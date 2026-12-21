using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// Background loop: ping-sweeps the subnet to populate the ARP cache,
/// reads the ARP table, resolves hostnames + vendors, upserts into the
/// store, and fires a webhook when a brand-new MAC appears.
/// </summary>
public partial class ScannerService : BackgroundService
{
    private readonly HostStore _store;
    private readonly OuiLookup _oui;
    private readonly ILogger<ScannerService> _log;
    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _httpFactory;
    private readonly UpdateChecker _updates;

    /// <summary>
    /// Floor for any scan interval. Below this the sweep barely finishes before
    /// the next one starts, and the traffic stops being background noise.
    /// </summary>
    public const int MinIntervalSeconds = 5;

    public DateTime? LastScanUtc { get; private set; }

    /// <summary>Interval used by any network without its own override.</summary>
    public int ScanIntervalSeconds { get; private set; } = 60;

    /// <summary>Effective interval per network, after overrides are applied.</summary>
    public IReadOnlyDictionary<string, int> SubnetIntervals { get; private set; } =
        new Dictionary<string, int>();

    public IReadOnlyList<string> SubnetLabels { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// Configured networks the dashboard has paused. Still listed in
    /// <see cref="SubnetLabels"/> - they remain configured, so their hosts keep
    /// their tab and last-known state - but never scanned and never judged
    /// offline. Only a label already among the networks (see SavedNetworks)
    /// can appear here.
    /// </summary>
    public IReadOnlySet<string> DisabledSubnets { get; private set; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> SubnetModes { get; private set; } =
        new Dictionary<string, string>();
    private bool _npcapWarned;
    private DateTime _lastPruneUtc = DateTime.MinValue;

    // Scans asked for from outside (an inbound webhook): the networks wanted,
    // "*" for all, and a way to wake the loop from its wait.
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _requests = new();
    private CancellationTokenSource _wake = new();

    /// <summary>Makes a network (or every network) due now and wakes the loop.</summary>
    public void RequestScan(string? subnet)
    {
        _requests.Enqueue(string.IsNullOrWhiteSpace(subnet) ? "*" : subnet.Trim());
        try { _wake.Cancel(); } catch { }
    }

    /// <summary>When each network is next due, keyed by CIDR label.</summary>
    private readonly Dictionary<string, DateTime> _dueAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Snapshot of <see cref="_dueAt"/> for the API, replaced whole after each
    /// pass. The dictionary itself is only ever touched on the scan thread;
    /// readers get an immutable copy rather than a view of it mid-edit. Paused
    /// networks are absent - they have no next scan.
    /// </summary>
    public IReadOnlyDictionary<string, DateTime> SubnetNextDue { get; private set; } =
        new Dictionary<string, DateTime>();

    /// <summary>
    /// Where this machine sits on one configured network: its own address and
    /// MAC there (null when it has no interface on it), and the default gateway
    /// if one is on that network.
    /// </summary>
    public sealed record NetworkPlace(string? SelfIp, string? SelfMac, string? Gateway);

    private IReadOnlyDictionary<string, NetworkPlace>? _places;
    private DateTime _placesAt;
    private readonly object _placesLock = new();

    /// <summary>
    /// <see cref="NetworkPlace"/> for every configured network. These are the two
    /// things the dashboard's map can state rather than guess: ARP shows who is on
    /// a network, not how anything is cabled, but the machine does know its own
    /// address and its routing table does know the gateway. Cached for a minute,
    /// because enumerating interfaces isn't free and the dashboard asks every ten
    /// seconds.
    /// </summary>
    public IReadOnlyDictionary<string, NetworkPlace> NetworkPlaces()
    {
        lock (_placesLock)
        {
            if (_places is not null && DateTime.UtcNow - _placesAt < TimeSpan.FromMinutes(1))
                return _places;

            var gateways = PortChecker.DefaultGateways();
            var result = new Dictionary<string, NetworkPlace>(StringComparer.OrdinalIgnoreCase);
            foreach (var label in SubnetLabels)
            {
                var parts = label.Split('/');
                if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var net)
                    || !int.TryParse(parts[1], out var prefix)) continue;

                var local = FindLocalEndpoint(net, prefix);
                string? gateway = null;
                foreach (var g in gateways)
                    if (IPAddress.TryParse(g, out var a) && InSubnet(a, net, prefix)) { gateway = g; break; }

                result[label] = new NetworkPlace(
                    local?.Ip.ToString(),
                    local is null ? null : FormatMac(local.Value.Mac),
                    gateway);
            }
            _places = result;
            _placesAt = DateTime.UtcNow;
            return result;
        }
    }

    /// <summary>Override keys already warned about, so the log says it once.</summary>
    private readonly HashSet<string> _warnedIntervalKeys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Duplicate Bamf:Subnets entries already warned about, likewise.</summary>
    private readonly HashSet<string> _warnedDuplicateSubnets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Networks already warned about for having no local interface. The warning
    /// is worth reading once; repeated every pass it buries everything else in
    /// the log. Cleared for a network the moment it does get an interface, so
    /// losing it again warns again.
    /// </summary>
    private readonly HashSet<string> _warnedNoInterface = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Effective toggle: DB override wins, else appsettings default.</summary>
    /// <summary>
    /// One ICMP echo to each online device after its network is scanned, for
    /// the latency column and sparkline. Dashboard setting wins over the file.
    /// </summary>
    public bool LatencyProbeEnabled
    {
        get
        {
            var db = _store.GetSetting("latencyProbe");
            if (db is not null) return db == "true";
            return _config.GetValue("Bamf:LatencyProbe", true);
        }
    }

    public bool ActiveArpEnabled
    {
        get
        {
            var db = _store.GetSetting("activeArpScan");
            if (db is not null) return db == "true";
            return _config.GetValue("Bamf:ActiveArpScan", false);
        }
    }

    /// <summary>
    /// Default interval, dashboard value winning over appsettings.json. Same
    /// precedence as <see cref="ActiveArpEnabled"/>: a setting saved from the UI
    /// lives in the database, and the file supplies the default it started from.
    /// </summary>
    public int ConfiguredDefaultInterval
    {
        get
        {
            var db = _store.GetSetting("scanIntervalSeconds");
            if (db is not null && int.TryParse(db, out var secs))
                return Math.Max(MinIntervalSeconds, secs);
            return Math.Max(MinIntervalSeconds, _config.GetValue("Bamf:ScanIntervalSeconds", 60));
        }
    }

    /// <summary>
    /// Consecutive scans of its network a host may be missed by before it is
    /// declared offline. 1 reproduces the old single-miss behaviour. Dashboard
    /// value wins over appsettings.json, same as the other scan settings.
    /// </summary>
    public int ConfiguredOfflineMisses
    {
        get
        {
            var db = _store.GetSetting("offlineAfterMissedScans");
            if (db is not null && int.TryParse(db, out var n))
                return Math.Clamp(n, 1, 20);
            return Math.Clamp(_config.GetValue("Bamf:OfflineAfterMissedScans", 2), 1, 20);
        }
    }

    /// <summary>Probe concurrency, dashboard value winning over appsettings.json.</summary>
    public int ConfiguredConcurrency
    {
        get
        {
            var db = _store.GetSetting("pingConcurrency");
            if (db is not null && int.TryParse(db, out var n))
                return Math.Clamp(n, 1, 1024);
            return Math.Clamp(_config.GetValue("Bamf:PingConcurrency", 64), 1, 1024);
        }
    }

    public bool NpcapAvailable => ArpScanner.IsAvailable;

    /// <summary>Effective toggle: DB override wins, else appsettings default.</summary>
    public bool AutoIgnoreRandomEnabled
    {
        get
        {
            var db = _store.GetSetting("autoIgnoreRandomizedMacs");
            if (db is not null) return db == "true";
            return _config.GetValue("Bamf:AutoIgnoreRandomizedMacs", false);
        }
    }

    private readonly MdnsListener _mdns;

    /// <summary>The mDNS listener, for status in the API.</summary>
    public MdnsListener Mdns => _mdns;

    /// <summary>Whether to listen for mDNS announcements; dashboard value wins over appsettings.json.</summary>
    public bool MdnsEnabled
    {
        get
        {
            var db = _store.GetSetting("mdnsListen");
            if (db is not null) return db == "true";
            return _config.GetValue("Bamf:MdnsListen", true);
        }
    }

    private readonly TrafficMonitor _traffic;
    public TrafficMonitor Traffic => _traffic;

    /// <summary>
    /// Bytes per device and DHCP/DNS watching, through Npcap. Dashboard
    /// setting wins over the file; only takes effect when Npcap is installed.
    /// </summary>
    public bool TrafficMonitorEnabled
    {
        get
        {
            var db = _store.GetSetting("trafficMonitor");
            if (db is not null) return db == "true";
            return _config.GetValue("Bamf:TrafficMonitor", true);
        }
    }

    public ScannerService(HostStore store, OuiLookup oui, IConfiguration config,
        IHttpClientFactory httpFactory, ILogger<ScannerService> log, UpdateChecker updates,
        MdnsListener mdns, TrafficMonitor traffic)
    {
        _store = store;
        _oui = oui;
        _config = config;
        _httpFactory = httpFactory;
        _log = log;
        _updates = updates;
        _mdns = mdns;
        _traffic = traffic;
        _traffic.OnAlert = a => SendWatchAlert(a, CancellationToken.None);
        _traffic.OnArp = OnArpSeen;
        _traffic.OnNdp = OnNdpSeen;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Re-read each pass so a change from the dashboard or an edit to
                // appsettings.json takes effect without a restart, the same as
                // the subnet list already does.
                ScanIntervalSeconds = ConfiguredDefaultInterval;
                var concurrency = ConfiguredConcurrency;
                var overrides = ReadIntervalOverrides();

                // Receive-only; starts or stops to follow the setting each pass.
                _mdns.EnsureRunning(MdnsEnabled);

                var subnets = ResolveSubnets();
                // Likewise the traffic monitor, on the interfaces that own the configured networks.
                _traffic.EnsureRunning(TrafficMonitorEnabled && ArpScanner.IsAvailable,
                    subnets.Select(s => FindLocalEndpoint(s.Network, s.Prefix)?.Ip).Where(ip => ip is not null).Select(ip => ip!).ToList());
                var labels = subnets.Select(s => $"{s.Network}/{s.Prefix}").ToList();
                SubnetLabels = labels;
                // Built by hand rather than ToDictionary: a duplicate label would
                // throw there and take the whole pass with it. ResolveSubnets now
                // de-duplicates, but a table that survives one anyway is cheaper
                // than a scanner that stops.
                var intervals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in labels)
                    intervals[l] = overrides.TryGetValue(l, out var secs) ? secs : ScanIntervalSeconds;
                SubnetIntervals = intervals;
                WarnAboutUnmatchedOverrides(overrides, labels);

                // Paused networks: only labels that are actually configured count,
                // so a stale entry for a removed network is simply ignored.
                var disabled = new HashSet<string>(
                    ReadDisabledSubnets().Where(d => labels.Contains(d, StringComparer.OrdinalIgnoreCase)),
                    StringComparer.OrdinalIgnoreCase);
                DisabledSubnets = disabled;

                // Forget schedules for networks that are no longer configured, and
                // for paused ones - so the loop doesn't wake on their account, and
                // so re-enabling one makes it due straight away rather than at
                // whatever time was pencilled in before it was paused.
                foreach (var gone in _dueAt.Keys.Where(k => !labels.Contains(k) || disabled.Contains(k)).ToList())
                    _dueAt.Remove(gone);
                // A network that has never run yet is due now; say so rather
                // than leaving it out, so the dashboard can count down to it.
                foreach (var l in labels)
                    if (!disabled.Contains(l) && !_dueAt.ContainsKey(l)) _dueAt[l] = DateTime.UtcNow;
                // Anything asked for from outside is due now.
                while (_requests.TryDequeue(out var wanted))
                    foreach (var l in labels)
                        if (!disabled.Contains(l) && (wanted == "*" || string.Equals(wanted, l, StringComparison.OrdinalIgnoreCase)))
                            _dueAt[l] = DateTime.UtcNow;
                SubnetNextDue = new Dictionary<string, DateTime>(_dueAt, StringComparer.OrdinalIgnoreCase);

                // Carry modes forward, mark paused networks as such, and drop any
                // network that has left the configuration.
                var modes = new Dictionary<string, string>(SubnetModes);
                foreach (var stale in modes.Keys.Where(k => !labels.Contains(k)).ToList())
                    modes.Remove(stale);
                foreach (var d in disabled) modes[d] = "paused";
                SubnetModes = modes;

                var startedAt = DateTime.UtcNow;
                var due = subnets
                    .Where(s => !disabled.Contains($"{s.Network}/{s.Prefix}"))
                    .Where(s => !_dueAt.TryGetValue($"{s.Network}/{s.Prefix}", out var at) || at <= startedAt)
                    .ToList();

                if (due.Count > 0)
                {
                    var activeArpWanted = ActiveArpEnabled;
                    if (activeArpWanted && !ArpScanner.IsAvailable && !_npcapWarned)
                    {
                        _npcapWarned = true;
                        _log.LogWarning("ActiveArpScan is enabled but the Npcap driver was not found " +
                                        "(https://npcap.com). Falling back to ping sweep.");
                    }

                    var seenMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var passStart = DateTime.UtcNow;
                    var covered = new List<string>();
                    foreach (var (network, prefix) in due)
                    {
                        ct.ThrowIfCancellationRequested();
                        var label = $"{network}/{prefix}";
                        var mode = await RunScan(network, prefix, concurrency,
                            activeArpWanted, seenMacs, ct);
                        modes[label] = mode;
                        covered.Add(label);
                        _dueAt[label] = DateTime.UtcNow.AddSeconds(SubnetIntervals[label]);
                    }
                    SubnetModes = modes;
                    SubnetNextDue = new Dictionary<string, DateTime>(_dueAt, StringComparer.OrdinalIgnoreCase);

                    // Only judge the networks this pass actually visited. When every
                    // network is on the same interval a pass covers them all and this
                    // is the original whole-database sweep; when intervals differ, a
                    // pass that skipped a network must not declare its hosts down.
                    // A paused network is never covered, so while one is paused this
                    // always takes the scoped path and its hosts keep their last
                    // known state instead of being declared offline unlooked-at.
                    // Hosts on a network that has been removed from the config
                    // are judged on every pass regardless: no pass can ever see
                    // them again, and before this they only went offline on the
                    // full sweep, which never comes while anything is paused.
                    // Networks read from the gateway (Network gear) aren't scanned, so no pass can see their devices: they are judged
                    // by that read, and left out of this one, as if they were networks that are configured but not covered.
                    var gatewayNets = _store.GearVlanNetworks().Where(n => !labels.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
                    var judged = gatewayNets.Count == 0 ? labels : labels.Concat(gatewayNets).ToList();
                    var wholeSweep = covered.Count == labels.Count && gatewayNets.Count == 0;
                    var wentDown = _store.MarkOffline(seenMacs,
                        wholeSweep ? null : covered,
                        ConfiguredOfflineMisses,
                        judged);
                    await SendStatusAlerts(wentDown, up: false, CancellationToken.None);

                    // The same judgement per address, for devices answering on
                    // several: an address that stopped answering is retired, and a
                    // device whose main address went moves to one still answering.
                    _store.SweepAddresses(passStart,
                        wholeSweep ? null : covered,
                        ConfiguredOfflineMisses,
                        judged);

                    var recovered = _store.DrainRecovered();
                    await SendStatusAlerts(recovered, up: true, CancellationToken.None);

                    // Round-trip time to every device still online on the networks
                    // this pass covered: one echo each, a few dozen at a time.
                    if (LatencyProbeEnabled) await ProbeLatency(covered, ct);

                    // Vendor/hostname-derived device guesses. No packets are sent -
                    // deeper fingerprinting stays behind the Identify action.
                    _store.ApplyPassiveFingerprints();

                    // What devices said about themselves since the last pass. Written
                    // here, on the scan thread, rather than from the receive loop, so
                    // the database sees one writer.
                    var learned = 0;
                    foreach (var o in _mdns.Drain())
                        if (_store.ApplyMdns(o.Ip, o.Name, o.Services)) learned++;
                    if (learned > 0)
                        _log.LogInformation("mDNS: learned names or services for {Count} device(s)", learned);

                    // IPv6 addresses: what the traffic monitor saw, and every five
                    // minutes the neighbour table. Same thread, same one writer.
                    try { await WatchIpv6(ct); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { _log.LogWarning(ex, "IPv6 watch failed"); }

                    LastScanUtc = DateTime.UtcNow;
                }

                // Opt-in, at most once a day, and failures are silent.
                await _updates.MaybeCheckAsync(ct);

                if ((DateTime.UtcNow - _lastPruneUtc).TotalHours >= 24)
                {
                    _store.PruneEvents();
                    _lastPruneUtc = DateTime.UtcNow;
                    if (_store.TidyEnabled)
                    {
                        var tidied = _store.TidyStale(_store.TidyDays, DateTime.UtcNow);
                        if (tidied.Count > 0) _log.LogInformation("Tidied {Count} device(s) not seen for {Days} days", tidied.Count, _store.TidyDays);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogError(ex, "Scan failed");
            }

            try
            {
                _wake = new CancellationTokenSource();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _wake.Token);
                await Task.Delay(WaitUntilNextDue(), linked.Token);
            }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) break; }
        }
    }

    /// <summary>
    /// Sleep until the soonest-due network, floored so a misconfigured interval
    /// can't spin and capped so an edit to appsettings.json is picked up within
    /// a minute even when every network is on a long interval.
    /// </summary>
    private TimeSpan WaitUntilNextDue()
    {
        var next = _dueAt.Count > 0
            ? _dueAt.Values.Min()
            : DateTime.UtcNow.AddSeconds(ScanIntervalSeconds);
        var wait = next - DateTime.UtcNow;
        if (wait < TimeSpan.FromSeconds(1)) return TimeSpan.FromSeconds(1);
        if (wait > TimeSpan.FromSeconds(60)) return TimeSpan.FromSeconds(60);
        return wait;
    }

    /// <summary>
    /// Per-network interval overrides, keyed by the subnet's CIDR label. A map
    /// saved from the dashboard replaces the appsettings.json section outright
    /// rather than merging with it, so removing a row in the UI actually removes
    /// the override instead of falling back to a stale file entry.
    /// </summary>
    public Dictionary<string, int> ReadIntervalOverrides()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var db = _store.GetSetting("subnetScanIntervalSeconds");
        if (db is not null)
        {
            try
            {
                var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(db);
                if (saved is not null)
                {
                    foreach (var (k, v) in saved) map[k] = Math.Max(MinIntervalSeconds, v);
                    return map;
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                _log.LogWarning(ex, "Saved per-network intervals could not be read; " +
                    "falling back to appsettings.json.");
            }
        }

        foreach (var child in _config.GetSection("Bamf:SubnetScanIntervalSeconds").GetChildren())
        {
            if (int.TryParse(child.Value, out var secs))
                map[child.Key] = Math.Max(MinIntervalSeconds, secs);
            else
                _log.LogWarning("Ignoring SubnetScanIntervalSeconds entry for {Key}: " +
                    "'{Value}' is not a whole number of seconds.", child.Key, child.Value);
        }
        return map;
    }

    /// <summary>
    /// Networks the dashboard has paused, as saved. Filtered against the
    /// configured list by the caller; anything else here is ignored.
    /// </summary>
    public HashSet<string> ReadDisabledSubnets()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var db = _store.GetSetting("disabledSubnets");
        if (db is null) return set;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<List<string>>(db);
            if (saved is not null)
                foreach (var s in saved)
                    if (!string.IsNullOrWhiteSpace(s)) set.Add(s.Trim());
        }
        catch (System.Text.Json.JsonException ex)
        {
            _log.LogWarning(ex, "Saved paused-network list could not be read; treating every network as active.");
        }
        return set;
    }

    /// <summary>
    /// An override keyed to a network that isn't configured silently does nothing,
    /// which looks identical to the feature not working. Say so once per key.
    /// </summary>
    private void WarnAboutUnmatchedOverrides(Dictionary<string, int> overrides, List<string> labels)
    {
        foreach (var key in overrides.Keys)
        {
            if (labels.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            if (!_warnedIntervalKeys.Add(key)) continue;
            _log.LogWarning("SubnetScanIntervalSeconds has an entry for {Key}, which is not in " +
                "Bamf:Subnets - it will have no effect. Configured networks: {Configured}",
                key, labels.Count == 0 ? "(none)" : string.Join(", ", labels));
        }
    }

    private readonly HashSet<string> _warnedSize = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Said once per network, not every pass: a network wider than a sweep covers is only swept from its first address, and on Linux a sweep
    /// of a thousand addresses or more can overflow the kernel's neighbour table, which loses entries before they are read.
    /// </summary>
    private void WarnAboutSize(string label, int prefix, int addresses)
    {
        if (prefix < WidestPrefix && _warnedSize.Add(label + "|wide"))
            _log.LogWarning("{Subnet} is wider than a /{Widest}: only its first {Count:N0} addresses are swept. List it as smaller networks to cover the rest.",
                label, WidestPrefix, WidestAddresses);
        if (OperatingSystem.IsLinux() && addresses > 900 && NeighbourLimit() is { } limit && limit < addresses + 200 && _warnedSize.Add(label + "|neigh"))
            _log.LogWarning("Sweeping {Subnet} makes {Count:N0} neighbour table entries and this kernel keeps at most {Limit:N0} (net.ipv4.neigh.default.gc_thresh3), so some " +
                "devices may be missed. Raise gc_thresh1, gc_thresh2 and gc_thresh3, for example to 4096.", label, addresses, limit);
    }

    /// <summary>The most entries Linux keeps in its neighbour (ARP) table before it starts to discard them, if it says.</summary>
    internal static int? NeighbourLimit()
    {
        try { return int.TryParse(File.ReadAllText("/proc/sys/net/ipv4/neigh/default/gc_thresh3").Trim(), out var v) ? v : null; }
        catch { return null; }
    }

    private async Task<string> RunScan(IPAddress network, int prefix, int concurrency,
        bool activeArpWanted, HashSet<string> seenMacs, CancellationToken ct)
    {
        var subnetLabel = $"{network}/{prefix}";

        // Discovery works by reading the OS ARP table, which only ever holds
        // entries for subnets this machine has an interface on. For anything
        // else the probes are routed via the default gateway, the ARP table
        // stays empty, and the scan reports zero hosts no matter what is out
        // there. Probing it anyway would send a full sweep through - and at -
        // the router every cycle, forever, for a result that cannot work.
        var local = FindLocalEndpoint(network, prefix);
        if (local is null)
        {
            if (_warnedNoInterface.Add(subnetLabel))
                _log.LogWarning("Skipping {Subnet}: no local interface on this network, so its hosts " +
                    "can never appear in the ARP table. Remove it from Bamf:Subnets, or add a NIC on " +
                    "this network to scan it. (Reported once; the dashboard marks the network too.)",
                    subnetLabel);
            return "skipped";
        }
        if (_warnedNoInterface.Remove(subnetLabel))
            _log.LogInformation("{Subnet} now has a local interface; scanning it.", subnetLabel);

        _log.LogInformation("Subnet {Subnet}: scanning from local {Ip}", subnetLabel, local.Value.Ip);

        var addresses = EnumerateSubnet(network, prefix).ToList();
        WarnAboutSize(subnetLabel, prefix, addresses.Count);

        List<(IPAddress Ip, string Mac)> arpEntries;
        string mode;

        if (activeArpWanted && ArpScanner.IsAvailable && local is not null)
        {
            try
            {
                _log.LogInformation("Scanning {Subnet} via active ARP ({Count} addresses)", subnetLabel, addresses.Count);
                arpEntries = await ArpScanner.ScanAsync(addresses, local.Value.Ip, local.Value.Mac, 1500, ct);
                // Include this machine itself (it doesn't answer its own ARP).
                arpEntries.Add((local.Value.Ip, FormatMac(local.Value.Mac)));
                mode = "active ARP";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Active ARP scan failed on {Subnet}; falling back to ping sweep", subnetLabel);
                arpEntries = await PingSweepDiscovery(network, prefix, addresses, concurrency, ct);
                mode = "ping sweep";
            }
        }
        else
        {
            _log.LogInformation("Scanning {Subnet} via ping sweep ({Count} addresses)", subnetLabel, addresses.Count);
            arpEntries = await PingSweepDiscovery(network, prefix, addresses, concurrency, ct);
            mode = "ping sweep";
        }

        // Filter to subnet and dedupe. One MAC can answer on several addresses
        // (a router, a server with a second IP), so every address is kept; in
        // address order, so a new device's lowest address becomes its main one.
        arpEntries = arpEntries
            .Where(e => InSubnet(e.Ip, network, prefix))
            .DistinctBy(e => (e.Mac.ToUpperInvariant(), e.Ip))
            .OrderBy(e => e.Ip.GetAddressBytes(), Comparer<byte[]>.Create((x, y) =>
            {
                for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
                    if (x[i] != y[i]) return x[i].CompareTo(y[i]);
                return x.Length.CompareTo(y.Length);
            }))
            .ToList();

        _log.LogInformation("{Mode} on {Subnet} found {Count} hosts", mode, subnetLabel,
            arpEntries.Select(e => e.Mac).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // Two devices on one address, or the gateway's MAC changing.
        try { await CheckArp(subnetLabel, arpEntries, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.LogWarning(ex, "ARP watch failed on {Subnet}", subnetLabel); }

        // Names first, a few at a time: one that has no record takes up to two seconds to give up, which one after another made a big network's
        // pass last minutes. The rest, which is quick, still goes in address order, so a new device is reported in the same order as before.
        var names = await ResolveNames(arpEntries.Select(e => e.Ip), NameLookups, (ip, _) => ResolveHostname(ip), ct);

        // Upsert.
        // All of them are saved in one transaction (see HostStore.UpsertSeenMany), and only then told about: no alert, which is a network call, is
        // ever sent while the database is mid-write.
        var autoIgnoreRandom = AutoIgnoreRandomEnabled;
        var batch = new List<HostStore.SeenDevice>(arpEntries.Count);
        foreach (var (ip, mac) in arpEntries)
        {
            ct.ThrowIfCancellationRequested();
            seenMacs.Add(mac);

            var hostname = names.TryGetValue(ip, out var found) ? found : "";
            var vendor = _oui.Lookup(mac);
            var isRandomized = vendor == "(randomized MAC)";
            batch.Add(new HostStore.SeenDevice(mac, ip.ToString(), hostname, vendor, subnetLabel, autoIgnoreRandom && isRandomized));
        }
        var saved = _store.UpsertSeenMany(batch);
        for (var i = 0; i < batch.Count; i++)
        {
            var d = batch[i];
            var (isNew, ignored) = saved[i];
            if (isNew && !ignored)
            {
                _log.LogWarning("NEW HOST on {Subnet}: {Mac} at {Ip} ({Hostname}) [{Vendor}]",
                    subnetLabel, d.Mac, d.Ip, d.Hostname, d.Vendor);
                await Notify(d.Mac, d.Ip, d.Hostname, d.Vendor, subnetLabel, ct);
            }
            else if (isNew)
            {
                _log.LogInformation("New randomized-MAC host auto-ignored on {Subnet}: {Mac} at {Ip}",
                    subnetLabel, d.Mac, d.Ip);
            }
        }

        // This scan's quieter changes: an address taken over from a device that was still online.
        try { await RaiseDrift(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.LogWarning(ex, "Takeover alert failed on {Subnet}", subnetLabel); }
        try { await RaiseOffHours(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.LogWarning(ex, "Off-hours alert failed on {Subnet}", subnetLabel); }

        return mode;
    }

    /// <summary>
    /// Fallback discovery: parallel ping sweep to populate the ARP cache,
    /// then read the OS ARP table.
    /// </summary>
    private async Task<List<(IPAddress Ip, string Mac)>> PingSweepDiscovery(
        IPAddress network, int prefix, List<IPAddress> addresses,
        int concurrency, CancellationToken ct)
    {
        // Bind the sweep to the NIC that actually owns this subnet. Without this,
        // on a multi-homed host the OS routing table may send pings for a
        // secondary subnet out the wrong interface, so their ARP entries never
        // populate and every host on that subnet looks offline.
        var localEndpoint = FindLocalEndpoint(network, prefix);

        // Callers are expected to have skipped subnets with no local interface.
        // Guard anyway: probing one from here would route every packet at the
        // gateway to populate an ARP table that cannot hold the answers.
        if (localEndpoint is null)
        {
            _log.LogWarning("Refusing to sweep {Network}/{Prefix}: no local interface on this network.",
                network, prefix);
            return new List<(IPAddress, string)>();
        }

        using var semaphore = new SemaphoreSlim(concurrency);
        var sweep = addresses.Select(async ip =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                // Bound UDP send forces ARP resolution out the correct NIC.
                await ProbeBound(localEndpoint.Value.Ip, ip, ct);
            }
            finally { semaphore.Release(); }
        });
        await Task.WhenAll(sweep);

        // Give the kernel a moment to move freshly-triggered ARP entries from
        // "incomplete" to "complete" before we read the table.
        await Task.Delay(400, ct);

        return await ReadArpTable(network, prefix);
    }

    /// <summary>
    /// Sends a bound UDP datagram from the given local subnet IP, forcing the
    /// kernel to ARP-resolve the target on the correct interface even on a
    /// multi-homed host. We don't care about a reply — the send is what triggers
    /// the ARP request whose result lands in the table.
    /// </summary>
    private static async Task ProbeBound(IPAddress localIp, IPAddress target, CancellationToken ct)
    {
        try
        {
            using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            udp.Bind(new IPEndPoint(localIp, 0));
            await udp.SendToAsync(new byte[] { 0 }, SocketFlags.None, new IPEndPoint(target, 9), ct);
        }
        catch { /* send failures are fine; some targets just won't resolve */ }
    }

    /// <summary>The server's own IP + MAC on the given subnet, if any.</summary>
    private static (IPAddress Ip, PhysicalAddress Mac)? FindLocalEndpoint(IPAddress network, int prefix)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (!InSubnet(addr.Address, network, prefix)) continue;
                var mac = nic.GetPhysicalAddress();
                if (mac.GetAddressBytes().Length == 6)
                    return (addr.Address, mac);
            }
        }
        return null;
    }

    private static string FormatMac(PhysicalAddress mac) =>
        string.Join(":", mac.GetAddressBytes().Select(b => b.ToString("X2")));

    // ---------------- helpers ----------------

    /// <summary>How many names are looked up at once after a sweep. Enough to take a /21 in seconds, few enough not to flood a small router's DNS.</summary>
    internal const int NameLookups = 16;

    /// <summary>
    /// Looks up the name of each address, at most <paramref name="concurrency"/> at a time. A lookup that fails gives no name rather than
    /// failing the rest; cancelling stops them all. Each address is looked up once, however often it appears.
    /// </summary>
    internal static async Task<Dictionary<IPAddress, string>> ResolveNames(IEnumerable<IPAddress> ips, int concurrency,
        Func<IPAddress, CancellationToken, Task<string>> resolve, CancellationToken ct)
    {
        var names = new Dictionary<IPAddress, string>();
        var distinct = ips.Distinct().ToList();
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));
        var found = await Task.WhenAll(distinct.Select(async ip =>
        {
            await gate.WaitAsync(ct);
            try { return (ip, name: await resolve(ip, ct)); }
            catch (OperationCanceledException) { throw; }
            catch { return (ip, name: ""); }
            finally { gate.Release(); }
        }));
        foreach (var (ip, name) in found) names[ip] = name ?? "";
        return names;
    }

    private static async Task<string> ResolveHostname(IPAddress ip)
    {
        // 1. Reverse DNS first. Filtered the same way NetBIOS answers are: a
        //    printer with no real name hands its MAC-derived one to DHCP, the
        //    gateway registers it, and it comes back from here looking official.
        //    Fall through to NetBIOS rather than returning "", in case that
        //    path has something better; if not, the caller keeps what it had.
        try
        {
            var task = Dns.GetHostEntryAsync(ip);
            var done = await Task.WhenAny(task, Task.Delay(1500));
            if (done == task && task.IsCompletedSuccessfully)
            {
                var dnsName = task.Result.HostName;
                if (!string.IsNullOrEmpty(dnsName) && !NetBiosResolver.LooksMacDerived(dnsName))
                    return dnsName;
            }
        }
        catch { }

        // 2. NetBIOS fallback (UDP 137) for the many devices without a PTR record.
        try
        {
            var name = await NetBiosResolver.QueryAsync(ip, 700, CancellationToken.None);
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch { }

        return "";
    }
}
