using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// A reader for a Pi-hole or an AdGuard Home on your network, or for a NextDNS profile in the cloud. They answer every DNS question their clients ask, so they know what BAMF can't see
/// on a switched network: which device asks how much, and how much of it was blocked. Every five minutes BAMF asks the one you name for its
/// totals and its busiest clients over the last day, and shows them on Activity beside the device they belong to.
///
/// Off by default, and it needs an address first. It only reads, it never changes a setting on the filter, and it can't see a device that
/// doesn't use it (that is what "Devices that skip your DNS" is for). Pi-hole 6 or newer, whose API changed in 6, and any AdGuard Home. The
/// password or app password is kept like a webhook's: never shown again, not in the settings export. A Pi-hole login is closed again after each
/// read, so BAMF never takes one of its few login seats.
///
/// NextDNS is the one that isn't on your network: BAMF asks api.nextdns.io, with the profile's ID and an API key, for the same three things (totals,
/// per-device counts, and a sample of what was blocked). Its key can do more than read, so it is kept like the others and never shown again.
/// What it can say per device depends on how the profile is used: queries from a router with no client info arrive as one unnamed device.
/// </summary>
public sealed class DnsFilterReader : BackgroundService
{
    // Mac and ViaLog: a device that came from the gateway's own log (see DnsClientLog), not from the filter. Its Queries is 0 because only what was blocked is known.
    public sealed record Client(string Ip, string Name, long Queries, long Blocked, string Mac = "", bool ViaLog = false);
    public sealed record BlockedDomain(string Domain, string Reason, long Count);
    // Domains is null in what an older version saved, and for a filter that didn't say. Approximate: each device's blocked count was counted from a
    // sample of the newest blocks, not read from the filter's own totals, so on a busy day they add up to less than the total.
    // Log: how the blocked lookups of the gateway device were sorted by the gateway's own log; null when that is off.
    public sealed record Snapshot(string At, string Provider, long Total, long Blocked, double Percent, List<Client> Clients, string? Error, List<BlockedDomain>? Domains = null, bool Approximate = false, ClientLogInfo? Log = null);
    // Attributed: blocked lookups given to the device that asked. Several: more than one device asked for that name around then. NotFound: the log has nothing
    // for it. Before: older than the log's first line. Capped: there were more blocked lookups than BAMF reads in a round.
    public sealed record ClientLogInfo(string Gateway, long Attributed, long Several, long NotFound, long Before, bool Capped, string? Since, string? Error, bool Gaps = false, string? ArchiveError = null);

    /// <summary>What each device the router's log gave a block to had blocked, as of one read. Kept in memory only: it is made again from the filter's own log at each read.</summary>
    public sealed record BlockedSet(DateTime At, List<ClientCount> Clients, List<UnattributedRow>? Unattributed = null);

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    public const int MostClients = 30;
    public const int MostDomains = 10;
    // A day's blocked lookups are read a thousand a page, this many pages at most; past that the rest stay with the gateway.
    public const int MostLogPages = 10;
    public const string NextDnsApi = "https://api.nextdns.io";
    private const int AdGuardLogSample = 1000;

    private readonly HostStore _store;
    private readonly DnsClientLog _clientLog;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<DnsFilterReader> _log;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private volatile BlockedSet? _blocks;

    /// <summary>The blocked lookups of each device found through the router's log, from the last read. Null when that is off, or nothing was read.</summary>
    public BlockedSet? Blocks => _clientLog.On && Enabled && Provider == "nextdns" ? _blocks : null;

    /// <summary>Forgets them: the router's log was switched off, or what it was reading from was changed.</summary>
    public void ClearBlocks() => _blocks = null;

    /// <summary>Sends a request and returns the status and body. Swapped out by tests.</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<(int Status, string Body)>>? Send { get; set; }

    public DnsFilterReader(HostStore store, DnsClientLog clientLog, IHttpClientFactory http, ILogger<DnsFilterReader> log)
    {
        _store = store; _clientLog = clientLog; _http = http; _log = log;
    }

    public string Provider => _store.GetSetting("dnsFilter") is "adguard" or "nextdns" ? _store.GetSetting("dnsFilter")! : "pihole";
    public string Profile => (_store.GetSetting("dnsFilterProfile") ?? "").Trim();
    /// <summary>Whether there is somewhere to ask: an address, or for NextDNS a profile ID.</summary>
    public bool Configured => Provider == "nextdns" ? Profile != "" : Url != "";
    public string Where => Provider == "nextdns" ? "NextDNS profile " + Profile : Url;
    public string Url => (_store.GetSetting("dnsFilterUrl") ?? "").Trim().TrimEnd('/');
    public string User => (_store.GetSetting("dnsFilterUser") ?? "").Trim();
    public string Secret => _store.GetSetting("dnsFilterSecret") ?? "";
    public bool Insecure => _store.GetSetting("dnsFilterInsecure") == "true";
    public bool Enabled => _store.GetSetting("dnsFilterOn") == "true" && Configured;

    public Snapshot? Last
    {
        get
        {
            try { return JsonSerializer.Deserialize<Snapshot>(_store.GetSetting("dnsFilterSnapshot") ?? "null"); }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>The address as it will be used (the web page's /admin left off), or an error to show.</summary>
    public static (string? Url, string? Error) CleanUrl(string text)
    {
        text = text.Trim().TrimEnd('/');
        if (text.EndsWith("/admin", StringComparison.OrdinalIgnoreCase)) text = text[..^"/admin".Length];
        if (text.Length > 300 || !Uri.TryCreate(text, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || u.Host == "")
            return (null, "Enter the address of its web page, like http://192.168.2.5 or http://pi.hole:3000.");
        if (u.UserInfo != "") return (null, "Leave the login out of the address: it goes in the boxes below.");
        return (text, null);
    }

    /// <summary>The profile ID as it will be used, or an error to show. Takes the ID alone or the address of its page on my.nextdns.io.</summary>
    public static (string? Id, string? Error) CleanProfile(string text)
    {
        text = text.Trim();
        var at = text.IndexOf("nextdns.io/", StringComparison.OrdinalIgnoreCase);
        if (at >= 0) text = text[(at + "nextdns.io/".Length)..].Split('/', '?', '#')[0];
        // It goes into a web address, so only what an ID is made of is let through.
        if (text.Length is < 3 or > 32 || !text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return (null, "Enter the profile ID: the six letters and numbers in the address of your profile's page on my.nextdns.io.");
        return (text, null);
    }

    private HttpRequestMessage Req(HttpMethod method, string path, string? sid = null, string? json = null)
    {
        var req = new HttpRequestMessage(method, (Provider == "nextdns" ? NextDnsApi : Url) + path);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.UserAgent.ParseAdd("BAMF-Network-Monitor");
        if (sid is not null) req.Headers.Add("sid", sid);
        if (Provider == "nextdns" && Secret != "") req.Headers.Add("X-Api-Key", Secret);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return req;
    }

    private async Task<(int Status, string Body)> Call(HttpRequestMessage req, CancellationToken ct)
    {
        if (Send is { } s) return await s(req, ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        // A filter on a home network often has a self-signed certificate; the switch for that is the person's to flip, per filter.
        // Never for NextDNS: its key goes there, and its certificate is always checked.
        using var own = Insecure && Provider != "nextdns" ? new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator }) : null;
        using var resp = await (own ?? _http.CreateClient()).SendAsync(req, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        return ((int)resp.StatusCode, body);
    }

    // ------------------------------------------------------------ Pi-hole 6

    private async Task<Snapshot> Pihole(CancellationToken ct)
    {
        string? sid = null;
        if (Secret != "")
        {
            var (st, body) = await Call(Req(HttpMethod.Post, "/api/auth", json: JsonSerializer.Serialize(new { password = Secret })), ct);
            if (st is 401 or 403) throw new InvalidOperationException("Pi-hole refused that password. Make an app password under Settings → Web interface / API and use that.");
            if (st == 404) throw new InvalidOperationException("That isn't a Pi-hole 6 or newer: it has no /api/auth. Check the address and port.");
            if (st < 200 || st >= 300) throw new InvalidOperationException($"Pi-hole answered HTTP {st} to the login.");
            using var d = JsonDocument.Parse(body);
            sid = d.RootElement.TryGetProperty("session", out var ses) && ses.TryGetProperty("sid", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            if (string.IsNullOrEmpty(sid)) throw new InvalidOperationException("Pi-hole didn't start a session: its two-factor login isn't supported here.");
        }
        try
        {
            var summary = await Get(Req(HttpMethod.Get, "/api/stats/summary", sid), "its totals", ct);
            var top = await Get(Req(HttpMethod.Get, $"/api/stats/top_clients?count={MostClients}", sid), "its clients", ct);
            var blocked = await Get(Req(HttpMethod.Get, $"/api/stats/top_clients?blocked=true&count={MostClients}", sid), "its blocked clients", ct);

            var q = summary.RootElement.TryGetProperty("queries", out var qs) ? qs : default;
            long Num(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
            var total = Num(q, "total"); var blockedTotal = Num(q, "blocked");
            var blockedBy = new Dictionary<string, long>();
            if (blocked.RootElement.TryGetProperty("clients", out var bc) && bc.ValueKind == JsonValueKind.Array)
                foreach (var c in bc.EnumerateArray()) if (c.TryGetProperty("ip", out var ip) && ip.GetString() is { } a) blockedBy[a] = Num(c, "count");
            var clients = new List<Client>();
            if (top.RootElement.TryGetProperty("clients", out var tc) && tc.ValueKind == JsonValueKind.Array)
                foreach (var c in tc.EnumerateArray())
                {
                    var addr = c.TryGetProperty("ip", out var ip) ? ip.GetString() ?? "" : "";
                    if (addr == "") continue;
                    clients.Add(new Client(addr, c.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "", Num(c, "count"), blockedBy.GetValueOrDefault(addr)));
                }
            // The most blocked names are a bonus: a Pi-hole that won't say leaves them out and the read still counts.
            List<BlockedDomain>? names = null;
            try
            {
                using var td = await Get(Req(HttpMethod.Get, $"/api/stats/top_domains?blocked=true&count={MostDomains}", sid), "its blocked names", ct);
                if (td.RootElement.TryGetProperty("domains", out var dl) && dl.ValueKind == JsonValueKind.Array)
                    names = dl.EnumerateArray().Where(x => x.TryGetProperty("domain", out var dn) && dn.ValueKind == JsonValueKind.String)
                        .Select(x => new BlockedDomain(x.GetProperty("domain").GetString()!, "", Num(x, "count"))).Take(MostDomains).ToList();
            }
            catch (InvalidOperationException) { /* see above */ }
            return Make("pihole", total, blockedTotal, clients) with { Domains = names };
        }
        finally
        {
            if (sid is not null) { try { await Call(Req(HttpMethod.Delete, "/api/auth", sid), ct); } catch (Exception) when (!ct.IsCancellationRequested) { /* it times out by itself */ } }
        }
    }

    // ------------------------------------------------------------ AdGuard Home

    private async Task<Snapshot> AdGuard(CancellationToken ct)
    {
        HttpRequestMessage A(string path)
        {
            var r = Req(HttpMethod.Get, path);
            if (User != "" || Secret != "") r.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + Secret)));
            return r;
        }
        var stats = await Get(A("/control/stats"), "its statistics", ct);
        var log = await Get(A($"/control/querylog?limit={AdGuardLogSample}&response_status=filtered"), "its query log", ct);
        var root = stats.RootElement;
        long Num(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
        var blockedBy = new Dictionary<string, long>();
        if (log.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var e in data.EnumerateArray())
                if (e.TryGetProperty("client", out var c) && c.GetString() is { } ip) blockedBy[ip] = blockedBy.GetValueOrDefault(ip) + 1;
        var clients = new List<Client>();
        if (root.TryGetProperty("top_clients", out var tc) && tc.ValueKind == JsonValueKind.Array)
            foreach (var item in tc.EnumerateArray())
                foreach (var p in item.EnumerateObject())
                    clients.Add(new Client(p.Name, "", p.Value.TryGetInt64(out var n) ? n : 0, blockedBy.GetValueOrDefault(p.Name)));
        List<BlockedDomain>? top = null;
        if (root.TryGetProperty("top_blocked_domains", out var tb) && tb.ValueKind == JsonValueKind.Array)
            top = tb.EnumerateArray().SelectMany(item => item.ValueKind == JsonValueKind.Object ? item.EnumerateObject() : Enumerable.Empty<JsonProperty>())
                .Select(p => new BlockedDomain(p.Name, "", p.Value.TryGetInt64(out var n) ? n : 0)).Take(MostDomains).ToList();
        return Make("adguard", Num(root, "num_dns_queries"), Num(root, "num_blocked_filtering"), clients) with { Domains = top, Approximate = true };
    }

    // ------------------------------------------------------------ NextDNS

    private async Task<JsonDocument> NextDnsGet(string path, string what, CancellationToken ct)
    {
        var (st, body) = await Call(Req(HttpMethod.Get, path), ct);
        if (st is 401 or 403) throw new InvalidOperationException(Secret == "" ? "NextDNS needs the API key: find it under Account on my.nextdns.io." : "NextDNS refused that API key, or the profile isn't one it may read. Check both.");
        if (st == 404) throw new InvalidOperationException("NextDNS doesn't know that profile ID. Check it against the address of your profile's page on my.nextdns.io.");
        if (st == 429) throw new InvalidOperationException("NextDNS asked BAMF to slow down. It will try again in five minutes.");
        if (st < 200 || st >= 300) throw new InvalidOperationException($"NextDNS answered HTTP {st} when asked for {what}.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException($"What NextDNS said for {what} wasn't JSON."); }
        // It can answer 200 and still say no, in an errors list.
        if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
        {
            var code = errs[0].TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : "an error";
            throw new InvalidOperationException($"NextDNS said {code} when asked for {what}.");
        }
        return doc;
    }

    private static IEnumerable<JsonElement> Rows(JsonDocument d) =>
        d.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : Enumerable.Empty<JsonElement>();
    private static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static long Num(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;

    private async Task<Snapshot> NextDns(CancellationToken ct)
    {
        if (Secret == "") throw new InvalidOperationException("NextDNS needs the API key: find it under Account on my.nextdns.io.");
        var id = Uri.EscapeDataString(Profile);
        using var status = await NextDnsGet($"/profiles/{id}/analytics/status?from=-1d", "its totals", ct);
        using var devices = await NextDnsGet($"/profiles/{id}/analytics/devices?from=-1d&limit={MostClients}", "its devices", ct);
        using var log = await NextDnsGet($"/profiles/{id}/logs?from=-1d&status=blocked&limit=1000", "what it blocked", ct);

        long total = 0, blocked = 0;
        foreach (var row in Rows(status)) { var n = Num(row, "queries"); total += n; if (Str(row, "status") == "blocked") blocked += n; }

        // The newest thousand blocked lookups give the names blocked most, what address each device has, and (if the exact counts below can't be
        // read) a count per device.
        var blockedBy = new Dictionary<string, long>();
        var ipOf = new Dictionary<string, string>();
        var domains = new Dictionary<string, (string Reason, long Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Rows(log))
        {
            var dev = e.TryGetProperty("device", out var d) ? d : default;
            var did = Str(dev, "id");
            if (did != "") { blockedBy[did] = blockedBy.GetValueOrDefault(did) + 1; if (Str(dev, "localIp") is { Length: > 0 } ip) ipOf[did] = ip; }
            var domain = Str(e, "domain");
            if (domain == "") continue;
            var reason = e.TryGetProperty("reasons", out var rs) && rs.ValueKind == JsonValueKind.Array && rs.GetArrayLength() > 0 ? Str(rs[0], "name") : "";
            domains.TryGetValue(domain, out var had);
            domains[domain] = (had.Reason is { Length: > 0 } ? had.Reason : reason, had.Count + 1);
        }

        // Each device's blocks are read exactly by asking for the totals again, for that device alone (a few small requests, at most MostClients).
        // If NextDNS won't answer one of them, the counts from the sample are used for every device instead and the card says so.
        Dictionary<string, long>? exact = new();
        try
        {
            foreach (var row in Rows(devices))
            {
                var did = Str(row, "id");
                if (did == "") continue;
                using var one = await NextDnsGet($"/profiles/{id}/analytics/status?from=-1d&device={Uri.EscapeDataString(did)}", "a device's blocks", ct);
                exact[did] = Rows(one).Where(r => Str(r, "status") == "blocked").Sum(r => Num(r, "queries"));
            }
        }
        catch (InvalidOperationException) { exact = null; }

        var clients = new List<Client>();
        string? gatewayName = null;      // what the gateway is called in the list, once it is found
        var gateway = _clientLog.On ? _clientLog.Gateway : "";
        foreach (var row in Rows(devices))
        {
            var did = Str(row, "id");
            if (did == "") continue;
            var name = did == "__UNIDENTIFIED__" ? "Not identified" : Str(row, "name") is { Length: > 0 } n ? n : did;
            if (gateway != "" && gatewayName is null && (did == gateway || string.Equals(name, gateway, StringComparison.OrdinalIgnoreCase))) gatewayName = name;
            clients.Add(new Client(ipOf.GetValueOrDefault(did, ""), name, Num(row, "queries"), exact is not null ? exact.GetValueOrDefault(did) : blockedBy.GetValueOrDefault(did)));
        }
        var top = domains.OrderByDescending(d => d.Value.Count).ThenBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Take(MostDomains)
            .Select(d => new BlockedDomain(d.Key, d.Value.Reason, d.Value.Count)).ToList();
        var snap = Make("nextdns", total, blocked, clients) with { Domains = top, Approximate = exact is null };
        return _clientLog.On ? await AttributeBlocks(snap, id, gateway, gatewayName, ct) : snap;
    }

    /// <summary>
    /// When the gateway forwards every question to NextDNS, all of its blocks arrive under the gateway's one name. The gateway's own DNS log says which device
    /// asked each one, so the day's blocked lookups from the gateway are read, matched to that log, and given to the devices that asked. The gateway's row keeps
    /// what could not be given to anyone, so every row still adds up to NextDNS's own total. If the log can't be read, nothing changes but a note saying why.
    /// </summary>
    private async Task<Snapshot> AttributeBlocks(Snapshot snap, string profile, string gateway, string? gatewayName, CancellationToken ct)
    {
        // A reason it can't be used: what was kept belonged to a read that could, so it goes. (A blip while paging leaves it: the card keeps its last answer too.)
        ClientLogInfo Note(string why) { _blocks = null; return new(gateway, 0, 0, 0, 0, false, null, why); }
        if (gateway == "") return snap with { Log = Note("Choose which NextDNS device is your router.") };
        var why = _clientLog.Refresh();
        if (why is not null) return snap with { Log = Note(why) };
        if (gatewayName is null) return snap with { Log = Note($"NextDNS lists no device called {gateway} among its busiest, so there is nothing to split.") };

        var rows = new List<BlockedRow>();
        string? cursor = null;
        var capped = false;
        for (var page = 0; page < MostLogPages; page++)
        {
            // raw=1: the lookups as NextDNS logged them, with the type of each.
            var path = $"/profiles/{Uri.EscapeDataString(profile)}/logs?from=-1d&status=blocked&limit=1000&raw=1" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            using var doc = await NextDnsGet(path, "what it blocked", ct);
            foreach (var e in Rows(doc))
            {
                var dev = e.TryGetProperty("device", out var d) ? d : default;
                var id = Str(dev, "id") is { Length: > 0 } a ? a : Str(e, "device_id");
                var name = Str(dev, "name") is { Length: > 0 } b ? b : Str(e, "device_name");
                if (!(id == gateway || string.Equals(name, gateway, StringComparison.OrdinalIgnoreCase) || string.Equals(name, gatewayName, StringComparison.OrdinalIgnoreCase))) continue;
                if (!DateTimeOffset.TryParse(Str(e, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) continue;
                var domain = ZeekDns.NormalizeDomain(Str(e, "domain"));
                if (domain == "") continue;
                var (reason, more) = FirstReason(e);
                rows.Add(new BlockedRow(at, domain, Str(e, "type").ToUpperInvariant(), reason, more));
            }
            cursor = doc.RootElement.TryGetProperty("meta", out var meta) && meta.TryGetProperty("pagination", out var pg) && pg.TryGetProperty("cursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (string.IsNullOrEmpty(cursor)) break;
            if (page == MostLogPages - 1) capped = true;
        }

        var result = _clientLog.Index.Attribute(rows);
        _blocks = new BlockedSet(DateTime.UtcNow, result.Clients, result.Unattributed);
        var clients = snap.Clients.ToList();
        var gw = clients.FindIndex(c => !c.ViaLog && c.Name == gatewayName);
        // What was given away comes off the gateway's row; the rest (and anything past the page limit) stays there.
        if (gw >= 0) clients[gw] = clients[gw] with { Blocked = Math.Max(0, clients[gw].Blocked - result.Matched) };
        clients.AddRange(result.Clients.Take(MostClients).Select(r => new Client(r.Ip, r.Mac != "" ? r.Mac : r.Ip, 0, r.Blocked, r.Mac, true)));
        var since = _clientLog.Index.Oldest;
        return snap with
        {
            Clients = clients,
            Log = new ClientLogInfo(gateway, result.Matched, result.Several, result.NotFound, result.Before, capped, since is null ? null : DnsClientLog.Iso(since.Value), null,
                // The router replaces its log and no folder of older files is set, so what was asked in between is missing.
                _clientLog.ArchivePath == "" && _clientLog.Rotations > 0, _clientLog.ArchiveError),
        };
    }

    /// <summary>What blocked a lookup: the first of the lists or settings NextDNS names for it, and how many more it names.</summary>
    internal static (string Reason, int More) FirstReason(JsonElement row)
    {
        if (!row.TryGetProperty("reasons", out var rs) || rs.ValueKind != JsonValueKind.Array || rs.GetArrayLength() == 0) return ("", 0);
        var first = Str(rs[0], "name") is { Length: > 0 } n ? n : Str(rs[0], "id");
        return (first.Length > 120 ? first[..120] : first, rs.GetArrayLength() - 1);
    }

    private async Task<JsonDocument> Get(HttpRequestMessage req, string what, CancellationToken ct)
    {
        var (st, body) = await Call(req, ct);
        if (st is 401 or 403) throw new InvalidOperationException("It refused the login. Check the user name and password.");
        if (st < 200 || st >= 300) throw new InvalidOperationException($"It answered HTTP {st} when asked for {what}.");
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException($"What it said for {what} wasn't JSON. Check the address and port."); }
    }

    private static Snapshot Make(string provider, long total, long blocked, List<Client> clients) =>
        new(DateTime.UtcNow.ToString("o"), provider, total, blocked, total > 0 ? Math.Round(100.0 * blocked / total, 1) : 0,
            clients.OrderByDescending(c => c.Queries).Take(MostClients).ToList(), null);

    /// <summary>Asks the filter now. Null if there is no address or one read is already running; otherwise what it said, or why not.</summary>
    public async Task<Snapshot?> Refresh(CancellationToken ct)
    {
        if (!Configured) return null;
        if (!await _busy.WaitAsync(0, ct)) return null;
        try
        {
            Snapshot snap;
            try { snap = Provider == "nextdns" ? await NextDns(ct) : Provider == "adguard" ? await AdGuard(ct) : await Pihole(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var why = ex is InvalidOperationException ? ex.Message : ex.GetBaseException().Message;
                _log.LogWarning("DNS filter: {Why}", why);
                // What it read last time stays, so a blip doesn't blank the card.
                snap = (Last ?? new Snapshot("", Provider, 0, 0, 0, new(), null)) with { Error = why, At = DateTime.UtcNow.ToString("o"), Provider = Provider };
            }
            if (snap.Log is null) _blocks = null;       // no router log in this read: whatever was kept belonged to an earlier one
            _store.SetSetting("dnsFilterSnapshot", JsonSerializer.Serialize(snap));
            return snap;
        }
        finally { _busy.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try { if (Enabled) await Refresh(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogWarning(ex, "The DNS filter reader failed"); }
            try { await Task.Delay(Every, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
