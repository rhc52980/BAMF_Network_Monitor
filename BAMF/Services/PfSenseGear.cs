using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// A pfSense firewall, read through the pfSense REST API package: a community add-on (not part of pfSense, and not supported by Netgate)
/// that you install on the firewall and that answers on its own address. BAMF reads its ARP table, which holds every device on every
/// network the firewall routes, VLANs included, and uses it for the networks you add under Devices on other networks. It only reads.
///
/// The login is an API key, sent in the X-API-Key header; the key has the privileges of the user who made it, so make it as a user who is
/// only allowed to read the ARP table. It is kept like a webhook's: never shown again, not in the settings export. A firewall on a home
/// network has a certificate it signed itself, so it isn't checked unless you tick the box.
///
/// pfSense's login protection counts failed API-key attempts and blocks the address they come from, so a wrong key must not be tried every
/// minute: after a failure BAMF waits five minutes, and after a refusal fifteen, and says so.
/// </summary>
public sealed class PfSenseGear : IGatewaySource
{
    public sealed record Settings(string Url, string Key, bool Verify);
    public sealed record TestResult(int Entries, int Devices);
    private sealed class Refusal(string message) : InvalidOperationException(message);

    public const string SourceId = "pfsense";
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(45), AfterFailure = TimeSpan.FromMinutes(5), AfterRefusal = TimeSpan.FromMinutes(15);
    private const string ArpPath = "/api/v2/diagnostics/arp_table";

    private readonly HostStore _store;
    private readonly IConfiguration _config;
    private readonly ILogger<PfSenseGear> _log;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly object _lock = new();
    private List<GearHost> _hosts = new();
    private DateTime _readAt = DateTime.MinValue, _retryAt = DateTime.MinValue;
    private string? _error;

    /// <summary>Sends a request and returns the status and body. Swapped out by tests.</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<(int Status, string Body)>>? Send { get; set; }

    public PfSenseGear(HostStore store, IConfiguration config, ILogger<PfSenseGear> log)
    {
        _store = store; _config = config; _log = log;
    }

    public string Id => SourceId;
    public string Name => "pfSense";
    public bool Cloud => false;
    public bool On => _store.GetSetting("firewallPfOn") == "true";

    /// <summary>The login saved under Firewalls, whether or not its switch is on; null when none is saved. For trying it and for showing it.</summary>
    public Settings? Saved()
    {
        var url = (_store.GetSetting("firewallPfUrl") ?? "").Trim();
        return url == "" ? null : new Settings(url, _store.GetSetting("firewallPfKey") ?? "", _store.GetSetting("firewallPfVerify") == "true");
    }

    /// <summary>
    /// The firewall to read: the one saved under Firewalls while its switch is on, else the one Router import already has the key for (Kind
    /// pfsense in appsettings.json), so an install that has given BAMF its pfSense login there doesn't have to give it again. Null when none.
    /// </summary>
    public Settings? Current()
    {
        if (Saved() is { } saved) return On ? saved : null;
        var cfg = _config.GetSection("Bamf:RouterImport");
        if (!(cfg["Kind"] ?? "").Trim().Equals("pfsense", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(cfg["Url"])) return null;
        return new Settings((cfg["Url"] ?? "").Trim().TrimEnd('/'), cfg["ApiKey"] ?? "", cfg.GetValue("VerifyCertificate", false));
    }

    public bool Enabled => Current() is { Url: not "", Key: not "" };

    /// <summary>Forgets what the last read said, so the next one asks again: after the address, the key or the switch changes.</summary>
    public void Reset()
    {
        lock (_lock) { _hosts = new(); _readAt = _retryAt = DateTime.MinValue; _error = null; }
    }

    // ------------------------------------------------------------ the address and the key

    /// <summary>The firewall's address as it will be used (its web page, nothing after the address), or an error to show.</summary>
    public static (string? Url, string? Error) CleanUrl(string text)
    {
        text = (text ?? "").Trim().TrimEnd('/');
        if (text.Length > 300 || !Uri.TryCreate(text, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || u.Host == "")
            return (null, "Enter the address of the firewall's web page, like https://192.168.1.1.");
        if (u.UserInfo != "") return (null, "Leave the login out of the address: the API key goes in its own box.");
        return ($"{u.Scheme}://{u.Authority}", null);
    }

    /// <summary>The key as it will be used. It goes in a header, so nothing that could end one.</summary>
    public static (string? Key, string? Error) CleanKey(string text)
    {
        text = (text ?? "").Trim();
        if (text == "" || text.Length > 500 || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return (null, "That doesn't look like an API key. Copy it again from System, REST API, Keys in pfSense.");
        return (text, null);
    }

    // ------------------------------------------------------------ asking

    private async Task<string> Get(Settings s, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, s.Url + ArpPath);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.UserAgent.ParseAdd("BAMF-Network-Monitor");
        req.Headers.TryAddWithoutValidation("X-API-Key", s.Key);
        int status; string body;
        try
        {
            if (Send is { } send) (status, body) = await send(req, ct);
            else
            {
                using var handler = new HttpClientHandler();
                if (!s.Verify) handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                using var resp = await http.SendAsync(req, ct);
                status = (int)resp.StatusCode;
                body = await resp.Content.ReadAsStringAsync(ct);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("pfSense didn't answer within 15 seconds. Check the address."); }
        catch (HttpRequestException ex) { throw new InvalidOperationException("Couldn't reach pfSense: " + ex.GetBaseException().Message); }

        return status switch
        {
            >= 200 and < 300 => body,
            401 or 403 => throw new Refusal("pfSense refused that API key. Make the key as a user allowed to read the ARP table (System, REST API, Keys). BAMF waits 15 minutes before trying again, so a wrong key doesn't set off pfSense's login protection."),
            404 => throw new InvalidOperationException("pfSense has no REST API at that address. Install the pfSense REST API package (a community add-on, not part of pfSense), and check the address."),
            429 => throw new InvalidOperationException("pfSense asked BAMF to slow down. It will try again later."),
            >= 500 => throw new InvalidOperationException($"pfSense had a problem (HTTP {status}). It will try again later."),
            _ => throw new InvalidOperationException($"pfSense answered HTTP {status}."),
        };
    }

    /// <summary>
    /// The devices an ARP table lists: those with a real MAC address and an IPv4 address (an unresolved entry, "(incomplete)", has no MAC, and
    /// there is nothing to match an IPv6 one by). The answer is the package's, {"data": [...]}, or the bare list.
    /// </summary>
    internal static (List<GearHost> Hosts, int Listed) ParseArp(string body)
    {
        JsonDocument d;
        try { d = JsonDocument.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException("What pfSense said wasn't what BAMF expected. Is that the address of the pfSense REST API package?"); }
        using (d)
        {
            var root = d.RootElement;
            JsonElement rows;
            if (root.ValueKind == JsonValueKind.Array) rows = root;
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array) rows = data;
            else throw new InvalidOperationException("What pfSense said for its ARP table wasn't what BAMF expected. The REST API package may have changed.");
            var hosts = new List<GearHost>();
            var listed = 0;
            foreach (var e in rows.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                listed++;
                var mac = RouterImport.NormMac(Text(e, "mac_address"));
                var ip = Text(e, "ip_address");
                if (mac == "" || !IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                hosts.Add(new GearHost(SourceId, mac, ip, RouterImport.CleanName(Text(e, "hostname")), ""));
            }
            return (hosts, listed);
        }
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    // ------------------------------------------------------------ what BAMF uses

    /// <summary>When pfSense last answered, or null.</summary>
    public DateTime? LastRead { get { lock (_lock) return _readAt == DateTime.MinValue ? null : _readAt; } }

    public async Task<List<GearHost>> ReadHosts(CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            // After a failure wait it out: a key pfSense refuses, tried every minute, would be counted as an attack on its login.
            if (_error is not null && now < _retryAt) throw new InvalidOperationException(_error);
            if (_error is null && now - _readAt < Fresh) lock (_lock) return _hosts.ToList();
            var s = Current() ?? throw new InvalidOperationException("No pfSense saved.");
            try
            {
                var (hosts, listed) = ParseArp(await Get(s, ct));
                lock (_lock) { _hosts = hosts; _readAt = now; _error = null; }
                _log.LogDebug("pfSense: {Devices} devices in {Listed} ARP entries", hosts.Count, listed);
                return hosts.ToList();
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                lock (_lock) { _error = ex.Message; _retryAt = now + (ex is Refusal ? AfterRefusal : AfterFailure); }
                throw;
            }
        }
        finally { _busy.Release(); }
    }

    /// <summary>Tries a login (the one given, or the saved one where a part is left empty) without saving it, and without the waiting a failure causes. How many ARP entries, and how many are devices BAMF can use.</summary>
    public async Task<TestResult> Test(Settings s, CancellationToken ct)
    {
        var (hosts, listed) = ParseArp(await Get(s, ct));
        return new TestResult(listed, hosts.Count);
    }
}
