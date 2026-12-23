using System.Net;
using LanWatch.Services;

namespace BAMF.Tests;

/// <summary>
/// Reading a Mac's neighbour tables. macOS prints both `arp -an` and `ndp -an` with the leading zero left off each part of a MAC (d7:9 for d7:09),
/// lists an address that never answered as "(incomplete)", and can list one address once per interface. The samples are in the form a real Mac
/// printed, with the addresses changed.
/// </summary>
public class MacOsNeighbourTests
{
    private const string Arp = """
        ? (17.249.132.66) at (incomplete) on bridge100 ifscope [bridge]
        ? (169.254.225.215) at aa:bb:cc:1f:b7:f5 on en0 [ethernet]
        ? (172.16.38.1) at ca:80:6d:15:0:65 on bridge101 ifscope permanent [bridge]
        ? (192.168.10.1) at 76:fa:29:a6:d7:b on en0 ifscope [ethernet]
        ? (192.168.10.16) at c8:d0:83:c7:d7:9 on en0 ifscope [ethernet]
        ? (192.168.10.16) at c8:d0:83:c7:d7:9 on bridge100 ifscope [bridge]
        ? (192.168.10.33) at (incomplete) on en0 ifscope [ethernet]
        ? (192.168.10.255) at ff:ff:ff:ff:ff:ff on en0 ifscope [ethernet]
        ? (224.0.0.251) at 1:0:5e:0:0:fb on en0 ifscope permanent [ethernet]
        """;

    [Fact]
    public void An_arp_line_gives_its_address_and_a_mac_with_every_part_padded()
    {
        var found = ScannerService.ParseArpMac(Arp);
        Assert.Contains((IPAddress.Parse("192.168.10.1"), "76:FA:29:A6:D7:0B"), found);        // d7:b is D7:0B
        Assert.Contains((IPAddress.Parse("192.168.10.16"), "C8:D0:83:C7:D7:09"), found);
        Assert.Contains((IPAddress.Parse("172.16.38.1"), "CA:80:6D:15:00:65"), found);
    }

    [Fact]
    public void An_address_that_never_answered_is_left_out()
    {
        var found = ScannerService.ParseArpMac(Arp);
        Assert.DoesNotContain(found, f => f.Ip.ToString() is "17.249.132.66" or "192.168.10.33");
    }

    [Fact]
    public void An_address_listed_on_two_interfaces_comes_back_for_each_and_the_scanner_keeps_one_per_mac()
    {
        var found = ScannerService.ParseArpMac(Arp);
        Assert.Equal(2, found.Count(f => f.Ip.ToString() == "192.168.10.16"));
    }

    [Fact]
    public void Broadcast_and_multicast_entries_are_read_as_they_are_and_filtered_by_the_scanner()
    {
        // ReadArpTable drops ff:ff:.., 01:00:5E and 33:33 entries after reading; the parser only has to give them in the right form.
        var found = ScannerService.ParseArpMac(Arp);
        Assert.Contains((IPAddress.Parse("224.0.0.251"), "01:00:5E:00:00:FB"), found);
        Assert.Contains((IPAddress.Parse("192.168.10.255"), "FF:FF:FF:FF:FF:FF"), found);
    }

    [Theory]
    [InlineData("")]
    [InlineData("arp: no entries")]
    [InlineData("? (192.168.10.16) at not-a-mac on en0")]
    public void Output_that_is_not_a_table_gives_nothing(string output) => Assert.Empty(ScannerService.ParseArpMac(output));

    [Theory]
    [InlineData("c8:d0:83:c7:d7:9", "C8:D0:83:C7:D7:09")]
    [InlineData("0:1:2:3:4:5", "00:01:02:03:04:05")]
    [InlineData("AA:bb:Cc:dd:ee:ff", "AA:BB:CC:DD:EE:FF")]
    public void A_mac_with_missing_zeros_is_padded(string given, string expected) => Assert.Equal(expected, ScannerService.PadMac(given));

    [Theory]
    [InlineData("(incomplete)")]
    [InlineData("c8:d0:83:c7:d7")]
    [InlineData("c8:d0:83:c7:d7:9:1")]
    [InlineData("zz:d0:83:c7:d7:9")]
    [InlineData("123:d0:83:c7:d7:9")]
    public void Something_that_is_not_a_mac_is_refused(string given) => Assert.Null(ScannerService.PadMac(given));

    private const string Ndp = """
        Neighbor                                Linklayer Address  Netif Expire    St Flgs Prbs
        fe80::1%lo0                             (incomplete)         lo0 permanent R
        fe80::1e:c6ec:abe9:d748%en0             c8:80:6d:51:df:fd    en0 permanent R
        fe80::4d3:715b:c8bb:a5da%en0            c8:d0:83:c7:d7:9     en0 23h58m34s S
        fe80::84b:d0bf:d6f5:b4ab%en0            14:35:b7:c2:f0:66    en0 28s       R
        fe80::c89:d87e:6574:ca45%en0            da:b:12:ca:8f:71     en0 expired   D
        fe80::aaaa:bbbb:cccc:dddd%bridge100     36:df:2c:6d:d2:c0    bridge100 3s  R
        fe80::1234%en0                          (incomplete)         en0 1s        N
        """;

    [Fact]
    public void An_ndp_line_gives_its_address_with_the_interface_after_the_percent_and_a_padded_mac()
    {
        var found = ScannerService.ParseNdpMac(Ndp, new HashSet<string> { "en0" });
        Assert.Contains(("fe80::4d3:715b:c8bb:a5da%en0", "C8:D0:83:C7:D7:09"), found);
        Assert.Contains(("fe80::c89:d87e:6574:ca45%en0", "DA:0B:12:CA:8F:71"), found);                // da:b is DA:0B
        Assert.Equal(4, found.Count);
    }

    [Fact]
    public void Ndp_entries_that_never_answered_the_header_and_other_interfaces_are_left_out()
    {
        var found = ScannerService.ParseNdpMac(Ndp, new HashSet<string> { "en0" });
        Assert.DoesNotContain(found, f => f.Ip.Contains("lo0") || f.Ip.Contains("bridge100") || f.Ip == "fe80::1234%en0");
        Assert.DoesNotContain(found, f => f.Ip == "Neighbor");
        Assert.Equal(new[] { "fe80::aaaa:bbbb:cccc:dddd%bridge100" }, ScannerService.ParseNdpMac(Ndp, new HashSet<string> { "bridge100" }).Select(f => f.Ip));
        Assert.Empty(ScannerService.ParseNdpMac(Ndp, new HashSet<string>()));
        Assert.Empty(ScannerService.ParseNdpMac("", new HashSet<string> { "en0" }));
    }

    [Theory]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0xC8, 0x80, 0x6D, 0x51, 0xDF, 0xFD }, false)]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 1 }, false)]
    [InlineData(new byte[0], false)]
    public void A_made_up_mac_is_told_from_a_real_one(byte[] mac, bool placeholder) => Assert.Equal(placeholder, ScannerService.IsPlaceholderMac(mac));

    [Fact]
    public void An_empty_table_with_a_made_up_mac_means_macos_is_hiding_the_network_not_that_it_is_empty()
    {
        var made = new byte[] { 2, 0, 0, 0, 0, 0 };
        var real = new byte[] { 0xC8, 0x80, 0x6D, 0x51, 0xDF, 0xFD };
        Assert.True(ScannerService.MacHidesNetwork(0, new[] { made }));
        Assert.True(ScannerService.MacHidesNetwork(0, new[] { real, made }));
        Assert.False(ScannerService.MacHidesNetwork(0, new[] { real }));            // a real MAC and nothing listed: just quiet
        Assert.False(ScannerService.MacHidesNetwork(5, new[] { made }));            // it did answer
        Assert.False(ScannerService.MacHidesNetwork(0, Array.Empty<byte[]>()));
    }
}
