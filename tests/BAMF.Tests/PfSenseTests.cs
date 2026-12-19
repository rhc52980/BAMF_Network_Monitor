using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// pfSense under Settings → Your network → Firewalls, read through the pfSense REST API package: the address and key it takes, the devices in
/// its ARP table, a key that is never shown again, and above all a failure that is waited out, because pfSense's login protection blocks an
/// address that keeps sending a wrong key. The firewall is played by a stand-in built on the package's documented answer; nothing here has
/// talked to a real pfSense.
/// </summary>
[Collection("Endpoints")]
public class PfSenseTests
{
    private const string Net = "192.168.10.0/24";
    private const string Key = "PF-KEY-ABC123";

    private const string Arp = """
        {"code":200,"status":"ok","response_id":"SUCCESS","message":"","data":[
          {"hostname":"tv.lan","ip_address":"192.168.10.51","mac_address":"dd:00:00:00:00:51","interface":"opt1","type":"ethernet","permanent":false,"dnsresolve":"tv.lan","expires":"1177 seconds"},
          {"hostname":"","ip_address":"192.168.10.52","mac_address":"DD:00:00:00:00:52","interface":"opt1","type":"ethernet","permanent":false,"dnsresolve":"","expires":"900 seconds"},
          {"hostname":"gone","ip_address":"192.168.10.53","mac_address":"(incomplete)","interface":"opt1","type":"ethernet","permanent":false},
          {"hostname":"v6","ip_address":"fe80::1","mac_address":"dd:00:00:00:00:54","interface":"opt1","type":"ethernet","permanent":false},
          {"hostname":"fw","ip_address":"192.168.10.1","mac_address":"dd:00:00:00:00:01","interface":"opt1","type":"ethernet","permanent":true}
        ]}
        """;

    private sealed class Fake
    {
        public readonly List<string> Calls = new();
        public readonly List<string?> Keys = new();
        public int Status = 200;
        public string Body = Arp;
        public Exception? Throw;

        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            Calls.Add(req.RequestUri!.PathAndQuery);
            Keys.Add(req.Headers.TryGetValues("X-API-Key", out var k) ? k.First() : null);
            if (Throw is not null) throw Throw;
            return Task.FromResult((Status, Status == 200 ? Body : "{}"));
        }
    }

    private static (HttpClient C, Fake F, HostStore Store, NetworkGear Gear, PfSenseGear Pf) Ready(BamfApp app)
    {
        LanWatch.Api.FirewallEndpoints.ForgetLastTest();
        var f = new Fake();
        var pf = app.Services.GetRequiredService<PfSenseGear>();
        pf.Send = f.Answer;
        return (app.Client(), f, app.Services.GetRequiredService<HostStore>(), app.Services.GetRequiredService<NetworkGear>(), pf);
    }

    private static async Task<JsonElement> Source(HttpClient c) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources").EnumerateArray().First(s => s.GetProperty("id").GetString() == "pfsense");

    // ---------- the address and the key ----------

    [Theory]
    [InlineData("https://192.168.1.1", "https://192.168.1.1")]
    [InlineData("  https://pfsense.lan:8443/  ", "https://pfsense.lan:8443")]
    [InlineData("https://192.168.1.1/index.php#x", "https://192.168.1.1")]
    public void The_address_is_tidied_to_the_firewalls_own(string typed, string expected) => Assert.Equal(expected, PfSenseGear.CleanUrl(typed).Url);

    [Theory]
    [InlineData("")]
    [InlineData("192.168.1.1")]
    [InlineData("ftp://192.168.1.1")]
    [InlineData("https://admin:pw@192.168.1.1")]
    public void An_address_that_cannot_be_used_is_refused_and_a_login_in_it_is_not_kept(string typed) => Assert.NotNull(PfSenseGear.CleanUrl(typed).Error);

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("line\nbreak")]
    public void A_key_that_could_not_go_in_a_header_is_refused(string typed) => Assert.NotNull(PfSenseGear.CleanKey(typed).Error);

    // ---------- the ARP table ----------

    [Fact]
    public void Devices_are_the_entries_with_a_real_mac_and_an_ipv4_address()
    {
        var (hosts, listed) = PfSenseGear.ParseArp(Arp);
        Assert.Equal(5, listed);
        Assert.Equal(new[] { "DD:00:00:00:00:51", "DD:00:00:00:00:52", "DD:00:00:00:00:01" }, hosts.Select(h => h.Mac).ToArray());     // not "(incomplete)", not an IPv6 one
        Assert.Equal(("pfsense", "192.168.10.51", "tv"), (hosts[0].Source, hosts[0].Ip, hosts[0].Name));                             // a domain is dropped
        Assert.Equal("", hosts[1].Name);
        Assert.All(hosts, h => Assert.Equal("", h.Vendor));                                                                            // BAMF's own list names the maker
    }

    [Fact]
    public void A_bare_list_is_read_too_and_anything_else_is_refused_in_plain_words()
    {
        Assert.Single(PfSenseGear.ParseArp("""[{"ip_address":"192.168.10.5","mac_address":"dd:00:00:00:00:05"}]""").Hosts);
        Assert.Contains("wasn't what BAMF expected", Assert.Throws<InvalidOperationException>(() => PfSenseGear.ParseArp("""{"code":200,"data":{"not":"a list"}}""")).Message);
        Assert.Contains("REST API package", Assert.Throws<InvalidOperationException>(() => PfSenseGear.ParseArp("<html>pfSense login</html>")).Message);
    }

    [Fact]
    public async Task The_key_goes_in_a_header_and_never_in_the_address_and_the_table_is_asked_for_once_in_a_while()
    {
        using var app = new BamfApp();
        var (c, f, store, _, pf) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = Key });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });
        store.SetSetting("gearVlans", "true");
        Assert.Equal(3, (await pf.ReadHosts(default)).Count);
        await pf.ReadHosts(default);
        Assert.Equal(new[] { "/api/v2/diagnostics/arp_table" }, f.Calls.ToArray());           // a second ask within the moment is answered from memory
        Assert.Equal(Key, f.Keys[0]);
    }

    // ---------- a failure is waited out ----------

    [Theory]
    [InlineData(401, "ARP table", "15 minutes")]
    [InlineData(403, "refused that API key", "login protection")]
    [InlineData(404, "REST API package", "community add-on")]
    [InlineData(429, "slow down", "later")]
    [InlineData(503, "HTTP 503", "later")]
    public async Task A_failure_says_what_to_do_never_repeats_the_key_and_is_not_tried_again_straight_away(int status, string says, string alsoSays)
    {
        using var app = new BamfApp();
        var (c, f, _, _, pf) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = Key });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });
        f.Status = status;
        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => pf.ReadHosts(default));         // a refusal is a kind of failure
        Assert.Contains(says, ex.Message);
        Assert.Contains(alsoSays, ex.Message);
        Assert.DoesNotContain(Key, ex.Message);
        var calls = f.Calls.Count;

        f.Status = 200;                                                                       // it is fine again, but a refused key must not be retried every minute
        for (var i = 0; i < 3; i++) await Assert.ThrowsAnyAsync<InvalidOperationException>(() => pf.ReadHosts(default));
        Assert.Equal(calls, f.Calls.Count);
        pf.Reset();                                                                           // a new address or key starts afresh
        Assert.Equal(3, (await pf.ReadHosts(default)).Count);
    }

    [Fact]
    public async Task A_firewall_that_cannot_be_reached_says_so_in_plain_words()
    {
        using var app = new BamfApp();
        var (c, f, _, _, pf) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = Key });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });
        f.Throw = new HttpRequestException("No route to host");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => pf.ReadHosts(default));
        Assert.Contains("Couldn't reach pfSense: No route to host", ex.Message);
    }

    // ---------- the card's endpoints ----------

    [Fact]
    public async Task The_key_is_never_given_back_or_exported_and_it_takes_an_address_and_a_key_to_switch_on()
    {
        using var app = new BamfApp();
        var (c, f, store, _, _) = Ready(app);
        var start = await Source(c);
        Assert.False(start.GetProperty("configured").GetBoolean());
        Assert.False(start.GetProperty("on").GetBoolean());
        Assert.Contains((await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("available").EnumerateArray(), a => a.GetProperty("id").GetString() == "pfsense");

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "192.168.1.1" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", key = "two words" })).StatusCode);

        var saved = await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1/", key = Key, verify = true });
        var text = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Key, text);
        var s = await Source(c);
        Assert.Equal(("https://192.168.1.1", true, false, true), (s.GetProperty("url").GetString(), s.GetProperty("hasKey").GetBoolean(), s.GetProperty("on").GetBoolean(), s.GetProperty("verify").GetBoolean()));
        Assert.Empty(f.Calls);                                                                // saving reads nothing
        foreach (var url in new[] { "/api/firewalls", "/api/settings", "/api/settings/export", "/api/gear" })
            Assert.DoesNotContain(Key, await c.GetStringAsync(url));
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true })).StatusCode);
        var on = await Source(c);
        Assert.Equal("waiting", on.GetProperty("state").GetString());
        Assert.Contains("Devices on other networks", on.GetProperty("detail").GetString());
        Assert.Empty(f.Calls);                                                                // nothing is read while that switch is off
    }

    [Fact]
    public async Task Removing_it_forgets_the_address_the_key_and_the_switch()
    {
        using var app = new BamfApp();
        var (c, _, store, _, _) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = Key });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", remove = true });
        var s = await Source(c);
        Assert.False(s.GetProperty("configured").GetBoolean());
        Assert.False(s.GetProperty("hasKey").GetBoolean());
        Assert.Equal("", store.GetSetting("firewallPfKey"));
    }

    [Fact]
    public async Task Test_connection_counts_entries_and_devices_uses_the_saved_key_where_none_is_typed_saves_nothing_and_is_limited()
    {
        using var app = new BamfApp();
        var (c, f, store, _, _) = Ready(app);
        var typed = await c.PostAsJsonAsync("/api/firewalls/test", new { id = "pfsense", url = "https://10.0.0.1", key = "typed-key" });
        var d = await typed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(typed.IsSuccessStatusCode, d.ToString());
        Assert.Equal((5, 3), (d.GetProperty("entries").GetInt32(), d.GetProperty("devices").GetInt32()));
        Assert.Equal("typed-key", f.Keys[0]);
        Assert.Equal("", store.GetSetting("firewallPfUrl") ?? "");                            // trying it saved nothing
        Assert.Equal("", store.GetSetting("firewallPfKey") ?? "");
        Assert.Equal((HttpStatusCode)429, (await c.PostAsJsonAsync("/api/firewalls/test", new { id = "pfsense" })).StatusCode);
    }

    [Fact]
    public async Task Test_connection_says_what_to_do_with_nothing_to_try_or_a_refused_key_and_does_not_make_BAMF_wait()
    {
        using var app = new BamfApp();
        var (c, f, store, _, pf) = Ready(app);
        var none = await c.PostAsJsonAsync("/api/firewalls/test", new { id = "pfsense" });
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Contains("address", await none.Content.ReadAsStringAsync());

        LanWatch.Api.FirewallEndpoints.ForgetLastTest();
        store.SetSetting("firewallPfUrl", "https://192.168.1.1"); store.SetSetting("firewallPfKey", Key); store.SetSetting("firewallPfOn", "true");
        f.Status = 401;
        var refused = await c.PostAsJsonAsync("/api/firewalls/test", new { id = "pfsense" });
        var text = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("refused that API key", text);
        Assert.DoesNotContain(Key, text);

        f.Status = 200;                                                                       // trying a login by hand doesn't start the 15 minutes the reader waits
        Assert.Equal(3, (await pf.ReadHosts(default)).Count);
    }

    // ---------- the login from Router import ----------

    [Fact]
    public async Task A_login_in_appsettings_is_used_and_shown_as_such_until_one_is_saved_and_then_the_saved_one_wins()
    {
        using var app = new BamfApp(settings: new()
        {
            ["Bamf:RouterImport:Kind"] = "pfsense", ["Bamf:RouterImport:Url"] = "https://fw.test", ["Bamf:RouterImport:ApiKey"] = "filekey",
        });
        var (c, _, _, _, pf) = Ready(app);
        Assert.Equal("https://fw.test", pf.Current()!.Url);
        var file = await Source(c);
        Assert.True(file.GetProperty("fromRouterImport").GetBoolean());
        Assert.True(file.GetProperty("configured").GetBoolean());
        Assert.True(file.GetProperty("on").GetBoolean());
        Assert.DoesNotContain("filekey", await c.GetStringAsync("/api/firewalls"));

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = Key });
        Assert.Null(pf.Current());                                                            // saved but not switched on: nothing is read
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });
        Assert.Equal(("https://192.168.1.1", Key), (pf.Current()!.Url, pf.Current()!.Key));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", remove = true });
        Assert.Equal("https://fw.test", pf.Current()!.Url);
    }

    // ---------- what BAMF does with it ----------

    [Fact]
    public async Task A_network_read_from_the_gateway_gets_the_devices_in_the_arp_table_and_only_while_on()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, _) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = Key });
        await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Net } });
        Assert.Empty(f.Calls);                                                                // saved, not on

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });
        var found = store.GetAll().Where(h => h.Subnet == Net).OrderBy(h => h.Ip).ToList();
        Assert.Equal(new[] { "192.168.10.1", "192.168.10.51", "192.168.10.52" }, found.Select(h => h.Ip).ToArray());
        Assert.Equal("tv", found.First(h => h.Ip == "192.168.10.51").Hostname);
        var s = await Source(c);
        Assert.Equal("ok", s.GetProperty("state").GetString());
        Assert.Contains("3 online devices", s.GetProperty("detail").GetString());

        var before = f.Calls.Count;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = false });
        await gear.Refresh(true, default);
        Assert.Equal(before, f.Calls.Count);                                                  // off again: not asked
    }

    [Fact]
    public async Task A_failed_read_shows_its_reason_and_does_not_say_every_device_left_and_it_is_listed_with_what_BAMF_reads()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, pf) = Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = Key });
        await c.PostAsJsonAsync("/api/settings/gear", new { vlans = true, vlanNetworks = new[] { Net } });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });
        Assert.Equal(3, store.GetAll().Count(h => h.Subnet == Net && h.Online));

        f.Status = 401; pf.Reset();
        await gear.Refresh(true, default);
        var s = await Source(c);
        Assert.Equal("error", s.GetProperty("state").GetString());
        Assert.Contains("ARP table", s.GetProperty("detail").GetString());
        Assert.Equal(3, store.GetAll().Count(h => h.Subnet == Net && h.Online));              // a read that got nothing is no reason to mark them offline

        var items = (await c.GetFromJsonAsync<JsonElement>("/api/connections")).GetProperty("items").EnumerateArray().ToList();
        var item = items.First(i => i.GetProperty("id").GetString() == "firewall:pfsense");
        Assert.Equal("Reads from", item.GetProperty("group").GetString());                    // it is on your own network, not out on the internet
        Assert.Equal("pfSense", item.GetProperty("name").GetString());
    }
}
