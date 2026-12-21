using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// Three optional alerts on how much is sent to a watched country, each with its own switch and each sent once a day: an upload limit for
/// a device (one for everything, with lower ones for single devices or tagged groups), a device sending far more than it usually does, and
/// a total for all devices together, each country counted on its own. All read the daily totals the country watch already keeps, so none of
/// them asks Firewalla for anything.
/// </summary>
public sealed partial class NetworkGear
{
    /// <summary>A megabyte as every figure in BAMF counts it: a million bytes.</summary>
    public const long MegaByte = 1_000_000;
    /// <summary>A limit is kept in bytes: from 1 kB (for a device that sends almost nothing) to 100 GB, 100 MB unless set.</summary>
    public const long DefaultLimitBytes = 100_000_000, LeastLimitBytes = 1_000, MostLimitBytes = 100_000_000_000;
    public const int MostLimitRules = 100;

    /// <summary>The total for all devices to one country is kept in bytes too: from 1 kB to 1 TB, 1 GB unless set.</summary>
    public const long DefaultTotalBytes = 1_000_000_000, MostTotalBytes = 1_000_000_000_000;

    // "Usual" is the highest day for that device and country in the last UsualDays; more than UsualTimes of that, and at least UsualFloor, is news.
    // Nothing is said until BAMF has been keeping the totals for UsualQuietDays, so there is something to compare with.
    public const int UsualDays = 14, UsualTimes = 3, UsualQuietDays = 7;
    public const long UsualFloor = MegaByte;

    /// <summary>A limit for one device (Key is its MAC), every device carrying a tag (Key is the tag), or everything sent to one country (Key is its code).</summary>
    public sealed record CountryLimitRule(string Kind, string Key, long Bytes);

    // Before 2.65.0 limits were whole megabytes (CountryLimitMb, and CountryLimits with an "Mb" in each rule). They are still read when the new
    // keys have never been written, as that many million bytes, and are never changed, so going back to an older BAMF finds what it left.
    private static string LimitKey(string source) => source + "CountryLimit";
    private static string LimitBytesKey(string source) => source + "CountryLimitBytes";
    private static string LimitMbKey(string source) => source + "CountryLimitMb";
    private static string LimitRulesKey(string source) => source + "CountryLimitsBytes";
    private static string OldLimitRulesKey(string source) => source + "CountryLimits";
    private static string UsualKey(string source) => source + "CountryUsual";
    private static string TotalKey(string source) => source + "CountryTotal";
    private static string TotalBytesKey(string source) => source + "CountryTotalBytes";
    private static string TotalToldKey(string source) => source + "CountryTotalTold";

    public bool CountryLimitOn(string source) => _store.GetSetting(LimitKey(source)) == "true";
    public bool CountryUsualOn(string source) => _store.GetSetting(UsualKey(source)) == "true";
    public bool CountryTotalOn(string source) => _store.GetSetting(TotalKey(source)) == "true";

    /// <summary>What all devices together may send one watched country in a day before the total alert, in bytes.</summary>
    public long CountryTotalBytes(string source) =>
        long.TryParse(_store.GetSetting(TotalBytesKey(source)), out var bytes) && bytes >= LeastLimitBytes && bytes <= MostTotalBytes ? bytes : DefaultTotalBytes;

    public void SetCountryTotalBytes(string source, long bytes) => _store.SetSetting(TotalBytesKey(source), bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The countries the total alert has already been sent for on <paramref name="day"/>. A note from an earlier day counts for nothing, so each day starts fresh.</summary>
    private HashSet<string> TotalTold(string source, string day)
    {
        try
        {
            var told = JsonSerializer.Deserialize<ToldNote>(_store.GetSetting(TotalToldKey(source)) ?? "");
            return told is not null && told.Day == day ? new HashSet<string>(told.Regions ?? new(), StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private void MarkTotalTold(string source, string day, IEnumerable<string> regions) =>
        _store.SetSetting(TotalToldKey(source), JsonSerializer.Serialize(new ToldNote(day, TotalTold(source, day).Concat(regions).Distinct(StringComparer.OrdinalIgnoreCase).ToList())));

    private sealed record ToldNote(string Day, List<string> Regions);

    private static bool InRange(long bytes) => bytes >= LeastLimitBytes && bytes <= MostLimitBytes;

    /// <summary>The limit that applies to everything without a different one of its own, in bytes.</summary>
    public long CountryLimitBytes(string source)
    {
        if (long.TryParse(_store.GetSetting(LimitBytesKey(source)), out var bytes) && InRange(bytes)) return bytes;
        if (long.TryParse(_store.GetSetting(LimitMbKey(source)), out var mb) && InRange(mb * MegaByte)) return mb * MegaByte;
        return DefaultLimitBytes;
    }

    /// <summary>How a rule is stored: in bytes now, in whole megabytes before 2.65.0 (either may be there; bytes win).</summary>
    private sealed record StoredRule(string? Kind, string? Key, long? Bytes, int? Mb);

    public List<CountryLimitRule> CountryLimitRules(string source)
    {
        try
        {
            // Once the new list has been written, even an empty one, it is the list: an old rule you took away doesn't come back.
            var raw = _store.GetSetting(LimitRulesKey(source)) ?? _store.GetSetting(OldLimitRulesKey(source));
            if (string.IsNullOrWhiteSpace(raw)) return new();
            return (JsonSerializer.Deserialize<List<StoredRule>>(raw) ?? new())
                .Select(r => new CountryLimitRule((r.Kind ?? "").ToLowerInvariant(), r.Key ?? "", r.Bytes ?? (r.Mb is { } m ? m * MegaByte : 0)))
                .Where(r => InRange(r.Bytes) && r.Key != "" && r.Kind is "device" or "tag" or "country").ToList();
        }
        catch (JsonException) { return new(); }
    }

    public void SetCountryLimitRules(string source, IEnumerable<CountryLimitRule> rules) =>
        _store.SetSetting(LimitRulesKey(source), JsonSerializer.Serialize(rules.ToList()));

    public void SetCountryLimitBytes(string source, long bytes) => _store.SetSetting(LimitBytesKey(source), bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// The limit for one device sending to one country, in bytes: the device's own, else the lowest of those for the tags it carries (the safer
    /// reading when two disagree), else the one for that country, else the one for everything.
    /// </summary>
    internal static long LimitBytesFor(string mac, IReadOnlyCollection<string> tags, IReadOnlyCollection<CountryLimitRule> rules, long globalBytes, string region = "")
    {
        var own = rules.FirstOrDefault(r => r.Kind == "device" && string.Equals(r.Key, mac, StringComparison.OrdinalIgnoreCase));
        if (own is not null) return own.Bytes;
        var byTag = rules.Where(r => r.Kind == "tag" && tags.Any(t => string.Equals(t, r.Key, StringComparison.OrdinalIgnoreCase))).Select(r => r.Bytes).ToList();
        if (byTag.Count > 0) return byTag.Min();
        var country = region == "" ? null : rules.FirstOrDefault(r => r.Kind == "country" && string.Equals(r.Key, region, StringComparison.OrdinalIgnoreCase));
        return country?.Bytes ?? globalBytes;
    }

    private sealed record UploadHit(HostStore.CountryDay Row, string Detail);

    /// <summary>One watched country whose total, over all devices, has reached the limit today. Senders are the devices that sent it anything, biggest first.</summary>
    private sealed record TotalHit(string Region, long Up, long Limit, List<HostStore.CountryDay> Senders);

    /// <summary>Looks at today's totals for the three upload alerts. Called once for each read that is taken in.</summary>
    private async Task CheckCountryUploads(IGatewaySource src, CountryRead c, CancellationToken ct)
    {
        var limitOn = CountryLimitOn(src.Id) && c.Regions.Count > 0;
        var usualOn = CountryUsualOn(src.Id) && c.Regions.Count > 0;
        var totalOn = CountryTotalOn(src.Id) && c.Regions.Count > 0;
        if (!limitOn && !usualOn && !totalOn) return;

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
            var globalBytes = CountryLimitBytes(src.Id);
            var tagsByMac = TagsByMac();
            foreach (var d in rowsToday.Where(d => !d.AlertedLimit))
            {
                var limit = LimitBytesFor(d.Mac, tagsByMac.GetValueOrDefault(d.Mac) ?? new List<string>(), rules, globalBytes, d.Region);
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

        // All devices together, each country on its own. A total that the devices which have raised (or are raising now) their own upload alert make
        // up between them is left to those alerts, so one big device isn't told twice. It is not marked, so it still fires if what the others
        // send brings the rest over the limit later today.
        var totals = new List<TotalHit>();
        if (totalOn)
        {
            var limit = CountryTotalBytes(src.Id);
            var told = TotalTold(src.Id, today);
            foreach (var g in rowsToday.GroupBy(d => d.Region).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                if (told.Contains(g.Key)) continue;
                var senders = g.Where(d => d.Up > 0).OrderByDescending(d => d.Up).ThenBy(d => d.Mac, StringComparer.Ordinal).ToList();
                var sum = senders.Sum(d => d.Up);
                if (sum < limit) continue;
                var told2 = senders.Where(d => d.AlertedLimit || over.Any(o => o.Row == d)).Sum(d => d.Up);
                if (told2 >= limit) continue;
                totals.Add(new TotalHit(g.Key, sum, limit, senders));
            }
        }

        // Marked before anything is sent, so a failing notifier can't make the same alert come round again.
        if (totals.Count > 0) MarkTotalTold(src.Id, today, totals.Select(t => t.Region));
        if (over.Count > 0) _store.MarkCountryAlerted(src.Id, today, over.Select(o => (o.Row.Mac, o.Row.Region)), limit: true, usual: true);
        if (more.Count > 0) _store.MarkCountryAlerted(src.Id, today, more.Select(o => (o.Row.Mac, o.Row.Region)), limit: false, usual: true);
        if (over.Count > 0) await RaiseUploadAlert(over, "Large upload to", "sent a lot to a watched country", ct);
        if (more.Count > 0) await RaiseUploadAlert(more, "More than usual sent to", "sent more than usual to a watched country", ct);
        foreach (var t in totals) await RaiseTotalAlert(t, ct);
    }

    /// <summary>One alert for a country whose total has been reached: how much all devices have sent, and who sent the most. It is about no one device.</summary>
    private async Task RaiseTotalAlert(TotalHit t, CancellationToken ct)
    {
        var hosts = _store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var routerNames = _store.GetRouterNames();
        var biggest = t.Senders.Take(MostNamedInAlert).Select(d =>
        {
            hosts.TryGetValue(d.Mac, out var host);
            return $"{DeviceWho(host, d.Mac, d.Name, d.Ip, routerNames)} {CountryNames.Bytes(d.Up)}";
        });
        var title = $"Large total sent to {CountryNames.Label(t.Region)}";
        var detail = $"All devices together have sent {CountryNames.Label(t.Region)} {CountryNames.Bytes(t.Up)} so far today, at or over the limit of {CountryNames.Bytes(t.Limit)}. " +
                     $"The biggest: {string.Join(", ", biggest)}{(t.Senders.Count > MostNamedInAlert ? $", and {t.Senders.Count - MostNamedInAlert} more" : "")}. {Plural(t.Senders.Count, "device")} sent something.";
        _log.LogWarning("Country watch: {Title}. {Detail}", title, detail);
        _store.AddAlert("security", title, detail, 0);
        await _scanner.SendGenericAlert(title, detail, "security", ct);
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
