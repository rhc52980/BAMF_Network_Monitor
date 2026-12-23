using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>One DNS question as a gateway's own log recorded it: who asked, for what, and when.</summary>
public sealed record DnsQuestion(DateTimeOffset At, string Domain, string Type, string Mac, string Ip)
{
    /// <summary>What tells one asker from another: the MAC address when the log has one, otherwise the IP address.</summary>
    public string Client => Mac != "" ? Mac : Ip;
}

/// <summary>A lookup the filter blocked, as its own log has it. Type is empty when the filter didn't say.</summary>
public sealed record BlockedRow(DateTimeOffset At, string Domain, string Type);

public sealed record ClientCount(string Mac, string Ip, long Blocked);

/// <summary>Where a day's blocked lookups went: to the devices that asked, to "more than one device could have", to "not in the log", or to "older than the log".</summary>
public sealed record AttributionResult(List<ClientCount> Clients, long Several, long NotFound, long Before)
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
            return new DnsQuestion(DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(secs * 1000)), domain, Str(r, "qtype_name").ToUpperInvariant(), mac, ip);
        }
        catch (JsonException) { return null; }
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
    private readonly Queue<DnsQuestion> _order = new();                          // in the order they arrived
    private readonly int _max;
    private readonly Func<DateTimeOffset> _now;

    public DnsClientIndex(int max = MostEntries, Func<DateTimeOffset>? now = null)
    {
        _max = max;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public int Count { get { lock (_lock) return _order.Count; } }

    /// <summary>When the log's oldest kept question was asked (the log's own order, so close enough), or null with nothing kept.</summary>
    public DateTimeOffset? Oldest { get { lock (_lock) return _order.Count == 0 ? null : _order.Peek().At; } }

    public void Add(DnsQuestion q)
    {
        lock (_lock)
        {
            if (!_byDomain.TryGetValue(q.Domain, out var list)) _byDomain[q.Domain] = list = new();
            // The log is written in time order, so this is nearly always the end of the list.
            var i = list.Count;
            while (i > 0 && list[i - 1].At > q.At) i--;
            list.Insert(i, q);
            _order.Enqueue(q);
            var cutoff = _now() - Window;
            while (_order.Count > 0 && (_order.Count > _max || _order.Peek().At < cutoff))
            {
                var old = _order.Dequeue();
                if (!_byDomain.TryGetValue(old.Domain, out var l)) continue;
                var ix = l.IndexOf(old);
                if (ix >= 0) l.RemoveAt(ix);
                if (l.Count == 0) _byDomain.Remove(old.Domain);
            }
        }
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
        var by = new Dictionary<string, (string Mac, string Ip, long N)>();
        long several = 0, notFound = 0, before = 0;
        foreach (var row in rows)
        {
            // From before the log begins: nothing can be said about it, which is different from the log having no record.
            if (oldest is null || row.At < oldest.Value - Tolerance) { before++; continue; }
            switch (Match(row, out var who))
            {
                case Found.One:
                    by.TryGetValue(who!.Client, out var had);
                    by[who.Client] = (who.Mac, who.Ip != "" ? who.Ip : had.Ip, had.N + 1);
                    break;
                case Found.Several: several++; break;
                default: notFound++; break;
            }
        }
        var clients = by.Values.OrderByDescending(v => v.N).ThenBy(v => v.Mac != "" ? v.Mac : v.Ip, StringComparer.Ordinal).Select(v => new ClientCount(v.Mac, v.Ip, v.N)).ToList();
        return new AttributionResult(clients, several, notFound, before);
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
/// The gateway's DNS log as BAMF uses it: which file, whether it is switched on, and what it holds. Off by default; it needs the file's path first.
/// Read only (the file is only opened to read it, so a read-only mount is fine) and nothing it holds is saved: a restart reads the file again.
/// </summary>
public sealed class DnsClientLog
{
    private readonly HostStore _store;
    private readonly ILogger<DnsClientLog> _log;
    private DnsLogTail? _tail;

    public DnsClientIndex Index { get; private set; } = new();
    public long Lines { get; private set; }
    public string? Error { get; private set; }

    public DnsClientLog(HostStore store, ILogger<DnsClientLog> log) { _store = store; _log = log; }

    public string Path => (_store.GetSetting("dnsClientLogPath") ?? "").Trim();
    /// <summary>Which device NextDNS (or any filter) lists the gateway as: its ID or its name.</summary>
    public string Gateway => (_store.GetSetting("dnsClientLogGateway") ?? "").Trim();
    public bool On => _store.GetSetting("dnsClientLogOn") == "true" && Path != "";

    /// <summary>A path that can be used: a whole path, to a file, with nothing odd in it. Null is fine; otherwise why not.</summary>
    public static string? CheckPath(string path)
    {
        path = path.Trim();
        if (path.Length > 500 || path.Contains('\0') || !System.IO.Path.IsPathRooted(path) || path.EndsWith('/') || path.EndsWith('\\'))
            return "Give the whole path of the DNS log file, like /dns-log/current/dns.log.";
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
        }
        try
        {
            var rounds = 0;
            do
            {
                foreach (var line in _tail.ReadNew())
                {
                    var q = ZeekDns.Parse(line);
                    if (q is null) continue;
                    Index.Add(q);
                    Lines++;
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

    private string Fail(string why)
    {
        Error = why;
        return why;
    }

    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
}
