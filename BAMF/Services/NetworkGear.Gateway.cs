using System.Net;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// The two features that ask the gateway rather than the gear: devices on networks BAMF can't scan itself (VLANs, a guest
/// network), and the gateway's own events (an internet connection going down or failing over, and what its intrusion
/// detection blocked). Each is off until switched on, and the events are off kind by kind until ticked.
///
/// A network "read from the gateway" has no scan: its devices are the ones the gateway lists, found in a UniFi controller's
/// client list, an OPNsense firewall's ARP table, or the ARP table of any router that answers SNMP. A device is online while the
/// gateway still lists it, and offline after it has been missing for as many reads as a scanned network allows missed scans.
/// </summary>
public sealed partial class NetworkGear
{
    /// <summary>Swapped out by tests, to stand in for the firewall.</summary>
    internal OpnSenseGear Opn { get; } = new();

    private readonly Dictionary<long, List<(string Mac, string Ip)>> _lastArp = new();
    private readonly Dictionary<string, string> _lastNames = new();
    private readonly Dictionary<string, string> _lastTotals = new();      // the same for the bandwidth totals
    private readonly HashSet<string> _historyKept = new();                // the sources whose totals have been written to the daily history since it was switched on or BAMF started

    /// <summary>The clock the daily history reads its day from. The server's own calendar day, like the quiet hours and the reports. Swapped out by tests.</summary>
    internal Func<DateTime> LocalNow { get; set; } = () => DateTime.Now;

    /// <summary>Today's date as the daily history writes it, yyyy-MM-dd.</summary>
    public string Today() => LocalNow().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Takes back the bandwidth totals a firewall supplied, so the Activity card and the report stop showing them.</summary>
    public void TakeBackTotals(string id)
    {
        _lastTotals.Remove(id);
        _historyKept.Remove(id);
        Forget(id + ":totals");
        _store.SetSetting(TotalsSnapshot.Key(id), "");
    }      // what each firewall's names last said, so an unchanged list isn't written again

    /// <summary>Takes back the names a firewall supplied and forgets what they were, so switching them on again writes them afresh.</summary>
    public int TakeBackNames(string id)
    {
        _lastNames.Remove(id);
        Forget(id + ":names");
        return _store.ForgetSourceNames(id);
    }
    private List<GearHost> _gatewayHosts = new();
    private readonly List<GearEvent> _pendingThreats = new();
    private static readonly TimeSpan ThreatEvery = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The OPNsense firewall to read: the one saved under Firewalls, else the one Router import already has the API key for, so an
    /// install that has given BAMF its OPNsense login in appsettings.json doesn't have to give it again. A login saved under Firewalls
    /// wins, and while its switch is off nothing is read. Null when there is none.
    /// </summary>
    public OpnSenseGear.Settings? OpnSenseSettings()
    {
        if (OpnSenseSavedLogin() is { } saved) return _store.GetSetting("firewallOpnOn") == "true" ? saved : null;
        var cfg = _config.GetSection("Bamf:RouterImport");
        if (!(cfg["Kind"] ?? "").Trim().Equals("opnsense", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(cfg["Url"])) return null;
        return new OpnSenseGear.Settings((cfg["Url"] ?? "").Trim().TrimEnd('/'), cfg["ApiKey"] ?? "", cfg["ApiSecret"] ?? "", cfg.GetValue("VerifyCertificate", false));
    }

    /// <summary>The login saved under Firewalls, whether or not its switch is on; null when none is saved. For trying it and for showing it.</summary>
    public OpnSenseGear.Settings? OpnSenseSavedLogin()
    {
        var url = (_store.GetSetting("firewallOpnUrl") ?? "").Trim();
        return url == "" ? null : new OpnSenseGear.Settings(url, _store.GetSetting("firewallOpnKey") ?? "", _store.GetSetting("firewallOpnSecret") ?? "", _store.GetSetting("firewallOpnVerify") == "true");
    }

    /// <summary>Networks the gateway lists devices on that BAMF doesn't scan and you haven't added: a /24 around each, with how many devices.</summary>
    public List<(string Network, int Devices)> Suggestions()
    {
        var scanned = _scanner.CurrentNetworks();
        var chosen = _store.GearVlanNetworkList();
        var found = new Dictionary<string, int>();
        foreach (var h in _gatewayHosts.GroupBy(h => h.Mac.ToUpperInvariant()).Select(g => g.First()))
        {
            if (!IPAddress.TryParse(h.Ip, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
            if (scanned.Concat(chosen).Any(n => ScannerService.NetworkContains(n, h.Ip))) continue;
            var b = ip.GetAddressBytes();
            var net = $"{b[0]}.{b[1]}.{b[2]}.0/24";
            if (ScannerService.CheckNetwork(net, out var label) is not null) continue;     // not private
            found[label] = found.GetValueOrDefault(label) + 1;
        }
        return found.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal).Take(8).Select(f => (f.Key, f.Value)).ToList();
    }

    /// <summary>A device a gateway lists that BAMF has no record of. <see cref="Scanned"/> is true when it is on a network BAMF scans itself.</summary>
    public sealed record UnseenDevice(string Mac, string Ip, string Name, string Vendor, string Network, bool Scanned);

    /// <summary>How many devices the gateways listed in the last read; zero before the first one.</summary>
    public int GatewayListed => _gatewayHosts.Select(h => h.Mac.ToUpperInvariant()).Distinct().Count();

    /// <summary>The most devices of this kind the card lists; the rest are counted.</summary>
    public const int MostUnseen = 50;

    /// <summary>
    /// Devices the gateway lists as online whose MAC BAMF has no record of at all (a device you forgot or ignored is a record, so it isn't
    /// here). Either they are on a network BAMF scans and its scans didn't find them, which happens to a device that is asleep when BAMF
    /// looks or that ignores ARP, or they are on a network BAMF neither scans nor reads, which the suggestions above offer to read.
    /// A network you have added to read from the gateway isn't listed: its devices are taken in on the same pass.
    /// </summary>
    public (int Total, List<UnseenDevice> Devices) UnseenByBamf()
    {
        var scanned = _scanner.CurrentNetworks();
        var chosen = _store.GearVlanNetworkList();
        var known = _store.GetAll().Select(h => h.Mac.ToUpperInvariant()).ToHashSet();
        var found = new List<UnseenDevice>();
        foreach (var g in _gatewayHosts.GroupBy(h => h.Mac.ToUpperInvariant()))
        {
            if (known.Contains(g.Key)) continue;
            var h = g.OrderByDescending(x => x.Name != "").First();
            if (!IPAddress.TryParse(h.Ip, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
            if (chosen.Any(n => ScannerService.NetworkContains(n, h.Ip))) continue;
            var own = scanned.FirstOrDefault(n => ScannerService.NetworkContains(n, h.Ip));
            string net;
            if (own is not null) net = own;
            else
            {
                var b = ip.GetAddressBytes();
                if (ScannerService.CheckNetwork($"{b[0]}.{b[1]}.{b[2]}.0/24", out var label) is not null) continue;     // not a private address
                net = label;
            }
            var name = g.Select(x => x.Name).FirstOrDefault(n => n != "") ?? "";
            var vendor = g.Select(x => x.Vendor).FirstOrDefault(v => v != "") ?? _oui.Lookup(g.Key);
            found.Add(new UnseenDevice(g.Key, h.Ip, name, vendor, net, own is not null));
        }
        var ordered = found.OrderBy(d => d.Network, StringComparer.Ordinal)
            .ThenBy(d => IPAddress.Parse(d.Ip).GetAddressBytes(), Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))).ToList();
        return (ordered.Count, ordered.Take(MostUnseen).ToList());
    }

    /// <summary>How many devices each network read from the gateway has, and how many are online.</summary>
    public List<(string Network, int Devices, int Online)> VlanSummary()
    {
        var hosts = _store.GetAll().Where(h => !h.Forgotten).ToList();
        return _store.GearVlanNetworkList().Select(n => (n, hosts.Count(h => h.Subnet == n), hosts.Count(h => h.Subnet == n && h.Online))).ToList();
    }

    private async Task GatewayPass(GearSnapshot? snap, List<HostStore.SnmpConfig> snmpConfigs, bool vlans, bool threatsOn, bool wanOn, CancellationToken ct)
    {
        var listed = new List<GearHost>();
        var gateways = new List<GearDevice>();
        var threats = new List<GearEvent>();
        var hostSources = new HashSet<string>();      // sources whose list of devices was read this time
        var wanSources = new HashSet<string>();
        var threatSources = new HashSet<string>();

        // ----- a UniFi controller: the clients and gear it lists, its gateway's connections, and its intrusion events
        if (snap is not null)
        {
            if (vlans)
            {
                listed.AddRange(snap.Clients.Where(c => c.Ip != "").Select(c => new GearHost("unifi", c.Mac, c.Ip, c.Name, c.Vendor)));
                listed.AddRange(snap.Devices.Where(d => d.Ip != "").Select(d => new GearHost("unifi", d.Mac, d.Ip, d.Name, "")));
                hostSources.Add("unifi");
            }
            if (wanOn) { gateways.AddRange(snap.Devices.Where(d => d.Kind == "router")); wanSources.Add("unifi"); }
            if (threatsOn && UniFiSettings() is { } uni)
            {
                try
                {
                    var t = await Unifi.ReadThreats(uni.Settings, ct);
                    threats.AddRange(t); threatSources.Add("unifi");
                    Set("unifi:threats", "UniFi intrusion events", "ok", t.Count == 0 ? "None logged. (A controller with Threat Management off, or one that keeps them elsewhere, lists none.)" : $"{Plural(t.Count, "event")} logged");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Set("unifi:threats", "UniFi intrusion events", "error", Why(ex)); }
            }
            else Forget("unifi:threats");
        }

        // ----- an OPNsense firewall: its ARP table, its gateways and its intrusion detection alerts
        if (OpnSenseSettings() is { } opn)
        {
            var name = "OPNsense firewall at " + (Uri.TryCreate(opn.Url, UriKind.Absolute, out var ou) ? ou.Host : opn.Url);
            var said = new List<string>(); string? error = null;
            if (vlans)
            {
                try { var h = await Opn.ReadHosts(opn, ct); listed.AddRange(h); hostSources.Add("opnsense"); said.Add(Plural(h.Count, "ARP entry", "ARP entries")); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { error = Why(ex); }
            }
            if (wanOn)
            {
                try { var g = await Opn.ReadGateway(opn, ct); gateways.Add(g); wanSources.Add("opnsense"); said.Add(Plural(g.Wans?.Count ?? 0, "gateway")); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { error ??= Why(ex); }
            }
            if (threatsOn)
            {
                try { var t = await Opn.ReadThreats(opn, ct); threats.AddRange(t); threatSources.Add("opnsense"); said.Add(Plural(t.Count, "alert")); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { error ??= Why(ex); }
            }
            Set("opnsense", name, error is null ? "ok" : "error", error ?? string.Join(", ", said));
        }
        else Forget("opnsense");

        // ----- the firewalls set up under Firewalls (Firewalla, and whatever comes after it): the devices each lists as online
        foreach (var src in _sources)
        {
            if (!src.Enabled) { Forget(src.Id); Forget(src.Id + ":alarms"); Forget(src.Id + ":names"); Forget(src.Id + ":totals"); Forget(src.Id + ":countries"); _countryRead.Remove(src.Id); continue; }
            // Its devices are only used for networks read from the gateway.
            if (vlans)
            {
                try
                {
                    var h = await src.ReadHosts(ct);
                    listed.AddRange(h); hostSources.Add(src.Id);
                    Set(src.Id, src.Name, "ok", Plural(h.Count, "online device"));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Set(src.Id, src.Name, "error", Why(ex)); }
            }
            // Its alarms go the way a gateway's intrusion events do: a security alert, in a batch, at most one every ten minutes.
            if (threatsOn)
            {
                try
                {
                    var a = await src.ReadAlarms(ct);
                    if (a is null) Forget(src.Id + ":alarms");      // not asked for: the card has its switch for them off
                    else
                    {
                        threats.AddRange(a); threatSources.Add(src.Id);
                        Set(src.Id + ":alarms", src.Name + " alarms", "ok", a.Count == 0 ? "None in the last day." : $"{Plural(a.Count, "alarm")} in the last day");
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Set(src.Id + ":alarms", src.Name + " alarms", "error", Why(ex)); }
            }
            else Forget(src.Id + ":alarms");

            // Its names for devices go in where a router's do: the name of a device with none of its own, and never in place of one you set.
            if (src.WantsNames)
            {
                try
                {
                    var n = await src.ReadNames(ct);
                    if (n is not null)
                    {
                        var key = string.Join("|", n.OrderBy(x => x.Mac, StringComparer.Ordinal).Select(x => x.Mac + "=" + x.Name));
                        if (!_lastNames.TryGetValue(src.Id, out var before) || before != key)
                        {
                            _store.SaveSourceNames(n.Select(x => (x.Mac, x.Name, x.Ip)), src.Id);      // only when they changed: the list is re-read from memory every minute
                            _lastNames[src.Id] = key;
                        }
                        Set(src.Id + ":names", src.Name + " names", "ok", Plural(n.Count, "device name"));
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Set(src.Id + ":names", src.Name + " names", "error", Why(ex)); }
            }
            else { Forget(src.Id + ":names"); _lastNames.Remove(src.Id); }

            // How much each device moved over the last 24 hours, kept for the Activity card and the report.
            if (src.WantsTotals)
            {
                try
                {
                    var t = await src.ReadTotals(ct);
                    if (t is not null)
                    {
                        var key = string.Join("|", t.OrderBy(x => x.Mac, StringComparer.Ordinal).Select(x => $"{x.Mac}={x.DownBytes}/{x.UpBytes}"));
                        var changed = !_lastTotals.TryGetValue(src.Id, out var before) || before != key;
                        if (changed)
                        {
                            _store.SetSetting(TotalsSnapshot.Key(src.Id), JsonSerializer.Serialize(new TotalsSnapshot(src.Id, DateTime.UtcNow.ToString("o"), t)));
                            _lastTotals[src.Id] = key;
                        }
                        // The day's row is the last reading of the day. A reading that says what the last one did adds nothing, and writing it
                        // after midnight would copy yesterday into today; so it is written when it changed, or the first time since it was switched on.
                        if (src.KeepsTotalsHistory)
                        {
                            if (changed || _historyKept.Add(src.Id)) { _store.SaveTotalsDay(src.Id, Today(), t); _historyKept.Add(src.Id); }
                        }
                        else _historyKept.Remove(src.Id);
                        Set(src.Id + ":totals", src.Name + " bandwidth", "ok", Plural(t.Count, "device") + " moved data in the last 24 hours");
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { Set(src.Id + ":totals", src.Name + " bandwidth", "error", Why(ex)); }
            }
            else { Forget(src.Id + ":totals"); _lastTotals.Remove(src.Id); _historyKept.Remove(src.Id); }

            // Traffic to the countries being watched: kept per device and day, and a first contact is an alert.
            if (src.WantsCountries) await ReadCountries(src, ct);
            else { Forget(src.Id + ":countries"); _countryRead.Remove(src.Id); }
        }

        // ----- any router over SNMP: its ARP table, as of its last read
        var arpOk = false;
        if (vlans)
        {
            var live = snmpConfigs.Select(c => c.SwitchId).ToHashSet();
            var routers = _store.GetSwitches().Where(s => live.Contains(s.Id) && s.Kind == "router").ToList();
            lock (_lastArp)
                foreach (var r in routers)
                    if (_lastArp.TryGetValue(r.Id, out var arp)) { listed.AddRange(arp.Select(e => new GearHost("snmp", e.Mac, e.Ip, "", ""))); arpOk = true; }
        }

        _gatewayHosts = listed;
        if (vlans) await ApplyVlanHosts(listed, hostSources.Count > 0 || arpOk, ct);
        if (wanOn) await ApplyWan(gateways, wanSources, ct);
        if (threatsOn) await ApplyThreats(threats, threatSources, ct);
    }

    private static string Why(Exception ex) => ex is InvalidOperationException or TimeoutException ? ex.Message : ex.GetBaseException().Message;

    // ------------------------------------------------------------ devices on the networks the gateway lists

    private async Task ApplyVlanHosts(List<GearHost> listed, bool anySource, CancellationToken ct)
    {
        var scanned = _scanner.CurrentNetworks();
        var nets = _store.GearVlanNetworks().Where(n => !scanned.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (nets.Count == 0 || !anySource) return;      // a read that got nothing isn't a reason to say every device left

        var passStart = DateTime.UtcNow;
        var before = _store.GetAll();
        // A network read for the first time is learned quietly, as a scanned one's first devices are on a new install: the alert is for what turns up after.
        var quiet = nets.Where(n => !before.Any(h => h.Subnet == n)).ToHashSet();
        var autoIgnore = _scanner.AutoIgnoreRandomEnabled;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var added = 0;

        // One entry per device; where several sources know it, the one with a name. All saved in one transaction, then the new ones told about.
        var found = new List<HostStore.SeenDevice>();
        foreach (var g in listed.GroupBy(h => h.Mac.ToUpperInvariant()))
        {
            var h = g.OrderByDescending(x => x.Name != "").First();
            var net = nets.FirstOrDefault(n => ScannerService.NetworkContains(n, h.Ip));
            if (net is null) continue;
            var mac = g.Key;
            var vendor = h.Vendor != "" ? h.Vendor : _oui.Lookup(mac);
            var name = g.Select(x => x.Name).FirstOrDefault(n => n != "") ?? "";
            found.Add(new HostStore.SeenDevice(mac, h.Ip, name, vendor, net, autoIgnore && vendor == "(randomized MAC)"));
        }
        var saved = _store.UpsertSeenMany(found);
        for (var i = 0; i < found.Count; i++)
        {
            var d = found[i];
            var (isNew, ignored) = saved[i];
            seen.Add(d.Mac);
            if (!isNew) continue;
            added++;
            if (!ignored && !quiet.Contains(d.Subnet)) await _scanner.NotifyNewHost(d.Mac, d.Ip, d.Hostname, d.Vendor, d.Subnet, ct);
        }

        // Gone from the list for as many reads as a scanned network may miss scans: offline, and the same alerts as for any device.
        var misses = _scanner.ConfiguredOfflineMisses;
        var wentDown = _store.MarkOffline(seen, nets, misses, null);
        await _scanner.SendStatusAlerts(wentDown, up: false, ct);
        _store.SweepAddresses(passStart, nets, misses, null);
        await _scanner.SendStatusAlerts(_store.DrainRecovered(), up: true, ct);
        if (added > 0) _log.LogInformation("Networks read from the gateway: {Added} new device(s)", added);
    }

    // ------------------------------------------------------------ the gateway's own events

    private T Remembered<T>(string key) where T : new()
    {
        try { return JsonSerializer.Deserialize<T>(_store.GetSetting(key) ?? "") ?? new T(); }
        catch (JsonException) { return new T(); }
    }

    private async Task RaiseGatewayEvent(GearEvent e, CancellationToken ct) => await RaiseGatewayEvent(e.Kind, e.Title, e.Detail, e.At, ct);

    /// <summary>
    /// The one device a batch of events was all about, found by its MAC among the devices BAMF knows, so the alert is routed by that device's
    /// tags like any other alert about one device; null when they were about several, or one BAMF hasn't seen, or the source doesn't say.
    /// </summary>
    internal long? DeviceOf(IReadOnlyList<GearEvent> events)
    {
        var macs = events.Select(e => e.Mac).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (macs.Count != 1 || macs[0] == "") return null;
        return _store.GetAll().FirstOrDefault(h => !h.Forgotten && string.Equals(h.Mac, macs[0], StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private async Task RaiseGatewayEvent(string kind, string title, string detail, string at, CancellationToken ct, long? hostId = null)
    {
        var alertKind = kind == "threat" ? "security" : "internet";
        _log.LogWarning("Gateway event: {Title}. {Detail}", title, detail);
        _store.AddAlert(alertKind, title, detail, hostId ?? 0);
        _store.LogGearEvent(kind, title, at);
        await _scanner.SendGenericAlert(title, detail, alertKind, ct, hostId: hostId);
    }

    private async Task ApplyWan(List<GearDevice> gateways, HashSet<string> sourcesRead, CancellationToken ct)
    {
        if (sourcesRead.Count == 0) return;
        var before = Remembered<GatewayEvents.WanMemory>("gearWanState");
        var (next, events) = GatewayEvents.Step(before, gateways, DateTime.UtcNow);
        // A gateway whose source couldn't be read keeps what was known about it, so a failover during the outage is still noticed afterwards.
        foreach (var (key, state) in before)
            if (!sourcesRead.Contains(key[..key.IndexOf('|')]) && !next.ContainsKey(key)) next[key] = state;
        _store.SetSetting("gearWanState", JsonSerializer.Serialize(next));
        foreach (var e in events) await RaiseGatewayEvent(e, ct);
    }

    private async Task ApplyThreats(List<GearEvent> threats, HashSet<string> sourcesRead, CancellationToken ct)
    {
        foreach (var source in sourcesRead)
        {
            var mine = threats.Where(t => t.Source == source).ToList();
            var key = "gearThreatMark:" + source;
            var mark = _store.GetSetting(key);
            if (string.IsNullOrEmpty(mark))
            {
                // The first read only sets where it starts from: what the gateway logged before is history, not news.
                _store.SetSetting(key, mine.Count > 0 ? mine.Max(t => t.At)! : DateTime.UtcNow.ToString("o"));
                if (source == "firewalla") LogEarlierAlarms(source, mine);
                continue;
            }
            var fresh = mine.Where(t => string.CompareOrdinal(t.At, mark) > 0).ToList();
            if (fresh.Count == 0) continue;
            _store.SetSetting(key, fresh.Max(t => t.At)!);
            if (source == "firewalla") fresh = ApplyAlarmPolicy(source, fresh);        // a firewall's alarms: the history, and the repeats of the day set aside
            if (fresh.Count == 0) continue;
            _pendingThreats.AddRange(fresh);
        }
        if (_pendingThreats.Count == 0) return;
        // A scan from the internet can log hundreds in a minute: one alert at most every ten minutes, saying how many.
        if (DateTime.TryParse(_store.GetSetting("gearThreatAt"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var last) && DateTime.UtcNow - last.ToUniversalTime() < ThreatEvery) return;
        var batch = _pendingThreats.ToList();
        _pendingThreats.Clear();
        _store.SetSetting("gearThreatAt", DateTime.UtcNow.ToString("o"));
        // Intrusion events and a firewall's alarms are told apart: "blocked" means something for one and nothing for the other.
        foreach (var kind in batch.GroupBy(e => e.BlockKnown).OrderByDescending(g => g.Key))
        {
            var list = kind.ToList();
            var (title, detail) = GatewayEvents.Summarize(list);
            if (!kind.Key && TakeHeld(list.Select(e => e.Source)) is > 0 and var held)
                detail += $" Plus {held} {(held == 1 ? "repeat" : "repeats")} of alarms already told, held back since the last alert.";
            await RaiseGatewayEvent("threat", title, detail, DateTime.UtcNow.ToString("o"), ct, DeviceOf(list));
        }
    }

    /// <summary>Forgets where a kind of event had got to, so switching it on again starts from now rather than from a backlog.</summary>
    public void ForgetEventState(string kind)
    {
        if (kind == "threats")
        {
            _store.SetSetting("gearThreatMark:unifi", ""); _store.SetSetting("gearThreatMark:opnsense", "");
            foreach (var src in _sources) _store.SetSetting("gearThreatMark:" + src.Id, "");
            _pendingThreats.Clear();
        }
        else if (kind == "wan") _store.SetSetting("gearWanState", "");
        else if (kind == "all") { ForgetEventState("threats"); ForgetEventState("wan"); _store.SetSetting("gearEventLog", "[]"); }
    }
}
