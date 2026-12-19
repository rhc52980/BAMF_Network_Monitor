using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// The Firewalla reader and the Firewalls card behind it: the address it will take, the devices it lists, a token that is never
/// shown again, a failure that is waited out rather than repeated, and the networks it fills in. The answers are Firewalla's
/// own documented examples, played by a stand-in; nothing here has talked to a real Firewalla.
/// </summary>
[Collection("Endpoints")]
public class FirewallaTests
{
    private const string Net = "192.168.40.0/24";
    private const string Token = "TOP-SECRET-TOKEN-123";

    private const string Devices = """
        [
          {"id":"AA:BB:CC:00:00:01","macVendor":"Apple Inc.","gid":"g1","ip":"192.168.40.11","ipReserved":true,"name":"My iPhone","online":true,
           "network":{"name":"Kids","id":"n1"},"group":{"name":"Kid","id":"15"},"totalDownload":45185926,"totalUpload":55977001},
          {"id":"aa:bb:cc:00:00:02","gid":"g1","ip":"192.168.40.12","name":"Playstation","online":true,"network":{"name":"Kids","id":"n1"},"totalDownload":1,"totalUpload":2},
          {"id":"AA:BB:CC:00:00:03","gid":"g1","ip":"192.168.40.13","name":"Old laptop","online":false,"lastSeen":"1647832113.571","network":{"name":"Kids","id":"n1"},"totalDownload":0,"totalUpload":0},
          {"id":"AA:BB:CC:00:00:04","gid":"g1","ip":"192.168.40.14","name":"Old tablet","online":false,"lastSeen":1647832113.571,"network":{"name":"Kids","id":"n1"},"totalDownload":0,"totalUpload":0},
          {"id":"ovpn:profile-1","gid":"g1","ip":"10.8.0.2","name":"Phone over VPN","online":true,"network":{"name":"VPN","id":"n2"},"totalDownload":0,"totalUpload":0},
          {"id":"wg_peer:profile-2","gid":"g1","ip":"10.9.0.2","name":"Laptop over WireGuard","online":true,"network":{"name":"VPN","id":"n2"},"totalDownload":0,"totalUpload":0},
          {"id":"AA:BB:CC:00:00:05","gid":"g1","ip":"fe80::1","name":"IPv6 only","online":true,"network":{"name":"Kids","id":"n1"},"totalDownload":0,"totalUpload":0},
          {"id":"AA:BB:CC:00:00:06","gid":"g1","name":"No address","online":true,"network":{"name":"Kids","id":"n1"},"totalDownload":0,"totalUpload":0},
          {"id":"AA:BB:CC:00:00:07","gid":"g1","ip":"192.168.40.17","name":"On another network","online":true,"network":{"name":"Lab","id":"n3"},"totalDownload":0,"totalUpload":0}
        ]
        """;

    private const string Boxes = """[{"gid":"g1","model":"gold","name":"My Firewalla","mode":"router","online":true,"version":"1.975","deviceCount":9}]""";

    private sealed class Fake
    {
        public readonly List<string> Calls = new();
        public readonly List<string?> Auth = new();
        public readonly List<string> Hosts = new();
        public int DevicesStatus = 200, BoxesStatus = 200;
        public string DevicesBody = Devices;
        public Exception? Throw;

        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            Calls.Add(req.Method + " " + req.RequestUri!.AbsolutePath);
            Hosts.Add(req.RequestUri.Host);
            Auth.Add(req.Headers.Authorization?.ToString());
            if (Throw is not null) throw Throw;
            return Task.FromResult(req.RequestUri.AbsolutePath switch
            {
                "/v2/devices" => (DevicesStatus, DevicesStatus == 200 ? DevicesBody : "{}"),
                "/v2/boxes" => (BoxesStatus, BoxesStatus == 200 ? Boxes : "{}"),
                "/api/v2/devices" => (DevicesStatus, DevicesBody),
                "/api/v2/boxes" => (BoxesStatus, Boxes),
                _ => (404, ""),
            });
        }
    }

    private static (FirewallaGear G, HostStore Store, Fake F) Set(BamfApp app, bool on = true)
    {
        var g = app.Services.GetRequiredService<FirewallaGear>();
        var store = app.Services.GetRequiredService<HostStore>();
        var f = new Fake();
        g.Send = f.Answer;
        store.SetSetting("firewallaUrl", "https://mydomain.firewalla.net");
        store.SetSetting("firewallaToken", Token);
        store.SetSetting("firewallaOn", on ? "true" : "false");
        return (g, store, f);
    }

    // ---------- the address and the token ----------

    [Theory]
    [InlineData("https://mydomain.firewalla.net", "https://mydomain.firewalla.net")]
    [InlineData("  https://MyDomain.Firewalla.net/  ", "https://mydomain.firewalla.net")]
    [InlineData("https://mydomain.firewalla.net/#/dashboard?x=1", "https://mydomain.firewalla.net")]
    [InlineData("https://firewalla.net", "https://firewalla.net/api")]
    [InlineData("https://firewalla.net/api/", "https://firewalla.net/api")]
    public void The_address_is_tidied_to_the_one_the_api_lives_at(string typed, string expected) => Assert.Equal(expected, FirewallaGear.CleanUrl(typed).Url);

    [Theory]
    [InlineData("")]
    [InlineData("mydomain.firewalla.net")]
    [InlineData("http://mydomain.firewalla.net")]                 // never over plain HTTP: the token would travel in the clear
    [InlineData("https://me:pw@mydomain.firewalla.net")]
    [InlineData("https://mydomain.firewalla.net:8443")]
    [InlineData("https://evilfirewalla.net")]                      // only Firewalla's own, not a lookalike
    [InlineData("https://firewalla.net.evil.test")]
    [InlineData("https://192.168.1.1")]
    public void An_address_that_is_not_firewallas_own_is_refused(string typed) => Assert.NotNull(FirewallaGear.CleanUrl(typed).Error);

    [Theory]
    [InlineData("")]
    [InlineData("has a space")]
    [InlineData("line\nbreak")]
    public void A_token_that_could_not_go_in_a_header_is_refused(string typed) => Assert.NotNull(FirewallaGear.CleanToken(typed).Error);

    [Fact]
    public void A_token_is_trimmed_and_kept_as_pasted() => Assert.Equal("abc123", FirewallaGear.CleanToken("  abc123 ").Token);

    // ---------- reading the devices ----------

    [Fact]
    public void Only_online_devices_with_a_mac_and_an_ipv4_address_are_listed()
    {
        var read = FirewallaGear.ParseDevices(Devices);
        Assert.Equal(9, read.Listed);                                  // every device it lists, online or not
        Assert.Equal(new[] { "AA:BB:CC:00:00:01", "AA:BB:CC:00:00:02", "AA:BB:CC:00:00:07" }, read.Online.Select(h => h.Mac).ToArray());
        var first = read.Online[0];
        Assert.Equal(("firewalla", "192.168.40.11", "My iPhone", "Apple Inc."), (first.Source, first.Ip, first.Name, first.Vendor));
        Assert.Equal("", read.Online[1].Vendor);                       // no vendor given
    }

    [Fact]
    public void A_long_name_is_cut_and_an_answer_that_is_not_a_list_is_refused()
    {
        var long_ = new string('x', 300);
        var read = FirewallaGear.ParseDevices($$"""[{"id":"AA:BB:CC:00:00:01","ip":"192.168.40.11","name":"{{long_}}","online":true}]""");
        Assert.Equal(100, read.Online[0].Name.Length);
        Assert.Contains("wasn't what BAMF expected", Assert.Throws<InvalidOperationException>(() => FirewallaGear.ParseDevices("""{"error":"nope"}""")).Message);
        Assert.Contains("wasn't what BAMF expected", Assert.Throws<InvalidOperationException>(() => FirewallaGear.ParseDevices("<html>")).Message);
        Assert.Single(FirewallaGear.ParseDevices("""{"results":[{"id":"AA:BB:CC:00:00:01","ip":"192.168.40.11","online":true}]}""").Online);    // a wrapped list is read too
    }

    [Fact]
    public async Task Devices_are_asked_for_with_the_token_in_a_header_and_never_in_the_address()
    {
        using var app = new BamfApp();
        var (g, _, f) = Set(app);
        Assert.Equal(3, (await g.ReadHosts(default)).Count);
        Assert.Equal(new[] { "GET /v2/devices" }, f.Calls);
        Assert.Equal("Token " + Token, f.Auth[0]);
        Assert.Equal("mydomain.firewalla.net", f.Hosts[0]);
    }

    [Fact]
    public async Task The_shared_address_has_its_api_under_slash_api()
    {
        using var app = new BamfApp();
        var (g, store, f) = Set(app);
        store.SetSetting("firewallaUrl", "https://firewalla.net/api");
        await g.ReadHosts(default);
        Assert.Equal(new[] { "GET /api/v2/devices" }, f.Calls);
    }

    [Fact]
    public async Task It_asks_once_per_interval_not_every_minute()
    {
        using var app = new BamfApp();
        var (g, _, f) = Set(app);
        await g.ReadHosts(default);
        await g.ReadHosts(default);
        await g.ReadHosts(default);
        Assert.Single(f.Calls);                                         // the last answer stands between reads
        g.Reset();
        await g.ReadHosts(default);
        Assert.Equal(2, f.Calls.Count);
    }

    [Theory]
    [InlineData(401, "Read Only")]
    [InlineData(403, "refused that token")]
    [InlineData(404, "nothing at that address")]
    [InlineData(429, "slow down")]
    [InlineData(503, "HTTP 503")]
    [InlineData(418, "HTTP 418")]
    public async Task A_failure_says_what_to_do_and_never_repeats_the_token(int status, string says)
    {
        using var app = new BamfApp();
        var (g, _, f) = Set(app);
        f.DevicesStatus = status;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => g.ReadHosts(default));
        Assert.Contains(says, ex.Message);
        Assert.DoesNotContain(Token, ex.Message);
    }

    [Fact]
    public async Task After_a_failure_it_waits_out_the_interval_instead_of_asking_every_minute()
    {
        using var app = new BamfApp();
        var (g, _, f) = Set(app);
        f.DevicesStatus = 500;
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.ReadHosts(default));
        f.DevicesStatus = 200;                                          // it is fine again, but BAMF is not told until the wait is over
        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => g.ReadHosts(default));
        Assert.Contains("HTTP 500", again.Message);
        Assert.Single(f.Calls);
        g.Reset();                                                      // changing the settings starts afresh
        Assert.Equal(3, (await g.ReadHosts(default)).Count);
    }

    [Fact]
    public async Task A_network_that_cannot_be_reached_says_so_without_the_token()
    {
        using var app = new BamfApp();
        var (g, _, f) = Set(app);
        f.Throw = new HttpRequestException("No such host is known");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => g.ReadHosts(default));
        Assert.Contains("Couldn't reach Firewalla", ex.Message);
        Assert.DoesNotContain(Token, ex.Message);
    }

    // ---------- the card's endpoints ----------

    [Fact]
    public async Task The_token_is_never_given_back_or_exported_and_it_takes_an_address_and_token_to_switch_on()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var f = new Fake();
        app.Services.GetRequiredService<FirewallaGear>().Send = f.Answer;

        var start = await c.GetFromJsonAsync<JsonElement>("/api/firewalls");
        var s0 = start.GetProperty("sources")[0];
        Assert.False(s0.GetProperty("configured").GetBoolean());
        Assert.False(s0.GetProperty("on").GetBoolean());
        Assert.Equal("firewalla", start.GetProperty("available")[0].GetProperty("id").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true })).StatusCode);    // nothing to read yet
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "http://mydomain.firewalla.net" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", token = "two words" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", minutes = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "someone-else", url = "https://x.firewalla.net" })).StatusCode);

        var saved = await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net/", token = Token, minutes = 15 });
        var text = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Token, text);
        Assert.Contains("\"hasToken\":true", text);
        Assert.Contains("\"url\":\"https://mydomain.firewalla.net\"", text);
        Assert.Contains("\"minutes\":15", text);
        Assert.Empty(f.Calls);                                          // saving reads nothing

        Assert.DoesNotContain(Token, await c.GetStringAsync("/api/firewalls"));
        Assert.DoesNotContain(Token, await c.GetStringAsync("/api/settings"));
        Assert.DoesNotContain(Token, await c.GetStringAsync("/api/settings/export"));
        Assert.DoesNotContain("firewalla", await c.GetStringAsync("/api/settings/export"));      // not exported at all: it belongs to this site

        var on = await (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(on.GetProperty("sources")[0].GetProperty("on").GetBoolean());
        Assert.False(on.GetProperty("devicesOn").GetBoolean());
        Assert.Equal("waiting", on.GetProperty("sources")[0].GetProperty("state").GetString());
        Assert.Contains("Devices on other networks", on.GetProperty("sources")[0].GetProperty("detail").GetString());
        Assert.Empty(f.Calls);                                          // nothing is read while that switch is off
    }

    [Fact]
    public async Task Removing_it_forgets_the_address_the_token_and_the_switch()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (_, store, _) = Set(app);
        var gone = await (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true })).Content.ReadFromJsonAsync<JsonElement>();
        var s = gone.GetProperty("sources")[0];
        Assert.False(s.GetProperty("configured").GetBoolean());
        Assert.False(s.GetProperty("on").GetBoolean());
        Assert.False(s.GetProperty("hasToken").GetBoolean());
        Assert.Equal("", s.GetProperty("url").GetString());
        Assert.Equal("", store.GetSetting("firewallaToken"));
    }

    [Fact]
    public async Task Test_connection_counts_boxes_and_devices_uses_the_saved_login_when_none_is_typed_and_saves_nothing()
    {
        using var app = new BamfApp();
        LanWatch.Api.FirewallEndpoints.ForgetLastTest();          // the limit of one every ten seconds is shared by every test that tries a login
        var c = app.Client();
        var f = new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;

        var typed = await c.PostAsJsonAsync("/api/firewalls/test", new { id = "firewalla", url = "https://other.firewalla.net", token = "typed-token" });
        var d = await typed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(typed.IsSuccessStatusCode, d.ToString());
        Assert.Equal(1, d.GetProperty("boxes").GetInt32());
        Assert.Equal("My Firewalla", d.GetProperty("boxNames")[0].GetString());
        Assert.Equal(9, d.GetProperty("devices").GetInt32());
        Assert.Equal(3, d.GetProperty("online").GetInt32());
        Assert.Equal(new[] { "GET /v2/boxes", "GET /v2/devices" }, f.Calls);
        Assert.All(f.Auth, a => Assert.Equal("Token typed-token", a));
        Assert.Equal("", g.Url);                                        // trying it saved nothing
        Assert.Equal("", g.Token);

        Assert.Equal((HttpStatusCode)429, (await c.PostAsJsonAsync("/api/firewalls/test", new { id = "firewalla" })).StatusCode);   // once every ten seconds
    }

    [Fact]
    public async Task Test_connection_with_nothing_to_try_or_a_refused_token_says_what_to_do()
    {
        using var app = new BamfApp();
        var (g, _, f) = Set(app, on: false);
        var none = await g.Test("https://mydomain.firewalla.net", null, default);
        Assert.Equal(1, none.Boxes);                                    // the saved token is used when none is typed
        f.BoxesStatus = 401;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => g.Test(null, null, default));
        Assert.Contains("Read Only", ex.Message);
        Assert.Contains("address", (await Assert.ThrowsAsync<InvalidOperationException>(() => g.Test("http://nope", "t", default))).Message);
    }

    // ---------- what BAMF does with it ----------

    private static async Task<HttpClient> Ready(BamfApp app, Fake f)
    {
        var c = app.Client();
        app.Services.GetRequiredService<FirewallaGear>().Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token });
        return c;
    }

    [Fact]
    public async Task A_network_read_from_the_gateway_gets_the_devices_firewalla_lists_online_on_it_and_nothing_else()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var f = new Fake();
        var c = await Ready(app, f);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        Assert.Empty(f.Calls);                                          // the other switch is still off

        var res = await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Net } });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var found = store.GetAll().Where(h => h.Subnet == Net).OrderBy(h => h.Ip).ToList();
        Assert.Equal(new[] { "AA:BB:CC:00:00:01", "AA:BB:CC:00:00:02", "AA:BB:CC:00:00:07" }, found.Select(h => h.Mac).ToArray());
        Assert.Equal("Apple Inc.", found[0].Vendor);
        Assert.All(found, h => Assert.True(h.Online));
        Assert.DoesNotContain(store.GetAll(), h => h.Mac == "AA:BB:CC:00:00:03");          // offline on Firewalla's side: not added

        var src = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("ok", src.GetProperty("state").GetString());
        Assert.Contains("3 online devices", src.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_device_on_a_network_that_was_not_chosen_is_left_alone()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var f = new Fake { DevicesBody = """[{"id":"AA:BB:CC:00:00:09","ip":"10.77.0.5","name":"Elsewhere","online":true}]""" };
        var c = await Ready(app, f);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Net } });
        Assert.DoesNotContain(store.GetAll(), h => h.Mac == "AA:BB:CC:00:00:09");
    }

    [Fact]
    public async Task A_failed_read_shows_its_reason_and_does_not_say_every_device_left()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var f = new Fake();
        var c = await Ready(app, f);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Net } });
        Assert.Equal(3, store.GetAll().Count(h => h.Subnet == Net && h.Online));

        f.DevicesStatus = 401;
        var gear = app.Services.GetRequiredService<NetworkGear>();
        app.Services.GetRequiredService<FirewallaGear>().Reset();
        await gear.Refresh(true, default);
        var src = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("error", src.GetProperty("state").GetString());
        Assert.Contains("Read Only", src.GetProperty("detail").GetString());
        Assert.Equal(3, store.GetAll().Count(h => h.Subnet == Net && h.Online));            // a read that got nothing is no reason to mark them offline
    }

    [Fact]
    public async Task Switched_off_it_is_never_asked_and_it_is_listed_with_the_other_calls_out_only_while_on()
    {
        using var app = new BamfApp();
        var f = new Fake();
        var c = await Ready(app, f);
        await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Net } });
        Assert.Empty(f.Calls);                                          // saved, but off

        Assert.DoesNotContain("its cloud service", await c.GetStringAsync("/api/connections"));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        var items = (await c.GetFromJsonAsync<JsonElement>("/api/connections")).GetProperty("items").EnumerateArray().ToList();
        var item = items.First(i => i.GetProperty("id").GetString() == "firewall:firewalla");
        Assert.Equal("Calls out to the internet", item.GetProperty("group").GetString());
        Assert.Equal("Firewalla (its cloud service)", item.GetProperty("name").GetString());
        Assert.NotEmpty(f.Calls);

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = false });
        Assert.DoesNotContain("its cloud service", await c.GetStringAsync("/api/connections"));
    }
}
