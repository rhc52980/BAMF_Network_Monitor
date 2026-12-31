using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

using System.Text.Json;

namespace LanWatch.Services;

/// <summary>One watchlist: names to listen for, which devices it applies to, and how often to repeat itself. Kept as JSON in the "watchlists" setting.</summary>
public sealed class Watchlist
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool On { get; set; } = true;
    /// <summary>Exact names (example.com) and wildcards (*.example.com), lower case, without a dot at the end.</summary>
    public List<string> Patterns { get; set; } = new();
    /// <summary>"all" devices, or "some": only the ones in <see cref="Devices"/>.</summary>
    public string Scope { get; set; } = "all";
    /// <summary>MAC addresses (AA:BB:CC:DD:EE:FF). Names a device that BAMF forgets and meets again by the one thing that stays the same.</summary>
    public List<string> Devices { get; set; } = new();
    /// <summary>Devices the list never applies to, whatever the scope.</summary>
    public List<string> Except { get; set; } = new();
    public int CooldownHours { get; set; } = Watchlists.DefaultCooldownHours;
    /// <summary>What the list tells you about: "lookups" (a device asked for the name), "connections" (it finished a secure connection to it) or "both". Lists made before connections existed read as "lookups".</summary>
    public string Alert { get; set; } = Watchlists.AlertLookups;

    public bool TellsLookups => Alert != Watchlists.AlertConnections;
    public bool TellsConnections => Alert != Watchlists.AlertLookups;
}

/// <summary>What the person typed for a list, before it is checked. Patterns is one per line (commas and spaces work too).</summary>
public sealed record WatchlistInput(string? Name, bool? On, string? Patterns, string? Scope, List<string>? Devices, List<string>? Except, int? CooldownHours, string? Alert = null);

/// <summary>Checking what a list says and finding which lists a lookup belongs to. Names only: a lookup shows that a device asked for something, not that it got there.</summary>
public static partial class Watchlists
{
    public const int Max = 20, MaxPatterns = 100, MaxNameLength = 60, MaxDevices = 200;
    public const int DefaultCooldownHours = 24, MinCooldownHours = 1, MaxCooldownHours = 168;

    public const string AlertLookups = "lookups", AlertConnections = "connections", AlertBoth = "both";

    /// <summary>What a row in the history is: the device asked for the name, the filter answered "nowhere" (0.0.0.0), a secure connection was made, or one started and never finished.</summary>
    public const string KindLookup = "lookup", KindSinkholed = "sinkholed", KindConnected = "connected", KindIncomplete = "incomplete";

    [GeneratedRegex("^[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?$")]
    private static partial Regex LabelRx();

    /// <summary>Splits what was typed into names: a line, a comma or a space apart. Blanks are dropped; a name given twice is kept once.</summary>
    public static List<string> SplitPatterns(string? text) =>
        (text ?? "").Split(new[] { '\n', '\r', ',', ' ', '\t', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s != "").ToList();

    /// <summary>
    /// A name BAMF can match, in its stored form (lower case, no dot at the end), or null with the reason in <paramref name="error"/>.
    /// Two forms: example.com, which is only that name, and *.example.com, which is every name under it (not example.com itself).
    /// </summary>
    public static string? NormalizePattern(string raw, out string error)
    {
        error = "";
        var p = raw.Trim().TrimEnd('.').ToLowerInvariant();
        if (p == "") { error = "A name is empty."; return null; }
        if (p.Length > 300) { error = $"\"{Shorten(raw)}\" is too long to be a domain name."; return null; }
        if (IPAddress.TryParse(p, out _) || p.Contains('/') && IsAddressRange(p))
        {
            error = $"\"{Shorten(raw)}\" is an address. Addresses and ranges aren't supported yet; add domain names like example.com or *.example.com.";
            return null;
        }
        var wildcard = p.StartsWith("*.", StringComparison.Ordinal);
        var body = wildcard ? p[2..] : p;
        if (body.Contains('*')) { error = $"\"{Shorten(raw)}\" has a * in the wrong place. A * is only allowed at the very start, as in *.example.com."; return null; }
        if (body.Contains("://") || body.Contains('/') || body.Contains(':') || body.Any(char.IsWhiteSpace))
        {
            error = $"\"{Shorten(raw)}\" isn't just a domain name. Leave out http://, paths and ports, like example.com.";
            return null;
        }
        try { body = new IdnMapping().GetAscii(body); }
        catch (ArgumentException) { error = $"\"{Shorten(raw)}\" isn't a domain name BAMF can match. Use letters, numbers and hyphens, like example.com."; return null; }
        body = body.ToLowerInvariant();
        var labels = body.Split('.');
        if (body.Length > 253 || labels.Any(l => !LabelRx().IsMatch(l)))
        {
            error = $"\"{Shorten(raw)}\" isn't a domain name BAMF can match. Use letters, numbers and hyphens, like example.com.";
            return null;
        }
        if (labels.Length < 2)
        {
            error = $"\"{Shorten(raw)}\" is too broad. Use a whole name like example.com.";
            return null;
        }
        return wildcard ? "*." + body : body;
    }

    private static bool IsAddressRange(string p)
    {
        var slash = p.IndexOf('/');
        return IPAddress.TryParse(p[..slash], out _) && int.TryParse(p[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static string Shorten(string s) { s = s.Trim(); return s.Length > 60 ? s[..57] + "…" : s; }

    /// <summary>
    /// Turns what was typed into a list ready to keep, or says what is wrong in words for the person. <paramref name="others"/> are the other lists
    /// (for the name check); <paramref name="existing"/> is the list being edited, whose id and switch carry over.
    /// </summary>
    public static string? Build(WatchlistInput input, IReadOnlyList<Watchlist> others, Watchlist? existing, out Watchlist list)
    {
        var id = existing?.Id ?? "";
        list = new Watchlist { Id = id, On = input.On ?? existing?.On ?? true };

        var name = (input.Name ?? "").Trim();
        if (name == "") return "Give the list a name.";
        if (name.Length > MaxNameLength) return $"A name is at most {MaxNameLength} characters.";
        if (name.Any(char.IsControl)) return "A name can't have control characters in it.";
        if (others.Any(o => o.Id != id && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))) return "Another list already has that name.";
        list.Name = name;

        var seen = new HashSet<string>();
        foreach (var raw in SplitPatterns(input.Patterns))
        {
            var p = NormalizePattern(raw, out var why);
            if (p is null) return why;
            if (seen.Add(p)) list.Patterns.Add(p);
        }
        if (list.Patterns.Count == 0) return "Add at least one domain name, like example.com or *.example.com.";
        if (list.Patterns.Count > MaxPatterns) return $"A list holds at most {MaxPatterns} names.";

        var scope = (input.Scope ?? "all").Trim().ToLowerInvariant();
        if (scope is not ("all" or "some")) return "Choose all devices or only some.";
        list.Scope = scope;
        var devices = CleanMacs(input.Devices, out var bad1);
        var except = CleanMacs(input.Except, out var bad2);
        if (bad1 || bad2) return "One of the devices isn't a device BAMF can recognise. Pick them from the list.";
        if (devices.Count > MaxDevices || except.Count > MaxDevices) return $"A list holds at most {MaxDevices} devices.";
        if (scope == "some" && devices.Count == 0) return "Pick at least one device, or choose all devices.";
        list.Devices = scope == "some" ? devices : new List<string>();
        list.Except = except;

        var cd = input.CooldownHours ?? existing?.CooldownHours ?? DefaultCooldownHours;
        if (cd < MinCooldownHours || cd > MaxCooldownHours) return $"Repeat an alert no sooner than every {MinCooldownHours} hour, and no later than every {MaxCooldownHours} hours (a week).";
        list.CooldownHours = cd;

        var alert = (input.Alert ?? existing?.Alert ?? AlertLookups).Trim().ToLowerInvariant();
        if (alert is not (AlertLookups or AlertConnections or AlertBoth)) return "Choose lookups, connections or both.";
        list.Alert = alert;
        return null;
    }

    private static List<string> CleanMacs(List<string>? raw, out bool bad)
    {
        bad = false;
        var list = new List<string>();
        foreach (var m in raw ?? new List<string>())
        {
            var mac = ZeekDns.NormalizeMac(m ?? "");
            if (mac == "") { bad = true; continue; }
            if (!list.Contains(mac)) list.Add(mac);
        }
        return list;
    }

    /// <summary>The query in a Zeek dns.log line, found without reading the whole line as JSON: most lines are not about any watched name. Null when there isn't one.</summary>
    public static string? ExtractQuery(string line) => ExtractName(line, "\"query\":\"");

    /// <summary>The server name (the hostname a device asked a server for) in a Zeek ssl.log line, found the same way. Null when there isn't one.</summary>
    public static string? ExtractServerName(string line) => ExtractName(line, "\"server_name\":\"");

    /// <summary>When a Zeek log line says it happened (its <c>ts</c>, seconds since 1970 by the router's clock). Null when the line doesn't say.</summary>
    public static DateTimeOffset? ExtractTime(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("ts", out var ts) || ts.ValueKind != JsonValueKind.Number) return null;
            return ts.TryGetDouble(out var secs) && secs >= 1e9 && secs <= 4e9 ? DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(secs * 1000)) : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? ExtractName(string line, string key)
    {
        var at = line.IndexOf(key, StringComparison.Ordinal);
        if (at < 0) return null;
        var start = at + key.Length;
        var end = start;
        while (end < line.Length && line[end] != '"')
        {
            if (line[end] == '\\') return null;     // an escaped name is not a domain name; the full parse would not take it either
            end++;
        }
        if (end >= line.Length || end == start) return null;
        return ZeekDns.NormalizeDomain(line[start..end]);
    }

    /// <summary>Whether a list applies to a device (by its MAC address, empty when the log didn't say).</summary>
    public static bool AppliesTo(Watchlist w, string mac)
    {
        if (mac != "" && w.Except.Contains(mac)) return false;
        return w.Scope != "some" || (mac != "" && w.Devices.Contains(mac));
    }

    /// <summary>Which lists a name belongs to. Built once from the lists and used for every line of the log.</summary>
    public sealed class Matcher
    {
        public sealed record Match(Watchlist List, string Pattern);

        private readonly Dictionary<string, List<Match>> _exact = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Match>> _under = new(StringComparer.Ordinal);
        public int Count { get; }

        public Matcher(IEnumerable<Watchlist> lists)
        {
            foreach (var w in lists.Where(l => l.On))
                foreach (var p in w.Patterns)
                {
                    var wild = p.StartsWith("*.", StringComparison.Ordinal);
                    var dict = wild ? _under : _exact;
                    var key = wild ? p[2..] : p;
                    if (!dict.TryGetValue(key, out var l)) dict[key] = l = new List<Match>();
                    l.Add(new Match(w, p));
                    Count++;
                }
        }

        /// <summary>Every list pattern the (normalised) name matches: itself exactly, or sitting under a wildcard at any depth.</summary>
        public List<Match> Find(string domain)
        {
            var found = new List<Match>();
            if (Count == 0 || domain == "") return found;
            if (_exact.TryGetValue(domain, out var e)) found.AddRange(e);
            for (var i = domain.IndexOf('.'); i >= 0; i = domain.IndexOf('.', i + 1))
                if (_under.TryGetValue(domain[(i + 1)..], out var u)) found.AddRange(u);
            return found;
        }
    }
}
