using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// Two optional alerts on how much a device sends to a watched country, each with its own switch and each sent once per device, country and
/// day: an upload limit (one for everything, with lower ones for single devices or tagged groups), and a device sending far more than it
/// usually does. Both read the daily totals the country watch already keeps, so neither asks Firewalla for anything.
/// </summary>
public sealed partial class NetworkGear
{
    /// <summary>A megabyte as the dashboard counts it (the same 1024 the byte figures in an alert use).</summary>
    public const long MegaByte = 1_048_576;
    public const int DefaultLimitMb = 100, MostLimitMb = 100_000, MostLimitRules = 100;

    // "Usual" is the highest day for that device and country in the last UsualDays; more than UsualTimes of that, and at least UsualFloor, is news.
    // Nothing is said until BAMF has been keeping the totals for UsualQuietDays, so there is something to compare with.
    public const int UsualDays = 14, UsualTimes = 3, UsualQuietDays = 7;
    public const long UsualFloor = MegaByte;

    /// <summary>A limit for one device (Key is its MAC), every device carrying a tag (Key is the tag), or everything sent to one country (Key is its code).</summary>
    public sealed record CountryLimitRule(string Kind, string Key, int Mb);

    private static string LimitKey(string source) => source + "CountryLimit";
    private static string LimitMbKey(string source) => source + "CountryLimitMb";
    private static string LimitRulesKey(string source) => source + "CountryLimits";
    private static string UsualKey(string source) => source + "CountryUsual";

    public bool CountryLimitOn(string source) => _store.GetSetting(LimitKey(source)) == "true";
    public bool CountryUsualOn(string source) => _store.GetSetting(UsualKey(source)) == "true";

    /// <summary>The limit that applies to everything without a lower one of its own, in megabytes.</summary>
    public int CountryLimitMb(string source) =>
        int.TryParse(_store.GetSetting(LimitMbKey(source)), out var mb) && mb >= 1 && mb <= MostLimitMb ? mb : DefaultLimitMb;

    public List<CountryLimitRule> CountryLimitRules(string source)
    {
        try
        {
            var raw = _store.GetSetting(LimitRulesKey(source));
            if (string.IsNullOrWhiteSpace(raw)) return new();
            return (JsonSerializer.Deserialize<List<CountryLimitRule>>(raw) ?? new()).Where(r => r.Mb >= 1 && r.Mb <= MostLimitMb && r.Key != "" && r.Kind is "device" or "tag" or "country").ToList();
        }
        catch (JsonException) { return new(); }
    }

    public void SetCountryLimitRules(string source, IEnumerable<CountryLimitRule> rules) =>
        _store.SetSetting(LimitRulesKey(source), JsonSerializer.Serialize(rules.ToList()));

    /// <summary>
    /// The limit for one device sending to one country, in bytes: the device's own, else the lowest of those for the tags it carries (the safer
    /// reading when two disagree), else the one for that country, else the one for everything.
    /// </summary>
    internal static long LimitBytesFor(string mac, IReadOnlyCollection<string> tags, IReadOnlyCollection<CountryLimitRule> rules, int globalMb, string region = "")
    {
        var own = rules.FirstOrDefault(r => r.Kind == "device" && string.Equals(r.Key, mac, StringComparison.OrdinalIgnoreCase));
        if (own is not null) return own.Mb * MegaByte;
        var byTag = rules.Where(r => r.Kind == "tag" && tags.Any(t => string.Equals(t, r.Key, StringComparison.OrdinalIgnoreCase))).Select(r => r.Mb).ToList();
        if (byTag.Count > 0) return byTag.Min() * MegaByte;
        var country = region == "" ? null : rules.FirstOrDefault(r => r.Kind == "country" && string.Equals(r.Key, region, StringComparison.OrdinalIgnoreCase));
        return (country?.Mb ?? globalMb) * MegaByte;
    }

    private sealed record UploadHit(HostStore.CountryDay Row, string Detail);

    /// <summary>Looks at today's totals for the two upload alerts. Called once for each read that is taken in.</summary>
    private async Task CheckCountryUploads(IGatewaySource src, CountryRead c, CancellationToken ct)
    {
        var limitOn = CountryLimitOn(src.Id) && c.Regions.Count > 0;
        var usualOn = CountryUsualOn(src.Id) && c.Regions.Count > 0;
        if (!limitOn && !usualOn) return;

        var today = Today();
        var from = DateTime.ParseExact(today, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(-UsualDays).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var days = _store.GetCountryDays(src.Id, from);
        var left = CountryExcluded(src.Id);
        var rowsToday = days.Where(d => d.Day == today && c.Regions.Contains(d.Region) && !left.Contains(d.Mac)).OrderBy(d => d.Mac, StringComparer.Ordinal).ThenBy(d => d.Region, StringComparer.Ordinal).ToList();
        if (rowsToday.Count == 0) return;

        var over = new List<UploadHit>();
        if (limitOn)
        {
            var rules = CountryLimitRules(src.Id);
            var globalMb = CountryLimitMb(src.Id);
            var tagsByMac = TagsByMac();
            foreach (var d in rowsToday.Where(d => !d.AlertedLimit))
            {
                var limit = LimitBytesFor(d.Mac, tagsByMac.GetValueOrDefault(d.Mac) ?? new List<string>(), rules, globalMb, d.Region);
                if (d.Up >= limit) over.Add(new UploadHit(d, $"has sent {CountryNames.Bytes(d.Up)} to {CountryNames.Label(d.Region)} so far today, at or over its limit of {CountryNames.Bytes(limit)}."));
            }
        }

        var more = new List<UploadHit>();
        var first = usualOn ? _store.FirstCountryDay(src.Id) : null;
        if (usualOn && first is not null && string.CompareOrdinal(first, DateTime.ParseExact(today, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(-UsualQuietDays).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) <= 0)
        {
            var past = days.Where(d => d.Day != today).GroupBy(d => (d.Mac, d.Region)).ToDictionary(g => g.Key, g => g.Max(d => d.Up));
            foreach (var d in rowsToday.Where(d => !d.AlertedUsual && d.Up >= UsualFloor && !over.Any(o => o.Row == d)))
            {
                if (!past.TryGetValue((d.Mac, d.Region), out var usual) || usual <= 0) continue;                 // no recent days to compare with: first contact's business
                if (d.Up > usual * UsualTimes)
                    more.Add(new UploadHit(d, $"has sent {CountryNames.Bytes(d.Up)} to {CountryNames.Label(d.Region)} so far today. Its biggest day in the past {UsualDays} was {CountryNames.Bytes(usual)}."));
            }
        }

        // Marked before anything is sent, so a failing notifier can't make the same alert come round again.
        if (over.Count > 0) _store.MarkCountryAlerted(src.Id, today, over.Select(o => (o.Row.Mac, o.Row.Region)), limit: true, usual: true);
        if (more.Count > 0) _store.MarkCountryAlerted(src.Id, today, more.Select(o => (o.Row.Mac, o.Row.Region)), limit: false, usual: true);
        if (over.Count > 0) await RaiseUploadAlert(over, "Large upload to", "sent a lot to a watched country", ct);
        if (more.Count > 0) await RaiseUploadAlert(more, "More than usual sent to", "sent more than usual to a watched country", ct);
    }

    private Dictionary<string, List<string>> TagsByMac()
    {
        var byHost = _store.GetTags();
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in _store.GetAll())
            if (h.Mac != "" && byHost.TryGetValue(h.Id, out var t)) map[h.Mac.ToUpperInvariant()] = t;
        return map;
    }

    /// <summary>One alert for a read: for a single device it names the country, for several it lists them.</summary>
    private async Task RaiseUploadAlert(List<UploadHit> hits, string singleTitle, string severalTitle, CancellationToken ct)
    {
        var hosts = _store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var routerNames = _store.GetRouterNames();
        var lines = hits.Select(h =>
        {
            hosts.TryGetValue(h.Row.Mac, out var host);
            return $"{DeviceWho(host, h.Row.Mac, h.Row.Name, h.Row.Ip, routerNames)} {h.Detail}";
        }).ToList();
        var macs = hits.Select(h => h.Row.Mac).Distinct().ToList();
        long? hostId = macs.Count == 1 ? _store.HostIdOfMac(macs[0]) : null;
        string title, detail;
        if (hits.Count == 1) { title = $"{singleTitle} {CountryNames.Label(hits[0].Row.Region)}"; detail = lines[0]; }
        else
        {
            title = $"{Plural(macs.Count, "device")} {severalTitle}";
            detail = string.Join(" ", lines.Take(MostNamedInAlert)) + (lines.Count > MostNamedInAlert ? $" And {lines.Count - MostNamedInAlert} more." : "");
        }
        _log.LogWarning("Country watch: {Title}. {Detail}", title, detail);
        _store.AddAlert("security", title, detail, hostId ?? 0);
        await _scanner.SendGenericAlert(title, detail, "security", ct, hostId: hostId);
    }

    /// <summary>How an alert names a device: its name, then its address when that adds something.</summary>
    private static string DeviceWho(HostRecord? h, string mac, string flowName, string flowIp, IReadOnlyDictionary<string, string> routerNames)
    {
        var ip = h?.Ip is { Length: > 0 } hip ? hip : flowIp;
        var own = h is null ? "" : DeviceNames.Own(h, routerNames);
        var label = own != "" ? own : flowName != "" ? flowName : ip != "" ? ip : mac;
        return ip != "" && ip != label ? $"{label} ({ip})" : label;
    }
}
