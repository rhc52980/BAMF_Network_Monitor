using System.Net;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// The shipped default is no networks, which means every private network the machine is on. That only works if auto-detect never scans
/// what it shouldn't, so a public network (a cloud server's, a router's WAN side) is left alone, as Settings leaves it.
/// </summary>
[Collection("Endpoints")]
public class AutoNetworksTests
{
    private static bool Scans(string network, int prefix) => ScannerService.AutoScans(IPAddress.Parse(network), prefix);

    [Theory]
    [InlineData("192.168.10.0", 24)]
    [InlineData("192.168.0.0", 16)]
    [InlineData("10.1.2.0", 24)]
    [InlineData("10.0.0.0", 8)]
    [InlineData("172.16.5.0", 24)]
    [InlineData("172.31.255.0", 24)]
    [InlineData("100.64.0.0", 10)]
    [InlineData("100.127.7.0", 24)]
    [InlineData("192.168.1.4", 30)]
    public void A_private_network_with_room_for_devices_is_scanned(string network, int prefix) => Assert.True(Scans(network, prefix));

    [Theory]
    [InlineData("8.8.8.0", 24)]                 // public
    [InlineData("203.0.113.0", 24)]             // public (a documentation range, but not private)
    [InlineData("172.15.0.0", 16)]              // just below 172.16.0.0/12
    [InlineData("172.32.0.0", 16)]              // just above it
    [InlineData("100.63.0.0", 16)]              // just below the carrier range
    [InlineData("100.128.0.0", 16)]             // just above it
    [InlineData("11.0.0.0", 8)]                 // next to 10/8, not in it
    [InlineData("169.254.0.0", 16)]             // an address nothing handed out
    [InlineData("127.0.0.0", 8)]                // loopback
    [InlineData("0.0.0.0", 0)]
    [InlineData("192.168.1.0", 31)]             // no room for a device
    [InlineData("192.168.1.7", 32)]             // a single address, as a VPN gives
    [InlineData("10.8.0.1", 32)]
    public void A_public_or_meaningless_network_is_left_alone(string network, int prefix) => Assert.False(Scans(network, prefix));

    [Fact]
    public void A_network_that_only_overlaps_a_private_range_is_not_private()
    {
        Assert.False(Scans("0.0.0.0", 0));          // all addresses
        Assert.False(Scans("192.0.0.0", 8));        // wider than 192.168.0.0/16 and not inside it
        Assert.False(Scans("100.0.0.0", 8));
        Assert.True(Scans("10.0.0.0", 8));          // exactly the private range is fine
        Assert.False(ScannerService.AutoScans(IPAddress.IPv6Loopback, 64));
        Assert.False(ScannerService.AutoScans(IPAddress.Parse("fd00::"), 64));
    }

    [Fact]
    public void The_shipped_appsettings_lists_no_networks()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var text = File.ReadAllText(Path.Combine(root, "BAMF", "appsettings.json"));
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var subnets = doc.RootElement.GetProperty("Bamf").GetProperty("Subnets");
        Assert.Equal(JsonValueKind.Array, subnets.ValueKind);
        Assert.Equal(0, subnets.GetArrayLength());
        Assert.DoesNotContain("192.168.1.0/24", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")).Aggregate("", (a, l) => a + l));   // not even as an example outside a comment
    }

    [Fact]
    public void With_no_networks_configured_BAMF_scans_only_what_auto_detect_accepts_and_says_where_they_came_from()
    {
        using var app = new BamfApp(settings: new Dictionary<string, string> { ["Bamf:Subnets:0"] = "" });           // as shipped: the list is empty
        var scanner = app.Services.GetRequiredService<ScannerService>();
        Assert.Equal("auto", scanner.NetworkSource);
        var now = scanner.CurrentNetworks();                                                                    // empty is allowed when this machine has no private network
        foreach (var n in now)
        {
            var parts = n.Split('/');
            Assert.True(ScannerService.AutoScans(IPAddress.Parse(parts[0]), int.Parse(parts[1])), $"{n} is not something auto-detect may scan");
        }
        // Everything it found that it would not scan is still listed, with the reason, for the first-run screen and Settings to show.
        var found = ScannerService.DetectLocalNetworks();
        Assert.Equal(found.Count(f => ScannerService.AutoScans(f.Network, f.Prefix)), now.Count);
    }

    [Fact]
    public void A_network_in_the_list_is_scanned_whatever_it_is_so_a_public_one_can_still_be_asked_for_in_the_file()
    {
        using var app = new BamfApp(settings: new Dictionary<string, string> { ["Bamf:Subnets:0"] = "203.0.113.0/24" });
        var scanner = app.Services.GetRequiredService<ScannerService>();
        Assert.Equal("file", scanner.NetworkSource);
        Assert.Equal(new[] { "203.0.113.0/24" }, scanner.CurrentNetworks());
    }
}
