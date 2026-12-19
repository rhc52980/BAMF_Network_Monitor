using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// Firewalla's names for devices: used for devices BAMF scans itself, matched by MAC, only for a device with no name of its own, never in
/// place of a name you set or one Router import supplied, taken back when switched off, and written only when they change. Firewalla is
/// played by a stand-in; nothing here has talked to a real one.
/// </summary>
[Collection("Endpoints")]
public class FirewallaNamesTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string Local = "192.168.30.0/24";            // the network the test app scans

    private const string Devices = """
        [
          {"id":"AA:BB:CC:00:00:01","ip":"192.168.30.11","name":"Living room TV","online":true,"macVendor":"LG"},
          {"id":"aa:bb:cc:00:00:02","ip":"192.168.30.12","name":"kitchen-echo.lan","online":false},
          {"id":"AA:BB:CC:00:00:03","ip":"192.168.30.13","name":"192.168.30.13","online":true},
          {"id":"AA:BB:CC:00:00:04","ip":"192.168.30.14","name":"AA:BB:CC:00:00:04","online":true},
          {"id":"AA:BB:CC:00:00:05","ip":"192.168.30.15","name":"Unknown","online":true},
          {"id":"AA:BB:CC:00:00:06","ip":"192.168.30.16","name":"","online":true},
          {"id":"ovpn:profile-1","ip":"10.8.0.2","name":"Phone over VPN","online":true}
        ]
        """;

    private sealed class Fake
    {
        public readonly List<string> Calls = new();
        public string Body = Devices;
        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            Calls.Add(req.RequestUri!.AbsolutePath);
            return Task.FromResult(req.RequestUri.AbsolutePath == "/v2/devices" ? (200, Body) : (404, ""));
        }
    }

    private static async Task<(HttpClient C, Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G)> Ready(BamfApp app, bool names = true)
    {
        var c = app.Client();
        var f = new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, names });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        return (c, f, app.Services.GetRequiredService<HostStore>(), app.Services.GetRequiredService<NetworkGear>(), g);
    }

    // ---------- which names are kept ----------

    [Fact]
    public void A_name_is_kept_for_any_device_with_a_mac_online_or_not_unless_it_says_nothing()
    {
        var read = FirewallaGear.ParseDevices(Devices);
        Assert.Equal(new[] { ("AA:BB:CC:00:00:01", "Living room TV"), ("AA:BB:CC:00:00:02", "kitchen-echo") },
            read.Named.Select(n => (n.Mac, n.Name)).ToArray());                                 // an offline device is named too, and a domain is dropped
        Assert.Equal("192.168.30.11", read.Named[0].Ip);
        Assert.All(read.Named, n => Assert.Equal("firewalla", n.Source));
        Assert.DoesNotContain(read.Named, n => n.Name is "Unknown" or "" || n.Name.StartsWith("192.") || n.Name.StartsWith("AA:"));   // its address, its MAC and "Unknown" are no name
        Assert.DoesNotContain(read.Named, n => n.Mac.StartsWith("ovpn"));                       // a VPN client has no MAC to go by
        Assert.Equal(new[] { "AA:BB:CC:00:00:01", "AA:BB:CC:00:00:03", "AA:BB:CC:00:00:04", "AA:BB:CC:00:00:05", "AA:BB:CC:00:00:06" }, read.Online.Select(h => h.Mac).ToArray());   // the devices read from the gateway are as before
    }

    // ---------- asking ----------

    [Fact]
    public async Task Nothing_is_read_for_names_until_they_are_switched_on_and_one_read_serves_the_devices_and_the_names()
    {
        using var app = new BamfApp();
        var (_, f, _, _, g) = await Ready(app, names: false);
        Assert.Null(await g.ReadNames(default));
        Assert.Empty(f.Calls);

        g.Reset();
        app.Services.GetRequiredService<HostStore>().SetSetting("firewallaNames", "true");
        var named = await g.ReadNames(default);
        var online = await g.ReadHosts(default);
        Assert.Equal(2, named!.Count);
        Assert.Equal(5, online.Count);
        Assert.Single(f.Calls);                                                                 // one request per interval, shared
    }

    // ---------- what BAMF does with them ----------

    [Fact]
    public async Task A_device_on_a_scanned_network_gets_its_name_without_devices_on_other_networks_and_without_a_duplicate()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, _) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.UpsertSeen("AA:BB:CC:00:00:03", "192.168.30.13", "", "", Local);
        var before = store.GetAll().Count;
        Assert.False(store.GearVlansOn);                                                        // the other feature is off
        Assert.True(gear.AnyOn);                                                                // and names run on their own

        await gear.Refresh(true, default);
        Assert.Equal("Living room TV", store.GetRouterNames()["AA:BB:CC:00:00:01"]);
        Assert.False(store.GetRouterNames().ContainsKey("AA:BB:CC:00:00:03"));                  // named only by its address: no name
        Assert.Equal(before, store.GetAll().Count);                                             // no new device made from Firewalla's list
        Assert.Contains("/v2/devices", f.Calls);

        var hosts = await c.GetFromJsonAsync<JsonElement>("/api/hosts");
        var tv = hosts.GetProperty("hosts").EnumerateArray().First(h => h.GetProperty("mac").GetString() == "AA:BB:CC:00:00:01");
        Assert.Equal("Living room TV", tv.GetProperty("routerName").GetString());
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("ok", s.GetProperty("nameState").GetString());
        Assert.Contains("2 device names", s.GetProperty("nameDetail").GetString());
    }

    [Fact]
    public async Task A_name_you_set_is_never_replaced_and_a_name_from_router_import_is_not_taken()
    {
        using var app = new BamfApp();
        var (_, _, store, gear, _) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.UpsertSeen("AA:BB:CC:00:00:02", "192.168.30.12", "", "", Local);
        store.SetName(store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").Id, "My own name");
        store.SaveRouterNames(new[] { ("AA:BB:CC:00:00:02", "From the router", "192.168.30.12") }, "unifi");

        await gear.Refresh(true, default);
        Assert.Equal("My own name", store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").CustomName);       // what you set stays
        Assert.Equal("From the router", store.GetRouterNames()["AA:BB:CC:00:00:02"]);                         // Router import keeps its device
        Assert.Equal("Living room TV", store.GetRouterNames()["AA:BB:CC:00:00:01"]);

        // And a later Router import still takes over, as it always did.
        store.SaveRouterNames(new[] { ("AA:BB:CC:00:00:01", "Router says TV", "192.168.30.11") }, "unifi");
        Assert.Equal("Router says TV", store.GetRouterNames()["AA:BB:CC:00:00:01"]);
        await gear.Refresh(true, default);
        Assert.Equal("Router says TV", store.GetRouterNames()["AA:BB:CC:00:00:01"]);                          // not flipped back
    }

    [Fact]
    public async Task Copying_names_across_names_only_the_devices_with_no_name()
    {
        using var app = new BamfApp();
        var (_, _, store, gear, _) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.UpsertSeen("AA:BB:CC:00:00:02", "192.168.30.12", "", "", Local);
        store.SetName(store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:02").Id, "Kitchen speaker");
        await gear.Refresh(true, default);
        Assert.Equal(1, store.ApplyRouterNames(false));
        Assert.Equal("Living room TV", store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").CustomName);
        Assert.Equal("Kitchen speaker", store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:02").CustomName);
    }

    [Fact]
    public async Task An_unchanged_list_is_not_written_again_and_a_changed_name_is()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app);
        await gear.Refresh(true, default);
        string Seen() { using var db = new SqliteConnection($"Data Source={Path.Combine(app.Dir, "bamf.db")};Pooling=False"); db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT seen_at FROM router_names WHERE mac = 'AA:BB:CC:00:00:01'"; return (string)cmd.ExecuteScalar()!; }
        var first = Seen();
        await Task.Delay(30);
        await gear.Refresh(true, default);
        Assert.Equal(first, Seen());                                                            // the list is the same: nothing written

        f.Body = Devices.Replace("Living room TV", "Lounge TV");
        g.Reset();
        await gear.Refresh(true, default);
        Assert.Equal("Lounge TV", store.GetRouterNames()["AA:BB:CC:00:00:01"]);
        Assert.NotEqual(first, Seen());
    }

    [Fact]
    public async Task Switching_names_off_or_firewalla_off_or_removing_it_takes_back_only_its_names()
    {
        using var app = new BamfApp();
        var (c, _, store, gear, _) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.SaveRouterNames(new[] { ("DD:00:00:00:00:99", "Router's own", "192.168.30.99") }, "unifi");
        await gear.Refresh(true, default);
        Assert.Contains("AA:BB:CC:00:00:01", store.GetRouterNames().Keys);

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", names = false });
        Assert.DoesNotContain("AA:BB:CC:00:00:01", store.GetRouterNames().Keys);
        Assert.Equal("Router's own", store.GetRouterNames()["DD:00:00:00:00:99"]);              // another source's name stays
        Assert.False((await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0].GetProperty("names").GetBoolean());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", names = true });
        Assert.Contains("AA:BB:CC:00:00:01", store.GetRouterNames().Keys);                      // on again writes them afresh
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = false });
        Assert.DoesNotContain("AA:BB:CC:00:00:01", store.GetRouterNames().Keys);

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        Assert.Contains("AA:BB:CC:00:00:01", store.GetRouterNames().Keys);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true });
        Assert.DoesNotContain("AA:BB:CC:00:00:01", store.GetRouterNames().Keys);
        Assert.Equal("Router's own", store.GetRouterNames()["DD:00:00:00:00:99"]);
    }

    [Fact]
    public async Task A_name_copied_into_BAMFs_own_names_stays_when_firewalla_is_switched_off()
    {
        using var app = new BamfApp();
        var (c, _, store, gear, _) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        await gear.Refresh(true, default);
        store.ApplyRouterNames(false);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", names = false });
        Assert.Equal("Living room TV", store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").CustomName);
    }
}
