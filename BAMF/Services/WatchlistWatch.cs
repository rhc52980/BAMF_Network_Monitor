using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// Destination watchlists: names you want to hear about, checked against your router's logs. Each list names domains (example.com, or *.example.com for
/// everything under it), says which devices it applies to, what it tells you about, and how long to wait before telling you about the same device and name again.
///
/// Two things can match. A LOOKUP is in the Zeek dns.log (the one the DNS card reads, found through the same path): the device asked for that name, which does
/// not say it connected. A CONNECTION is in the ssl.log beside it: the device started a secure connection to a server of that name and the handshake finished.
/// A lookup the filter answered with 0.0.0.0 or :: went nowhere, so it is kept in the history and never alerted. A connection that began and never finished is
/// kept in the history too; BAMF can't tell from the log whether something stopped it, so it never says "blocked".
///
/// Off by default, and it does nothing without a list. It follows the logs like tail -f (and reads the router's finished log files if they are given), looks at
/// each line cheaply first (is this one of the watched names?) and only then reads it properly. It never keeps what it reads: what is kept is one row for each
/// match that wasn't a repeat, for 90 days. Anything from before BAMF began following a log (a few minutes of grace aside) is not alerted.
/// </summary>
public sealed class WatchlistWatch : BackgroundService
{
    /// <summary>When BAMF starts following the log, how far back it still tells you about: a restart or a first start should not read out the whole day.</summary>
    public static readonly TimeSpan LookBack = TimeSpan.FromMinutes(10);
    public const int MostAlertsPerRound = 10;
    /// <summary>How long a connection that began without finishing is waited for before it counts as not completed (the finishing line follows within a moment).</summary>
    public static readonly TimeSpan TlsGrace = TimeSpan.FromMinutes(2);
    public const string NoPath = "BAMF doesn't know where your router's DNS log is yet. Set it under Settings → Scanning, in The router's DNS log: the path of dns.log as BAMF sees it, such as /dns-log/dns.log.";
    private const int RememberMost = 5000;

    public sealed record State(bool Reading, string? Error, string? ArchiveError, string? LastRead, long Lines, bool ConnectionsReading = false, string? ConnectionsError = null, string? NewestDns = null, string? NewestSsl = null);
    /// <summary>One thing the logs said that a list cares about. Kind is a <c>Watchlists.Kind…</c>; Mac is empty for a connection (the ssl.log has only the address).</summary>
    private sealed record Found(DateTimeOffset At, string Domain, string Mac, string Ip, string Kind, List<Watchlists.Matcher.Match> Matches, TlsHandshake? Tls = null);
    private sealed record Pending(string Title, string Detail, long? HostId, string Kind);
    /// <summary>A secure connection seen starting but not (yet) finishing, and when BAMF first saw it.</summary>
    private sealed record Unfinished(TlsHandshake Hello, List<Watchlists.Matcher.Match> Matches, DateTimeOffset Seen);

    private readonly HostStore _store;
    private readonly ScannerService _scanner;
    private readonly DnsClientLog _log;
    private readonly ILogger<WatchlistWatch> _logger;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Dictionary<string, DateTimeOffset> _last = new();

    private DnsLogTail? _tail, _sslTail;
    private DnsLogArchive? _archive, _sslArchive;
    private string _tailPath = "", _archivePath = "", _sslPath = "", _sslArchivePath = "", _matcherKey = "";
    private readonly Dictionary<string, Unfinished> _unfinished = new();
    private readonly HashSet<string> _connected = new();
    private DateTimeOffset _sslSince;
    private string? _sslError, _sslArchiveError;
    private Watchlists.Matcher _matcher = new(Array.Empty<Watchlist>());
    private DateTimeOffset _since;
    private DateTime _pruned = DateTime.MinValue;
    private string? _error, _archiveError, _lastRead;
    /// <summary>The time inside the newest line read from each log, so a log that has gone quiet can be seen. The file's own date would not do: a router starts a new file every few minutes.</summary>
    private DateTimeOffset? _newestDns, _newestSsl;
    private long _lines;

    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;
    /// <summary>How an alert goes out. Swapped out by tests.</summary>
    internal Func<string, string, long?, CancellationToken, Task> Send { get; set; }

    public WatchlistWatch(HostStore store, ScannerService scanner, DnsClientLog log, ILogger<WatchlistWatch> logger)
    {
        _store = store; _scanner = scanner; _log = log; _logger = logger;
        Send = (title, detail, hostId, ct) => _scanner.SendGenericAlert(title, detail, "watchlist", ct, hostId: hostId);
    }

    public bool Enabled => _store.WatchlistsOn;

    public State Snapshot() => new(_tail is not null && _error is null, _error, _archiveError, _lastRead, _lines, _sslTail is not null && _sslError is null, _sslError ?? _sslArchiveError,
        _newestDns?.UtcDateTime.ToString("o"), _newestSsl?.UtcDateTime.ToString("o"));

    /// <summary>The later of what was already newest and this line's time. A router clock that is ahead counts as now, so one odd line can't pin it in the future.</summary>
    private static DateTimeOffset? Newest(DateTimeOffset? newest, string? line, DateTimeOffset now)
    {
        if (line is null || Watchlists.ExtractTime(line) is not { } at) return newest;
        if (at > now) at = now;
        return newest is { } n && n >= at ? n : at;
    }

    /// <summary>Forgets the position in the log, so the next time it starts again from the log's end.</summary>
    private void Reset()
    {
        _tail = null; _archive = null; _tailPath = ""; _archivePath = ""; _lines = 0; _lastRead = null; _archiveError = null; _newestDns = null;
        _last.Clear();
        ResetConnections();
    }

    private void ResetConnections()
    {
        _sslTail = null; _sslArchive = null; _sslPath = ""; _sslArchivePath = ""; _sslError = null; _sslArchiveError = null; _newestSsl = null;
        _unfinished.Clear(); _connected.Clear();
    }

    /// <summary>The ssl.log is the file called that in the same folder as the DNS log.</summary>
    private static string SslPathFor(string dnsPath)
    {
        var dir = Path.GetDirectoryName(dnsPath);
        return string.IsNullOrEmpty(dir) ? "ssl.log" : Path.Combine(dir, "ssl.log");
    }

    /// <summary>Reads what the log gained since the last round and says what needs saying. Null when a round was already running.</summary>
    public async Task<int?> RunOnce(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) return null;
        try
        {
            var now = Now();
            var lists = _store.GetWatchlists().Where(l => l.On && l.Patterns.Count > 0).ToList();
            if (lists.Count == 0) { Reset(); _error = null; return 0; }

            var path = _log.Path;
            if (path == "") { Reset(); _error = NoPath; return 0; }
            if (_tail is null || _tailPath != path)
            {
                Reset();
                _tail = new DnsLogTail(path);
                _tailPath = path;
                _since = now - LookBack;
            }
            var archive = _log.ArchivePath;
            if (archive == "") { _archive = null; _archivePath = ""; _archiveError = null; }
            else if (_archive is null || _archivePath != archive) { _archive = new DnsLogArchive(archive); _archivePath = archive; }

            var key = JsonSerializer.Serialize(lists);
            if (key != _matcherKey) { _matcher = new Watchlists.Matcher(lists); _matcherKey = key; }

            var found = new List<Found>();
            string? lastDns = null;     // only the last line's time is read, once a round
            void TakeDns(string line)
            {
                _lines++;
                if (line.StartsWith('{')) lastDns = line;
                var domain = Watchlists.ExtractQuery(line);
                if (domain is null) return;
                var matches = _matcher.Find(domain);
                if (matches.Count == 0) return;
                var q = ZeekDns.Parse(line);
                if (q is null || q.At < _since) return;
                // An answer of 0.0.0.0 is the filter saying "nowhere": every list keeps it in its history, whatever it alerts on.
                var take = q.Sinkholed ? matches : matches.Where(m => m.List.TellsLookups).ToList();
                if (take.Count == 0) return;
                found.Add(new Found(q.At, q.Domain, q.Mac, q.Ip, q.Sinkholed ? Watchlists.KindSinkholed : Watchlists.KindLookup, take));
            }

            _archiveError = ReadArchive(_archive, TakeDns);
            var err = ReadLive(_tail!, TakeDns, $"There is no file at {_tailPath}. In Docker, check that the log's folder is mounted into BAMF's container, and that the path is the one inside it.");
            _error = err;
            _newestDns = Newest(_newestDns, lastDns, now);
            var ok = err is null;
            if (ok) _lastRead = now.UtcDateTime.ToString("o");

            ReadConnections(lists.Any(l => l.TellsConnections), path, now, found);

            // What the older files held is only read once, so it is dealt with even when the live file couldn't be read this time.
            var sent = await Process(found, ct);
            if (DateTime.UtcNow - _pruned > TimeSpan.FromHours(1)) { _store.PruneWatchlistHits(DateTime.UtcNow.AddDays(-HostStore.WatchlistKeepDays)); _pruned = DateTime.UtcNow; }
            return sent;
        }
        finally { _busy.Release(); }
    }

    /// <summary>Reads the router's finished log files, once each. The reason it couldn't, in words, or null.</summary>
    private string? ReadArchive(DnsLogArchive? archive, Action<string> take)
    {
        if (archive is null) return null;
        try { archive.ReadNew(take, _logger); return null; }
        catch (DirectoryNotFoundException) { return $"There is no folder at {archive.Folder}. In Docker, check that the folder is mounted into BAMF's container, and that the path is the one inside it."; }
        catch (UnauthorizedAccessException) { return $"BAMF isn't allowed to read {archive.Folder}."; }
        catch (IOException ex) { _logger.LogWarning(ex, "Watchlists: reading the folder {Folder} failed", archive.Folder); return $"Reading {archive.Folder} failed: {ex.Message}"; }
    }

    /// <summary>Reads what the live file gained. The reason it couldn't, in words, or null.</summary>
    private string? ReadLive(DnsLogTail tail, Action<string> take, string missing)
    {
        try
        {
            var rounds = 0;
            do { foreach (var line in tail.ReadNew()) take(line); } while (tail.Behind && ++rounds < 8);
            return null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return missing; }
        catch (UnauthorizedAccessException) { return $"BAMF isn't allowed to read {tail.Path}."; }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Watchlists: reading {Path} failed", tail.Path);
            return $"Reading {tail.Path} failed: {ex.Message}";
        }
    }

    /// <summary>
    /// The secure connections in the ssl.log beside the DNS log, when some list wants them. One connection is one uid, and the log may say it twice (it began;
    /// it finished), so each uid is counted once: finished means connected, and one that is still unfinished after <see cref="TlsGrace"/> did not complete.
    /// </summary>
    private void ReadConnections(bool want, string dnsPath, DateTimeOffset now, List<Found> found)
    {
        if (!want) { if (_sslTail is not null || _sslArchive is not null) ResetConnections(); return; }
        var path = SslPathFor(dnsPath);
        if (_sslTail is null || _sslPath != path)
        {
            ResetConnections();
            _sslTail = new DnsLogTail(path);
            _sslPath = path;
            _sslSince = now - LookBack;
        }
        var archive = _log.ArchivePath;
        if (archive == "") { _sslArchive = null; _sslArchivePath = ""; }
        else if (_sslArchive is null || _sslArchivePath != archive) { _sslArchive = new DnsLogArchive(archive, null, "ssl"); _sslArchivePath = archive; }

        string? lastSsl = null;
        void TakeTls(string line)
        {
            if (line.StartsWith('{')) lastSsl = line;
            var domain = Watchlists.ExtractServerName(line);
            if (domain is null) return;
            var matches = _matcher.Find(domain).Where(m => m.List.TellsConnections).ToList();
            if (matches.Count == 0) return;
            var hello = ZeekSsl.Parse(line);
            if (hello is null || hello.At < _sslSince || _connected.Contains(hello.Uid)) return;
            if (hello.Established)
            {
                _unfinished.Remove(hello.Uid);
                _connected.Add(hello.Uid);
                found.Add(new Found(hello.At, hello.Domain, "", hello.Ip, Watchlists.KindConnected, matches, hello));
            }
            else _unfinished.TryAdd(hello.Uid, new Unfinished(hello, matches, now));
        }

        _sslArchiveError = ReadArchive(_sslArchive, TakeTls);
        _sslError = ReadLive(_sslTail, TakeTls,
            $"There is no ssl.log beside the DNS log: BAMF looked for {path}. Lookups still work; connections need that file. In Docker, check that the folder it is in is mounted into BAMF's container.");
        _newestSsl = Newest(_newestSsl, lastSsl, now);

        foreach (var (uid, u) in _unfinished.ToList())
        {
            if (now - u.Seen < TlsGrace) continue;
            _unfinished.Remove(uid);
            found.Add(new Found(u.Hello.At, u.Hello.Domain, "", u.Hello.Ip, Watchlists.KindIncomplete, u.Matches, u.Hello));
        }
        if (_unfinished.Count > RememberMost) _unfinished.Clear();      // it only holds what happened in the last couple of minutes
        if (_connected.Count > RememberMost * 4) _connected.Clear();    // and the cooldown stops a repeat that slips through
    }

    private static string Word(string kind) => kind switch
    {
        Watchlists.KindConnected => "connected to",
        _ => "looked up",
    };

    /// <summary>Where a connection went, as a sentence for the alert (with a space before it), or nothing when the log didn't say.</summary>
    private static string Where(TlsHandshake? t)
    {
        if (t is null) return "";
        var port = t.DestPort > 0 ? $"port {t.DestPort}" : "";
        var to = t.DestIp != "" ? $"went to {t.DestIp}" + (port != "" ? $" on {port}" : "") : port != "" ? $"was on {port}" : "";
        if (to == "") return t.Version == "" ? "" : $" The connection used {t.Version}.";
        return $" The connection {to}" + (t.Version == "" ? "." : $", using {t.Version}.");
    }

    /// <summary>Turns what matched into history rows and alerts: the devices a list applies to, and not a repeat inside the list's wait.</summary>
    private async Task<int> Process(List<Found> found, CancellationToken ct)
    {
        if (found.Count == 0) return 0;
        if (_last.Count > RememberMost) _last.Clear();     // it is only a cache of the history table
        var hosts = _store.GetAll().Where(h => !h.Forgotten).ToList();
        var byMac = hosts.Where(h => ZeekDns.NormalizeMac(h.Mac) != "").GroupBy(h => ZeekDns.NormalizeMac(h.Mac)).ToDictionary(g => g.Key, g => g.First());
        var byIp = hosts.Where(h => h.Ip != "").GroupBy(h => h.Ip).ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.Online).First());
        var pending = new List<Pending>();

        foreach (var f in found.OrderBy(x => x.At))
        {
            HostRecord? h = null;
            if (f.Mac != "") byMac.TryGetValue(f.Mac, out h);
            if (h is null && f.Ip != "") byIp.TryGetValue(f.Ip, out h);
            if (h is { Ignored: true }) continue;
            var mac = f.Mac != "" ? f.Mac : h is null ? "" : ZeekDns.NormalizeMac(h.Mac);
            var address = f.Ip != "" ? f.Ip : h?.Ip ?? "";
            // A lookup that went nowhere and a connection that never finished are kept in the history and not alerted.
            var tells = f.Kind is Watchlists.KindLookup or Watchlists.KindConnected;

            foreach (var m in f.Matches.GroupBy(x => x.List.Id).Select(g => g.First()))
            {
                if (!Watchlists.AppliesTo(m.List, mac)) continue;
                var client = mac != "" ? mac : address;
                // A lookup and a connection to the same name are different things, each with its own wait.
                var k = $"{m.List.Id}|{client}|{f.Domain}|{f.Kind}";
                DateTimeOffset? last = _last.TryGetValue(k, out var cached) ? cached : _store.LastWatchlistHit(m.List.Id, client, f.Domain, f.Kind);
                if (last is { } l && Math.Abs((f.At - l).TotalHours) < m.List.CooldownHours) { _last[k] = l; continue; }
                _last[k] = f.At;

                var quiet = h is not null && _store.IsSnoozed(h.Id);
                var label = h is not null ? _store.AlertLabel(h) : address != "" ? address : mac;
                var who = h is not null ? _store.AlertName(h) : label;
                _store.AddWatchlistHit(f.At, m.List, mac, address, label, f.Domain, m.Pattern, tells && !quiet, f.Kind, f.Tls);
                if (!tells || quiet) continue;
                var via = m.Pattern.StartsWith("*.", StringComparison.Ordinal) ? $" (it matches {m.Pattern})" : "";
                var hours = m.List.CooldownHours;
                var again = $"BAMF won't say it again for this device and name for {hours} hour{(hours == 1 ? "" : "s")}.";
                var detail = f.Kind == Watchlists.KindConnected
                    ? $"{label} completed a secure connection to {f.Domain}, which is on your watchlist \"{m.List.Name}\"{via}.{Where(f.Tls)} BAMF can see that the connection was made, not what was sent over it. {again}"
                    : $"{label} looked up {f.Domain}, which is on your watchlist \"{m.List.Name}\"{via}. A lookup means it asked for the address; it doesn't mean it connected. {again}";
                pending.Add(new Pending($"{who} {Word(f.Kind)} {f.Domain}", detail, h?.Id, f.Kind));
            }
        }

        foreach (var p in pending.Take(MostAlertsPerRound))
            await Send(p.Title, p.Detail, p.HostId, ct);
        if (pending.Count > MostAlertsPerRound)
        {
            var more = pending.Count - MostAlertsPerRound;
            var noun = pending.All(p => p.Kind == Watchlists.KindLookup) ? "lookup" : "catch";
            await Send($"{more} more watchlist {noun}{(more == 1 ? "" : noun == "catch" ? "es" : "s")}",
                "Too many matched at once to send one alert each. The rest are in the watchlist history on the Activity tab: " + string.Join("; ", pending.Skip(MostAlertsPerRound).Take(5).Select(p => p.Title)) + (more > 5 ? "…" : "."), null, ct);
        }
        return pending.Count;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(60), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try { if (Enabled) await RunOnce(ct); else if (_tail is not null) Reset(); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "The watchlists failed"); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { break; }
        }
    }
}
