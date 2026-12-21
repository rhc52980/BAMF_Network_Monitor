namespace LanWatch.Services;

// What a source of network gear (a UniFi controller, a managed switch over SNMP, and whatever comes
// after them) reports, in terms that don't belong to any one make. A source fills in what it can and
// leaves the rest empty: BAMF only uses what's there, so a source that can't say a device's Wi-Fi
// signal simply gives no Wi-Fi readings, and nothing breaks.

/// <summary>One port on a piece of gear: its number as the Map counts it, whether it has a link, and how fast.</summary>
public sealed record GearPort(int Port, string Name, bool Up, int SpeedMbps, double PoeWatts);

/// <summary>A wireless network an access point broadcasts, with the radio bands it is on.</summary>
public sealed record GearSsid(string Name, string Bands);

/// <summary>
/// A switch, router or access point, as its source describes it. Kind is "switch", "router" or "ap".
/// Mac is the key BAMF knows the device by; UplinkMac and UplinkPort say what it's plugged into
/// (the parent's MAC, and the port on the parent when that's a switch).
/// </summary>
public sealed record GearDevice(
    string Source, string Mac, string Name, string Kind, string Model, string Version, string UpgradeTo,
    long UptimeSeconds, bool Online, string Ip, int PortCount, string UplinkMac, int UplinkPort,
    double? Cpu, double? Mem, double? TempC, double? PoeWatts, double? PoeBudget,
    List<GearPort> Ports, List<GearSsid> Ssids, List<GearWan>? Wans = null);

/// <summary>One internet connection on a gateway: whether it has a link, and whether it's the one traffic is using right now.</summary>
public sealed record GearWan(string Name, bool Up, string Ip, bool Active);

/// <summary>
/// A device on the network and how it connects. A wired one names the switch (by MAC) and port; a
/// wireless one names the access point (by MAC), the SSID and how well it hears the device.
/// </summary>
public sealed record GearClient(
    string Source, string Mac, string Ip, bool Wired, string ViaMac, int Port,
    string Ssid, string Band, int Channel, int? Signal, int? Noise, int? TxMbps, int? RxMbps, int? Satisfaction, int Roams,
    string Name = "", string Vendor = "");

/// <summary>Everything one source reported in one read.</summary>
/// <param name="Gateways">The addresses the gateway holds on its networks (192.168.10.1 for 192.168.10.0/24), when the source can say.
/// A gateway's LAN interface often has a different MAC from the one its controller lists, so this is how the gateway is found among the hosts.</param>
public sealed record GearSnapshot(string Source, string At, List<GearDevice> Devices, List<GearClient> Clients, List<string>? Gateways = null);

/// <summary>How strong a Wi-Fi signal is, in words. The cut-offs are the usual rule of thumb for 2.4, 5 and 6 GHz.</summary>
public static class WifiQuality
{
    public static string Label(int? dbm) => dbm switch
    {
        null => "",
        >= -55 => "excellent",
        >= -67 => "good",
        >= -75 => "fair",
        _ => "weak",
    };

    /// <summary>Whether a signal is poor enough that the device is probably struggling.</summary>
    public static bool Weak(int? dbm) => dbm is < -75;
}

/// <summary>The name a firewall or gateway has for a device, by MAC: what the person called it in that firewall's own app.</summary>
public sealed record GearName(string Source, string Mac, string Name, string Ip);

/// <summary>How much a device downloaded and uploaded over the last 24 hours, as a firewall counted it. Bytes; "down" is to the device.</summary>
public sealed record GearTotal(string Source, string Mac, string Name, string Ip, long DownBytes, long UpBytes);

/// <summary>How much one device sent to and received from one country on one day (the server's calendar day), as a firewall counted it. Region is the two-letter country code.</summary>
public sealed record GearCountry(string Source, string Day, string Mac, string Region, string Name, string Ip, long DownBytes, long UpBytes);

/// <summary>
/// One read of the watched countries. Days are the rows to keep (today's, and yesterday's again just after midnight so its last stretch isn't lost).
/// Earlier are the device and country pairs seen over the past week, which is only for learning what already happened: a country being watched
/// for the first time is learned quietly. Regions are the countries that were asked for; Learned are the ones whose past week was read, so
/// from the next read on a new pair in them is news.
/// </summary>
/// <summary>One place a device talked to in a watched country: what it sent and received there, over how many connections, and how many of those the firewall blocked.</summary>
public sealed record GearDestination(string Host, string Ip, int Port, string Protocol, long DownBytes, long UpBytes, int Connections, int Blocked);

/// <summary>
/// A look at where one device's traffic to one country went. Scanned is how many flows Firewalla sent; Matched how many were this device's to this
/// country; Truncated that there were more than BAMF reads. Oldest is when the oldest flow read started (UTC), null when none had a time: with
/// Truncated it says how far back the read reached, without it how far back Firewalla's flows go.
/// </summary>
public sealed record DestinationRead(List<GearDestination> Rows, int Scanned, int Matched, bool Truncated, DateTime From, DateTime To, DateTime? Oldest = null);

public sealed record CountryRead(List<GearCountry> Days, List<(string Mac, string Region)> Earlier, List<string> Regions, List<string> Learned);

/// <summary>What one firewall last said about every device's last 24 hours, kept so the Activity card and the report can show it. At is ISO 8601.</summary>
public sealed record TotalsSnapshot(string Source, string At, List<GearTotal> Devices)
{
    public static string Key(string source) => "gearTotals:" + source;

    public static TotalsSnapshot? Load(HostStore store, string source)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<TotalsSnapshot>(store.GetSetting(Key(source)) ?? ""); }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>A device a gateway or router knows about, on any network it routes: the address and MAC it holds for it, and the name it has.</summary>
public sealed record GearHost(string Source, string Mac, string Ip, string Name, string Vendor);

/// <summary>
/// Something the gateway says happened. Kind is "threat" (its intrusion detection saw something; Blocked says whether it
/// stopped it) or "wan" (an internet connection went down, came back, or traffic moved to another one). At is ISO 8601.
/// BlockKnown is false when the source doesn't say whether it stopped what it saw (a Firewalla alarm doesn't), so BAMF
/// doesn't claim either way. Mac is the device it was about, when the source says, and Who how to name that device (BAMF's own
/// name for it, with its address), so an alert can name it and a batch can be told to be about one device. Remote and Region are where it
/// was going (a domain, or an address when there is no domain, and the country), and Id is the source's own number for it, when it has one.
/// </summary>
public sealed record GearEvent(string Source, string At, string Kind, string Title, string Detail, bool Blocked = false, bool BlockKnown = true, string Mac = "", string Who = "",
    string Remote = "", string Region = "", string Id = "");

/// <summary>Everything a gateway reader returned in one read. Null Hosts or Events means that wasn't asked for, or can't be given.</summary>
public sealed record GatewayRead(string Source, List<GearHost>? Hosts, List<GearEvent>? Threats, List<GearDevice>? Gateways);
