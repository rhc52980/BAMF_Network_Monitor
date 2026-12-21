using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LanWatch.Services;

/// <summary>
/// A Firewalla firewall, read through Firewalla's own MSP service (its REST API). Unlike the rest of BAMF's gear this one is
/// in the cloud: the box reports to MSP, and BAMF asks MSP, so it needs the address you sign in to MSP with and a personal
/// access token. Make the token Read Only: BAMF never changes anything on Firewalla, and a token that can't is the safe one
/// to give. The token is kept like a webhook's, never shown again and not in the settings export.
///
/// Off until switched on. What it gives so far: the devices Firewalla lists as online, on any network it manages, which
/// BAMF can then read as networks it doesn't scan itself (Devices on other networks); and, if you tick it, the security
/// alarms Firewalla raises, which go out as security alerts through Gateway events. Per-device totals come next.
///
/// MSP's API is documented at https://docs.firewalla.net. Used here: GET /v2/boxes, GET /v2/devices, GET /v2/alarms and GET /v2/flows, with
/// the header "Authorization: Token ...". It names no rate limit, so BAMF asks every five minutes by default, and after a
/// failure waits a whole interval before it tries again.
/// </summary>
public sealed class FirewallaGear : IGatewaySource
{
    public sealed record TestResult(int Boxes, List<string> BoxNames, int Devices, int Online);
    internal sealed record DeviceRead(List<GearHost> Online, int Listed, List<GearName> Named, List<GearTotal> Totals);

    /// <summary>
    /// The alarms BAMF turns into security alerts, by Firewalla's alarm type number. The rest (a new or offline device, which BAMF
    /// alerts on itself; video, gaming or porn activity, which is content filtering; bandwidth and data plan) are left out.
    /// </summary>
    internal static readonly Dictionary<int, string> AlarmTypes = new()
    {
        [1] = "Security activity", [2] = "Abnormal upload", [14] = "Open port", [16] = "Large upload",
    };
    private const int AlarmPageSize = 500, MostAlarmPages = 5, MostAlarmText = 300, MostDetailsPerRead = 20, MostDetailTries = 3, MostAlertText = 500;

    /// <summary>What an alarm's own record says about who it was about and where it was going: from the lookup of one alarm.</summary>
    internal sealed record AlarmDetail(string Mac, string Name, string Ip, string RemoteDomain, string RemoteIp, string Region, string Direction);
    private static readonly TimeSpan AlarmWindow = TimeSpan.FromHours(24);

    private sealed class Cache<T>
    {
        public T Value;
        public DateTime ReadAt = DateTime.MinValue, RetryAt = DateTime.MinValue;
        public string? Error;
        public Cache(T empty) => Value = empty;
        public void Reset(T empty) { Value = empty; ReadAt = RetryAt = DateTime.MinValue; Error = null; }
    }

    public const string SourceId = "firewalla";
    public static readonly int[] IntervalChoices = { 1, 5, 15 };
    private const int DefaultMinutes = 5;
    private const int MostText = 100;
    private static readonly Regex MacPattern = new("^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}$", RegexOptions.Compiled);

    private readonly HostStore _store;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<FirewallaGear> _log;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly object _lock = new();
    private readonly Cache<DeviceRead> _hosts = new(new DeviceRead(new(), 0, new(), new()));
    private readonly Cache<List<GearEvent>> _alarms = new(new());
    private readonly Cache<CountryRead?> _countries = new(null);
    private int _learnTries;
    private readonly Dictionary<(string Gid, long Aid), AlarmDetail?> _details = new();
    private readonly Dictionary<(string Gid, long Aid), int> _detailTries = new();

    /// <summary>Sends a request and returns the status and body. Swapped out by tests.</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<(int Status, string Body)>>? Send { get; set; }

    public FirewallaGear(HostStore store, IHttpClientFactory http, ILogger<FirewallaGear> log)
    {
        _store = store; _http = http; _log = log;
    }

    public string Id => SourceId;
    public string Name => "Firewalla";
    public bool Cloud => true;
    public bool On => _store.GetSetting("firewallaOn") == "true";
    public string Url => (_store.GetSetting("firewallaUrl") ?? "").Trim();
    public string Token => _store.GetSetting("firewallaToken") ?? "";
    public bool Enabled => On && Url != "" && Token != "";

    /// <summary>Whether to read Firewalla's security alarms. They are only turned into alerts while Gateway events' threats are on too.</summary>
    public bool Alarms => _store.GetSetting("firewallaAlarms") == "true";

    /// <summary>Whether to use the names Firewalla has for devices, as the name of a device that has none of its own.</summary>
    public bool Names => _store.GetSetting("firewallaNames") == "true";
    public bool WantsNames => Names;

    /// <summary>Whether to keep Firewalla's 24-hour download and upload totals for each device, for its card on Activity.</summary>
    public bool Totals => _store.GetSetting("firewallaTotals") == "true";
    public bool WantsTotals => Totals;

    /// <summary>Whether to keep each day's last reading of the totals, for a week or a month on the card. Only with the totals on.</summary>
    public bool TotalsHistory => _store.GetSetting("firewallaTotalsHistory") == "true";
    public bool KeepsTotalsHistory => Totals && TotalsHistory;

    /// <summary>Whether to watch traffic to the countries on <see cref="CountryList"/>.</summary>
    public bool Countries => _store.GetSetting("firewallaCountries") == "true";

    /// <summary>The countries to watch, as two-letter codes, as saved.</summary>
    public List<string> CountryList => SplitRegions(_store.GetSetting("firewallaCountryList") ?? "");
    public bool WantsCountries => Countries && CountryList.Count > 0;

    /// <summary>The server's own clock, which decides where a day starts and ends. Swapped out by tests.</summary>
    internal Func<DateTime> LocalNow { get; set; } = () => DateTime.Now;

    /// <summary>How often the countries are read, in minutes. Fixed, and not the shortest choice: it is one request, but the totals it keeps are daily.</summary>
    public const int CountryMinutes = 15;

    public int Minutes
    {
        get
        {
            var m = int.TryParse(_store.GetSetting("firewallaMinutes"), out var n) ? n : DefaultMinutes;
            return IntervalChoices.Contains(m) ? m : DefaultMinutes;
        }
    }

    /// <summary>Forgets what the last read said, so the next one asks again: after the address, the token or the switch changes.</summary>
    public void Reset()
    {
        lock (_lock) { _hosts.Reset(new DeviceRead(new(), 0, new(), new())); _alarms.Reset(new()); _countries.Reset(null); _details.Clear(); _detailTries.Clear(); _looks.Clear(); }
    }

    // ------------------------------------------------------------ the address and the token

    /// <summary>
    /// The address as it will be used, or an error to show. Only Firewalla's own, over HTTPS: the address you sign in to MSP
    /// with is either your own (mydomain.firewalla.net) or the shared one, whose API lives under /api.
    /// </summary>
    public static (string? Url, string? Error) CleanUrl(string text)
    {
        const string how = "Enter the address you sign in to Firewalla MSP with, like https://mydomain.firewalla.net.";
        text = (text ?? "").Trim().TrimEnd('/');
        if (text.Length > 200 || !Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.Host == "") return (null, how);
        if (u.UserInfo != "") return (null, "Leave the login out of the address: the token goes in its own box.");
        var host = u.Host.ToLowerInvariant();
        if (host != "firewalla.net" && !host.EndsWith(".firewalla.net", StringComparison.Ordinal)) return (null, "That isn't a Firewalla address: it should end in firewalla.net. " + how);
        if (!u.IsDefaultPort) return (null, how);
        return (host == "firewalla.net" ? "https://firewalla.net/api" : "https://" + host, null);
    }

    /// <summary>The token as it will be used, or an error to show. It goes in a header, so nothing that could end a header.</summary>
    public static (string? Token, string? Error) CleanToken(string text)
    {
        text = (text ?? "").Trim();
        if (text == "") return (null, "Paste the personal access token from Firewalla MSP Settings, MSP API.");
        if (text.Length > 500 || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return (null, "That doesn't look like a token. Copy it again from Firewalla MSP Settings, MSP API.");
        return (text, null);
    }

    // ------------------------------------------------------------ asking

    private static HttpRequestMessage Req(string url, string token, string path)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url + path);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.UserAgent.ParseAdd("BAMF-Network-Monitor");
        req.Headers.Authorization = new AuthenticationHeaderValue("Token", token);
        return req;
    }

    private async Task<string> Get(string url, string token, string path, CancellationToken ct)
    {
        int status; string body;
        try
        {
            if (Send is { } s) (status, body) = await s(Req(url, token, path), ct);
            else
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(15));
                using var resp = await _http.CreateClient().SendAsync(Req(url, token, path), cts.Token);
                status = (int)resp.StatusCode;
                body = await resp.Content.ReadAsStringAsync(cts.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Firewalla didn't answer within 15 seconds."); }
        catch (HttpRequestException ex) { throw new InvalidOperationException("Couldn't reach Firewalla: " + ex.GetBaseException().Message); }

        return status switch
        {
            >= 200 and < 300 => body,
            401 or 403 => throw new InvalidOperationException("Firewalla refused that token. Make a Read Only token under MSP Settings, MSP API, and paste it here again."),
            404 => throw new InvalidOperationException("Firewalla has nothing at that address. Check it is the one you sign in to MSP with."),
            429 => throw new InvalidOperationException("Firewalla asked BAMF to slow down. It will try again at the next read."),
            >= 500 => throw new InvalidOperationException($"Firewalla's service had a problem (HTTP {status}). It will try again at the next read."),
            _ => throw new InvalidOperationException($"Firewalla answered HTTP {status}."),
        };
    }

    private static JsonDocument Parse(string body)
    {
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException("Firewalla's answer wasn't what BAMF expected. Its API may have changed."); }
    }

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    private static string Clip(string s) => s.Length > MostText ? s[..MostText] : s;

    /// <summary>The array an answer holds: the answer itself, or its "results" if it is wrapped.</summary>
    private static JsonElement? Rows(JsonDocument d)
    {
        var root = d.RootElement;
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array) return r;
        return null;
    }

    /// <summary>
    /// The devices an answer lists: those online, with a MAC address and an IPv4 address. A device's id is its MAC, unless it is
    /// a VPN client (ovpn: or wg_peer: ahead of the profile), which has none to go by and is left out.
    /// </summary>
    internal static DeviceRead ParseDevices(string body)
    {
        using var d = Parse(body);
        var rows = Rows(d) ?? throw new InvalidOperationException("Firewalla's device list wasn't what BAMF expected. Its API may have changed.");
        var online = new List<GearHost>();
        var named = new List<GearName>();
        var totals = new List<GearTotal>();
        var listed = 0;
        foreach (var e in rows.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            listed++;
            var id = Text(e, "id");
            if (!MacPattern.IsMatch(id)) continue;
            var ip = Text(e, "ip");
            var mac = id.ToUpperInvariant();
            // The name it has for the device, online or not. Left out when it is only the address or the MAC again, which says nothing.
            var label = RouterImport.CleanName(Text(e, "name"));
            if (label != "" && label != ip && RouterImport.NormMac(label) != mac) named.Add(new GearName(SourceId, mac, label, ip));
            // What it counted over the last 24 hours, in bytes: for a device that moved nothing there is nothing to show.
            long down = Bytes(e, "totalDownload"), up = Bytes(e, "totalUpload");
            if (down + up > 0) totals.Add(new GearTotal(SourceId, mac, label != "" && label != ip && RouterImport.NormMac(label) != mac ? label : "", ip, down, up));
            if (!(e.TryGetProperty("online", out var on) && on.ValueKind == JsonValueKind.True)) continue;
            if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
            online.Add(new GearHost(SourceId, id.ToUpperInvariant(), ip, Clip(Text(e, "name")), Clip(Text(e, "macVendor"))));
        }
        return new DeviceRead(online, listed, named, totals);
    }

    // ------------------------------------------------------------ what BAMF uses

    /// <summary>One read per interval; between reads the last answer stands, and after a failure the same failure, until the interval is up.</summary>
    private async Task<T> Cached<T>(Cache<T> c, Func<Task<T>> read, CancellationToken ct, int? minutes = null)
    {
        await _busy.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            var every = TimeSpan.FromMinutes(minutes ?? Minutes);
            if (c.Error is not null && now < c.RetryAt) throw new InvalidOperationException(c.Error);
            if (c.Error is null && now - c.ReadAt < every) return c.Value;
            try
            {
                var fresh = await read();
                lock (_lock) { c.Value = fresh; c.ReadAt = now; c.Error = null; }
                return fresh;
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                lock (_lock) { c.Error = ex.Message; c.RetryAt = now + every; }
                throw;
            }
        }
        finally { _busy.Release(); }
    }

    /// <summary>When Firewalla last answered the device list (which names and totals come from too), or null.</summary>
    public DateTime? LastRead { get { lock (_lock) return _hosts.ReadAt == DateTime.MinValue ? null : _hosts.ReadAt; } }

    /// <summary>When Firewalla last answered the alarm list, or null.</summary>
    public DateTime? AlarmsLastRead { get { lock (_lock) return _alarms.ReadAt == DateTime.MinValue ? null : _alarms.ReadAt; } }

    /// <summary>When Firewalla last answered the countries, or null.</summary>
    public DateTime? CountriesLastRead { get { lock (_lock) return _countries.ReadAt == DateTime.MinValue ? null : _countries.ReadAt; } }

    public async Task<List<GearHost>> ReadHosts(CancellationToken ct)
    {
        return (await Devices(ct)).Online.ToList();
    }

    /// <summary>The device list, read once per interval for whoever asks: the devices BAMF reads from the gateway, and the names.</summary>
    private Task<DeviceRead> Devices(CancellationToken ct) => Cached(_hosts, async () =>
    {
        var read = ParseDevices(await Get(Url, Token, "/v2/devices", ct));
        _log.LogDebug("Firewalla: {Online} of {Listed} devices online, {Named} named", read.Online.Count, read.Listed, read.Named.Count);
        return read;
    }, ct);

    /// <summary>A byte count that is a whole number of at least zero, whether Firewalla sends it as an integer or with a fraction; 0 when it is missing or odd.</summary>
    private static long Bytes(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return 0;
        if (v.TryGetInt64(out var n)) return Math.Max(0, n);
        var d = v.GetDouble();
        return double.IsFinite(d) && d > 0 && d < long.MaxValue ? (long)d : 0;
    }

    /// <summary>The last 24 hours' download and upload for each device that moved anything; null while they aren't switched on.</summary>
    public async Task<List<GearTotal>?> ReadTotals(CancellationToken ct)
    {
        if (!Totals) return null;
        return (await Devices(ct)).Totals.ToList();
    }

    /// <summary>The names Firewalla has for its devices; null while they aren't switched on.</summary>
    public async Task<List<GearName>?> ReadNames(CancellationToken ct)
    {
        if (!Names) return null;
        return (await Devices(ct)).Named.ToList();
    }

    /// <summary>The alarms Firewalla raised in the last day that BAMF cares about, newest first; null while they aren't switched on.</summary>
    public async Task<List<GearEvent>?> ReadAlarms(CancellationToken ct)
    {
        if (!Alarms) return null;
        var alarms = await Cached(_alarms, async () =>
        {
            var since = (DateTimeOffset.UtcNow - AlarmWindow).ToUnixTimeMilliseconds() / 1000.0;
            var query = Uri.EscapeDataString($"ts:>{since.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} type:{string.Join(",", AlarmTypes.Keys)}");
            var all = new List<GearEvent>();
            var keys = new List<(string Gid, long Aid)>();
            string? cursor = null;
            for (var page = 0; page < MostAlarmPages; page++)
            {
                var path = $"/v2/alarms?query={query}&limit={AlarmPageSize}" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
                var (events, next) = ParseAlarms(await Get(Url, Token, path, ct), keys);
                all.AddRange(events);
                if (string.IsNullOrEmpty(next)) break;
                cursor = next;
            }
            _log.LogDebug("Firewalla: {Count} alarms in the last day", all.Count);
            var ordered = all.Select((e, i) => (Event: e, Key: keys[i])).OrderByDescending(x => x.Event.At, StringComparer.Ordinal).ToList();
            return await NameDevices(ordered, ct);
        }, ct);
        return alarms.ToList();
    }

    /// <summary>
    /// One page of alarms: those of a kind BAMF alerts on, as threat events, and the cursor for the next page (null on the last).
    /// An alarm's list entry has its type, a plain-language message and the time; the device and the rest need a call of their
    /// own, which the message makes unnecessary here. Firewalla doesn't say whether it blocked anything, so nothing is claimed.
    /// </summary>
    internal static (List<GearEvent> Events, string? Next) ParseAlarms(string body, List<(string Gid, long Aid)>? keys = null)
    {
        using var d = Parse(body);
        var rows = Rows(d) ?? throw new InvalidOperationException("Firewalla's alarm list wasn't what BAMF expected. Its API may have changed.");
        var events = new List<GearEvent>();
        foreach (var e in rows.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("type", out var t) || !t.TryGetInt32(out var type) || !AlarmTypes.TryGetValue(type, out var title)) continue;
            double ts;
            if (!e.TryGetProperty("ts", out var tv)) continue;
            if (tv.ValueKind == JsonValueKind.Number) ts = tv.GetDouble();
            else if (!(tv.ValueKind == JsonValueKind.String && double.TryParse(tv.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ts))) continue;
            if (ts <= 0 || ts > 4_000_000_000) continue;
            var at = DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000)).UtcDateTime.ToString("o");
            var message = Text(e, "message");
            var gid = Text(e, "gid");
            var number = e.TryGetProperty("aid", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt64(out var aid) ? aid : 0;
            events.Add(new GearEvent(SourceId, at, "threat", title, message.Length > MostAlarmText ? message[..MostAlarmText] : message, Blocked: false, BlockKnown: false, Id: number == 0 ? "" : $"{gid}:{number}"));
            keys?.Add((gid, number));
        }
        string? next = null;
        if (d.RootElement.ValueKind == JsonValueKind.Object) next = Text(d.RootElement, "next_cursor");
        return (events, next == "" ? null : next);
    }

    // ------------------------------------------------------------ traffic to the countries being watched

    private const int FlowPageSize = 500, MostFlowPages = 4, LearnDays = 7, MostLearnTries = 3;

    /// <summary>Two-letter country codes from a comma-separated list: upper case, no repeats, anything else left out.</summary>
    public static List<string> SplitRegions(string text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(r => r.ToUpperInvariant()).Where(r => RegionPattern.IsMatch(r)).Distinct(StringComparer.Ordinal).Take(HostStore.MostCountries).ToList();

    private static readonly Regex RegionPattern = new("^[A-Z]{2}$", RegexOptions.Compiled);

    /// <summary>The countries as they will be saved, or an error to show. Firewalla names the United Kingdom GB, which people don't guess.</summary>
    public static (List<string>? Regions, string? Error) CleanRegions(IEnumerable<string> codes)
    {
        var clean = new List<string>();
        foreach (var raw in codes)
            foreach (var part in (raw ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var code = part.ToUpperInvariant();
                if (code == "UK") return (null, "Firewalla uses GB for the United Kingdom.");
                if (!RegionPattern.IsMatch(code)) return (null, $"\"{(part.Length > 10 ? part[..10] : part)}\" isn't a country code. Use the two letters, like CN or RU.");
                if (!clean.Contains(code)) clean.Add(code);
            }
        if (clean.Count > HostStore.MostCountries) return (null, $"Watch at most {HostStore.MostCountries} countries.");
        return (clean, null);
    }

    /// <summary>A window as Firewalla's query language writes it: ts:START-END, in seconds, for the given regions.</summary>
    internal static string CountryQuery(DateTime from, DateTime to, IEnumerable<string> regions)
    {
        static string Sec(DateTime t) => new DateTimeOffset(t).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"ts:{Sec(from)}-{Sec(to)} region:{string.Join(",", regions)}";
    }

    /// <summary>
    /// One page of a request grouped by device and country: a row for each, with what it sent and received. Rows for a device with no MAC (a VPN
    /// client), a country that wasn't asked for, or no traffic are left out. Next is the cursor for the next page, null on the last; Count is how many rows came.
    /// </summary>
    internal static (List<GearCountry> Rows, string? Next, int Count) ParseCountries(string body, string day, string source, ICollection<string> regions)
    {
        using var d = Parse(body);
        var rows = Rows(d) ?? throw new InvalidOperationException("Firewalla's flow list wasn't what BAMF expected. Its API may have changed.");
        var list = new List<GearCountry>();
        var count = 0;
        foreach (var e in rows.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            count++;
            var region = Text(e, "region").ToUpperInvariant();
            if (region == "") region = Text(e, "country").ToUpperInvariant();
            if (!RegionPattern.IsMatch(region) || !regions.Contains(region)) continue;
            if (!e.TryGetProperty("device", out var dev) || dev.ValueKind != JsonValueKind.Object) continue;
            var mac = Text(dev, "id");
            if (!MacPattern.IsMatch(mac)) continue;
            long down = Bytes(e, "download"), up = Bytes(e, "upload");
            if (down + up == 0) continue;
            var ip = Text(dev, "ip");
            var name = RouterImport.CleanName(Text(dev, "name"));
            if (name == ip || RouterImport.NormMac(name) == mac.ToUpperInvariant()) name = "";
            list.Add(new GearCountry(source, day, mac.ToUpperInvariant(), region, name, ip, down, up));
        }
        string? next = d.RootElement.ValueKind == JsonValueKind.Object ? Text(d.RootElement, "next_cursor") : null;
        return (list, next == "" ? null : next, count);
    }

    /// <summary>Every device and country row over a window, grouped by Firewalla itself, so a day is a few dozen rows however much traffic there was.</summary>
    private async Task<List<GearCountry>> ReadWindow(DateTime from, DateTime to, string day, List<string> regions, CancellationToken ct)
    {
        var query = Uri.EscapeDataString(CountryQuery(from, to, regions));
        var found = new Dictionary<(string, string), GearCountry>();
        string? cursor = null;
        for (var page = 0; page < MostFlowPages; page++)
        {
            var path = $"/v2/flows?query={query}&groupBy={Uri.EscapeDataString("device,region")}&sortBy={Uri.EscapeDataString("total:desc")}&limit={FlowPageSize}"
                + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var (rows, next, count) = ParseCountries(await Get(Url, Token, path, ct), day, SourceId, regions);
            foreach (var r in rows)
                found[(r.Mac, r.Region)] = found.TryGetValue((r.Mac, r.Region), out var before)
                    ? r with { DownBytes = Math.Max(before.DownBytes, r.DownBytes), UpBytes = Math.Max(before.UpBytes, r.UpBytes) } : r;
            if (next is null || count < FlowPageSize) break;
            cursor = next;
        }
        return found.Values.ToList();
    }

    // ---- where one device's traffic to one country went (read when asked for, never kept)

    private const int MostDestinationPages = 6, MostCachedLooks = 40;
    private static readonly TimeSpan LookCache = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (DateTime At, DestinationRead Read)> _looks = new();
    private readonly SemaphoreSlim _looking = new(1, 1);

    /// <summary>A device's flows to a country over a window, as Firewalla's query language writes it. The address is quoted because it holds colons.</summary>
    internal static string DestinationQuery(DateTime from, DateTime to, string region, string mac)
    {
        static string Sec(DateTime t) => new DateTimeOffset(t).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"ts:{Sec(from)}-{Sec(to)} region:{region} device.id:\"{mac}\"";
    }

    /// <summary>
    /// One page of raw flows folded into destinations. Only flows that are this device's and to this country count, whatever Firewalla was asked,
    /// so an answer that ignored the filter can't put another device's traffic on screen. A flow the device started names its far end as the
    /// destination; one that came in names it as the source.
    /// </summary>
    internal static (string? Next, int Scanned, int Matched, DateTime? Oldest) ParseDestinations(string body, string mac, string region, Dictionary<(string, string, int, string), GearDestination> into)
    {
        using var d = Parse(body);
        var rows = Rows(d) ?? throw new InvalidOperationException("Firewalla's flow list wasn't what BAMF expected. Its API may have changed.");
        int scanned = 0, matched = 0;
        DateTime? oldest = null;
        foreach (var e in rows.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            scanned++;
            var flowRegion = Text(e, "region").ToUpperInvariant();
            if (flowRegion == "") flowRegion = Text(e, "country").ToUpperInvariant();
            if (flowRegion != region) continue;
            if (!e.TryGetProperty("device", out var dev) || dev.ValueKind != JsonValueKind.Object || !string.Equals(Text(dev, "id"), mac, StringComparison.OrdinalIgnoreCase)) continue;
            matched++;
            // Flows carry their start as Unix seconds, fractions and all; the earliest one read says how far back the answer reaches.
            if (e.TryGetProperty("ts", out var tsv) && tsv.ValueKind == JsonValueKind.Number && tsv.TryGetDouble(out var secs) && secs > 0 && secs < 4_000_000_000)
            {
                var at = DateTimeOffset.FromUnixTimeMilliseconds((long)(secs * 1000)).UtcDateTime;
                if (oldest is null || at < oldest) oldest = at;
            }
            var inbound = string.Equals(Text(e, "direction"), "inbound", StringComparison.OrdinalIgnoreCase);
            var far = e.TryGetProperty(inbound ? "source" : "destination", out var f) && f.ValueKind == JsonValueKind.Object ? f : default;
            var ip = Text(far, "ip");
            var host = Text(e, "domain");
            if (host == "") host = Text(far, "name");
            if (host == "" || host == ip) host = Text(far, "id") is { Length: > 0 } id && id != ip && !System.Net.IPAddress.TryParse(id, out _) ? id : "";
            var port = 0;
            if (far.ValueKind == JsonValueKind.Object && far.TryGetProperty("portInfo", out var pi) && pi.ValueKind == JsonValueKind.Object && pi.TryGetProperty("port", out var pn) && pn.ValueKind == JsonValueKind.Number && pn.TryGetInt32(out var p) && p is > 0 and <= 65535) port = p;
            var protocol = Text(e, "protocol").ToLowerInvariant();
            if (protocol == "" && far.ValueKind == JsonValueKind.Object && far.TryGetProperty("portInfo", out var pi2)) protocol = Text(pi2, "protocol").ToLowerInvariant();
            var connections = e.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var cn) && cn > 0 ? cn : 1;
            var blocked = e.TryGetProperty("block", out var b) && b.ValueKind == JsonValueKind.True;
            var key = (host.ToLowerInvariant(), ip, port, protocol);
            into.TryGetValue(key, out var before);
            into[key] = new GearDestination(Clip(host), ip, port, protocol, (before?.DownBytes ?? 0) + Bytes(e, "download"), (before?.UpBytes ?? 0) + Bytes(e, "upload"),
                (before?.Connections ?? 0) + connections, (before?.Blocked ?? 0) + (blocked ? connections : 0));
        }
        string? next = d.RootElement.ValueKind == JsonValueKind.Object ? Text(d.RootElement, "next_cursor") : null;
        return (next == "" ? null : next, scanned, matched, oldest);
    }

    /// <summary>The spans the drill-down reads, in days: today, yesterday and today (older pages), the last 7 and the last 30. Anything else is today.</summary>
    public static int DestinationSpan(int? days) => days is 2 or 7 or 30 ? days.Value : 1;

    /// <summary>
    /// Where one device's traffic to one country went over a span (today, yesterday and today, 7 days or 30), read from Firewalla's flows when the
    /// dashboard asks. Nothing is kept: an answer is held for five minutes so opening and closing it doesn't ask again, and then it is gone. At most
    /// six pages of 500 flows, newest first, so a very busy device shows its latest stretch and says so, and how far back that stretch reaches.
    /// </summary>
    public async Task<DestinationRead> CountryDestinations(string mac, string region, int days, CancellationToken ct)
    {
        if (!Enabled) throw new InvalidOperationException("Firewalla isn't switched on.");
        var today = LocalNow().Date;
        var from = today.AddDays(1 - DestinationSpan(days));
        var to = today.AddDays(1);
        var key = $"{mac.ToUpperInvariant()}|{region}|{from:yyyyMMdd}";
        await _looking.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            lock (_lock)
            {
                if (_looks.TryGetValue(key, out var held) && now - held.At < LookCache) return held.Read;
                foreach (var stale in _looks.Where(l => now - l.Value.At >= LookCache).Select(l => l.Key).ToList()) _looks.Remove(stale);
            }
            var found = new Dictionary<(string, string, int, string), GearDestination>();
            var query = Uri.EscapeDataString(DestinationQuery(from, to, region, mac.ToUpperInvariant()));
            string? cursor = null;
            int scanned = 0, matched = 0;
            var truncated = false;
            DateTime? oldest = null;
            for (var page = 0; page < MostDestinationPages; page++)
            {
                var path = $"/v2/flows?query={query}&limit={FlowPageSize}" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
                var (next, s, m, old) = ParseDestinations(await Get(Url, Token, path, ct), mac, region, found);
                scanned += s; matched += m;
                if (old is { } o && (oldest is null || o < oldest)) oldest = o;
                if (next is null || s < FlowPageSize) break;
                if (page == MostDestinationPages - 1) truncated = true;
                cursor = next;
            }
            var read = new DestinationRead(found.Values.OrderByDescending(r => r.UpBytes).ThenByDescending(r => r.DownBytes).ThenBy(r => r.Host, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Ip, StringComparer.Ordinal).ToList(), scanned, matched, truncated, from, to, oldest);
            lock (_lock)
            {
                if (_looks.Count >= MostCachedLooks) _looks.Remove(_looks.OrderBy(l => l.Value.At).First().Key);
                _looks[key] = (now, read);
            }
            return read;
        }
        finally { _looking.Release(); }
    }

    /// <summary>
    /// Today's traffic to the watched countries (and, once after midnight, yesterday's again, so its last stretch is counted), and, for a country
    /// not watched before, which devices talked to it over the past week, so that only what happens after is news. One request each, grouped by
    /// Firewalla. Null while watching isn't switched on.
    /// </summary>
    public async Task<CountryRead?> ReadCountries(CancellationToken ct)
    {
        if (!WantsCountries) return null;
        return await Cached(_countries, async () =>
        {
            var regions = CountryList;
            var today = LocalNow().Date;
            var days = new List<GearCountry>();
            var fmt = System.Globalization.CultureInfo.InvariantCulture;
            var last = _store.GetSetting("firewallaCountryDay") ?? "";
            if (DateTime.TryParseExact(last, "yyyy-MM-dd", fmt, System.Globalization.DateTimeStyles.None, out var lastDay) && lastDay < today && (today - lastDay).TotalDays <= 7)
                days.AddRange(await ReadWindow(lastDay, lastDay.AddDays(1), lastDay.ToString("yyyy-MM-dd", fmt), regions, ct));
            days.AddRange(await ReadWindow(today, today.AddDays(1), today.ToString("yyyy-MM-dd", fmt), regions, ct));
            _store.SetSetting("firewallaCountryDay", today.ToString("yyyy-MM-dd", fmt));

            var learned = _store.CountryLearned(SourceId);
            var fresh = regions.Where(r => !learned.Contains(r)).ToList();
            var earlier = new List<(string, string)>();
            var done = new List<string>();
            if (fresh.Count > 0)
            {
                try
                {
                    var past = await ReadWindow(today.AddDays(-LearnDays), today.AddDays(1), "", fresh, ct);
                    earlier = past.Select(r => (r.Mac, r.Region)).ToList();
                    done = fresh; _learnTries = 0;
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
                {
                    // A failure to read the past week is tried again at the next read; after a few, the day's own rows are all there is to learn from.
                    _learnTries++;
                    _log.LogDebug("Firewalla: couldn't read the past week for {Regions}: {Message}", string.Join(",", fresh), ex.Message);
                    if (_learnTries >= MostLearnTries) { done = fresh; _learnTries = 0; }
                }
            }
            _log.LogDebug("Firewalla: {Rows} device and country rows today for {Regions}", days.Count, string.Join(",", regions));
            return (CountryRead?)new CountryRead(days, earlier, regions, done);
        }, ct, CountryMinutes);
    }

    // ------------------------------------------------------------ which device an alarm was about

    /// <summary>
    /// Looks up the alarms that are news, one by one, for the device they were about: the list doesn't say, a single alarm's record does.
    /// News means after the place BAMF had got to (the mark the alerts keep), so what was there when alarms were first switched on, which
    /// is only history, costs nothing; each alarm is looked up once, a lookup that fails is tried a few times and then given up on, and
    /// no more than a few are asked for in one read. An alarm that can't be looked up is still told, as Firewalla's own message.
    /// </summary>
    private async Task<List<GearEvent>> NameDevices(List<(GearEvent Event, (string Gid, long Aid) Key)> ordered, CancellationToken ct)
    {
        var mark = _store.GetSetting("gearThreatMark:" + SourceId) ?? "";
        var asked = 0;
        var hosts = mark == "" ? null : _store.GetAll().Where(h => !h.Forgotten && h.Mac != "").GroupBy(h => h.Mac.ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var result = new List<GearEvent>();
        foreach (var (ev, key) in ordered)
        {
            if (mark == "" || string.CompareOrdinal(ev.At, mark) <= 0 || key.Gid == "" || key.Aid == 0) { result.Add(ev); continue; }
            AlarmDetail? detail;
            bool known;
            lock (_lock) known = _details.TryGetValue(key, out detail);
            if (!known)
            {
                int tries;
                lock (_lock) tries = _detailTries.GetValueOrDefault(key);
                if (tries >= MostDetailTries || asked >= MostDetailsPerRead) { result.Add(ev); continue; }
                asked++;
                try
                {
                    detail = ParseAlarmDetail(await Get(Url, Token, $"/v2/alarms/{Uri.EscapeDataString(key.Gid)}/{key.Aid}", ct));
                    lock (_lock) { if (_details.Count > 2000) _details.Clear(); _details[key] = detail; }      // a day's alarms are a few dozen: this is only a ceiling
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
                {
                    lock (_lock) _detailTries[key] = tries + 1;
                    _log.LogDebug("Firewalla: couldn't look up alarm {Aid}: {Message}", key.Aid, ex.Message);
                    result.Add(ev);
                    continue;
                }
            }
            if (detail is null) { result.Add(ev); continue; }
            var mac = detail.Mac;
            var host = mac != "" && hosts!.TryGetValue(mac, out var h) ? h : null;
            var ownName = host is null ? "" : host.CustomName != "" ? host.CustomName : host.Hostname is { Length: > 0 } and not "—" ? host.Hostname : "";
            var ip = host?.Ip is { Length: > 0 } hip ? hip : detail.Ip;
            var label = ownName != "" ? ownName : detail.Name != "" ? detail.Name : ip != "" ? ip : mac;
            var who = label == "" ? "" : ip != "" && ip != label ? $"{label} ({ip})" : label;
            result.Add(ev with { Mac = mac, Who = who, Remote = detail.RemoteDomain != "" ? detail.RemoteDomain : detail.RemoteIp, Region = detail.Region, Detail = Describe(ev.Detail, detail, who) });
        }
        return result;
    }

    /// <summary>The device, the remote end and the direction of one alarm, from its own record; null when it says none of them.</summary>
    internal static AlarmDetail? ParseAlarmDetail(string body)
    {
        using var d = Parse(body);
        var root = d.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        string mac = "", name = "", ip = "", domain = "", rip = "", region = "";
        if (root.TryGetProperty("device", out var dev) && dev.ValueKind == JsonValueKind.Object)
        {
            var id = Text(dev, "id");
            mac = MacPattern.IsMatch(id) ? id.ToUpperInvariant() : "";       // a VPN client has no MAC
            name = Clip(Text(dev, "name")); ip = Text(dev, "ip");
        }
        if (root.TryGetProperty("remote", out var rem) && rem.ValueKind == JsonValueKind.Object)
        {
            domain = Clip(Text(rem, "domain")); rip = Text(rem, "ip"); region = Text(rem, "region");
        }
        var direction = Text(root, "direction");
        direction = direction is "inbound" or "outbound" or "local" ? direction : "";
        return mac == "" && name == "" && ip == "" && domain == "" && rip == "" ? null : new AlarmDetail(mac, name, ip, domain, rip, region.Length == 2 ? region.ToUpperInvariant() : "", direction);
    }

    /// <summary>Firewalla's message, then who it was about and where it was going: "Device: Lounge TV (192.168.1.11). Remote: example.com (US), outbound."</summary>
    internal static string Describe(string message, AlarmDetail d, string who)
    {
        var parts = new List<string>();
        if (who != "") parts.Add($"Device: {who}.");
        var remote = d.RemoteDomain != "" ? d.RemoteDomain : d.RemoteIp;
        if (remote != "") parts.Add($"Remote: {remote}{(d.Region != "" ? $" ({d.Region})" : "")}{(d.Direction != "" ? ", " + d.Direction : "")}.");
        else if (d.Direction != "") parts.Add($"Direction: {d.Direction}.");
        var text = (message.Trim() + " " + string.Join(" ", parts)).Trim();
        return text.Length > MostAlertText ? text[..MostAlertText] : text;
    }

    /// <summary>
    /// Tries an address and token (the ones typed, or the saved ones where one is left empty) without saving anything: how many
    /// boxes there are, and how many devices are listed and online. For the Test connection button.
    /// </summary>
    public async Task<TestResult> Test(string? url, string? token, CancellationToken ct)
    {
        string address, secret;
        if (url is { Length: > 0 })
        {
            var (clean, error) = CleanUrl(url);
            address = clean ?? throw new InvalidOperationException(error);
        }
        else address = Url != "" ? Url : throw new InvalidOperationException("Type the address first.");
        if (token is { Length: > 0 })
        {
            var (clean, error) = CleanToken(token);
            secret = clean ?? throw new InvalidOperationException(error);
        }
        else secret = Token != "" ? Token : throw new InvalidOperationException("Paste the token first.");

        var names = new List<string>();
        var boxes = 0;
        using (var b = Parse(await Get(address, secret, "/v2/boxes", ct)))
            if (Rows(b) is { } list)
                foreach (var e in list.EnumerateArray())
                {
                    boxes++;
                    if (Text(e, "name") is { Length: > 0 } n && names.Count < 5) names.Add(Clip(n));
                }
        var devices = ParseDevices(await Get(address, secret, "/v2/devices", ct));
        return new TestResult(boxes, names, devices.Listed, devices.Online.Count);
    }
}
