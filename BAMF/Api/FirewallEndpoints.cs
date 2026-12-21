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

    /// <summary>BAMF's own name for a device: the one you gave it, else the one it calls itself, else its address.</summary>
    private static string HostLabel(HostRecord h, IReadOnlyDictionary<string, string> routerNames) => DeviceNames.Own(h, routerNames) is { Length: > 0 } own ? own : h.Ip != "" ? h.Ip : h.Mac;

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
        var countryStatus = gear.Statuses().FirstOrDefault(x => x.Id == firewalla.Id + ":countries");
        var countriesWaiting = firewalla.Enabled && firewalla.Countries && countryStatus is null;
        var routerNames = store.GetRouterNames();
        var hostsByMac = store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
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
                    alarmQuiet = gear.AlarmQuietOn(firewalla.Id),
                    alarmHistory = gear.AlarmHistoryOn(firewalla.Id),
                    alarmHistoryDays = HostStore.AlarmHistoryDays,
                    alarmHistoryCount = gear.AlarmHistoryOn(firewalla.Id) ? store.CountAlarmLog(firewalla.Id) : 0,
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
                    countries = firewalla.Countries,
                    countryList = firewalla.CountryList,
                    countryFirst = gear.CountryFirstOn(firewalla.Id),
                    countryLimit = gear.CountryLimitOn(firewalla.Id),
                    countryLimitBytes = gear.CountryLimitBytes(firewalla.Id),
                    countryLimitMb = (int)Math.Round(gear.CountryLimitBytes(firewalla.Id) / (double)NetworkGear.MegaByte),    // before 2.65.0 this was the field; read-only now
                    countryLimitDefaultBytes = NetworkGear.DefaultLimitBytes,
                    countryLimitLeast = NetworkGear.LeastLimitBytes,
                    countryLimitMost = NetworkGear.MostLimitBytes,
                    countryLabels = firewalla.CountryList.ToDictionary(c => c, CountryNames.Label),
                    countryLimits = gear.CountryLimitRules(firewalla.Id).Select(r => new
                    {
                        kind = r.Kind, key = r.Key, bytes = r.Bytes, mb = (int)Math.Round(r.Bytes / (double)NetworkGear.MegaByte),
                        name = r.Kind == "device" && hostsByMac.TryGetValue(r.Key.ToUpperInvariant(), out var lh) ? HostLabel(lh, routerNames) : r.Kind == "country" ? CountryNames.Label(r.Key) : r.Key,
                    }).ToList(),
                    countryTotal = gear.CountryTotalOn(firewalla.Id),
                    countryTotalBytes = gear.CountryTotalBytes(firewalla.Id),
                    countryTotalDefaultBytes = NetworkGear.DefaultTotalBytes,
                    countryTotalMost = NetworkGear.MostTotalBytes,
                    countryUsual = gear.CountryUsualOn(firewalla.Id),
                    countryUsualQuietDays = NetworkGear.UsualQuietDays,
                    countryTrackedDays = TrackedDays(store.FirstCountryDay(firewalla.Id), gear.Today()),
                    countryExcludedDevices = (store.GetSetting(firewalla.Id + "CountryExcludedMacs") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(m => m.ToUpperInvariant()).Select(m => new { mac = m, name = hostsByMac.TryGetValue(m, out var eh) ? HostLabel(eh, routerNames) : m }).ToList(),
                    countryExcludedTags = (store.GetSetting(firewalla.Id + "CountryExcludedTags") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                    countryState = countryStatus?.State ?? (countriesWaiting ? "waiting" : "off"),
                    countryDetail = countryStatus?.Detail ?? (countriesWaiting ? "Not read yet." : ""),
                    countryAt = countryStatus?.At,
                    countriesLastRead = Iso(firewalla.CountriesLastRead),
                    countryEvery = FirewallaGear.CountryMinutes * 60,
                    countryDays = firewalla.Countries ? store.CountryDaysKept(firewalla.Id) : 0,
                    tags = store.GetTags().Values.SelectMany(t => t).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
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

        // One device's day-by-day traffic to the watched countries, for its History panel. Empty while watching is off, or for a device left out.
        app.MapGet("/api/hosts/{id:long}/countries", (long id, int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla) =>
        {
            var host = store.GetAll().FirstOrDefault(h => h.Id == id);
            if (host is null) return Results.NotFound();
            var span = days is 7 or 14 or 30 ? days.Value : 30;
            var on = firewalla.Enabled && firewalla.WantsCountries;
            var mac = host.Mac.ToUpperInvariant();
            if (!on || mac == "" || gear.CountryExcluded(firewalla.Id).Contains(mac))
                return Results.Json(new { enabled = on, days = span, daysRead = 0, up = 0L, down = 0L, countries = Array.Empty<object>(), series = Array.Empty<object>() });
            var regions = firewalla.CountryList;
            var today = DateTime.ParseExact(gear.Today(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var from = today.AddDays(1 - span);
            var rows = store.GetCountryDays(firewalla.Id, from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            var read = rows.Select(r => r.Day).ToHashSet(StringComparer.Ordinal);                              // a day any device was recorded on was a day BAMF was reading
            var mine = rows.Where(r => r.Mac == mac && regions.Contains(r.Region)).ToList();
            var series = Enumerable.Range(0, span).Select(i =>
            {
                var day = from.AddDays(i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var by = mine.Where(r => r.Day == day).OrderByDescending(r => r.Up).ThenBy(r => r.Region, StringComparer.Ordinal)
                    .Select(r => new { region = r.Region, up = r.Up, down = r.Down }).ToList();
                return new { day, read = read.Contains(day), up = by.Sum(b => b.up), down = by.Sum(b => b.down), by };
            }).ToList();
            var countries = mine.GroupBy(r => r.Region).Select(g => new { region = g.Key, country = CountryNames.Label(g.Key), up = g.Sum(r => r.Up), down = g.Sum(r => r.Down) })
                .OrderByDescending(c => c.up).ThenBy(c => c.region, StringComparer.Ordinal).ToList();
            return Results.Json(new { enabled = true, days = span, daysRead = series.Count(s => s.read), up = series.Sum(s => s.up), down = series.Sum(s => s.down), countries, series });
        });

        // Every country BAMF can name, for the picker that adds one to Watch countries: its two-letter code and its name, by name. The list never changes
        // while BAMF runs, so the page asks once. Ordered by name as written; the page folds accents and orders what it shows itself.
        app.MapGet("/api/countries", () => Results.Json(CountryNames.All.OrderBy(c => c.Value, StringComparer.OrdinalIgnoreCase).Select(c => new { code = c.Key, name = c.Value }).ToList()));

        // What each device sent to and received from the watched countries, for the card on Activity: today, or the days kept, busiest first.
        app.MapGet("/api/firewalls/countries", (int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla) => Results.Json(CountriesJson(store, gear, firewalla, days ?? 1)));

        // Where one device's traffic to one country went, read from Firewalla's flows when asked and shown, never kept. Today, yesterday and today, 7 days or 30.
        // periodUp and periodDown are what BAMF's own daily totals say that device sent and received over the same span, so a read that was cut off can say how much of it it covers.
        app.MapGet("/api/firewalls/countries/destinations", async (string? mac, string? region, int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla, CancellationToken ct) =>
        {
            var (device, code, refused) = DrillTarget(mac, region, gear, firewalla);
            if (refused is not null) return refused;
            var span = FirewallaGear.DestinationSpan(days);
            try
            {
                var r = await firewalla.CountryDestinations(device, code, span, ct);
                var fromDay = DateTime.ParseExact(gear.Today(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(1 - span).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var kept = store.GetCountryDays(firewalla.Id, fromDay).Where(k => k.Mac == device && k.Region == code).ToList();
                var ports = DestinationPorts.Build(r.Rows);
                var rest = DestinationPorts.Rest(ports);
                var shown = r.Rows.Take(MostDestinations).Select(x => new { host = x.Host, ip = x.Ip, port = x.Port, protocol = x.Protocol, up = x.UpBytes, down = x.DownBytes, connections = x.Connections, blocked = x.Blocked }).ToList();
                return Results.Json(new
                {
                    mac = device, region = code, country = CountryNames.Label(code), days = span,
                    from = r.From.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    scanned = r.Scanned, matched = r.Matched, truncated = r.Truncated,
                    oldest = r.Oldest?.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                    periodUp = kept.Sum(k => k.Up), periodDown = kept.Sum(k => k.Down),
                    up = r.Rows.Sum(x => x.UpBytes), down = r.Rows.Sum(x => x.DownBytes), connections = r.Rows.Sum(x => x.Connections), blocked = r.Rows.Sum(x => x.Blocked),
                    count = r.Rows.Count, rows = shown,
                    // The same flows by protocol and port: the biggest few with their shares, and the rest as one row.
                    portCount = ports.Count,
                    ports = ports.Take(DestinationPorts.Listed).Select(PortJson).ToList(),
                    portsOther = rest is not { } o ? null : new { ports = o.Ports, connections = o.Connections, blocked = o.Blocked, up = o.Up, down = o.Down, connectionShare = Share(o.ConnectionShare), byteShare = Share(o.ByteShare) },
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return Results.Json(new { error = ex.Message }, statusCode: 502); }
        });

        // What the panel shows as a CSV: every place (view=places, the default) or every port (view=ports) that the read found, not just the busiest few.
        app.MapGet("/api/firewalls/countries/destinations/export", async (string? mac, string? region, int? days, string? view, NetworkGear gear, FirewallaGear firewalla, CancellationToken ct) =>
        {
            var (device, code, refused) = DrillTarget(mac, region, gear, firewalla);
            if (refused is not null) return refused;
            var span = FirewallaGear.DestinationSpan(days);
            var byPort = string.Equals(view, "ports", StringComparison.OrdinalIgnoreCase);
            try
            {
                var r = await firewalla.CountryDestinations(device, code, span, ct);
                var csv = byPort ? PortsCsv(DestinationPorts.Build(r.Rows)) : PlacesCsv(r.Rows);
                return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8",
                    $"bamf-{(byPort ? "ports" : "places")}-{code}-{device.Replace(":", "")}-{span}d-{DateTime.Now:yyyyMMdd}.csv");
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return Results.Json(new { error = ex.Message }, statusCode: 502); }
        });

        // The same days as a CSV for a spreadsheet, for the range the card is showing (1, 7 or 30 days).
        app.MapGet("/api/firewalls/countries/export", (int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla) =>
            !(firewalla.Enabled && firewalla.WantsCountries) ? Results.Conflict(new { error = "Watch countries is switched off in Settings." })
            : Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(CountriesCsv(store, gear, firewalla, TotalsRanges.Contains(days ?? 1) ? days ?? 1 : 1))).ToArray(),
                "text/csv; charset=utf-8", $"bamf-countries-{DateTime.Now:yyyyMMdd}.csv"));

        // The alarms BAMF kept, for the range the card is showing (1, 7 or 30 days), and the same as a CSV.
        app.MapGet("/api/firewalls/alarms", (int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla) =>
        {
            if (!gear.AlarmHistoryOn(firewalla.Id)) return Results.Conflict(new { error = "Alarm history is switched off in Settings." });
            var span = TotalsRanges.Contains(days ?? 1) ? days ?? 1 : 1;
            var (rows, total) = store.GetAlarmLog(firewalla.Id, DateTime.UtcNow.AddDays(-span).ToString("o"));
            return Results.Json(new
            {
                days = span, keptDays = HostStore.AlarmHistoryDays, total, shown = rows.Count, quiet = gear.AlarmQuietOn(firewalla.Id),
                rows = rows.Select(r => new { at = r.At, title = r.Title, mac = r.Mac, who = r.Who, remote = r.Remote, region = r.Region, regionName = r.Region == "" ? "" : CountryNames.Label(r.Region), message = r.Message, status = r.Status }),
            });
        });
        app.MapGet("/api/firewalls/alarms/export", (int? days, HostStore store, NetworkGear gear, FirewallaGear firewalla) =>
        {
            if (!gear.AlarmHistoryOn(firewalla.Id)) return Results.Conflict(new { error = "Alarm history is switched off in Settings." });
            var span = TotalsRanges.Contains(days ?? 1) ? days ?? 1 : 1;
            var (rows, _) = store.GetAlarmLog(firewalla.Id, DateTime.UtcNow.AddDays(-span).ToString("o"));
            var sb = new System.Text.StringBuilder();
            sb.Append(string.Join(",", new[] { "Time (UTC)", "Alarm", "Device", "MAC address", "Remote", "Country code", "Told", "Message" }.Select(CsvText.Cell))).Append("\r\n");
            foreach (var r in rows.OrderBy(r => r.At, StringComparer.Ordinal))
                sb.Append(string.Join(",", new[] { r.At, r.Title, r.Who, r.Mac, r.Remote, r.Region, r.Status, r.Message }.Select(CsvText.Cell))).Append("\r\n");
            return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv; charset=utf-8", $"bamf-alarms-{DateTime.Now:yyyyMMdd}.csv");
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
                gear.TakeBackNames(firewalla.Id); gear.TakeBackTotals(firewalla.Id); gear.TakeBackCountries(firewalla.Id); gear.TakeBackAlarmHistory(firewalla.Id); gear.TakeBackAlarmQuiet(firewalla.Id);
                store.SetSetting("firewallaAlarmQuiet", "false"); store.SetSetting("firewallaAlarmHistory", "false");
                foreach (var key in new[] { "firewallaCountryList", "firewallaCountryFirst", "firewallaCountryExcludedMacs", "firewallaCountryExcludedTags", "firewallaCountryLimit", "firewallaCountryLimitMb", "firewallaCountryLimits", "firewallaCountryLimitBytes", "firewallaCountryLimitsBytes", "firewallaCountryUsual" }) store.SetSetting(key, "");
                store.SetSetting("firewallaCountries", "false");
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
            if (body.AlarmQuiet is { } quietOn)
            {
                store.SetSetting("firewallaAlarmQuiet", quietOn ? "true" : "false");
                if (!quietOn) gear.TakeBackAlarmQuiet(firewalla.Id);
            }
            if (body.AlarmHistory is { } historyOn)
            {
                store.SetSetting("firewallaAlarmHistory", historyOn ? "true" : "false");
                if (!historyOn) gear.TakeBackAlarmHistory(firewalla.Id);          // switching it off forgets what it kept, like the country watch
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
            if (body.Countries is { } watch)
            {
                var was = firewalla.Countries;
                store.SetSetting("firewallaCountries", watch ? "true" : "false");
                // Switched off, what it kept goes: on again it starts fresh and learns what is already happening quietly.
                if (!watch) gear.TakeBackCountries(firewalla.Id);
                if (watch != was) changed = true;
            }
            if (body.CountryList is { } list)
            {
                var (regions, error) = FirewallaGear.CleanRegions(list);
                if (regions is null) return Results.BadRequest(new { error });
                var before = firewalla.CountryList;
                store.SetSetting("firewallaCountryList", string.Join(",", regions));
                // A country taken off the list is forgotten as learned, so adding it again learns what is there quietly.
                store.SetCountryLearned(firewalla.Id, store.CountryLearned(firewalla.Id).Intersect(regions));
                if (!before.SequenceEqual(regions)) changed = true;
            }
            if (body.CountryFirst is { } first) store.SetSetting("firewallaCountryFirst", first ? "true" : "false");
            if (body.CountryLimit is { } limitOn) store.SetSetting("firewallaCountryLimit", limitOn ? "true" : "false");
            if (body.CountryUsual is { } usualOn) store.SetSetting("firewallaCountryUsual", usualOn ? "true" : "false");
            if (body.CountryTotal is { } totalOn) store.SetSetting("firewallaCountryTotal", totalOn ? "true" : "false");
            // What all devices together may send one country in a day: in bytes, from 1 kB to 1 TB.
            if (body.CountryTotalBytes is { } totalBytes)
            {
                if (totalBytes < NetworkGear.LeastLimitBytes || totalBytes > NetworkGear.MostTotalBytes) return Results.BadRequest(new { error = TotalRangeText });
                gear.SetCountryTotalBytes(firewalla.Id, totalBytes);
            }
            // The limit for everything: in bytes. A script written for 2.63 or 2.64 sends whole megabytes in countryLimitMb, and that still works.
            if (body.CountryLimitBytes is not null || body.CountryLimitMb is not null)
            {
                var wanted = body.CountryLimitBytes ?? (long)body.CountryLimitMb! * NetworkGear.MegaByte;
                if (wanted < NetworkGear.LeastLimitBytes || wanted > NetworkGear.MostLimitBytes) return Results.BadRequest(new { error = LimitRangeText });
                gear.SetCountryLimitBytes(firewalla.Id, wanted);
            }
            if (body.CountryLimits is { } limitRules)
            {
                var clean = new List<NetworkGear.CountryLimitRule>();
                foreach (var rule in limitRules)
                {
                    var kind = (rule.Kind ?? "").Trim().ToLowerInvariant();
                    var key = (rule.Key ?? "").Trim();
                    var bytes = rule.Bytes ?? (rule.Mb is { } megabytes ? megabytes * NetworkGear.MegaByte : (long?)null);
                    if (bytes is not { } amount || amount < NetworkGear.LeastLimitBytes || amount > NetworkGear.MostLimitBytes) return Results.BadRequest(new { error = LimitRangeText });
                    if (kind == "device")
                    {
                        key = key.ToUpperInvariant();
                        if (!System.Text.RegularExpressions.Regex.IsMatch(key, "^[0-9A-F]{2}(:[0-9A-F]{2}){5}$")) return Results.BadRequest(new { error = "That isn't a device BAMF can set a limit for." });
                    }
                    else if (kind == "tag")
                    {
                        if (key == "" || key.Length > HostStore.MaxTagLength || key.Contains(',')) return Results.BadRequest(new { error = "That isn't a tag." });
                    }
                    else if (kind == "country")
                    {
                        var (code, codeError) = FirewallaGear.CleanRegions(new[] { key });
                        if (code is null || code.Count != 1) return Results.BadRequest(new { error = codeError ?? "That isn't a country code. Use the two letters, like CN or RU." });
                        key = code[0];
                    }
                    else return Results.BadRequest(new { error = "A limit is for a device, a tag or a country." });
                    clean.RemoveAll(r => r.Kind == kind && string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));   // the same device or tag twice: the last one counts
                    clean.Add(new NetworkGear.CountryLimitRule(kind, key, amount));
                }
                if (clean.Count > NetworkGear.MostLimitRules) return Results.BadRequest(new { error = $"Set at most {NetworkGear.MostLimitRules} different limits; a tag covers a group." });
                gear.SetCountryLimitRules(firewalla.Id, clean);
            }
            if (body.ExcludeMacs is { } macs)
            {
                var clean = new List<string>();
                foreach (var mac in macs.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x != ""))
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(mac, "^[0-9A-F]{2}(:[0-9A-F]{2}){5}$")) return Results.BadRequest(new { error = "That isn't a device BAMF can leave out." });
                    if (!clean.Contains(mac)) clean.Add(mac);
                }
                if (clean.Count > MostExcluded) return Results.BadRequest(new { error = $"Leave out at most {MostExcluded} devices; use a tag for a group." });
                store.SetSetting("firewallaCountryExcludedMacs", string.Join(",", clean));
            }
            if (body.ExcludeTags is { } tags)
            {
                var clean = new List<string>();
                foreach (var tag in tags.Select(x => (x ?? "").Trim()).Where(x => x != ""))
                {
                    if (tag.Length > HostStore.MaxTagLength || tag.Contains(',')) return Results.BadRequest(new { error = "That isn't a tag." });
                    if (!clean.Contains(tag, StringComparer.OrdinalIgnoreCase)) clean.Add(tag);
                }
                if (clean.Count > HostStore.MaxTagsPerHost) return Results.BadRequest(new { error = $"Leave out at most {HostStore.MaxTagsPerHost} tags." });
                store.SetSetting("firewallaCountryExcludedTags", string.Join(",", clean));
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
            if (changed && firewalla.Enabled && (store.GearVlansOn || store.GearEventThreats || firewalla.Names || firewalla.Totals || firewalla.WantsCountries)) await gear.Refresh(true, ct);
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

    private const int MostTotals = 25, MostExcluded = 100, MostDestinations = 25;

    private const string LimitRangeText = "A limit has to be between 1 kB and 100 GB.";
    private const string TotalRangeText = "A total has to be between 1 kB and 1 TB (1000 GB).";

    /// <summary>How many days BAMF has been keeping country totals, counting from the first row to today.</summary>
    private static int TrackedDays(string? firstDay, string today) =>
        firstDay is null ? 0 : Math.Max(0, (DateTime.ParseExact(today, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) - DateTime.ParseExact(firstDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Days);

    private static object CountriesJson(HostStore store, NetworkGear gear, FirewallaGear firewalla, int days)
    {
        var on = firewalla.Enabled && firewalla.WantsCountries;
        days = TotalsRanges.Contains(days) ? days : 1;
        var regions = on ? firewalla.CountryList : new List<string>();
        var lastRead = firewalla.CountriesLastRead;
        if (!on) return new { enabled = false, days, regions, at = (string?)null, daysKept = 0, count = 0, down = 0L, up = 0L, rows = Array.Empty<object>() };

        var from = DateTime.ParseExact(gear.Today(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(1 - days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var (daysKept, all) = store.GetCountryTotals(firewalla.Id, from);
        var left = gear.CountryExcluded(firewalla.Id);
        var shown = all.Where(r => regions.Contains(r.Region) && !left.Contains(r.Mac)).ToList();
        var routerNames = store.GetRouterNames();
        var hosts = store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var rows = shown.OrderByDescending(r => r.Down + r.Up).ThenBy(r => r.Mac, StringComparer.Ordinal).Take(MostTotals).Select(r =>
        {
            hosts.TryGetValue(r.Mac, out var h);
            var name = CountryDeviceName(h, r.Name, r.Ip, r.Mac, routerNames);
            return new { mac = r.Mac, hostId = h?.Id ?? 0, name, ip = h?.Ip is { Length: > 0 } ip ? ip : r.Ip, region = r.Region, country = CountryNames.Label(r.Region), down = r.Down, up = r.Up };
        }).ToList();
        return new { enabled = true, days, regions, at = Iso(lastRead), daysKept, count = shown.Count, down = shown.Sum(r => r.Down), up = shown.Sum(r => r.Up), rows = rows.Cast<object>().ToArray() };
    }

    /// <summary>What the card and the download call a device: BAMF's own name for it, then the one Firewalla gave the flow, then its address.</summary>
    private static string CountryDeviceName(HostRecord? h, string flowName, string flowIp, string mac, IReadOnlyDictionary<string, string> routerNames)
    {
        var own = h is null ? "" : DeviceNames.Own(h, routerNames);
        return own != "" ? own : flowName != "" ? flowName : h?.Ip is { Length: > 0 } hip ? hip : flowIp != "" ? flowIp : mac;
    }

    /// <summary>
    /// The kept days as a CSV for a spreadsheet: a row for each device, country and day, with the bytes as plain numbers so they can be added up.
    /// The same countries and devices the card shows (watched countries only, nothing left out), but every row, not the busiest few.
    /// </summary>
    /// <summary>Which device and country a drill-down is for, or the answer that says why it can't be: the same checks for the panel and for its downloads.</summary>
    private static (string Device, string Code, IResult? Refused) DrillTarget(string? mac, string? region, NetworkGear gear, FirewallaGear firewalla)
    {
        var device = (mac ?? "").Trim().ToUpperInvariant();
        var code = (region ?? "").Trim().ToUpperInvariant();
        if (!(firewalla.Enabled && firewalla.WantsCountries)) return (device, code, Results.Conflict(new { error = "Watch countries is switched off in Settings." }));
        if (!System.Text.RegularExpressions.Regex.IsMatch(device, "^[0-9A-F]{2}(:[0-9A-F]{2}){5}$")) return (device, code, Results.BadRequest(new { error = "That isn't a device BAMF can look up." }));
        if (!firewalla.CountryList.Contains(code)) return (device, code, Results.BadRequest(new { error = "That country isn't being watched." }));
        if (gear.CountryExcluded(firewalla.Id).Contains(device)) return (device, code, Results.BadRequest(new { error = "That device is left out under Watch countries." }));
        return (device, code, null);
    }

    private static double Share(double s) => Math.Round(s, 4);

    private static object PortJson(PortShare p) => new { protocol = p.Protocol, port = p.Port, name = p.Name, connections = p.Connections, blocked = p.Blocked, up = p.Up, down = p.Down, connectionShare = Share(p.ConnectionShare), byteShare = Share(p.ByteShare) };

    private static string Plain(long n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A drill-down's places, one row each: where it went, the port, what was sent and received and how many connections, as plain numbers.</summary>
    private static string PlacesCsv(IEnumerable<GearDestination> rows)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Join(",", new[] { "Place", "Address", "Port", "Protocol", "Sent (bytes)", "Received (bytes)", "Connections", "Blocked connections" }.Select(CsvText.Cell))).Append("\r\n");
        foreach (var r in rows)
            sb.Append(string.Join(",", new[] { r.Host, r.Ip, r.Port > 0 ? Plain(r.Port) : "", r.Protocol.ToUpperInvariant(), Plain(r.UpBytes), Plain(r.DownBytes), Plain(r.Connections), Plain(r.Blocked) }.Select(CsvText.Cell))).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>A drill-down's ports, one row each, with each one's share of the connections and of the bytes (sent plus received) as a percentage to one decimal.</summary>
    private static string PortsCsv(IEnumerable<PortShare> ports)
    {
        static string Pct(double share) => (share * 100).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Join(",", new[] { "Protocol", "Port", "Service", "Connections", "Blocked connections", "Sent (bytes)", "Received (bytes)", "Share of connections (%)", "Share of bytes (%)" }.Select(CsvText.Cell))).Append("\r\n");
        foreach (var p in ports)
            sb.Append(string.Join(",", new[] { p.Protocol.ToUpperInvariant(), p.Port > 0 ? Plain(p.Port) : "", p.Name, Plain(p.Connections), Plain(p.Blocked), Plain(p.Up), Plain(p.Down), Pct(p.ConnectionShare), Pct(p.ByteShare) }.Select(CsvText.Cell))).Append("\r\n");
        return sb.ToString();
    }

    private static string CountriesCsv(HostStore store, NetworkGear gear, FirewallaGear firewalla, int days)
    {
        var from = DateTime.ParseExact(gear.Today(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(1 - days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var regions = firewalla.CountryList;
        var left = gear.CountryExcluded(firewalla.Id);
        var routerNames = store.GetRouterNames();
        var hosts = store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var rows = store.GetCountryDays(firewalla.Id, from).Where(r => regions.Contains(r.Region) && !left.Contains(r.Mac)).Select(r =>
        {
            hosts.TryGetValue(r.Mac, out var h);
            return (r.Day, Name: CountryDeviceName(h, r.Name, r.Ip, r.Mac, routerNames), Ip: h?.Ip is { Length: > 0 } ip ? ip : r.Ip, r.Mac, r.Region, r.Up, r.Down);
        }).OrderBy(r => r.Day, StringComparer.Ordinal).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Mac, StringComparer.Ordinal).ThenBy(r => r.Region, StringComparer.Ordinal).ToList();
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Join(",", new[] { "Day", "Device", "IP address", "MAC address", "Country code", "Country", "Sent (bytes)", "Received (bytes)" }.Select(CsvText.Cell))).Append("\r\n");
        foreach (var r in rows)
            sb.Append(string.Join(",", new[] { r.Day, r.Name, r.Ip, r.Mac, r.Region, CountryNames.Label(r.Region), r.Up.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Down.ToString(System.Globalization.CultureInfo.InvariantCulture) }.Select(CsvText.Cell))).Append("\r\n");
        return sb.ToString();
    }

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

internal sealed record FirewallRequest(string? Id, bool? On, string? Url, string? Token, int? Minutes, bool? Remove, bool? Alarms = null, string? Key = null, string? Secret = null, bool? Verify = null, bool? Names = null, bool? Totals = null, bool? TotalsHistory = null, bool? Countries = null, string[]? CountryList = null, bool? CountryFirst = null, string[]? ExcludeMacs = null, string[]? ExcludeTags = null, bool? CountryLimit = null, int? CountryLimitMb = null, FirewallLimitRule[]? CountryLimits = null, bool? CountryUsual = null, long? CountryLimitBytes = null, bool? AlarmQuiet = null, bool? AlarmHistory = null, bool? CountryTotal = null, long? CountryTotalBytes = null);
internal sealed record FirewallLimitRule(string? Kind, string? Key, int? Mb, long? Bytes = null);
internal sealed record FirewallTestRequest(string? Id, string? Url, string? Token, string? Key = null, string? Secret = null, bool? Verify = null);
