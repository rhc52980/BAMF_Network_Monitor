using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>Address ranges: names for stretches of a network's addresses, how full each is, the next free address in it, and the devices that aren't where their range says. Off until switched on.</summary>
internal static class RangeEndpoints
{
    private static object RangeJson(AddressRanges.Usage u) => new
    {
        id = u.Effective.Range.Id, network = u.Effective.Range.Network, name = u.Effective.Range.Name, kind = u.Effective.Range.Kind,
        start = u.Effective.Range.Start, end = u.Effective.Range.End, from = u.From, to = u.To, size = u.Size, used = u.Used, online = u.Online,
        percent = u.Percent, nextFree = u.NextFree, source = u.Effective.Source, derived = u.Effective.Derived,
    };

    private static object Json(HostStore store, ScannerService scanner, AddressRanges ranges, PoolWatch pools, RangeCheck check)
    {
        var networks = scanner.CurrentNetworks().Concat(store.GearVlanNetworkList()).Concat(store.GetAll().Where(h => !h.Forgotten).Select(h => h.Subnet))
            .Where(n => n != "").Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        var on = ranges.Enabled;
        var effective = on ? ranges.EffectiveRanges(pools.All()) : new List<AddressRanges.Effective>();
        var usages = on ? AddressRanges.Measure(effective, store.GetAll(), DateTime.UtcNow) : new List<AddressRanges.Usage>();
        return new
        {
            enabled = on, check = ranges.CheckOn, alert = ranges.AlertOn, max = AddressRanges.MaxRanges, networks,
            kinds = AddressRanges.Kinds.Select(k => new { id = k, label = AddressRanges.KindLabel(k) }),
            stored = ranges.Stored.Select(r => new { id = r.Id, network = r.Network, name = r.Name, start = r.Start, end = r.End, kind = r.Kind }),
            ranges = usages.Select(RangeJson),
            bars = effective.GroupBy(e => e.Range.Network).Select(g => { var (f, t) = AddressRanges.BarSpan(g.Key, g); return new { network = g.Key, from = f, to = t }; }),
            findings = ranges.CheckOn
                ? check.Findings().Select(f => new { code = f.Code, rangeId = f.RangeId, range = f.RangeName, kind = f.Kind, hostId = f.HostId, name = f.Name, ip = f.Ip, network = f.Network, why = f.Why })
                : [],
        };
    }

    /// <summary>For the device list: the range each device is in, by device id. Empty while it is off.</summary>
    public static (bool On, IReadOnlyList<AddressRanges.Effective> Ranges) ForList(AddressRanges ranges, PoolWatch pools) =>
        ranges.Enabled ? (true, ranges.EffectiveRanges(pools.All())) : (false, Array.Empty<AddressRanges.Effective>());

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/ranges", (HostStore store, ScannerService scanner, AddressRanges ranges, PoolWatch pools, RangeCheck check) =>
            Results.Json(Json(store, scanner, ranges, pools, check)));

        app.MapPost("/api/settings/ranges", async (RangesRequest body, HostStore store, ScannerService scanner, AddressRanges ranges, PoolWatch pools, RangeCheck check, CancellationToken ct) =>
        {
            var wasOn = ranges.Enabled;
            var changedRanges = false;
            if (body.Ranges is { } wanted)
            {
                var (clean, error) = AddressRanges.Clean(wanted.Select(r => new AddressRanges.Range(r.Id ?? "", r.Network ?? "", r.Name ?? "", r.Start ?? "", r.End ?? "", r.Kind ?? "")));
                if (clean is null) return Results.BadRequest(new { error });
                store.SetJsonList("addrRanges", clean);
                changedRanges = true;
            }
            var alertWas = ranges.AlertOn;
            if (body.Alert is { } a) store.SetSetting("rangesAlert", a ? "true" : "false");
            if (body.Check is { } c) store.SetSetting("rangesCheck", c ? "true" : "false");
            if (body.Enabled is { } on)
            {
                store.SetSetting("rangesOn", on ? "true" : "false");
                // Switching it on keeps the pools you entered for the address pool check as DHCP-pool ranges, so each is entered once.
                if (on && !wasOn) Adopt(store, pools);
            }
            // Switching the alert on (or the check, with the alert already on) speaks of what happens next, not of what is already out of place (that is in the list).
            if (ranges.AlertOn && !alertWas || ranges.AlertOn && body.Enabled == true && !wasOn) check.Baseline();
            if (pools.Enabled && (changedRanges || body.Enabled is not null && body.Enabled != wasOn)) await pools.Run(ct);
            return Results.Json(Json(store, scanner, ranges, pools, check));
        });
    }

    /// <summary>The pools entered under Address pool pressure become DHCP-pool ranges, where they fit among the ranges already made.</summary>
    private static void Adopt(HostStore store, PoolWatch pools)
    {
        var stored = store.GetJsonList<AddressRanges.Range>("addrRanges");
        var adopted = new List<AddressRanges.Range>();
        foreach (var p in pools.Manual)
        {
            if (stored.Any(r => r.Network == p.Network && r.Kind == "dhcp")) continue;
            var (clean, _) = AddressRanges.Clean(stored.Concat(adopted).Append(new AddressRanges.Range("", p.Network, p.Name, p.Start, p.End, "dhcp")));
            if (clean is null) continue;             // overlaps something already there: leave it as a pool
            adopted = clean.Skip(stored.Count).ToList();
            stored = clean.Take(stored.Count).ToList();
        }
        if (adopted.Count > 0) store.SetJsonList("addrRanges", stored.Concat(adopted));
    }
}

internal sealed record RangeRequest(string? Id, string? Network, string? Name, string? Start, string? End, string? Kind);
internal sealed record RangesRequest(bool? Enabled, bool? Check, bool? Alert, List<RangeRequest>? Ranges);
