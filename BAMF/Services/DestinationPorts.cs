namespace LanWatch.Services;

/// <summary>
/// One protocol and port in a drill-down: how many connections went to it, how much was sent and received, and what share of the whole each
/// is. A share is 0 to 1. Port 0 is a flow that carried no port (ICMP, say).
/// </summary>
public sealed record PortShare(string Protocol, int Port, string Name, int Connections, int Blocked, long Up, long Down, double ConnectionShare, double ByteShare);

/// <summary>
/// Where one device's traffic to one country went, seen by port instead of by place: the destination rows folded by protocol and port, with each
/// one's share of the connections and of the bytes (sent plus received). Worked out from rows already read, so it costs Firewalla nothing.
/// </summary>
public static class DestinationPorts
{
    /// <summary>The ports the panel lists before folding the rest into one "other" row.</summary>
    public const int Listed = 10;

    private static readonly Dictionary<int, string> Names = new()
    {
        [20] = "FTP data", [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "SMTP", [53] = "DNS", [67] = "DHCP", [68] = "DHCP", [80] = "HTTP",
        [110] = "POP3", [123] = "NTP", [137] = "NetBIOS", [143] = "IMAP", [161] = "SNMP", [389] = "LDAP", [443] = "HTTPS", [445] = "SMB",
        [465] = "SMTPS", [514] = "Syslog", [587] = "SMTP submission", [853] = "DNS over TLS", [993] = "IMAPS", [995] = "POP3S", [1194] = "OpenVPN",
        [1883] = "MQTT", [1900] = "SSDP", [3389] = "RDP", [5060] = "SIP", [5222] = "XMPP", [5353] = "mDNS", [8080] = "HTTP alt", [8443] = "HTTPS alt",
        [8883] = "MQTT over TLS", [51820] = "WireGuard",
    };

    /// <summary>What a port is usually used for, or "" when it isn't a well-known one. UDP on 443 is QUIC.</summary>
    public static string Name(int port, string protocol) =>
        port == 443 && string.Equals(protocol, "udp", StringComparison.OrdinalIgnoreCase) ? "QUIC" : Names.GetValueOrDefault(port, "");

    /// <summary>
    /// The rows folded by protocol and port, the biggest by bytes first (then by connections, so a port that was only ever blocked still comes
    /// before a smaller one), each with its shares. With nothing sent or received, or no connections, that share is 0 rather than a divide by zero.
    /// </summary>
    public static List<PortShare> Build(IEnumerable<GearDestination> rows)
    {
        var folded = rows.GroupBy(r => (Protocol: r.Protocol.ToLowerInvariant(), r.Port))
            .Select(g => (g.Key.Protocol, g.Key.Port, Connections: g.Sum(r => r.Connections), Blocked: g.Sum(r => r.Blocked), Up: g.Sum(r => r.UpBytes), Down: g.Sum(r => r.DownBytes)))
            .ToList();
        double conns = folded.Sum(f => (double)f.Connections), bytes = folded.Sum(f => (double)f.Up + f.Down);
        return folded
            .Select(f => new PortShare(f.Protocol, f.Port, Name(f.Port, f.Protocol), f.Connections, f.Blocked, f.Up, f.Down,
                conns > 0 ? f.Connections / conns : 0, bytes > 0 ? (f.Up + f.Down) / bytes : 0))
            .OrderByDescending(p => p.Up + p.Down).ThenByDescending(p => p.Connections).ThenBy(p => p.Protocol, StringComparer.Ordinal).ThenBy(p => p.Port)
            .ToList();
    }

    /// <summary>Everything past the first <see cref="Listed"/> as one row: how many ports it stands for, and their combined figures and shares. Null when nothing was left over.</summary>
    public static (int Ports, int Connections, int Blocked, long Up, long Down, double ConnectionShare, double ByteShare)? Rest(IReadOnlyList<PortShare> all)
    {
        if (all.Count <= Listed) return null;
        var rest = all.Skip(Listed).ToList();
        return (rest.Count, rest.Sum(p => p.Connections), rest.Sum(p => p.Blocked), rest.Sum(p => p.Up), rest.Sum(p => p.Down), rest.Sum(p => p.ConnectionShare), rest.Sum(p => p.ByteShare));
    }
}
