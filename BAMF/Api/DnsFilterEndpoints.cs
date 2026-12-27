using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>The Pi-hole, AdGuard Home and NextDNS reader: its switch, its address (or NextDNS profile) and login (kept, never shown again), and reading now.</summary>
internal static class DnsFilterEndpoints
{
    private static DateTime _lastRun = DateTime.MinValue;

    private static object Json(DnsFilterReader r, DnsClientLog clog, HostStore store)
    {
        var last = r.Last;
        var hosts = store.GetAll();
        var routerNames = store.GetRouterNames();
        object? shown = last is null ? null : new
        {
            at = last.At, provider = last.Provider, total = last.Total, blocked = last.Blocked, percent = last.Percent, error = last.Error, approximate = last.Approximate,
            clients = last.Clients.Select(c =>
            {
                // By address when it gave one; NextDNS often gives only a name, so that is tried by name.
                // One that came from the gateway's own log has the device's MAC address, which is the surest way to find it.
                var h = c.ViaLog && c.Mac != "" ? hosts.FirstOrDefault(x => string.Equals(x.Mac, c.Mac, StringComparison.OrdinalIgnoreCase)) ?? (c.Ip != "" ? hosts.FirstOrDefault(x => x.Ip == c.Ip) : null)
                    : c.Ip != "" ? hosts.FirstOrDefault(x => x.Ip == c.Ip)
                    : c.Name == "" ? null : hosts.FirstOrDefault(x => string.Equals(x.CustomName, c.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Hostname, c.Name, StringComparison.OrdinalIgnoreCase));
                // The name the rest of the dashboard shows: yours, its own, the router's, then what it announced.
                var name = h is null ? "" : DeviceNames.Own(h, routerNames);
                // How many different names the lookups listed under this device are (the newest ones held, so a floor when there are more).
                var held = !c.ViaLog || r.Blocks is not { } bs ? null
                    : (c.Mac != "" ? bs.Clients.FirstOrDefault(x => x.Mac == c.Mac) : null) ?? (c.Ip != "" ? bs.Clients.FirstOrDefault(x => x.Ip == c.Ip) : null);
                int? domains = held?.Events is { Count: > 0 } ev ? DnsClientLog.DistinctDomains(ev) : null;
                return new { ip = c.Ip, name = name != "" ? name : c.Name, hostId = h?.Id, queries = c.Queries, blocked = c.Blocked, mac = c.Mac, viaLog = c.ViaLog, domains, domainsPartial = held is { Events: { } he } && held.Blocked > he.Count };
            }).ToList(),
            log = last.Log is null ? null : new { gateway = last.Log.Gateway, attributed = last.Log.Attributed, several = last.Log.Several, notFound = last.Log.NotFound, before = last.Log.Before, capped = last.Log.Capped, since = last.Log.Since, error = last.Log.Error, gaps = last.Log.Gaps, archiveError = last.Log.ArchiveError },
            domains = (last.Domains ?? new()).Select(d => new { domain = d.Domain, reason = d.Reason, count = d.Count }).ToList(),
        };
        // The gateway's DNS log: its own switch (off by default), the file, and which device the filter lists the gateway as.
        var clientLog = new { on = clog.On, path = clog.Path, gateway = clog.Gateway, error = clog.Error, lines = clog.Lines, archive = clog.ArchivePath, archiveError = clog.ArchiveError, archiveFiles = clog.ArchiveFiles };
        return new { enabled = r.Enabled, configured = r.Configured, provider = r.Provider, url = r.Url, profile = r.Profile, user = r.User, hasSecret = r.Secret != "", insecure = r.Insecure, clientLog, last = shown };
    }

    /// <summary>The name the dashboard shows for a device found in the router's log: by MAC address, else IP address. Empty when BAMF doesn't know it.</summary>
    private static string NameOf(string mac, string ip, List<HostRecord> hosts, Dictionary<string, string> routerNames)
    {
        var h = (mac != "" ? hosts.FirstOrDefault(x => string.Equals(x.Mac, mac, StringComparison.OrdinalIgnoreCase)) : null) ?? (ip != "" ? hosts.FirstOrDefault(x => x.Ip == ip) : null);
        return h is null ? "" : DeviceNames.Own(h, routerNames);
    }

    private static string WhyText(string why) => why switch
    {
        Why.Several => "More than one device asked for it at that moment",
        Why.Before => "Older than the router's log",
        _ => "Not in the router's log",
    };

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/dns-filter", (DnsFilterReader r, DnsClientLog clog, HostStore store) => Results.Json(Json(r, clog, store)));

        // What one device had blocked, from the router's log: the blocked count on its row, made of the lookups themselves. By MAC address, else by IP address,
        // as the card finds it. Only lookups that exactly one device asked for are in it, so the device is never given another's.
        app.MapGet("/api/dns-filter/blocks", (string? mac, string? ip, DnsFilterReader r, DnsClientLog clog) =>
        {
            var m = ZeekDns.NormalizeMac(mac ?? "");
            var a = (ip ?? "").Trim();
            if ((m == "" && a == "") || a.Length > 64) return Results.BadRequest(new { error = "Give the device's MAC address or IP address." });
            var set = r.Blocks;
            if (set is null) return Results.Json(new { on = false, asOf = (string?)null, blocked = 0L, events = Array.Empty<object>() });
            var c = (m != "" ? set.Clients.FirstOrDefault(x => x.Mac == m) : null) ?? (a != "" ? set.Clients.FirstOrDefault(x => x.Ip == a) : null);
            var events = (c?.Events ?? new()).Select(e => new { at = DnsClientLog.Iso(e.At), domain = e.Domain, type = e.Type, reason = e.Reason, more = e.MoreReasons }).ToList();
            return Results.Json(new { on = true, asOf = set.At.ToString("o"), blocked = c?.Blocked ?? 0L, events });
        });

        // The same lookups as a CSV for a spreadsheet or a script: one device with ?mac= or ?ip=, or every device that has some when neither is given.
        // Only what the page lists (the newest of each device, never a lookup that more than one device could have asked for), made of what BAMF holds in memory.
        app.MapGet("/api/dns-filter/blocks/export", (string? mac, string? ip, DnsFilterReader r, HostStore store) =>
        {
            var m = ZeekDns.NormalizeMac(mac ?? "");
            var a = (ip ?? "").Trim();
            if (a.Length > 64 || ((mac ?? "").Trim() != "" && m == "")) return Results.BadRequest(new { error = "That isn't a MAC address." });
            var set = r.Blocks;
            if (set is null) return Results.Conflict(new { error = "The router's DNS log is off in Settings." });
            var one = m != "" || a != "";
            // One device is found as the list finds it: by MAC address, else by IP address.
            var found = (m != "" ? set.Clients.FirstOrDefault(x => x.Mac == m) : null) ?? (a != "" ? set.Clients.FirstOrDefault(x => x.Ip == a) : null);
            var clients = !one ? set.Clients : found is null ? new List<ClientCount>() : new List<ClientCount> { found };
            var hosts = store.GetAll();
            var routerNames = store.GetRouterNames();
            var sb = new System.Text.StringBuilder();
            sb.Append(string.Join(",", new[] { "Time (UTC)", "Device", "MAC address", "IP address", "Domain", "Query type", "Blocked by", "More lists" }.Select(CsvText.Cell))).Append("\r\n");
            foreach (var c in clients.OrderBy(x => x.Mac != "" ? x.Mac : x.Ip, StringComparer.Ordinal))
            {
                var h = (c.Mac != "" ? hosts.FirstOrDefault(x => string.Equals(x.Mac, c.Mac, StringComparison.OrdinalIgnoreCase)) : null) ?? (c.Ip != "" ? hosts.FirstOrDefault(x => x.Ip == c.Ip) : null);
                var name = h is null ? "" : DeviceNames.Own(h, routerNames);
                foreach (var e in (c.Events ?? new()).OrderByDescending(x => x.At))
                    sb.Append(string.Join(",", new[] { DnsClientLog.Iso(e.At), name, c.Mac, c.Ip, e.Domain, e.Type, e.Reason, e.MoreReasons > 0 ? e.MoreReasons.ToString() : "" }.Select(CsvText.Cell))).Append("\r\n");
            }
            var who = !one ? "all" : (m != "" ? m : a).Replace(":", "").Replace(".", "-");
            return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv; charset=utf-8",
                $"bamf-blocked-lookups-{who}-{DateTime.Now:yyyyMMdd}.csv");
        });


        // The blocked lookups the router's log could not give to one device, so there is something to look at behind the router's own blocked count: why each
        // was left (several devices asked, nothing in the log, older than the log) and, for the first, who could have asked. Memory only, newest 500.
        app.MapGet("/api/dns-filter/blocks/unattributed", (DnsFilterReader r, HostStore store) =>
        {
            var set = r.Blocks;
            if (set is null) return Results.Json(new { on = false, asOf = (string?)null, held = 0, totals = new { several = 0L, notFound = 0L, before = 0L }, events = Array.Empty<object>() });
            var hosts = store.GetAll();
            var routerNames = store.GetRouterNames();
            var rows = set.Unattributed ?? new();
            var log = r.Last?.Log;
            var events = rows.Select(e => new
            {
                at = DnsClientLog.Iso(e.At), domain = e.Domain, type = e.Type, reason = e.Reason, more = e.MoreReasons, why = e.Why,
                candidates = e.Candidates.Select(c => new { mac = c.Mac, ip = c.Ip, name = NameOf(c.Mac, c.Ip, hosts, routerNames) }).ToList(),
            }).ToList();
            return Results.Json(new { on = true, asOf = set.At.ToString("o"), held = events.Count, totals = new { several = log?.Several ?? 0L, notFound = log?.NotFound ?? 0L, before = log?.Before ?? 0L }, events });
        });

        // The same as a CSV for a spreadsheet or a script.
        app.MapGet("/api/dns-filter/blocks/unattributed/export", (DnsFilterReader r, HostStore store) =>
        {
            var set = r.Blocks;
            if (set is null) return Results.Conflict(new { error = "The router's DNS log is off in Settings." });
            var hosts = store.GetAll();
            var routerNames = store.GetRouterNames();
            var sb = new System.Text.StringBuilder();
            sb.Append(string.Join(",", new[] { "Time (UTC)", "Domain", "Query type", "Blocked by", "More lists", "Why it was not given to a device", "Could have been" }.Select(CsvText.Cell))).Append("\r\n");
            foreach (var e in set.Unattributed ?? new())
            {
                var could = string.Join("; ", e.Candidates.Select(c => { var n = NameOf(c.Mac, c.Ip, hosts, routerNames); var id = string.Join(", ", new[] { c.Mac, c.Ip }.Where(x => x != "")); return n != "" && n != c.Mac && n != c.Ip ? $"{n} ({id})" : id; }));
                sb.Append(string.Join(",", new[] { DnsClientLog.Iso(e.At), e.Domain, e.Type, e.Reason, e.MoreReasons > 0 ? e.MoreReasons.ToString() : "", WhyText(e.Why), could }.Select(CsvText.Cell))).Append("\r\n");
            }
            return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv; charset=utf-8",
                $"bamf-unattributed-lookups-{DateTime.Now:yyyyMMdd}.csv");
        });

        // Any of them can be left out. The password is only ever sent in; "" forgets it. Switching on reads at once, so there is an answer to show.
        app.MapPost("/api/settings/dns-filter", async (DnsFilterRequest body, HostStore store, DnsFilterReader r, DnsClientLog clog, CancellationToken ct) =>
        {
            // What was found for the device lists belongs to what was set before; the next read makes it again.
            if (body.Provider is not null || body.Url is not null || body.Profile is not null || body.ClientLogPath is not null || body.ClientLogGateway is not null || body.ClientLogOn == false || body.Enabled == false)
                r.ClearBlocks();
            if (body.Provider is { } p)
            {
                if (p is not ("pihole" or "adguard" or "nextdns")) return Results.BadRequest(new { error = "Pi-hole, AdGuard Home or NextDNS." });
                // Another filter is another login: the old password must not go to a different one (NextDNS is on the internet), and what was
                // read from the old one is not this one's.
                if (p != r.Provider)
                {
                    store.SetSetting("dnsFilter", p);
                    if (body.Secret is null) store.SetSetting("dnsFilterSecret", "");
                    store.SetSetting("dnsFilterSnapshot", "");
                    store.SetSetting("dnsFilterOn", "false");
                }
            }
            if (body.Profile is { } profile)
            {
                if (profile.Trim() == "") { store.SetSetting("dnsFilterProfile", ""); if (r.Provider == "nextdns") { store.SetSetting("dnsFilterOn", "false"); store.SetSetting("dnsFilterSnapshot", ""); } }
                else
                {
                    var (id, perr) = DnsFilterReader.CleanProfile(profile);
                    if (id is null) return Results.BadRequest(new { error = perr });
                    store.SetSetting("dnsFilterProfile", id);
                }
            }
            if (body.Url is { } u)
            {
                if (u.Trim() == "") { store.SetSetting("dnsFilterUrl", ""); store.SetSetting("dnsFilterOn", "false"); store.SetSetting("dnsFilterSnapshot", ""); }
                else
                {
                    var (clean, error) = DnsFilterReader.CleanUrl(u);
                    if (clean is null) return Results.BadRequest(new { error });
                    store.SetSetting("dnsFilterUrl", clean);
                }
            }
            if (body.User is { } user) store.SetSetting("dnsFilterUser", user.Trim().Length > 100 ? user.Trim()[..100] : user.Trim());
            if (body.Secret is { } secret) store.SetSetting("dnsFilterSecret", secret.Length > 200 ? secret[..200] : secret);
            if (body.Insecure is { } ins) store.SetSetting("dnsFilterInsecure", ins ? "true" : "false");
            // The gateway's own DNS log, which tells which device asked for what NextDNS blocked. Read only, off unless switched on, and it needs the file's path.
            if (body.ClientLogPath is { } logPath)
            {
                if (logPath.Trim() == "") { store.SetSetting("dnsClientLogPath", ""); store.SetSetting("dnsClientLogOn", "false"); }
                else
                {
                    var bad = DnsClientLog.CheckPath(logPath);
                    if (bad is not null) return Results.BadRequest(new { error = bad });
                    store.SetSetting("dnsClientLogPath", logPath.Trim());
                }
            }
            // Where the router keeps the log files it has finished with (it starts a new one every few minutes): read too, so nothing falls between two looks.
            if (body.ClientLogArchive is { } archive)
            {
                if (archive.Trim() == "") store.SetSetting("dnsClientLogArchive", "");
                else
                {
                    var bad = DnsClientLog.CheckFolder(archive);
                    if (bad is not null) return Results.BadRequest(new { error = bad });
                    store.SetSetting("dnsClientLogArchive", archive.Trim());
                }
                if (clog.On && r.Enabled) await r.Refresh(ct);
            }
            if (body.ClientLogGateway is { } gw) store.SetSetting("dnsClientLogGateway", gw.Trim().Length > 100 ? gw.Trim()[..100] : gw.Trim());
            if (body.ClientLogOn is { } logOn)
            {
                if (logOn && clog.Path == "") return Results.BadRequest(new { error = "Give it the path of the DNS log file first." });
                store.SetSetting("dnsClientLogOn", logOn ? "true" : "false");
                if (logOn && r.Enabled) await r.Refresh(ct);
            }
            if (body.Enabled is { } on)
            {
                if (on && !r.Configured) return Results.BadRequest(new { error = r.Provider == "nextdns" ? "Give it your NextDNS profile ID first." : "Give it the address of your Pi-hole or AdGuard Home first." });
                store.SetSetting("dnsFilterOn", on ? "true" : "false");
                if (on) await r.Refresh(ct);
            }
            return Results.Json(Json(r, clog, store));
        });

        // Reads now, whatever the schedule, even with the switch off so the details can be tried first; once every ten seconds at most.
        app.MapPost("/api/dns-filter/run", async (DnsFilterReader r, DnsClientLog clog, HostStore store, CancellationToken ct) =>
        {
            if (!r.Configured) return Results.Json(new { error = r.Provider == "nextdns" ? "Give it your NextDNS profile ID first." : "Give it the address of your Pi-hole or AdGuard Home first." }, statusCode: 409);
            if (DateTime.UtcNow - _lastRun < TimeSpan.FromSeconds(10)) return Results.Json(new { error = "Just asked. Give it a moment." }, statusCode: 429);
            _lastRun = DateTime.UtcNow;
            var snap = await r.Refresh(ct);
            return snap is null ? Results.Json(new { error = "It is already reading." }, statusCode: 409) : Results.Json(Json(r, clog, store));
        });
    }
}

internal sealed record DnsFilterRequest(bool? Enabled, string? Provider, string? Url, string? User, string? Secret, bool? Insecure, string? Profile = null, bool? ClientLogOn = null, string? ClientLogPath = null, string? ClientLogGateway = null, string? ClientLogArchive = null);
