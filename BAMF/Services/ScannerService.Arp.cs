using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace LanWatch.Services;

/// <summary>Reading this machine's ARP table, on Windows, Linux and macOS.</summary>
public partial class ScannerService
{
    // ---------------- ARP ----------------

    private async Task<List<(IPAddress Ip, string Mac)>> ReadArpTable(IPAddress network, int prefix)
    {
        var raw = OperatingSystem.IsWindows() ? await ReadArpTableWindows()
            : OperatingSystem.IsMacOS() ? await ReadArpTableMac()
            : ReadArpTableLinux();
        if (OperatingSystem.IsMacOS() && !_warnedMacHidden && MacHidesNetwork(raw.Count, NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetPhysicalAddress().GetAddressBytes())))
        {
            _warnedMacHidden = true;
            _log.LogWarning("macOS gave BAMF an empty neighbour table and a made-up MAC address for this machine (02:00:00:00:00:00). It does that to a "
                + "program it hasn't allowed to use the local network, and until it is allowed BAMF finds no devices here. Allow it under System Settings, "
                + "Privacy & Security, Local Network, or run it as a system service.");
        }

        var results = new List<(IPAddress, string)>();
        foreach (var (ip, mac) in raw)
        {
            // Skip broadcast/multicast pseudo-entries.
            if (mac is "FF:FF:FF:FF:FF:FF") continue;
            if (mac.StartsWith("01:00:5E") || mac.StartsWith("33:33")) continue;
            if (mac is "00:00:00:00:00:00") continue;

            // Only keep hosts inside the target subnet.
            if (!InSubnet(ip, network, prefix)) continue;

            results.Add((ip, mac));
        }

        // Include this machine itself (it never appears in its own ARP table).
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var addr in nic.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (!InSubnet(addr.Address, network, prefix)) continue;
                var mac = string.Join(":", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
                if (mac.Length == 17)
                    results.Add((addr.Address, mac));
            }
        }

        return results
            .GroupBy(r => r.Item2)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>Windows: parse `arp -a` output, dynamic entries only.</summary>
    private static async Task<List<(IPAddress Ip, string Mac)>> ReadArpTableWindows()
    {
        var results = new List<(IPAddress, string)>();

        var psi = new ProcessStartInfo
        {
            FileName = "arp",
            Arguments = "-a",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.ASCII,
        };
        using var proc = Process.Start(psi);
        if (proc is null) return results;
        var output = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();

        // Lines look like:  192.168.1.10          00-11-32-9f-44-2a     dynamic
        foreach (Match m in ArpLine().Matches(output))
        {
            if (!IPAddress.TryParse(m.Groups[1].Value, out var ip)) continue;
            if (!m.Groups[3].Value.Contains("dynamic", StringComparison.OrdinalIgnoreCase)) continue;
            results.Add((ip, m.Groups[2].Value.Replace('-', ':').ToUpperInvariant()));
        }
        return results;
    }

    /// <summary>Linux: parse /proc/net/arp. Flag 0x2 = complete entry.</summary>
    private static List<(IPAddress Ip, string Mac)> ReadArpTableLinux()
    {
        var results = new List<(IPAddress, string)>();
        const string path = "/proc/net/arp";
        if (!File.Exists(path)) return results;

        // Columns: IP address  HW type  Flags  HW address  Mask  Device
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) continue;
            if (!IPAddress.TryParse(parts[0], out var ip)) continue;

            int flags;
            try { flags = Convert.ToInt32(parts[2], 16); }
            catch { continue; }
            if ((flags & 0x2) == 0) continue; // incomplete entry

            results.Add((ip, parts[3].ToUpperInvariant()));
        }
        return results;
    }

    /// <summary>
    /// The full path of one of macOS's network tools. They live in /sbin and /usr/sbin, which a shell started without a login (and so a program
    /// started from one) can leave off its PATH, and then the tool isn't found.
    /// </summary>
    internal static string MacTool(string name) =>
        new[] { "/usr/sbin/" + name, "/sbin/" + name, "/usr/bin/" + name }.FirstOrDefault(File.Exists) ?? name;

    private bool _warnedMacHidden;

    /// <summary>
    /// Whether macOS is hiding the network from this program: a live network always has at least this machine's own entry in its ARP table, so
    /// an empty table together with a made-up MAC on an interface that is up means the answer was blanked, not that nothing is there.
    /// </summary>
    internal static bool MacHidesNetwork(int tableEntries, IEnumerable<byte[]> upInterfaceMacs) =>
        tableEntries == 0 && upInterfaceMacs.Any(IsPlaceholderMac);

    /// <summary>An address the system makes up rather than reads from a card: all zeros, or the 02:00:00:00:00:00 a Mac reports.</summary>
    internal static bool IsPlaceholderMac(byte[] mac) => mac.Length == 6 && (mac.All(b => b == 0) || mac.SequenceEqual(new byte[] { 2, 0, 0, 0, 0, 0 }));

    /// <summary>macOS: `arp -an`.</summary>
    private static async Task<List<(IPAddress Ip, string Mac)>> ReadArpTableMac()
    {
        var psi = new ProcessStartInfo(MacTool("arp"), "-an") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.ASCII };
        using var proc = Process.Start(psi);
        if (proc is null) return new();
        var output = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return ParseArpMac(output);
    }

    /// <summary>
    /// The output of macOS's `arp -an`: "? (192.168.10.16) at c8:d0:83:c7:d7:9 on en0 ifscope [ethernet]". Unlike Linux and Windows it leaves
    /// the zeros off each part of a MAC (d7:9, not d7:09), so each part is padded. A line with "(incomplete)" instead of a MAC is an address
    /// that never answered, and is left out. The same address can be listed once per interface (virtual-machine bridges do this).
    /// </summary>
    internal static List<(IPAddress Ip, string Mac)> ParseArpMac(string output)
    {
        var results = new List<(IPAddress, string)>();
        foreach (Match m in ArpLineMac().Matches(output))
            if (IPAddress.TryParse(m.Groups[1].Value, out var ip) && PadMac(m.Groups[2].Value) is { } mac)
                results.Add((ip, mac));
        return results;
    }

    /// <summary>A MAC as BSD tools print it (parts of one or two digits) in the form the rest of BAMF uses: upper case, two digits a part. Null if it isn't six parts.</summary>
    internal static string? PadMac(string mac)
    {
        var parts = mac.Trim().Split(':');
        if (parts.Length != 6 || parts.Any(p => p.Length is < 1 or > 2 || !p.All(Uri.IsHexDigit))) return null;
        return string.Join(":", parts.Select(p => p.PadLeft(2, '0'))).ToUpperInvariant();
    }

    [GeneratedRegex(@"^\s*(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})\s+(\w+)", RegexOptions.Multiline)]
    private static partial Regex ArpLine();

    [GeneratedRegex(@"\((\d{1,3}(?:\.\d{1,3}){3})\) at ([0-9a-fA-F]{1,2}(?::[0-9a-fA-F]{1,2}){5}) on ", RegexOptions.Multiline)]
    private static partial Regex ArpLineMac();
}
