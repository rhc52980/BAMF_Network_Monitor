using System.Net;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// How a notification names a device: the name it shows on the dashboard (its own, its hostname, the router's, its mDNS one),
/// then the address in brackets, and the address on its own, once, when there is no name.
/// </summary>
[Collection("Endpoints")]
public class AlertNamesTests
{
    private static HostRecord Host(string ip = "192.168.1.102", string hostname = "", string custom = "", string mdns = "") =>
        new(1, "AA:BB:CC:00:01:02", ip, hostname, custom, "", "192.168.1.0/24", true, false, false, false, false, "", "", "", "", "", mdns, "");

    private static readonly IReadOnlyDictionary<string, string> NoRouter = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, string> Router = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["AA:BB:CC:00:01:02"] = "Samsung-Microwave" };

    [Fact]
    public void A_device_with_no_name_is_its_address_once()
    {
        var h = Host();
        Assert.Equal("192.168.1.102", DeviceNames.Name(h, NoRouter));
        Assert.Equal("192.168.1.102", DeviceNames.Label(h, NoRouter));          // not "192.168.1.102 (192.168.1.102)"
    }

    [Fact]
    public void A_named_device_is_its_name_then_its_address()
    {
        Assert.Equal("Kitchen (192.168.1.102)", DeviceNames.Label(Host(custom: "Kitchen"), NoRouter));
        Assert.Equal("galaxy (192.168.1.102)", DeviceNames.Label(Host(hostname: "galaxy"), NoRouter));
    }

    [Fact]
    public void The_router_s_name_is_used_when_the_device_has_none_of_its_own()
    {
        Assert.Equal("Samsung-Microwave (192.168.1.102)", DeviceNames.Label(Host(), Router));
        Assert.Equal("Samsung-Microwave", DeviceNames.Name(Host(), Router));
    }

    [Fact]
    public void The_order_is_own_name_then_hostname_then_router_then_mdns()
    {
        Assert.Equal("Kitchen", DeviceNames.Name(Host(custom: "Kitchen", hostname: "galaxy"), Router));
        Assert.Equal("galaxy", DeviceNames.Name(Host(hostname: "galaxy"), Router));
        Assert.Equal("Samsung-Microwave", DeviceNames.Name(Host(mdns: "oven.local"), Router));
        Assert.Equal("oven.local", DeviceNames.Name(Host(mdns: "oven.local"), NoRouter));
        Assert.Equal("192.168.1.102", DeviceNames.Name(Host(hostname: "—"), NoRouter));       // the dashboard's dash is not a name
    }

    [Fact]
    public void A_device_with_neither_name_nor_address_is_its_mac()
    {
        Assert.Equal("AA:BB:CC:00:01:02", DeviceNames.Label(Host(ip: ""), NoRouter));
        Assert.Equal("Kitchen", DeviceNames.Label(Host(ip: "", custom: "Kitchen"), NoRouter));
    }

    [Theory]
    [InlineData("Kitchen", "10.0.0.5", "Kitchen (10.0.0.5)")]
    [InlineData("10.0.0.5", "10.0.0.5", "10.0.0.5")]
    [InlineData("Kitchen", "", "Kitchen")]
    public void An_address_is_only_added_when_it_says_something_new(string name, string ip, string expected) =>
        Assert.Equal(expected, DeviceNames.WithAddress(name, ip));

    private static async Task<List<string>> ScanTitles(string mac, string ip, string? routerName)
    {
        using var app = new BamfApp();
        using var host = app.WithWebHostBuilder(_ => { });
        var store = host.Services.GetRequiredService<HostStore>();
        store.UpsertSeen(mac, ip, "", "", "192.168.1.0/24");
        if (routerName is not null) store.SaveRouterNames(new[] { (mac, routerName, ip) }, "unifi");
        var flows = host.Services.GetRequiredService<FlowWatch>();
        var now = DateTime.UtcNow;
        for (var i = 0; i < FlowWatch.ScanPorts + 5; i++)
            flows.Observe(mac, IPAddress.Parse(ip), IPAddress.Parse("192.168.1.40"), 6, 1000 + i, 60, now.AddMilliseconds(i * 50), srcPort: 50000 + i);
        await flows.Evaluate(CancellationToken.None, now.AddMinutes(1));
        return store.GetAlerts(20).Select(a => a.Title).ToList();
    }

    [Fact]
    public async Task A_security_alert_names_the_device_the_way_the_dashboard_does()
    {
        var titles = await ScanTitles("AA:BB:CC:00:01:02", "192.168.1.102", "Samsung-Microwave");
        Assert.Contains(titles, t => t == "Samsung-Microwave (192.168.1.102) is probing ports on 192.168.1.40");
    }

    [Fact]
    public async Task A_security_alert_for_an_unnamed_device_shows_its_address_once()
    {
        var titles = await ScanTitles("AA:BB:CC:00:01:03", "192.168.1.103", null);
        Assert.Contains(titles, t => t == "192.168.1.103 is probing ports on 192.168.1.40");
        Assert.DoesNotContain(titles, t => t.Contains("192.168.1.103 (192.168.1.103)"));
    }

    [Fact]
    public void The_store_gives_alerts_the_router_s_name_for_a_device()
    {
        using var app = new BamfApp();
        using var host = app.WithWebHostBuilder(_ => { });
        var store = host.Services.GetRequiredService<HostStore>();
        store.UpsertSeen("AA:BB:CC:00:01:02", "192.168.1.102", "", "", "192.168.1.0/24");
        var h = store.GetAll().Single(x => x.Mac == "AA:BB:CC:00:01:02");
        Assert.Equal("192.168.1.102", store.AlertLabel(h));
        store.SaveRouterNames(new[] { ("AA:BB:CC:00:01:02", "Samsung-Microwave", "192.168.1.102") }, "unifi");
        Assert.Equal("Samsung-Microwave (192.168.1.102)", store.AlertLabel(h));
        Assert.Equal("Samsung-Microwave", store.AlertName(h));
    }
}
