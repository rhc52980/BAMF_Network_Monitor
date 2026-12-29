using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// Destination watchlists, stage one: names you want to hear about, checked against the lookups in your router's DNS log (the same Zeek dns.log the DNS card
/// reads, found through the same path). Each list names domains (example.com, or *.example.com for everything under it), says which devices it applies to,
/// and how long to wait before telling you about the same device and name again.
///
/// A match is a LOOKUP: the device asked for that name. It does not say the device connected. The alert and the history say so.
///
/// Off by default, and it does nothing without a list. It follows the log like tail -f (and reads the router's finished log files if they are given), looks at
/// each line cheaply first (is this one of the watched names?) and only then reads it properly. It never keeps what it reads: what is kept is one row for each
/// match that wasn't a repeat, for 90 days. Lookups from before BAMF began following the log (a few minutes of grace aside) are not alerted.
/// </summary>
public sealed class WatchlistWatch : BackgroundService
{
    /// <summary>When BAMF starts following the log, how far back it still tells you about: a restart or a first start should not read out the whole day.</summary>
    public static readonly TimeSpan LookBack = TimeSpan.FromMinutes(10);
    public const int MostAlertsPerRound = 10;
    public const string NoPath = "BAMF doesn't know where your router's DNS log is yet. Set it under Settings → Scanning, in The router's DNS log: the path of dns.log as BAMF sees it, such as /dns-log/dns.log.";
    private const int RememberMost = 5000;

    public sealed record State(bool Reading, string? Error, string? ArchiveError, string? LastRead, long Lines);
    private sealed record Found(DnsQuestion Q, List<Watchlists.Matcher.Match> Matches);
    private sealed record Pending(string Title, string Detail, long? HostId);

    private readonly HostStore _store;
    private readonly ScannerService _scanner;
    private readonly DnsClientLog _log;
    private readonly ILogger<WatchlistWatch> _logger;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly Dictionary<string, DateTimeOffset> _last = new();

    private DnsLogTail? _tail;
    private DnsLogArchive? _archive;
    private string _tailPath = "", _archivePath = "", _matcherKey = "";
    private Watchlists.Matcher _matcher = new(Array.Empty<Watchlist>());
    private DateTimeOffset _since;
    private DateTime _pruned = DateTime.MinValue;
    private string? _error, _archiveError, _lastRead;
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

    public State Snapshot() => new(_tail is not null && _error is null, _error, _archiveError, _lastRead, _lines);

    /// <summary>Forgets the position in the log, so the next time it starts again from the log's end.</summary>
    private void Reset()
    {
        _tail = null; _archive = null; _tailPath = ""; _archivePath = ""; _lines = 0; _lastRead = null; _archiveError = null;
        _last.Clear();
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
            void Take(string line)
            {
                _lines++;
                var domain = Watchlists.ExtractQuery(line);
                if (domain is null) return;
                var matches = _matcher.Find(domain);
                if (matches.Count == 0) return;
                var q = ZeekDns.Parse(line);
                if (q is null || q.At < _since) return;
                found.Add(new Found(q, matches));
            }

            ReadArchive(Take);
            var ok = ReadLive(Take);
            if (ok) { _error = null; _lastRead = now.UtcDateTime.ToString("o"); }

            // What the older files held is only read once, so it is dealt with even when the live file couldn't be read this time.
            var sent = await Process(found, ct);
            if (DateTime.UtcNow - _pruned > TimeSpan.FromHours(1)) { _store.PruneWatchlistHits(DateTime.UtcNow.AddDays(-HostStore.WatchlistKeepDays)); _pruned = DateTime.UtcNow; }
            return sent;
        }
        finally { _busy.Release(); }
    }

    private void ReadArchive(Action<string> take)
    {
        if (_archive is null) return;
        _archiveError = null;
        try { _archive.ReadNew(take, _logger); }
        catch (DirectoryNotFoundException) { _archiveError = $"There is no folder at {_archive.Folder}. In Docker, check that the folder is mounted into BAMF's container, and that the path is the one inside it."; }
        catch (UnauthorizedAccessException) { _archiveError = $"BAMF isn't allowed to read {_archive.Folder}."; }
        catch (IOException ex) { _logger.LogWarning(ex, "Watchlists: reading the folder {Folder} failed", _archive.Folder); _archiveError = $"Reading {_archive.Folder} failed: {ex.Message}"; }
    }

    /// <summary>False when the live file couldn't be read, with <see cref="_error"/> saying why.</summary>
    private bool ReadLive(Action<string> take)
    {
        try
        {
            var rounds = 0;
            do { foreach (var line in _tail!.ReadNew()) take(line); } while (_tail.Behind && ++rounds < 8);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _error = $"There is no file at {_tailPath}. In Docker, check that the log's folder is mounted into BAMF's container, and that the path is the one inside it.";
        }
        catch (UnauthorizedAccessException) { _error = $"BAMF isn't allowed to read {_tailPath}."; }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Watchlists: reading {Path} failed", _tailPath);
            _error = $"Reading {_tailPath} failed: {ex.Message}";
        }
        return false;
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

        foreach (var f in found.OrderBy(x => x.Q.At))
        {
            var q = f.Q;
            HostRecord? h = null;
            if (q.Mac != "") byMac.TryGetValue(q.Mac, out h);
            if (h is null && q.Ip != "") byIp.TryGetValue(q.Ip, out h);
            if (h is { Ignored: true }) continue;
            var mac = q.Mac != "" ? q.Mac : h is null ? "" : ZeekDns.NormalizeMac(h.Mac);
            var address = q.Ip != "" ? q.Ip : h?.Ip ?? "";

            foreach (var m in f.Matches.GroupBy(x => x.List.Id).Select(g => g.First()))
            {
                if (!Watchlists.AppliesTo(m.List, mac)) continue;
                var client = mac != "" ? mac : address;
                var k = $"{m.List.Id}|{client}|{q.Domain}";
                DateTimeOffset? last = _last.TryGetValue(k, out var cached) ? cached : _store.LastWatchlistHit(m.List.Id, client, q.Domain);
                if (last is { } l && Math.Abs((q.At - l).TotalHours) < m.List.CooldownHours) { _last[k] = l; continue; }
                _last[k] = q.At;

                var quiet = h is not null && _store.IsSnoozed(h.Id);
                var label = h is not null ? _store.AlertLabel(h) : address != "" ? address : mac;
                var who = h is not null ? _store.AlertName(h) : label;
                _store.AddWatchlistHit(q.At, m.List, mac, address, label, q.Domain, m.Pattern, !quiet);
                if (quiet) continue;
                var via = m.Pattern.StartsWith("*.", StringComparison.Ordinal) ? $" (it matches {m.Pattern})" : "";
                var hours = m.List.CooldownHours;
                pending.Add(new Pending($"{who} looked up {q.Domain}",
                    $"{label} looked up {q.Domain}, which is on your watchlist \"{m.List.Name}\"{via}. A lookup means it asked for the address; it doesn't mean it connected. " +
                    $"BAMF won't say it again for this device and name for {hours} hour{(hours == 1 ? "" : "s")}.", h?.Id));
            }
        }

        foreach (var p in pending.Take(MostAlertsPerRound))
            await Send(p.Title, p.Detail, p.HostId, ct);
        if (pending.Count > MostAlertsPerRound)
        {
            var more = pending.Count - MostAlertsPerRound;
            await Send($"{more} more watchlist lookup{(more == 1 ? "" : "s")}",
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
