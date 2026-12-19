namespace LanWatch.Services;

/// <summary>
/// Watching traffic to a few countries: the daily totals a firewall gives for them are kept per device, and a device talking to a watched
/// country for the first time is an alert. Off until switched on, and the alert has its own switch. What already exists when watching starts
/// (or a country is added) is learned quietly, so the alert is for what happens after.
/// </summary>
public sealed partial class NetworkGear
{
    private readonly Dictionary<string, CountryRead> _countryRead = new();      // the last read of each source that has been taken in

    private static string FirstKey(string source) => source + "CountryFirst";
    private static string ExcludedMacsKey(string source) => source + "CountryExcludedMacs";
    private static string ExcludedTagsKey(string source) => source + "CountryExcludedTags";

    /// <summary>Whether a first contact with a watched country is an alert.</summary>
    public bool CountryFirstOn(string source) => _store.GetSetting(FirstKey(source)) == "true";

    /// <summary>The devices left out of the country alerts and card, as upper-case MACs: the ones named, and those carrying a tag that is left out.</summary>
    public HashSet<string> CountryExcluded(string source)
    {
        var macs = (_store.GetSetting(ExcludedMacsKey(source)) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(m => m.ToUpperInvariant()).ToHashSet();
        var tags = (_store.GetSetting(ExcludedTagsKey(source)) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (tags.Count > 0)
        {
            var byHost = _store.GetTags();
            foreach (var h in _store.GetAll())
                if (h.Mac != "" && byHost.TryGetValue(h.Id, out var t) && t.Any(tags.Contains)) macs.Add(h.Mac.ToUpperInvariant());
        }
        return macs;
    }

    /// <summary>Takes back what watching kept, so switching it on again starts from nothing and learns quietly.</summary>
    public void TakeBackCountries(string id)
    {
        _countryRead.Remove(id);
        Forget(id + ":countries");
        _store.ClearCountries(id);
        _store.SetSetting("firewallaCountryDay", "");
    }

    private async Task ReadCountries(IGatewaySource src, CancellationToken ct)
    {
        try
        {
            var c = await src.ReadCountries(ct);
            if (c is null) { Forget(src.Id + ":countries"); return; }
            if (!_countryRead.TryGetValue(src.Id, out var before) || !ReferenceEquals(before, c))
            {
                _countryRead[src.Id] = c;
                await ApplyCountries(src, c, ct);
            }
            var left = CountryExcluded(src.Id);
            var talked = c.Days.Where(d => !left.Contains(d.Mac)).Select(d => d.Mac).Distinct().Count();
            var where = string.Join(", ", c.Regions);
            Set(src.Id + ":countries", src.Name + " countries", "ok", talked == 0 ? $"No device has talked to {where} today." : $"{Plural(talked, "device")} talked to {where} today");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Set(src.Id + ":countries", src.Name + " countries", "error", Why(ex)); }
    }

    private async Task ApplyCountries(IGatewaySource src, CountryRead c, CancellationToken ct)
    {
        var learned = _store.CountryLearned(src.Id);
        _store.SaveCountryDays(src.Id, c.Days);
        var fresh = _store.LearnCountryPairs(src.Id, c.Days.Select(d => (d.Mac, d.Region)).Concat(c.Earlier));
        if (c.Learned.Count > 0) _store.SetCountryLearned(src.Id, learned.Concat(c.Learned));

        // News is a pair that is new in a country that was already being watched; a country just added has everything learned quietly.
        var left = CountryExcluded(src.Id);
        var news = fresh.Where(p => learned.Contains(p.Region) && !left.Contains(p.Mac)).ToList();
        if (news.Count == 0 || !CountryFirstOn(src.Id)) return;
        await RaiseFirstContact(news, c, ct);
    }

    private const int MostNamedInAlert = 5;

    private async Task RaiseFirstContact(List<(string Mac, string Region)> news, CountryRead c, CancellationToken ct)
    {
        var hosts = _store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var lines = new List<string>();
        var first = "";
        foreach (var (mac, region) in news.OrderBy(n => n.Mac, StringComparer.Ordinal).ThenBy(n => n.Region, StringComparer.Ordinal))
        {
            var rows = c.Days.Where(d => d.Mac == mac && d.Region == region).ToList();
            long down = rows.Sum(r => r.DownBytes), up = rows.Sum(r => r.UpBytes);
            hosts.TryGetValue(mac, out var h);
            var ip = h?.Ip is { Length: > 0 } hip ? hip : rows.Select(r => r.Ip).FirstOrDefault(i => i != "") ?? "";
            var own = h is null ? "" : h.CustomName != "" ? h.CustomName : h.Hostname is { Length: > 0 } and not "—" ? h.Hostname : "";
            var label = own != "" ? own : rows.Select(r => r.Name).FirstOrDefault(n => n != "") ?? (ip != "" ? ip : mac);
            var who = ip != "" && ip != label ? $"{label} ({ip})" : label;
            var traffic = $"{CountryNames.Bytes(up)} sent and {CountryNames.Bytes(down)} received so far today.";
            lines.Add($"{who}: {CountryNames.Label(region)}, {traffic}");
            if (first == "") first = $"{who} talked to {CountryNames.Label(region)} for the first time: {traffic}";
        }
        var macs = news.Select(n => n.Mac).Distinct().ToList();
        long? hostId = macs.Count == 1 ? _store.HostIdOfMac(macs[0]) : null;
        string title, detail;
        if (news.Count == 1)
        {
            title = $"First contact with {CountryNames.Label(news[0].Region)}";
            detail = first;
        }
        else
        {
            title = $"{Plural(macs.Count, "device")} talked to a watched country for the first time";
            detail = string.Join(" ", lines.Take(MostNamedInAlert)) + (lines.Count > MostNamedInAlert ? $" And {lines.Count - MostNamedInAlert} more." : "");
        }
        _log.LogWarning("Country watch: {Title}. {Detail}", title, detail);
        _store.AddAlert("security", title, detail, hostId ?? 0);
        await _scanner.SendGenericAlert(title, detail, "security", ct, hostId: hostId);
    }
}
