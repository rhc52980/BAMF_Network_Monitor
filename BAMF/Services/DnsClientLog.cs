using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>One DNS question as a gateway's own log recorded it: who asked, for what, and when.</summary>
public sealed record DnsQuestion(DateTimeOffset At, string Domain, string Type, string Mac, string Ip, bool Sinkholed = false)
{
    /// <summary>What tells one asker from another: the MAC address when the log has one, otherwise the IP address.</summary>
    public string Client => Mac != "" ? Mac : Ip;
}

/// <summary>A lookup the filter blocked, as its own log has it. Type is empty when the filter didn't say. Reason is the first blocklist (or setting) that blocked it, MoreReasons how many others did too.</summary>
public sealed record BlockedRow(DateTimeOffset At, string Domain, string Type, string Reason = "", int MoreReasons = 0);

/// <summary>One blocked lookup that a single device asked for: what a device's blocked count is made of.</summary>
public sealed record BlockedEvent(DateTimeOffset At, string Domain, string Type, string Reason, int MoreReasons);

/// <summary>A device that asked for a name around the time of a blocked lookup: one of those it could have been.</summary>
public sealed record Candidate(string Mac, string Ip);

/// <summary>Why a blocked lookup was not given to one device.</summary>
public static class Why
{
    public const string Several = "several";       // more than one device asked for that name around then
    public const string NotFound = "notfound";     // the router's log has nothing for it
    public const string Before = "before";         // older than the log's first line
}

/// <summary>A blocked lookup the log could not give to one device, with the reason. Candidates are the devices that could have asked (only for Several).</summary>
public sealed record UnattributedRow(DateTimeOffset At, string Domain, string Type, string Reason, int MoreReasons, string Why, List<Candidate> Candidates);

/// <summary>What the device asked for that was blocked is kept for the newest <see cref="Attribution.MostEventsPerDevice"/> only; Blocked is the whole count.</summary>
public sealed record ClientCount(string Mac, string Ip, long Blocked, List<BlockedEvent>? Events = null);

public static class Attribution
{
    public const int MostEventsPerDevice = 500;
    public const int MostUnattributed = 500;
    public const int MostCandidates = 8;
}

/// <summary>Where a day's blocked lookups went: to the devices that asked, to "more than one device could have", to "not in the log", or to "older than the log".</summary>
public sealed record AttributionResult(List<ClientCount> Clients, long Several, long NotFound, long Before, List<UnattributedRow>? Unattributed = null)
{
    public long Matched => Clients.Sum(c => c.Blocked);
}

/// <summary>
/// Reads one line of a Zeek JSON dns.log: Firewalla keeps one, and so does anything else built on Zeek. Each line is a question a device asked the
/// gateway, with the address and MAC of the device that asked. That is what a filter in the cloud can't know when the gateway forwards every question
/// to it under its own name.
/// </summary>
public static class ZeekDns
{
    public static DnsQuestion? Parse(string line)
    {
        line = line.Trim();
        if (line.Length < 2 || line[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (!r.TryGetProperty("ts", out var ts) || ts.ValueKind != JsonValueKind.Number || !ts.TryGetDouble(out var secs) || secs < 1e9 || secs > 4e9) return null;
            var domain = NormalizeDomain(Str(r, "query"));
            if (domain == "") return null;
            var mac = NormalizeMac(Str(r, "orig_l2_addr"));
            var ip = Str(r, "id.orig_h");
            if (ip == "" && r.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Object) ip = Str(id, "orig_h");
            if (mac == "" && ip == "") return null;
            return new DnsQuestion(DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(secs * 1000)), domain, Str(r, "qtype_name").ToUpperInvariant(), mac, ip, IsSinkholed(r));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Whether the answer was a filter's "nowhere": a lookup that came back with addresses, all of them 0.0.0.0 or ::. A name that does not resolve
    /// (NXDOMAIN, no answers) is not this. Other answers in the same reply (a CNAME on the way) are ignored.
    /// </summary>
    private static bool IsSinkholed(JsonElement r)
    {
        if (!r.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Array) return false;
        var addresses = 0;
        foreach (var a in answers.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.String || !System.Net.IPAddress.TryParse(a.GetString(), out var ip)) continue;
            if (!ip.Equals(System.Net.IPAddress.Any) && !ip.Equals(System.Net.IPAddress.IPv6Any)) return false;
            addresses++;
        }
        return addresses > 0;
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Lower case and without the dot at the end, so the same name written two ways is one name.</summary>
    public static string NormalizeDomain(string s) => s.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>AA:BB:CC:DD:EE:FF from the same six pairs with colons or hyphens in either case; empty for anything else.</summary>
    public static string NormalizeMac(string s)
    {
        var hex = new StringBuilder(12);
        foreach (var c in s.Trim())
        {
            if (c is ':' or '-') continue;
            if (!Uri.IsHexDigit(c)) return "";
            hex.Append(char.ToUpperInvariant(c));
        }
        if (hex.Length != 12) return "";
        var h = hex.ToString();
        return string.Join(':', Enumerable.Range(0, 6).Select(i => h.Substring(i * 2, 2)));
    }
}

/// <summary>
/// What the gateway's log says was asked, kept in memory for a day (and at most <see cref="MostEntries"/> questions: the oldest go first), so that a blocked
/// lookup from the filter can be matched to the device that asked for it. Nothing is written to disk.
/// </summary>
public sealed class DnsClientIndex
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);
    public const int MostEntries = 200_000;
    /// <summary>How far apart in time the gateway's record and the filter's record of the same question may be. They were 4 ms apart in a real test; this leaves room for clocks that disagree a little.</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(2);

    public enum Found { None, One, Several }

    private readonly object _lock = new();
    private readonly Dictionary<string, List<DnsQuestion>> _byDomain = new();   // each list in time order
    private readonly PriorityQueue<DnsQuestion, DateTimeOffset> _order = new();   // the earliest question first, whatever order they arrived in
    private readonly int _max;
    private readonly Func<DateTimeOffset> _now;

    public DnsClientIndex(int max = MostEntries, Func<DateTimeOffset>? now = null)
    {
        _max = max;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public int Count { get { lock (_lock) return _order.Count; } }

    /// <summary>When the earliest question kept was asked, or null with nothing kept. Older files can be read after newer ones (the router's folder is set after the live file was first read), so this is the earliest time, not the first to arrive.</summary>
    public DateTimeOffset? Oldest { get { lock (_lock) return _order.Count == 0 ? null : _order.Peek().At; } }

    /// <summary>Keeps the question. False when it was already there: the same device asking for the same name at the same moment, which is what reading a file twice gives.</summary>
    public bool Add(DnsQuestion q)
    {
        lock (_lock)
        {
            if (!_byDomain.TryGetValue(q.Domain, out var list)) _byDomain[q.Domain] = list = new();
            // The log is written in time order, so this is nearly always the end of the list.
            var i = list.Count;
            while (i > 0 && list[i - 1].At > q.At) i--;
            for (var j = i - 1; j >= 0 && list[j].At == q.At; j--)
                if (list[j].Client == q.Client && list[j].Type == q.Type) return false;
            list.Insert(i, q);
            _order.Enqueue(q, q.At);
            var cutoff = _now() - Window;
            while (_order.Count > 0 && (_order.Count > _max || _order.Peek().At < cutoff))
            {
                var old = _order.Dequeue();
                if (!_byDomain.TryGetValue(old.Domain, out var l)) continue;
                var ix = l.IndexOf(old);
                if (ix >= 0) l.RemoveAt(ix);
                if (l.Count == 0) _byDomain.Remove(old.Domain);
            }
            return true;
        }
    }

    /// <summary>The devices that asked for this name near this time, for a lookup that <see cref="Match"/> found several for. The same scan, so it names exactly the ones that made it ambiguous.</summary>
    public List<Candidate> Candidates(BlockedRow row)
    {
        var found = new List<Candidate>();
        var seen = new HashSet<string>();
        lock (_lock)
        {
            if (!_byDomain.TryGetValue(row.Domain, out var list)) return found;
            var from = row.At - Tolerance;
            var to = row.At + Tolerance;
            int lo = 0, hi = list.Count;
            while (lo < hi) { var mid = (lo + hi) / 2; if (list[mid].At < from) lo = mid + 1; else hi = mid; }
            for (var i = lo; i < list.Count && list[i].At <= to && found.Count < Attribution.MostCandidates; i++)
            {
                var q = list[i];
                if (row.Type != "" && q.Type != "" && q.Type != row.Type) continue;
                if (seen.Add(q.Client)) found.Add(new Candidate(q.Mac, q.Ip));
            }
        }
        return found;
    }

    /// <summary>Who asked for this name, near this time. Several when more than one device did: then it is not known which of them was blocked.</summary>
    public Found Match(BlockedRow row, out DnsQuestion? who)
    {
        who = null;
        lock (_lock)
        {
            if (!_byDomain.TryGetValue(row.Domain, out var list)) return Found.None;
            var from = row.At - Tolerance;
            var to = row.At + Tolerance;
            // The first question that is not too early.
            int lo = 0, hi = list.Count;
            while (lo < hi) { var mid = (lo + hi) / 2; if (list[mid].At < from) lo = mid + 1; else hi = mid; }
            string? client = null;
            for (var i = lo; i < list.Count && list[i].At <= to; i++)
            {
                var q = list[i];
                // A filter that doesn't say what type was asked matches any; so does a log line without one.
                if (row.Type != "" && q.Type != "" && q.Type != row.Type) continue;
                if (client is null) { client = q.Client; who = q; }
                else if (client != q.Client) return Found.Several;
            }
            return client is null ? Found.None : Found.One;
        }
    }

    /// <summary>Sorts a day's blocked lookups by who asked. Every row ends up in exactly one place, so the parts add up to the whole.</summary>
    public AttributionResult Attribute(IEnumerable<BlockedRow> rows)
    {
        var oldest = Oldest;
        var by = new Dictionary<string, (string Mac, string Ip, long N, List<BlockedEvent> Events)>();
        long several = 0, notFound = 0, before = 0;
        var left = new List<UnattributedRow>();
        UnattributedRow Left(BlockedRow r, string why, List<Candidate>? who = null) => new(r.At, r.Domain, r.Type, r.Reason, r.MoreReasons, why, who ?? new());
        foreach (var row in rows)
        {
            // From before the log begins: nothing can be said about it, which is different from the log having no record.
            if (oldest is null || row.At < oldest.Value - Tolerance) { before++; left.Add(Left(row, Why.Before)); continue; }
            switch (Match(row, out var who))
            {
                case Found.One:
                    by.TryGetValue(who!.Client, out var had);
                    var events = had.Events ?? new List<BlockedEvent>();
                    events.Add(new BlockedEvent(row.At, row.Domain, row.Type, row.Reason, row.MoreReasons));
                    by[who.Client] = (who.Mac, who.Ip != "" ? who.Ip : had.Ip, had.N + 1, events);
                    break;
                case Found.Several: several++; left.Add(Left(row, Why.Several, Candidates(row))); break;
                default: notFound++; left.Add(Left(row, Why.NotFound)); break;
            }
        }
        var clients = by.Values.OrderByDescending(v => v.N).ThenBy(v => v.Mac != "" ? v.Mac : v.Ip, StringComparer.Ordinal).Select(v => new ClientCount(v.Mac, v.Ip, v.N,
            v.Events.OrderByDescending(e => e.At).ThenBy(e => e.Domain, StringComparer.Ordinal).Take(Attribution.MostEventsPerDevice).ToList())).ToList();
        // The newest of the ones that could not be given to a device, so they can be looked at: counted above, listed here.
        var unattributed = left.OrderByDescending(e => e.At).ThenBy(e => e.Domain, StringComparer.Ordinal).Take(Attribution.MostUnattributed).ToList();
        return new AttributionResult(clients, several, notFound, before, unattributed);
    }
}

/// <summary>
/// Follows a log file that something else keeps writing to, like <c>tail -f</c>: each call gives the whole lines added since the last. It notices when the
/// file was rotated or emptied (it is shorter than where it had got to, or no longer starts the way it did) and starts again from the top of the new one,
/// and it waits for a line to be finished rather than reading half of it.
/// </summary>
public sealed class DnsLogTail
{
    /// <summary>The most it reads at once, and (the first time) the most it goes back into a large file: the end of it is what is wanted.</summary>
    public const int ChunkMost = 32 * 1024 * 1024;
    public const int FirstReadMost = 64 * 1024 * 1024;
    private const int HeadBytes = 256;

    public string Path { get; }
    private long _pos;
    private byte[] _head = Array.Empty<byte>();
    private bool _first = true;

    /// <summary>True when there was more in the file than one call read, so asking again gets more.</summary>
    public bool Behind { get; private set; }

    /// <summary>How many times the file was found replaced or emptied. Whatever was written to the old one after the last look is not in the new one.</summary>
    public int Rotations { get; private set; }

    public DnsLogTail(string path) => Path = path;

    /// <summary>The whole lines added since the last call. Throws what opening the file throws (not found, no permission), for the caller to put plainly.</summary>
    public List<string> ReadNew()
    {
        using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var len = fs.Length;
        var skipFirstLine = false;
        if (_pos > 0 && (len < _pos || !HeadMatches(fs)))
        {
            _pos = 0;
            _head = Array.Empty<byte>();
            Rotations++;
        }
        if (_pos == 0 && _first && len > FirstReadMost)
        {
            _pos = len - FirstReadMost;
            skipFirstLine = true;     // it will start in the middle of a line
        }
        _first = false;

        var want = (int)Math.Min(ChunkMost, len - _pos);
        Behind = false;
        var lines = new List<string>();
        if (want <= 0) return lines;
        fs.Seek(_pos, SeekOrigin.Begin);
        var buf = new byte[want];
        var got = 0;
        while (got < want) { var n = fs.Read(buf, got, want - got); if (n <= 0) break; got += n; }

        if (got == 0) return lines;     // the file shrank while it was being read: the next call finds out why
        var last = Array.LastIndexOf(buf, (byte)'\n', got - 1);
        if (last < 0)
        {
            // No finished line yet: wait for it. Unless it fills the whole read, which is not a log line at all.
            if (got >= ChunkMost) _pos += got;
            Behind = _pos < len && got >= ChunkMost;
            return lines;
        }
        var text = Encoding.UTF8.GetString(buf, 0, last);
        var parts = text.Split('\n');
        for (var i = skipFirstLine ? 1 : 0; i < parts.Length; i++) lines.Add(parts[i].TrimEnd('\r'));
        var startedAtTop = _pos == 0;
        _pos += last + 1;
        if (startedAtTop || _head.Length < HeadBytes) RememberHead(fs);
        Behind = _pos < len;
        return lines;
    }

    private bool HeadMatches(FileStream fs)
    {
        if (_head.Length == 0) return true;
        var cur = new byte[_head.Length];
        fs.Seek(0, SeekOrigin.Begin);
        var got = 0;
        while (got < cur.Length) { var n = fs.Read(cur, got, cur.Length - got); if (n <= 0) break; got += n; }
        return got == cur.Length && cur.AsSpan().SequenceEqual(_head);
    }

    private void RememberHead(FileStream fs)
    {
        var n = (int)Math.Min(HeadBytes, Math.Min(_pos, fs.Length));
        if (n <= _head.Length) return;
        var b = new byte[n];
        fs.Seek(0, SeekOrigin.Begin);
        var got = 0;
        while (got < n) { var r = fs.Read(b, got, n - got); if (r <= 0) break; got += r; }
        _head = got == n ? b : _head;
    }
}

/// <summary>
/// The gateway's older log files. A router like a Firewalla starts a new dns.log every few minutes and keeps the finished ones, gzipped, in a folder for
/// each day; what was asked between two looks at the live file is only in them. This reads the ones from the last day, oldest first, each once. It only reads.
/// </summary>
public sealed class DnsLogArchive
{
    /// <summary>The most one file may grow to when unpacked, and the longest line kept: a damaged or hostile file must not fill the memory.</summary>
    public const long MostCharsPerFile = 64L * 1024 * 1024;
    public const int MostLineChars = 1024 * 1024;
    /// <summary>How many of the newest dated folders (2026-12-23 and so on) are looked in. Three, so a router on another clock is still covered.</summary>
    public const int DatedFolders = 3;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(10);

    private readonly HashSet<string> _done = new();
    private readonly Func<DateTimeOffset> _now;

    public string Folder { get; }
    /// <summary>How many of the files in the last day have been read.</summary>
    public int Files { get; private set; }
    /// <summary>How many could not be unpacked, the last time.</summary>
    public int Bad { get; private set; }

    /// <summary>The start of the file names this reads: "dns" for the lookups, "ssl" for the secure connections the same router logs beside them.</summary>
    public string Prefix { get; }

    public DnsLogArchive(string folder, Func<DateTimeOffset>? now = null, string prefix = "dns")
    {
        Folder = folder;
        Prefix = prefix;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Hands every line of the files not read yet to <paramref name="onLine"/>, oldest file first. Throws what listing the folder throws, for the caller to put plainly.</summary>
    public int ReadNew(Action<string> onLine, ILogger? log = null)
    {
        var dirs = new List<string> { Folder };
        dirs.AddRange(Directory.EnumerateDirectories(Folder)
            .Where(d => DateTime.TryParseExact(System.IO.Path.GetFileName(d), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .OrderByDescending(d => System.IO.Path.GetFileName(d), StringComparer.Ordinal).Take(DatedFolders));

        var now = _now();
        var oldest = now - DnsClientIndex.Window - Margin;
        var found = new List<(string Path, string Key, DateTime Written)>();
        foreach (var dir in dirs)
        {
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                var name = System.IO.Path.GetFileName(path);
                if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) continue;
                FileInfo fi;
                try { fi = new FileInfo(path); if (!fi.Exists) continue; }
                catch (IOException) { continue; }
                found.Add((path, $"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}", fi.LastWriteTimeUtc));
            }
        }
        // What is no longer there (or no longer the same file) is forgotten, so this does not grow for ever.
        var keys = found.Select(f => f.Key).ToHashSet();
        _done.RemoveWhere(k => !keys.Contains(k));

        var read = 0;
        var bad = 0;
        foreach (var f in found.OrderBy(f => f.Written).ThenBy(f => f.Path, StringComparer.Ordinal))
        {
            if (_done.Contains(f.Key) || f.Written < oldest.UtcDateTime) continue;
            // One written a moment ago may still be being written; it is picked up once it has settled.
            var age = now.UtcDateTime - f.Written;
            if (age >= TimeSpan.Zero && age < Settle) continue;
            _done.Add(f.Key);
            if (ReadFile(f.Path, onLine, log)) read++; else bad++;
        }
        Bad = bad;
        Files = found.Count(f => f.Written >= oldest.UtcDateTime && _done.Contains(f.Key));
        return read;
    }

    private static bool ReadFile(string path, Action<string> onLine, ILogger? log)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var rd = new StreamReader(gz, new UTF8Encoding(false), true);
            var buf = new char[64 * 1024];
            var line = new StringBuilder();
            long total = 0;
            var tooLong = false;
            int n;
            while ((n = rd.Read(buf, 0, buf.Length)) > 0)
            {
                total += n;
                for (var i = 0; i < n; i++)
                {
                    var c = buf[i];
                    if (c == '\n')
                    {
                        if (!tooLong && line.Length > 0) onLine(line.ToString().TrimEnd('\r'));
                        line.Clear();
                        tooLong = false;
                    }
                    else if (line.Length < MostLineChars) line.Append(c);
                    else tooLong = true;
                }
                if (total > MostCharsPerFile)
                {
                    log?.LogWarning("DNS client log: {Path} unpacks to more than {Most} characters; the rest was not read", path, MostCharsPerFile);
                    return true;
                }
            }
            if (!tooLong && line.Length > 0) onLine(line.ToString().TrimEnd('\r'));
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException or UnauthorizedAccessException)
        {
            log?.LogWarning("DNS client log: {Path} could not be unpacked: {Why}", path, ex.Message);
            return false;
        }
    }
}

/// <summary>
/// The gateway's DNS log as BAMF uses it: which file, whether it is switched on, and what it holds. Off by default; it needs the file's path first.
/// Read only (the file is only opened to read it, so a read-only mount is fine) and nothing it holds is saved: a restart reads the file again.
/// </summary>
public sealed class DnsClientLog
{
    private readonly HostStore _store;
    private readonly ILogger<DnsClientLog> _log;
    private DnsLogTail? _tail;
    private DnsLogArchive? _archive;

    public DnsClientIndex Index { get; private set; } = new();
    public long Lines { get; private set; }
    public string? Error { get; private set; }
    /// <summary>Why the older files could not be read, or null. Apart from <see cref="Error"/>: the live file is still read when this is set.</summary>
    public string? ArchiveError { get; private set; }
    public int ArchiveFiles => _archive?.Files ?? 0;
    /// <summary>How many times the live file was found replaced since BAMF began following it.</summary>
    public int Rotations => _tail?.Rotations ?? 0;

    public DnsClientLog(HostStore store, ILogger<DnsClientLog> log) { _store = store; _log = log; }

    public string Path => (_store.GetSetting("dnsClientLogPath") ?? "").Trim();
    /// <summary>Which device NextDNS (or any filter) lists the gateway as: its ID or its name.</summary>
    public string Gateway => (_store.GetSetting("dnsClientLogGateway") ?? "").Trim();
    public bool On => _store.GetSetting("dnsClientLogOn") == "true" && Path != "";
    /// <summary>The folder where the router keeps its finished log files. Empty when there is none, which is how it was before this setting.</summary>
    public string ArchivePath => (_store.GetSetting("dnsClientLogArchive") ?? "").Trim();

    /// <summary>A path that can be used: a whole path, to a file, with nothing odd in it. Null is fine; otherwise why not.</summary>
    public static string? CheckPath(string path)
    {
        path = path.Trim();
        if (path.Length > 500 || path.Contains('\0') || !System.IO.Path.IsPathRooted(path) || path.EndsWith('/') || path.EndsWith('\\'))
            return "Give the whole path of the DNS log file, like /dns-log/dns.log.";
        return null;
    }

    /// <summary>A folder that can be used: a whole path, not a file, with nothing odd in it. Null is fine; otherwise why not. It need not exist yet: in Docker it may not be mounted.</summary>
    public static string? CheckFolder(string path)
    {
        path = path.Trim();
        if (path.Length > 500 || path.Contains('\0') || !System.IO.Path.IsPathRooted(path))
            return "Give the whole path of the folder where your router keeps its older log files, like /dns-archive.";
        if (File.Exists(path)) return "That is a file. Give the folder that holds the older log files.";
        return null;
    }

    /// <summary>Reads what the log has gained since the last time. Null when it went well, otherwise what to tell the person.</summary>
    public string? Refresh()
    {
        if (!On) return null;
        if (_tail is null || _tail.Path != Path)
        {
            _tail = new DnsLogTail(Path);
            Index = new DnsClientIndex();
            Lines = 0;
            _archive = null;     // what it read went with the old index
        }
        var archive = ArchivePath;
        if (archive == "") { _archive = null; ArchiveError = null; }
        else if (_archive is null || _archive.Folder != archive) _archive = new DnsLogArchive(archive);
        ReadArchive();
        try
        {
            var rounds = 0;
            do
            {
                foreach (var line in _tail.ReadNew())
                {
                    var q = ZeekDns.Parse(line);
                    if (q is null) continue;
                    if (Index.Add(q)) Lines++;
                }
            } while (_tail.Behind && ++rounds < 8);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Fail($"There is no file at {Path}. In Docker, check that the log's folder is mounted into BAMF's container, and that the path is the one inside it.");
        }
        catch (UnauthorizedAccessException)
        {
            return Fail($"BAMF isn't allowed to read {Path}.");
        }
        catch (IOException ex)
        {
            _log.LogWarning(ex, "DNS client log: reading {Path} failed", Path);
            return Fail($"Reading {Path} failed: {ex.Message}");
        }
        if (Index.Count == 0) return Fail($"{Path} has no DNS questions BAMF can read yet. It needs the Zeek dns.log in JSON, with each device's address.");
        Error = null;
        return null;
    }

    /// <summary>The older files first, so the questions arrive in the order they were asked. A problem here is noted but does not stop the live file being read.</summary>
    private void ReadArchive()
    {
        if (_archive is null) return;
        ArchiveError = null;
        try
        {
            _archive.ReadNew(line =>
            {
                var q = ZeekDns.Parse(line);
                if (q is not null && Index.Add(q)) Lines++;
            }, _log);
        }
        catch (DirectoryNotFoundException)
        {
            ArchiveError = $"There is no folder at {_archive.Folder}. In Docker, check that the folder is mounted into BAMF's container, and that the path is the one inside it.";
        }
        catch (UnauthorizedAccessException)
        {
            ArchiveError = $"BAMF isn't allowed to read {_archive.Folder}.";
        }
        catch (IOException ex)
        {
            _log.LogWarning(ex, "DNS client log: reading the folder {Folder} failed", _archive.Folder);
            ArchiveError = $"Reading {_archive.Folder} failed: {ex.Message}";
        }
    }

    private string Fail(string why)
    {
        Error = why;
        return why;
    }

    /// <summary>How a name is told from another when counting distinct ones: without case or a trailing dot, and with A and AAAA lookups of it as one.</summary>
    public static string DomainKey(string domain) => domain.Trim().TrimEnd('.').ToLowerInvariant();

    public static int DistinctDomains(IEnumerable<BlockedEvent> events) => events.Select(e => DomainKey(e.Domain)).Distinct().Count();

    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
}
