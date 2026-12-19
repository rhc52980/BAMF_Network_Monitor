using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// OPNsense under Settings → Your network → Firewalls: the login saved there is used ahead of the one Router import has in
/// appsettings.json, it is off until switched on, the key and secret are never shown again, and what it reads goes where it
/// always has (devices on other networks, gateway events). The firewall is played by a stand-in.
/// </summary>
[Collection("Endpoints")]
public class OpnSenseCardTests
{
    private const string Net = "192.168.10.0/24";
    private const string Key = "KEY-ABC123", Secret = "SECRET-XYZ789";

    private sealed class FakeOpn : HttpMessageHandler
    {
        public readonly List<string> Calls = new();
        public string? Auth;
        public int ArpStatus = 200, GatewayStatus = 200;
        public string Arp = """[{"mac":"dd:00:00:00:00:51","ip":"192.168.10.51","hostname":"tv.lan","manufacturer":"LG"},{"mac":"dd:00:00:00:00:52","ip":"192.168.10.52","hostname":"","manufacturer":""}]""";
        public string Gateways = """{"items":[{"name":"WAN_DHCP","address":"203.0.113.5","status":"none"},{"name":"WAN2","address":"198.51.100.9","status":"none"}]}""";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Auth = req.Headers.Authorization?.ToString();
            Calls.Add(req.Method + " " + req.RequestUri!.AbsolutePath);
            return Task.FromResult(req.RequestUri.AbsolutePath switch
            {
                "/api/diagnostics/interface/getArp" => new HttpResponseMessage((HttpStatusCode)ArpStatus) { Content = new StringContent(ArpStatus == 200 ? Arp : "{}") },
                "/api/routes/gateway/status" => new HttpResponseMessage((HttpStatusCode)GatewayStatus) { Content = new StringContent(GatewayStatus == 200 ? Gateways : "{}") },
                "/api/ids/service/queryAlerts" => new HttpResponseMessage { Content = new StringContent("""{"rows":[],"total":0}""") },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }
    }

    private static (HttpClient C, FakeOpn F, HostStore Store, NetworkGear Gear) Ready(BamfApp app)
    {
        LanWatch.Api.FirewallEndpoints.ForgetLastTest();
        var f = new FakeOpn();
        var gear = app.Services.GetRequiredService<NetworkGear>();
        gear.Opn.Handler = f;
        return (app.Client(), f, app.Services.GetRequiredService<HostStore>(), gear);
    }

    private static async Task<JsonElement> Opn(HttpClient c) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources").EnumerateArray().First(s => s.GetProperty("id").GetString() == "opnsense");

    // ---------- the address and the login ----------

    [Theory]
    [InlineData("https://192.168.1.1", "https://192.168.1.1")]
    [InlineData("  http://opnsense.lan:8443/  ", "http://opnsense.lan:8443")]
    [InlineData("https://192.168.1.1/ui/core/firmware#status", "https://192.168.1.1")]
    public void The_address_is_tidied_to_the_firewalls_own(string typed, string expected) => Assert.Equal(expected, OpnSenseGear.CleanUrl(typed).Url);

    [Theory]
    [InlineData("")]
    [InlineData("192.168.1.1")]
    [InlineData("ftp://192.168.1.1")]
    [InlineData("https://me:pw@192.168.1.1")]
    public void An_address_that_cannot_be_used_is_refused_and_a_login_in_it_is_not_kept(string typed) => Assert.NotNull(OpnSenseGear.CleanUrl(typed).Error);

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("line\nbreak")]
    public void A_key_or_secret_that_could_not_go_in_a_header_is_refused(string typed) => Assert.NotNull(OpnSenseGear.CleanLogin(typed, "key").Error);

    // ---------- the card's endpoints ----------

    [Fact]
    public async Task The_secret_is_never_given_back_or_exported_and_it_takes_an_address_a_key_and_a_secret_to_switch_on()
    {
        using var app = new BamfApp();
        var (c, f, store, _) = Ready(app);
        var start = await Opn(c);
        Assert.False(start.GetProperty("configured").GetBoolean());
        Assert.False(start.GetProperty("on").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", on = true })).StatusCode);        // nothing to read yet
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", url = "192.168.1.1" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", key = "has space" })).StatusCode);

        var saved = await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", url = "https://192.168.1.1/", key = Key, secret = Secret, verify = true });
        var text = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Key, text);
        Assert.DoesNotContain(Secret, text);
        Assert.Contains("\"url\":\"https://192.168.1.1\"", text);
        var s = await Opn(c);
        Assert.True(s.GetProperty("configured").GetBoolean());
        Assert.False(s.GetProperty("on").GetBoolean());                                        // saved is not on
        Assert.True(s.GetProperty("hasKey").GetBoolean());
        Assert.True(s.GetProperty("hasSecret").GetBoolean());
        Assert.True(s.GetProperty("verify").GetBoolean());
        Assert.Empty(f.Calls);                                                                  // saving reads nothing

        foreach (var url in new[] { "/api/firewalls", "/api/settings", "/api/settings/export", "/api/gear" })
        {
            var body = await c.GetStringAsync(url);
            Assert.DoesNotContain(Key, body);
            Assert.DoesNotContain(Secret, body);
        }
        Assert.DoesNotContain("opnsense", (await c.GetStringAsync("/api/settings/export")).ToLowerInvariant().Replace("firewallopn", ""));        // not exported at all

        var on = await Opn(c);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", on = true })).StatusCode);
        on = await Opn(c);
        Assert.True(on.GetProperty("on").GetBoolean());
        Assert.Equal("waiting", on.GetProperty("state").GetString());
        Assert.Contains("Devices on other networks or Gateway events", on.GetProperty("detail").GetString());
        Assert.Empty(f.Calls);                                                                  // nothing is read while those features are off
        Assert.Equal("true", store.GetSetting("firewallOpnOn"));
    }

    [Fact]
    public async Task Removing_it_forgets_the_address_the_key_the_secret_and_the_switch()
    {
        using var app = new BamfApp();
        var (c, _, store, _) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", url = "https://192.168.1.1", key = Key, secret = Secret });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", on = true });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", remove = true });
        var s = await Opn(c);
        Assert.False(s.GetProperty("configured").GetBoolean());
        Assert.False(s.GetProperty("on").GetBoolean());
        Assert.False(s.GetProperty("hasKey").GetBoolean());
        Assert.False(s.GetProperty("hasSecret").GetBoolean());
        Assert.Equal("", store.GetSetting("firewallOpnKey"));
        Assert.Equal("", store.GetSetting("firewallOpnSecret"));
    }

    // ---------- which login is used ----------

    [Fact]
    public async Task A_login_in_appsettings_is_used_and_shown_as_such_until_one_is_saved_here_and_then_the_saved_one_wins()
    {
        using var app = new BamfApp(settings: new()
        {
            ["Bamf:RouterImport:Kind"] = "opnsense", ["Bamf:RouterImport:Url"] = "https://fw.test", ["Bamf:RouterImport:ApiKey"] = "filekey", ["Bamf:RouterImport:ApiSecret"] = "filesecret",
        });
        var (c, _, _, gear) = Ready(app);
        Assert.Equal("https://fw.test", gear.OpnSenseSettings()!.Url);
        var file = await Opn(c);
        Assert.True(file.GetProperty("fromRouterImport").GetBoolean());
        Assert.True(file.GetProperty("configured").GetBoolean());
        Assert.True(file.GetProperty("on").GetBoolean());
        Assert.DoesNotContain("filesecret", await c.GetStringAsync("/api/firewalls"));

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", url = "https://192.168.1.1", key = Key, secret = Secret });
        Assert.Null(gear.OpnSenseSettings());                                                  // saved but not switched on: nothing is read
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", on = true });
        var now = gear.OpnSenseSettings()!;
        Assert.Equal(("https://192.168.1.1", Key, Secret, false), (now.Url, now.Key, now.Secret, now.Verify));
        Assert.False((await Opn(c)).GetProperty("fromRouterImport").GetBoolean());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", remove = true });
        Assert.Equal("https://fw.test", gear.OpnSenseSettings()!.Url);                          // the file's login is there again
    }

    // ---------- what is read ----------

    [Fact]
    public async Task A_network_read_from_the_gateway_gets_the_devices_in_its_arp_table_with_the_saved_login_and_only_while_on()
    {
        using var app = new BamfApp();
        var (c, f, store, _) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", url = "https://192.168.1.1", key = Key, secret = Secret });
        await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Net } });
        Assert.Empty(f.Calls);                                                                  // saved, not on

        var on = await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", on = true });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        var found = store.GetAll().Where(h => h.Subnet == Net).OrderBy(h => h.Ip).ToList();
        Assert.Equal(new[] { "192.168.10.51", "192.168.10.52" }, found.Select(h => h.Ip).ToArray());
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Key + ":" + Secret)), f.Auth);
        var s = await Opn(c);
        Assert.Equal("ok", s.GetProperty("state").GetString());
        Assert.Contains("2 ARP entries", s.GetProperty("detail").GetString());

        f.Calls.Clear();
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "opnsense", on = false });
        await app.Services.GetRequiredService<NetworkGear>().Refresh(true, default);
        Assert.Empty(f.Calls);                                                                  // off again: not asked
    }

    // ---------- trying it ----------

    [Fact]
    public async Task Test_connection_counts_devices_and_connections_uses_the_saved_login_where_none_is_typed_and_saves_nothing()
    {
        using var app = new BamfApp();
        var (c, f, store, _) = Ready(app);
        var typed = await c.PostAsJsonAsync("/api/firewalls/test", new { id = "opnsense", url = "https://10.0.0.1", key = "typed-key", secret = "typed-secret" });
        var d = await typed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(typed.IsSuccessStatusCode, d.ToString());
        Assert.Equal(2, d.GetProperty("hosts").GetInt32());
        Assert.Equal(2, d.GetProperty("gateways").GetInt32());
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("typed-key:typed-secret")), f.Auth);
        Assert.Equal("", store.GetSetting("firewallOpnUrl") ?? "");                           // trying it saved nothing
        Assert.Equal("", store.GetSetting("firewallOpnKey") ?? "");
    }

    [Fact]
    public async Task Test_connection_says_what_to_do_when_there_is_nothing_to_try_or_the_key_is_refused()
    {
        using var app = new BamfApp();
        var (c, f, store, _) = Ready(app);
        var none = await c.PostAsJsonAsync("/api/firewalls/test", new { id = "opnsense" });
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Contains("address", await none.Content.ReadAsStringAsync());

        LanWatch.Api.FirewallEndpoints.ForgetLastTest();
        store.SetSetting("firewallOpnUrl", "https://192.168.1.1"); store.SetSetting("firewallOpnKey", Key); store.SetSetting("firewallOpnSecret", Secret);
        f.ArpStatus = 401;
        var refused = await c.PostAsJsonAsync("/api/firewalls/test", new { id = "opnsense" });
        var text = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("refused the API key", text);
        Assert.DoesNotContain(Secret, text);
        Assert.Equal((HttpStatusCode)429, (await c.PostAsJsonAsync("/api/firewalls/test", new { id = "opnsense" })).StatusCode);       // once every ten seconds
    }

    [Fact]
    public async Task A_firewall_with_no_gateway_api_still_tests_fine()
    {
        using var app = new BamfApp();
        var (_, f, _, gear) = Ready(app);
        f.GatewayStatus = 404;
        var r = await gear.Opn.Test(new OpnSenseGear.Settings("https://192.168.1.1", Key, Secret, false), default);
        Assert.Equal((2, 0), (r.Hosts, r.Gateways));
    }
}
