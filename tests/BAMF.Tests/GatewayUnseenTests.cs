using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// Devices a gateway lists that BAMF has no record of, under Devices on other networks: the ones on networks nobody reads, not the ones on a
/// network that is read, and not a device BAMF already knows (forgotten or not). Firewalla is played by a stand-in; nothing here has talked
/// to a real one.
/// </summary>
[Collection("Endpoints")]
public class GatewayUnseenTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string Read = "192.168.40.0/24";

    private static string Device(string mac, string ip, string name) => $$"""{"id":"{{mac}}","ip":"{{ip}}","name":"{{name}}","online":true,"macVendor":"Acme"}""";

    private static async Task<(HttpClient C, NetworkGear Gear, HostStore Store)> Ready(BamfApp app, string devices, bool vlans = true)
    {
        var c = app.Client();
        app.Services.GetRequiredService<FirewallaGear>().Send = (req, _) =>
            Task.FromResult(req.RequestUri!.AbsolutePath == "/v2/devices" ? (200, $"[{devices}]") : (404, ""));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        if (vlans) await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Read } });
        return (c, app.Services.GetRequiredService<NetworkGear>(), app.Services.GetRequiredService<HostStore>());
    }

    private static async Task<JsonElement> Unseen(HttpClient c) => (await c.GetFromJsonAsync<JsonElement>("/api/gear")).GetProperty("vlans").GetProperty("unseen");

    [Fact]
    public async Task A_device_on_a_network_nobody_reads_is_listed_and_one_on_a_network_that_is_read_or_already_known_is_not()
    {
        using var app = new BamfApp();
        var devices = string.Join(",", Device("AA:BB:CC:00:00:01", "192.168.40.11", "Read one"),
            Device("AA:BB:CC:00:00:02", "10.77.0.5", "Lab sensor"),
            Device("AA:BB:CC:00:00:03", "10.77.0.4", "Lab camera"),
            Device("AA:BB:CC:00:00:04", "10.88.0.9", "Forgotten before"),
            Device("AA:BB:CC:00:00:05", "10.88.0.10", "Known elsewhere"),
            Device("AA:BB:CC:00:00:06", "8.8.8.8", "Not a private address"),
            Device("AA:BB:CC:00:00:07", "fe80::1", "IPv6 only"));
        var (c, _, store) = await Ready(app, devices);
        store.UpsertSeen("AA:BB:CC:00:00:04", "10.88.0.9", "", "", "10.88.0.0/24");
        store.SetForgotten(store.GetAll().Single(h => h.Mac == "AA:BB:CC:00:00:04").Id, true);
        store.UpsertSeen("AA:BB:CC:00:00:05", "10.88.0.10", "", "", "10.88.0.0/24");

        var u = await Unseen(c);
        Assert.Equal(2, u.GetProperty("total").GetInt32());
        var rows = u.GetProperty("devices").EnumerateArray().ToList();
        Assert.Equal(new[] { "10.77.0.4", "10.77.0.5" }, rows.Select(r => r.GetProperty("ip").GetString()).ToArray());     // by address, not by arrival
        Assert.Equal("Lab camera", rows[0].GetProperty("name").GetString());
        Assert.Equal("AA:BB:CC:00:00:03", rows[0].GetProperty("mac").GetString());
        Assert.Equal("10.77.0.0/24", rows[0].GetProperty("network").GetString());
        Assert.False(rows[0].GetProperty("scanned").GetBoolean());
        Assert.Equal(6, u.GetProperty("listed").GetInt32());                                                                 // what reached the list: Firewalla's own reader drops the IPv6-only one
    }

    [Fact]
    public async Task A_device_that_BAMF_finds_afterwards_drops_off_the_list()
    {
        using var app = new BamfApp();
        var (c, _, store) = await Ready(app, Device("AA:BB:CC:00:00:02", "10.77.0.5", "Lab sensor"));
        Assert.Equal(1, (await Unseen(c)).GetProperty("total").GetInt32());
        store.UpsertSeen("AA:BB:CC:00:00:02", "10.77.0.5", "lab-sensor", "", "10.77.0.0/24");
        Assert.Equal(0, (await Unseen(c)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Nothing_is_listed_before_the_first_read_or_while_Devices_on_other_networks_is_off()
    {
        using var app = new BamfApp();
        var (c, _, _) = await Ready(app, Device("AA:BB:CC:00:00:02", "10.77.0.5", "Lab sensor"), vlans: false);
        var off = await Unseen(c);
        Assert.Equal((0, 0, 0), (off.GetProperty("total").GetInt32(), off.GetProperty("listed").GetInt32(), off.GetProperty("devices").GetArrayLength()));
    }

    [Fact]
    public async Task A_long_list_is_cut_and_counted_and_the_name_falls_back_to_the_vendor()
    {
        using var app = new BamfApp();
        var devices = string.Join(",", Enumerable.Range(1, NetworkGear.MostUnseen + 10).Select(i => Device($"AA:BB:CC:00:{i / 256:X2}:{i % 256:X2}", $"10.66.0.{i % 250 + 1}", "")).Concat(Enumerable.Empty<string>()));
        var (c, _, _) = await Ready(app, devices);
        var u = await Unseen(c);
        Assert.True(u.GetProperty("total").GetInt32() > NetworkGear.MostUnseen);
        Assert.Equal(NetworkGear.MostUnseen, u.GetProperty("shown").GetInt32());
        Assert.Equal(NetworkGear.MostUnseen, u.GetProperty("devices").GetArrayLength());
        Assert.Equal("Acme", u.GetProperty("devices")[0].GetProperty("vendor").GetString());
    }
}
