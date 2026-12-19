using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>
/// Firewalls: the ones BAMF can ask what they know (Firewalla, and an OPNsense firewall). Each has its own switch, an address
/// and a login that is kept and never shown again, and is off until switched on. BAMF only reads. A token, key or secret is only
/// ever sent in.
/// </summary>
internal static class FirewallEndpoints
{
    private const string OpnId = "opnsense";
    private const string PfId = "pfsense";
    private static DateTime _lastTest = DateTime.MinValue;

    /// <summary>Lets the next Test connection through at once. For tests, which share the limit of one every ten seconds.</summary>
    internal static void ForgetLastTest() => _lastTest = DateTime.MinValue;

    /// <summary>The pfSense entry: what is saved under Firewalls, or the login Router import already has, and what it last said.</summary>
    private static object PfJson(HostStore store, NetworkGear gear, PfSenseGear pf)
    {
        var saved = pf.Saved();
        var live = pf.Current();                                  // the saved one while its switch is on, else Router import's
        var fromFile = saved is null && live is not null;
        var shown = saved ?? live;
        var on = fromFile || pf.On;
        var status = gear.Statuses().FirstOrDefault(x => x.Id == PfId);
        var waiting = on && pf.Enabled && status is null;
        return new
        {
            id = PfId, name = "pfSense", configured = shown is not null, on, fromRouterImport = fromFile,
            url = shown?.Url ?? "", hasKey = (shown?.Key ?? "") != "", verify = shown?.Verify ?? false,
            state = status?.State ?? (waiting ? "waiting" : "off"),
            detail = status?.Detail ?? (waiting && !store.GearVlansOn ? "Waiting for Devices on other networks to be switched on." : waiting ? "Not read yet." : ""),
            at = status?.At,
            lastRead = Iso(pf.LastRead),
            every = 60,
        };
    }

    /// <summary>A time as the dashboard reads it, or null.</summary>
    private static string? Iso(DateTime? at) => at?.ToUniversalTime().ToString("o");

    /// <summary>The OPNsense entry: what is saved under Firewalls, or the login Router import already has, and what it last said.</summary>
    private static object OpnJson(HostStore store, NetworkGear gear)
    {
        var saved = gear.OpnSenseSavedLogin();
        var live = gear.OpnSenseSettings();                      // the saved one while its switch is on, else Router import's
        var fromFile = saved is null && live is not null;
        var shown = saved ?? live;
        var on = fromFile || store.GetSetting("firewallOpnOn") == "true";
        var status = gear.Statuses().FirstOrDefault(x => x.Id == OpnId);
        var anyFeature = store.GearVlansOn || store.GearEventThreats || store.GearEventWan;
        var waiting = on && live is not null && status is null;
        return new
        {
            id = OpnId, name = "OPNsense", configured = shown is not null, on, fromRouterImport = fromFile,
            url = shown?.Url ?? "", hasKey = (shown?.Key ?? "") != "", hasSecret = (shown?.Secret ?? "") != "", verify = shown?.Verify ?? false,
            state = status?.State ?? (waiting ? "waiting" : "off"),
            detail = status?.Detail ?? (waiting && !anyFeature ? "Waiting for Devices on other networks or Gateway events to be switched on." : waiting ? "Not read yet." : ""),
            at = status?.At,
            lastRead = Iso(gear.LastOk(OpnId)),
            every = 60,
        };
    }

    private static object Json(HostStore store, NetworkGear gear, FirewallaGear firewalla, PfSenseGear pf)
    {
        var status = gear.Statuses().FirstOrDefault(s => s.Id == firewalla.Id);
        var alarmStatus = gear.Statuses().FirstOrDefault(s => s.Id == firewalla.Id + ":alarms");
        var nameStatus = gear.Statuses().FirstOrDefault(s => s.Id == firewalla.Id + ":names");
        var namesWaiting = firewalla.Enabled && firewalla.Names && nameStatus is null;
        var totalStatus = gear.Statuses().FirstOrDefault(s => s.Id == firewalla.Id + ":totals");
        var totalsWaiting = firewalla.Enabled && firewalla.Totals && totalStatus is null;
        var waiting = firewalla.Enabled && status is null;
        var alarmsWaiting = firewalla.Enabled && firewalla.Alarms && alarmStatus is null;
        return new
        {
            available = new[] { new { id = firewalla.Id, name = firewalla.Name }, new { id = OpnId, name = "OPNsense" }, new { id = PfId, name = "pfSense" } },
            // Devices are only used for networks read from the gateway, so that switch has to be on for a firewall to be read at all.
            devicesOn = store.GearVlansOn,
            // Alarms are sent as security alerts through Gateway events, so its threats switch has to be on too.
            alertsOn = store.GearEventThreats,
            intervals = FirewallaGear.IntervalChoices,
            sources = new object[]
            {
                new
                {
                    id = firewalla.Id, name = firewalla.Name, configured = firewalla.Url != "" || firewalla.Token != "",
                    on = firewalla.On, url = firewalla.Url, hasToken = firewalla.Token != "", minutes = firewalla.Minutes,
                    state = status?.State ?? (waiting ? "waiting" : "off"),
                    detail = status?.Detail ?? (waiting && !store.GearVlansOn ? "Waiting for Devices on other networks to be switched on." : waiting ? "Not read yet." : ""),
                    at = status?.At,
                    lastRead = Iso(firewalla.LastRead),
                    alarmsLastRead = Iso(firewalla.AlarmsLastRead),
                    every = firewalla.Minutes * 60,
                    alarms = firewalla.Alarms,
                    alarmState = alarmStatus?.State ?? (alarmsWaiting ? "waiting" : "off"),
                    alarmDetail = alarmStatus?.Detail ?? (alarmsWaiting && !store.GearEventThreats ? "Waiting for Gateway events, Threats to be switched on." : alarmsWaiting ? "Not read yet." : ""),
                    alarmAt = alarmStatus?.At,
                    names = firewalla.Names,
                    nameState = nameStatus?.State ?? (namesWaiting ? "waiting" : "off"),
                    nameDetail = nameStatus?.Detail ?? (namesWaiting ? "Not read yet." : ""),
                    nameAt = nameStatus?.At,
                    totals = firewalla.Totals,
                    totalState = totalStatus?.State ?? (totalsWaiting ? "waiting" : "off"),
                    totalDetail = totalStatus?.Detail ?? (totalsWaiting ? "Not read yet." : ""),
                    totalAt = totalStatus?.At,
                    totalsHistory = firewalla.TotalsHistory,
                    totalsHistoryDays = firewalla.TotalsHistory ? store.TotalsHistoryDays(firewalla.Id) : 0,
                },
                OpnJson(store, gear),
                PfJson(store, gear, pf),
            },
        };
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/firewalls", (HostStore store, NetworkGear gear, FirewallaGear firewalla, PfSenseGear pf) => Results.Json(Json(store, gear, firewalla, pf)));

        // What each device moved in the last 24 hours, as Firewalla counted it, for the card on Activity: the busiest first, each matched to BAMF's own record of the device.
        // One device's day-by-day figures from the firewall, for its History panel. Empty while the history isn't being kept.
        app.MapGet("/api/hosts/{id:long}/bandwidth", (long id, int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla) =>
        {
            var host = store.GetAll().FirstOrDefault(h => h.Id == id);
            if (host is null) return Results.NotFound();
            var span = days is 7 or 14 or 30 ? days.Value : 14;
            var keeping = firewalla.Enabled && firewalla.Totals && firewalla.KeepsTotalsHistory;
            if (!keeping || host.Mac == "") return Results.Json(new { enabled = keeping, days = span, daysRead = 0, down = 0L, up = 0L, series = Array.Empty<object>() });
            var today = DateTime.ParseExact(gear.Today(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var from = today.AddDays(1 - span);
            var (read, rows) = store.GetDeviceTotalsDays(firewalla.Id, host.Mac, from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            var byDay = rows.ToDictionary(r => r.Day);
            var series = Enumerable.Range(0, span).Select(i =>
            {
                var day = from.AddDays(i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                byDay.TryGetValue(day, out var r);
                return new { day, read = read.Contains(day), down = r?.Down ?? 0L, up = r?.Up ?? 0L };
            }).ToList();
            return Results.Json(new { enabled = true, days = span, daysRead = series.Count(s => s.read), down = series.Sum(s => s.down), up = series.Sum(s => s.up), series });
        });

        app.MapGet("/api/firewalls/totals", (int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla) => Results.Json(TotalsJson(store, gear, firewalla, days ?? 1)));

        // Any of it can be left out. The token is only ever sent in; "" forgets it. Remove forgets all of it.
        app.MapPost("/api/settings/firewalls", async (FirewallRequest body, HostStore store, NetworkGear gear, FirewallaGear firewalla, PfSenseGear pf, CancellationToken ct) =>
        {
            if (body.Id == OpnId) return await SaveOpn(body, store, gear, firewalla, pf, ct);
            if (body.Id == PfId) return await SavePf(body, store, gear, firewalla, pf, ct);
            if (body.Id != firewalla.Id) return Results.BadRequest(new { error = "That firewall isn't one BAMF can read yet." });

            if (body.Remove == true)
            {
                foreach (var key in new[] { "firewallaUrl", "firewallaToken", "firewallaMinutes", "gearThreatMark:firewalla" }) store.SetSetting(key, "");
                store.SetSetting("firewallaOn", "false"); store.SetSetting("firewallaAlarms", "false"); store.SetSetting("firewallaNames", "false"); store.SetSetting("firewallaTotals", "false"); store.SetSetting("firewallaTotalsHistory", "false");
                gear.TakeBackNames(firewalla.Id); gear.TakeBackTotals(firewalla.Id);
                store.ClearTotalsHistory(firewalla.Id);                  // removing a firewall forgets what it said, days included
                firewalla.Reset(); gear.ForgetSource(firewalla.Id);
                return Results.Json(Json(store, gear, firewalla, pf));
            }

            var changed = false;
            if (body.Url is { } u)
            {
                if (u.Trim() == "") { store.SetSetting("firewallaUrl", ""); store.SetSetting("firewallaOn", "false"); }
                else
                {
                    var (clean, error) = FirewallaGear.CleanUrl(u);
                    if (clean is null) return Results.BadRequest(new { error });
                    store.SetSetting("firewallaUrl", clean);
                }
                changed = true;
            }
            if (body.Token is { } t)
            {
                if (t.Trim() == "") { store.SetSetting("firewallaToken", ""); store.SetSetting("firewallaOn", "false"); }
                else
                {
                    var (clean, error) = FirewallaGear.CleanToken(t);
                    if (clean is null) return Results.BadRequest(new { error });
                    store.SetSetting("firewallaToken", clean);
                }
                changed = true;
            }
            if (body.Minutes is { } m)
            {
                if (!FirewallaGear.IntervalChoices.Contains(m)) return Results.BadRequest(new { error = $"Choose {string.Join(", ", FirewallaGear.IntervalChoices)} minutes." });
                store.SetSetting("firewallaMinutes", m.ToString());
            }
            if (body.Alarms is { } alarms)
            {
                var was = store.GetSetting("firewallaAlarms") == "true";
                store.SetSetting("firewallaAlarms", alarms ? "true" : "false");
                // Switched off, it forgets where it had got to; on again it starts from then, not from a backlog.
                if (!alarms) store.SetSetting("gearThreatMark:firewalla", "");
                if (alarms != was) changed = true;
            }
            if (body.Names is { } names)
            {
                var was = store.GetSetting("firewallaNames") == "true";
                store.SetSetting("firewallaNames", names ? "true" : "false");
                // Switched off, what it supplied goes: a name you set, or copied across, stays.
                if (!names) gear.TakeBackNames(firewalla.Id);
                if (names != was) changed = true;
            }
            if (body.Totals is { } totals)
            {
                var was = store.GetSetting("firewallaTotals") == "true";
                store.SetSetting("firewallaTotals", totals ? "true" : "false");
                if (!totals) gear.TakeBackTotals(firewalla.Id);          // the card on Activity and the line in the report go
                if (totals != was) changed = true;
            }
            if (body.TotalsHistory is { } keep)
            {
                // Switched off it stops recording and the card goes back to the last 24 hours; what was kept ages out with the history window.
                var was = firewalla.TotalsHistory;
                store.SetSetting("firewallaTotalsHistory", keep ? "true" : "false");
                if (keep != was) changed = true;
            }
            if (body.On is { } on)
            {
                if (on && (firewalla.Url == "" || firewalla.Token == "")) return Results.BadRequest(new { error = "Give it the address and the token first." });
                var was = store.GetSetting("firewallaOn") == "true";
                store.SetSetting("firewallaOn", on ? "true" : "false");
                if (on != was) changed = true;
                if (!on) { gear.ForgetSource(firewalla.Id); store.SetSetting("gearThreatMark:firewalla", ""); gear.TakeBackNames(firewalla.Id); gear.TakeBackTotals(firewalla.Id); }
            }
            if (changed) { firewalla.Reset(); gear.ForgetSource(firewalla.Id); }
            // Switched on, or changed while on, reads at once so there is an answer to show.
            if (changed && firewalla.Enabled && (store.GearVlansOn || store.GearEventThreats || firewalla.Names || firewalla.Totals)) await gear.Refresh(true, ct);
            return Results.Json(Json(store, gear, firewalla, pf));
        });

        // Tries an address and token without saving them (an empty one uses the saved one), once every ten seconds at most.
        app.MapPost("/api/firewalls/test", async (FirewallTestRequest body, NetworkGear gear, FirewallaGear firewalla, PfSenseGear pf, CancellationToken ct) =>
        {
            if (body.Id != firewalla.Id && body.Id != OpnId && body.Id != PfId) return Results.BadRequest(new { error = "That firewall isn't one BAMF can read yet." });
            if (DateTime.UtcNow - _lastTest < TimeSpan.FromSeconds(10)) return Results.Json(new { error = "Just tried. Give it a moment." }, statusCode: 429);
            _lastTest = DateTime.UtcNow;
            if (body.Id == OpnId) return await TestOpn(body, gear, ct);
            if (body.Id == PfId) return await TestPf(body, pf, ct);
            try
            {
                var r = await firewalla.Test(body.Url, body.Token, ct);
                return Results.Json(new { ok = true, boxes = r.Boxes, boxNames = r.BoxNames, devices = r.Devices, online = r.Online });
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return Results.BadRequest(new { error = ex.Message }); }
        });
    }

    private const int MostTotals = 25;

    /// <summary>The ranges the card offers, in days. 1 is the rolling 24 hours Firewalla last said; the others add up the days kept.</summary>
    private static readonly int[] TotalsRanges = { 1, 7, 30 };

    private static object TotalsJson(HostStore store, NetworkGear gear, FirewallaGear firewalla, int days)
    {
        var on = firewalla.Enabled && firewalla.Totals;
        var keeping = on && firewalla.KeepsTotalsHistory;
        days = keeping && TotalsRanges.Contains(days) ? days : 1;          // the other ranges only exist while the history is kept
        var snap = on ? TotalsSnapshot.Load(store, firewalla.Id) : null;
        if (snap is null) return new { enabled = on, history = keeping, days, daysRecorded = 0, since = (string?)null, at = (string?)null, count = 0, down = 0L, up = 0L, devices = Array.Empty<object>() };

        List<GearTotal> source = snap.Devices;
        var daysRecorded = 0; string? since = null;
        if (days > 1)
        {
            // Today counts as the first day, so seven days is today and the six before it.
            var from = DateTime.ParseExact(gear.Today(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(1 - days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var h = store.GetTotalsHistory(firewalla.Id, from);
            source = h.Devices; daysRecorded = h.DaysRecorded; since = h.FirstDay;
        }

        var hosts = store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var routerNames = store.GetRouterNames();
        var rows = source.OrderByDescending(d => d.DownBytes + d.UpBytes).Take(MostTotals).Select(d =>
        {
            hosts.TryGetValue(d.Mac.ToUpperInvariant(), out var h);
            // BAMF's own name for the device first, then the one Firewalla has, then its address.
            var name = h is null ? (d.Name != "" ? d.Name : d.Ip != "" ? d.Ip : d.Mac)
                : h.CustomName != "" ? h.CustomName : h.Hostname is { Length: > 0 } and not "—" ? h.Hostname
                : routerNames.TryGetValue(h.Mac, out var rn) && rn != "" ? rn : d.Name != "" ? d.Name : h.Ip;
            return new { mac = d.Mac, hostId = h?.Id ?? 0, name, ip = h?.Ip is { Length: > 0 } ip ? ip : d.Ip, down = d.DownBytes, up = d.UpBytes };
        }).ToList();
        return new { enabled = true, history = keeping, days, daysRecorded, since, at = (string?)snap.At, count = source.Count, down = source.Sum(d => d.DownBytes), up = source.Sum(d => d.UpBytes), devices = rows.Cast<object>().ToArray() };
    }

    // ------------------------------------------------------------ pfSense

    private static async Task<IResult> SavePf(FirewallRequest body, HostStore store, NetworkGear gear, FirewallaGear firewalla, PfSenseGear pf, CancellationToken ct)
    {
        if (body.Remove == true)
        {
            foreach (var key in new[] { "firewallPfUrl", "firewallPfKey" }) store.SetSetting(key, "");
            store.SetSetting("firewallPfVerify", "false"); store.SetSetting("firewallPfOn", "false");
            pf.Reset(); gear.ForgetSource(PfId);
            return Results.Json(Json(store, gear, firewalla, pf));
        }
        var changed = false;
        if (body.Url is { } u)
        {
            if (u.Trim() == "") { store.SetSetting("firewallPfUrl", ""); store.SetSetting("firewallPfOn", "false"); }
            else
            {
                var (clean, error) = PfSenseGear.CleanUrl(u);
                if (clean is null) return Results.BadRequest(new { error });
                store.SetSetting("firewallPfUrl", clean);
            }
            changed = true;
        }
        if (body.Key is { } k)
        {
            if (k.Trim() == "") { store.SetSetting("firewallPfKey", ""); store.SetSetting("firewallPfOn", "false"); }
            else
            {
                var (clean, error) = PfSenseGear.CleanKey(k);
                if (clean is null) return Results.BadRequest(new { error });
                store.SetSetting("firewallPfKey", clean);
            }
            changed = true;
        }
        if (body.Verify is { } verify) { store.SetSetting("firewallPfVerify", verify ? "true" : "false"); changed = true; }
        if (body.On is { } on)
        {
            if (on && ((store.GetSetting("firewallPfUrl") ?? "") == "" || (store.GetSetting("firewallPfKey") ?? "") == ""))
                return Results.BadRequest(new { error = "Give it the address and the API key first." });
            var was = store.GetSetting("firewallPfOn") == "true";
            store.SetSetting("firewallPfOn", on ? "true" : "false");
            if (on != was) changed = true;
        }
        // A new address or key starts afresh: whatever failed before says nothing about it, and no waiting is owed.
        if (changed) { pf.Reset(); gear.ForgetSource(PfId); }
        // Switched on, or changed while on, reads at once so there is an answer to show.
        if (changed && pf.Enabled && store.GearVlansOn) await gear.Refresh(true, ct);
        return Results.Json(Json(store, gear, firewalla, pf));
    }

    /// <summary>Tries the typed address and key, or the saved ones where one is left empty, without saving anything.</summary>
    private static async Task<IResult> TestPf(FirewallTestRequest body, PfSenseGear pf, CancellationToken ct)
    {
        var saved = pf.Saved() ?? pf.Current();
        string url = saved?.Url ?? "", key = saved?.Key ?? "";
        var verify = body.Verify ?? saved?.Verify ?? false;
        if (body.Url is { Length: > 0 } typedUrl) { var (c, e) = PfSenseGear.CleanUrl(typedUrl); if (c is null) return Results.BadRequest(new { error = e }); url = c; }
        if (body.Key is { Length: > 0 } typedKey) { var (c, e) = PfSenseGear.CleanKey(typedKey); if (c is null) return Results.BadRequest(new { error = e }); key = c; }
        if (url == "") return Results.BadRequest(new { error = "Type the firewall's address first." });
        if (key == "") return Results.BadRequest(new { error = "Paste the API key first." });
        try
        {
            var r = await pf.Test(new PfSenseGear.Settings(url, key, verify), ct);
            return Results.Json(new { ok = true, entries = r.Entries, devices = r.Devices });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return Results.BadRequest(new { error = ex.Message }); }
    }

    // ------------------------------------------------------------ OPNsense

    private static async Task<IResult> SaveOpn(FirewallRequest body, HostStore store, NetworkGear gear, FirewallaGear firewalla, PfSenseGear pf, CancellationToken ct)
    {
        if (body.Remove == true)
        {
            foreach (var key in new[] { "firewallOpnUrl", "firewallOpnKey", "firewallOpnSecret" }) store.SetSetting(key, "");
            store.SetSetting("firewallOpnVerify", "false"); store.SetSetting("firewallOpnOn", "false");
            gear.ForgetSource(OpnId);
            return Results.Json(Json(store, gear, firewalla, pf));
        }
        var changed = false;
        if (body.Url is { } u)
        {
            if (u.Trim() == "") { store.SetSetting("firewallOpnUrl", ""); store.SetSetting("firewallOpnOn", "false"); }
            else
            {
                var (clean, error) = OpnSenseGear.CleanUrl(u);
                if (clean is null) return Results.BadRequest(new { error });
                store.SetSetting("firewallOpnUrl", clean);
            }
            changed = true;
        }
        foreach (var (given, setting, what) in new[] { (body.Key, "firewallOpnKey", "key"), (body.Secret, "firewallOpnSecret", "secret") })
        {
            if (given is not { } text) continue;
            if (text.Trim() == "") { store.SetSetting(setting, ""); store.SetSetting("firewallOpnOn", "false"); }
            else
            {
                var (clean, error) = OpnSenseGear.CleanLogin(text, what);
                if (clean is null) return Results.BadRequest(new { error });
                store.SetSetting(setting, clean);
            }
            changed = true;
        }
        if (body.Verify is { } verify) { store.SetSetting("firewallOpnVerify", verify ? "true" : "false"); changed = true; }
        if (body.On is { } on)
        {
            if (on && ((store.GetSetting("firewallOpnUrl") ?? "") == "" || (store.GetSetting("firewallOpnKey") ?? "") == "" || (store.GetSetting("firewallOpnSecret") ?? "") == ""))
                return Results.BadRequest(new { error = "Give it the address, the API key and the secret first." });
            var was = store.GetSetting("firewallOpnOn") == "true";
            store.SetSetting("firewallOpnOn", on ? "true" : "false");
            if (on != was) changed = true;
        }
        if (changed) gear.ForgetSource(OpnId);
        // Switched on, or changed while on, reads at once so there is an answer to show.
        if (changed && gear.OpnSenseSettings() is not null) await gear.Refresh(true, ct);
        return Results.Json(Json(store, gear, firewalla, pf));
    }

    /// <summary>Tries the typed address, key and secret, or the saved ones where one is left empty, without saving anything.</summary>
    private static async Task<IResult> TestOpn(FirewallTestRequest body, NetworkGear gear, CancellationToken ct)
    {
        var saved = gear.OpnSenseSavedLogin() ?? gear.OpnSenseSettings();
        string url = saved?.Url ?? "", key = saved?.Key ?? "", secret = saved?.Secret ?? "";
        var verify = body.Verify ?? saved?.Verify ?? false;
        if (body.Url is { Length: > 0 } typedUrl) { var (c, e) = OpnSenseGear.CleanUrl(typedUrl); if (c is null) return Results.BadRequest(new { error = e }); url = c; }
        if (body.Key is { Length: > 0 } typedKey) { var (c, e) = OpnSenseGear.CleanLogin(typedKey, "key"); if (c is null) return Results.BadRequest(new { error = e }); key = c; }
        if (body.Secret is { Length: > 0 } typedSecret) { var (c, e) = OpnSenseGear.CleanLogin(typedSecret, "secret"); if (c is null) return Results.BadRequest(new { error = e }); secret = c; }
        if (url == "") return Results.BadRequest(new { error = "Type the firewall's address first." });
        if (key == "" || secret == "") return Results.BadRequest(new { error = "Give it the API key and the secret first." });
        try
        {
            var r = await gear.Opn.Test(new OpnSenseGear.Settings(url, key, secret, verify), ct);
            return Results.Json(new { ok = true, hosts = r.Hosts, gateways = r.Gateways });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var why = ex is InvalidOperationException ? ex.Message : ex is OperationCanceledException or TimeoutException ? "OPNsense didn't answer in time. Check the address." : "Couldn't reach OPNsense: " + ex.GetBaseException().Message;
            return Results.BadRequest(new { error = why });
        }
    }
}

internal sealed record FirewallRequest(string? Id, bool? On, string? Url, string? Token, int? Minutes, bool? Remove, bool? Alarms = null, string? Key = null, string? Secret = null, bool? Verify = null, bool? Names = null, bool? Totals = null, bool? TotalsHistory = null);
internal sealed record FirewallTestRequest(string? Id, string? Url, string? Token, string? Key = null, string? Secret = null, bool? Verify = null);
