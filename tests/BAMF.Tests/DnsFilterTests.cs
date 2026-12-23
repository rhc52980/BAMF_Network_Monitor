using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>The Pi-hole, AdGuard Home and NextDNS reader: who asked how much and what was blocked, a login that is closed again, and a password or key that is never shown.</summary>
[Collection("Endpoints")]
public class DnsFilterTests
{
    private sealed class Fake
    {
        public readonly List<string> Calls = new();
        public readonly List<string?> Sids = new();
        public readonly List<string?> Logins = new();
        public string? LoginBody;
        public int AuthStatus = 200;
        public int StatsStatus = 200;
        public int TopDomainsStatus = 200;
        public readonly List<string?> Keys = new();
        public int NextDnsStatus = 200;
        public int DeviceStatusStatus = 200;     // what a status request for one device answers
        public string? NextDnsBody;      // when set, what every NextDNS call answers

        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            var path = req.RequestUri!.PathAndQuery;
            Calls.Add(req.Method + " " + path);
            Sids.Add(req.Headers.TryGetValues("sid", out var s) ? s.First() : null);
            Keys.Add(req.Headers.TryGetValues("X-Api-Key", out var k) ? k.First() : null);
            if (req.RequestUri!.Host == "api.nextdns.io")
            {
                if (NextDnsStatus != 200) return Task.FromResult((NextDnsStatus, "{}"));
                if (NextDnsBody is not null) return Task.FromResult((200, NextDnsBody));
                if (path.Contains("/analytics/status") && path.Contains("device="))
                {
                    if (DeviceStatusStatus != 200) return Task.FromResult((DeviceStatusStatus, "{}"));
                    var blockedFor = path.Contains("device=AB12C") ? 120 : path.Contains("device=8TD1G") ? 30 : 5;
                    return Task.FromResult((200, "{\"data\":[{\"status\":\"default\",\"queries\":700},{\"status\":\"blocked\",\"queries\":" + blockedFor + "}]}"));
                }
                if (path.Contains("/analytics/status")) return Task.FromResult((200, """{"data":[{"status":"default","queries":1842},{"status":"blocked","queries":246},{"status":"allowed","queries":37}]}"""));
                if (path.Contains("/analytics/devices")) return Task.FromResult((200, """{"data":[{"id":"8TD1G","name":"Kitchen tablet","queries":614},{"id":"AB12C","name":"living-room-tv","queries":900},{"id":"__UNIDENTIFIED__","queries":82}]}"""));
                if (path.Contains("/logs")) return Task.FromResult((200, """{"data":[{"domain":"ads.example.com","status":"blocked","reasons":[{"id":"denylist","name":"Denylist"}],"device":{"id":"AB12C","name":"living-room-tv","localIp":"192.168.2.40"}},{"domain":"ads.example.com","status":"blocked","reasons":[{"id":"denylist","name":"Denylist"}],"device":{"id":"AB12C","localIp":"192.168.2.40"}},{"domain":"track.example.net","status":"blocked","reasons":[{"id":"nextdns-recommended","name":"NextDNS Ads & Trackers Blocklist"}],"device":{"id":"8TD1G","name":"Kitchen tablet"}},{"domain":"odd.example.org","status":"blocked","reasons":[]}]}"""));
                return Task.FromResult((404, ""));
            }
            Logins.Add(req.Headers.Authorization is { } a ? Encoding.UTF8.GetString(Convert.FromBase64String(a.Parameter!)) : null);
            if (path == "/api/auth" && req.Method == HttpMethod.Post)
            {
                LoginBody = req.Content!.ReadAsStringAsync().Result;
                return Task.FromResult((AuthStatus, AuthStatus == 200 ? """{"session":{"valid":true,"sid":"SID123","validity":300}}""" : "{}"));
            }
            if (path == "/api/auth") return Task.FromResult((204, ""));
            if (StatsStatus != 200) return Task.FromResult((StatsStatus, "{}"));
            if (path == "/api/stats/summary") return Task.FromResult((200, """{"queries":{"total":1000,"blocked":250,"percent_blocked":25.0}}"""));
            if (path.StartsWith("/api/stats/top_domains")) return Task.FromResult((TopDomainsStatus, """{"domains":[{"domain":"ads.example.com","count":120},{"domain":"track.example.net","count":30}]}"""));
            if (path.StartsWith("/api/stats/top_clients?blocked=true")) return Task.FromResult((200, """{"clients":[{"name":"tv","ip":"192.168.2.40","count":200}]}"""));
            if (path.StartsWith("/api/stats/top_clients")) return Task.FromResult((200, """{"clients":[{"name":"tv","ip":"192.168.2.40","count":600},{"name":"","ip":"192.168.2.41","count":400}]}"""));
            if (path == "/control/stats") return Task.FromResult((200, """{"num_dns_queries":2000,"num_blocked_filtering":500,"top_clients":[{"192.168.2.50":900},{"192.168.2.51":1100}],"top_blocked_domains":[{"ads.example.com":300},{"track.example.net":120}]}"""));
            if (path.StartsWith("/control/querylog")) return Task.FromResult((200, """{"data":[{"client":"192.168.2.51"},{"client":"192.168.2.51"},{"client":"192.168.2.50"}]}"""));
            return Task.FromResult((404, ""));
        }
    }

    private static (DnsFilterReader R, HostStore Store, Fake F) Set(BamfApp app, string provider = "pihole", string secret = "app-pass", string user = "")
    {
        var r = app.Services.GetRequiredService<DnsFilterReader>();
        var store = app.Services.GetRequiredService<HostStore>();
        var f = new Fake();
        r.Send = f.Answer;
        store.SetSetting("dnsFilter", provider);
        store.SetSetting("dnsFilterUrl", "http://pi.test");
        store.SetSetting("dnsFilterUser", user);
        store.SetSetting("dnsFilterSecret", secret);
        return (r, store, f);
    }

    private static (DnsFilterReader R, HostStore Store, Fake F) SetNextDns(BamfApp app, string key = "KEY123")
    {
        var r = app.Services.GetRequiredService<DnsFilterReader>();
        var store = app.Services.GetRequiredService<HostStore>();
        var f = new Fake();
        r.Send = f.Answer;
        store.SetSetting("dnsFilter", "nextdns");
        store.SetSetting("dnsFilterProfile", "c2ke6y");
        store.SetSetting("dnsFilterSecret", key);
        store.SetSetting("dnsFilterUrl", "");
        return (r, store, f);
    }

    [Theory]
    [InlineData("http://192.168.2.5", "http://192.168.2.5")]
    [InlineData("http://192.168.2.5/admin/", "http://192.168.2.5")]
    [InlineData("  https://pi.hole:8443/  ", "https://pi.hole:8443")]
    public void The_address_is_tidied(string typed, string expected) => Assert.Equal(expected, DnsFilterReader.CleanUrl(typed).Url);

    [Theory]
    [InlineData("pi.hole")]
    [InlineData("ftp://pi.hole")]
    [InlineData("http://me:secret@pi.hole")]
    [InlineData("")]
    public void An_address_that_cannot_be_used_is_refused_and_a_login_in_it_is_not_kept(string typed) => Assert.NotNull(DnsFilterReader.CleanUrl(typed).Error);

    [Fact]
    public async Task A_pihole_is_logged_into_asked_three_things_and_logged_out_again()
    {
        using var app = new BamfApp();
        var (r, _, f) = Set(app);
        var snap = await r.Refresh(default);
        Assert.Null(snap!.Error);
        Assert.Equal("pihole", snap.Provider);
        Assert.Equal(1000, snap.Total);
        Assert.Equal(250, snap.Blocked);
        Assert.Equal(25, snap.Percent);
        Assert.Equal(2, snap.Clients.Count);
        Assert.Equal(("192.168.2.40", "tv", 600L, 200L), (snap.Clients[0].Ip, snap.Clients[0].Name, snap.Clients[0].Queries, snap.Clients[0].Blocked));
        Assert.Equal(0, snap.Clients[1].Blocked);                          // heard in the busiest list, not in the blocked one
        Assert.Contains("app-pass", f.LoginBody);
        Assert.Equal(new[] { "POST /api/auth", "GET /api/stats/summary", "GET /api/stats/top_clients?count=30", "GET /api/stats/top_clients?blocked=true&count=30", "GET /api/stats/top_domains?blocked=true&count=10", "DELETE /api/auth" }, f.Calls);
        Assert.Equal(("ads.example.com", 120L), (snap.Domains![0].Domain, snap.Domains[0].Count));
        Assert.All(f.Sids.Skip(1), sid => Assert.Equal("SID123", sid));    // every later call carries the session, the login seat is closed at the end
    }

    [Fact]
    public async Task A_pihole_that_will_not_name_its_blocked_domains_is_still_read()
    {
        using var app = new BamfApp();
        var (r, _, f) = Set(app);
        f.TopDomainsStatus = 500;
        var snap = await r.Refresh(default);
        Assert.Null(snap!.Error);
        Assert.Equal(1000, snap.Total);
        Assert.Null(snap.Domains);
    }

    [Fact]
    public async Task A_pihole_with_no_password_is_asked_without_a_login()
    {
        using var app = new BamfApp();
        var (r, _, f) = Set(app, secret: "");
        Assert.Null((await r.Refresh(default))!.Error);
        Assert.DoesNotContain(f.Calls, c => c.Contains("/api/auth"));
    }

    [Fact]
    public async Task A_refused_password_or_an_older_pihole_says_so_and_what_was_read_before_stays()
    {
        using var app = new BamfApp();
        var (r, _, f) = Set(app);
        await r.Refresh(default);
        f.AuthStatus = 401;
        var bad = await r.Refresh(default);
        Assert.Contains("refused that password", bad!.Error);
        Assert.Equal(2, bad.Clients.Count);                                 // the last good read is still there to show
        Assert.Equal(1000, bad.Total);

        f.AuthStatus = 404;
        Assert.Contains("6 or newer", (await r.Refresh(default))!.Error);
        f.AuthStatus = 200; f.StatsStatus = 500;
        Assert.Contains("HTTP 500", (await r.Refresh(default))!.Error);
        Assert.Contains("DELETE /api/auth", f.Calls);                       // even a failed read gives the login back
    }

    [Fact]
    public async Task An_adguard_home_is_read_with_its_login_and_blocks_are_counted_from_its_log()
    {
        using var app = new BamfApp();
        var (r, _, f) = Set(app, "adguard", "pw", "admin");
        var snap = await r.Refresh(default);
        Assert.Null(snap!.Error);
        Assert.Equal("adguard", snap.Provider);
        Assert.Equal(2000, snap.Total);
        Assert.Equal(500, snap.Blocked);
        Assert.Equal(25, snap.Percent);
        Assert.Equal(("192.168.2.51", 1100L, 2L), (snap.Clients[0].Ip, snap.Clients[0].Queries, snap.Clients[0].Blocked));     // busiest first
        Assert.Equal(("192.168.2.50", 900L, 1L), (snap.Clients[1].Ip, snap.Clients[1].Queries, snap.Clients[1].Blocked));
        Assert.Equal(new[] { "ads.example.com", "track.example.net" }, snap.Domains!.Select(d => d.Domain));
        Assert.Equal(300, snap.Domains![0].Count);
        Assert.All(f.Logins, l => Assert.Equal("admin:pw", l));
        Assert.DoesNotContain(f.Calls, c => c.Contains("/api/auth"));
    }

    [Fact]
    public async Task Nothing_is_read_without_an_address()
    {
        using var app = new BamfApp();
        var (r, store, f) = Set(app);
        store.SetSetting("dnsFilterUrl", "");
        Assert.Null(await r.Refresh(default));
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task The_api_never_gives_the_password_back_maps_clients_to_devices_and_forgets_everything()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f) = Set(app, secret: "");
        store.SetSetting("dnsFilterUrl", "");
        store.UpsertSeen("AA:00:00:00:00:40", "192.168.2.40", "living-room-tv", "Acme", "192.168.2.0/24");
        var hostId = store.GetAll().First(h => h.Ip == "192.168.2.40").Id;

        var off = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter");
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true })).StatusCode);   // no address yet
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { url = "ftp://x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { provider = "unbound" })).StatusCode);

        var saved = await c.PostAsJsonAsync("/api/settings/dns-filter", new { provider = "pihole", url = "http://pi.test/admin", secret = "TOPSECRET" });
        var text = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain("TOPSECRET", text);
        Assert.Contains("\"hasSecret\":true", text);
        Assert.Contains("\"url\":\"http://pi.test\"", text);
        Assert.Empty(f.Calls);                                              // saving reads nothing; switching on does

        var on = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(on.GetProperty("enabled").GetBoolean());
        var clients = on.GetProperty("last").GetProperty("clients");
        Assert.Equal("living-room-tv", clients[0].GetProperty("name").GetString());           // BAMF's name for it, not the filter's
        Assert.Equal(hostId, clients[0].GetProperty("hostId").GetInt64());
        Assert.Equal(JsonValueKind.Null, clients[1].GetProperty("hostId").ValueKind);        // a device BAMF hasn't seen
        Assert.DoesNotContain("TOPSECRET", await c.GetStringAsync("/api/dns-filter"));
        Assert.DoesNotContain("TOPSECRET", await c.GetStringAsync("/api/settings"));

        var forgot = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { url = "", secret = "", user = "", enabled = false })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(forgot.GetProperty("enabled").GetBoolean());
        Assert.False(forgot.GetProperty("hasSecret").GetBoolean());
        Assert.Equal("", forgot.GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, forgot.GetProperty("last").ValueKind);
    }

    [Fact]
    public async Task Reading_now_needs_an_address_works_with_the_switch_off_and_is_limited_to_one_every_ten_seconds()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (_, store, _) = Set(app);
        store.SetSetting("dnsFilterUrl", "");
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync("/api/dns-filter/run", null)).StatusCode);
        await c.PostAsJsonAsync("/api/settings/dns-filter", new { url = "http://pi.test" });
        var go = await c.PostAsync("/api/dns-filter/run", null);
        Assert.True(go.IsSuccessStatusCode, await go.Content.ReadAsStringAsync());
        Assert.False((await go.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enabled").GetBoolean());
        Assert.Equal((HttpStatusCode)429, (await c.PostAsync("/api/dns-filter/run", null)).StatusCode);
    }

    [Theory]
    [InlineData("c2ke6y", "c2ke6y")]
    [InlineData("  c2ke6y ", "c2ke6y")]
    [InlineData("https://my.nextdns.io/c2ke6y/setup", "c2ke6y")]
    [InlineData("my.nextdns.io/c2ke6y?x=1", "c2ke6y")]
    public void A_nextdns_profile_id_is_taken_from_the_id_or_the_address_of_its_page(string typed, string expected) => Assert.Equal(expected, DnsFilterReader.CleanProfile(typed).Id);

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("c2ke6y/../../x")]
    [InlineData("c2ke 6y")]
    [InlineData("c2ke6y?from=-1d")]
    public void A_profile_id_that_could_change_the_web_address_is_refused(string typed) => Assert.NotNull(DnsFilterReader.CleanProfile(typed).Error);

    [Fact]
    public async Task A_nextdns_profile_is_asked_for_totals_devices_and_what_it_blocked_with_the_key_in_a_header()
    {
        using var app = new BamfApp();
        var (r, _, f) = SetNextDns(app);
        var snap = await r.Refresh(default);
        Assert.Null(snap!.Error);
        Assert.Equal("nextdns", snap.Provider);
        Assert.Equal(2125, snap.Total);                                     // every status counts as a lookup
        Assert.Equal(246, snap.Blocked);
        Assert.Equal(11.6, snap.Percent);
        Assert.Equal(new[] { "GET /profiles/c2ke6y/analytics/status?from=-1d", "GET /profiles/c2ke6y/analytics/devices?from=-1d&limit=30", "GET /profiles/c2ke6y/logs?from=-1d&status=blocked&limit=1000",
            "GET /profiles/c2ke6y/analytics/status?from=-1d&device=8TD1G", "GET /profiles/c2ke6y/analytics/status?from=-1d&device=AB12C", "GET /profiles/c2ke6y/analytics/status?from=-1d&device=__UNIDENTIFIED__" }, f.Calls);
        Assert.False(snap.Approximate);
        Assert.All(f.Keys, k => Assert.Equal("KEY123", k));
        Assert.DoesNotContain(f.Calls, c => c.Contains("KEY123"));          // never in the address

        Assert.Equal(("living-room-tv", "192.168.2.40", 900L, 120L), (snap.Clients[0].Name, snap.Clients[0].Ip, snap.Clients[0].Queries, snap.Clients[0].Blocked));   // busiest first; its address comes from the log, its blocks from the device's own totals
        Assert.Equal(("Kitchen tablet", "", 614L, 30L), (snap.Clients[1].Name, snap.Clients[1].Ip, snap.Clients[1].Queries, snap.Clients[1].Blocked));              // no address given, none made up
        Assert.Equal("Not identified", snap.Clients[2].Name);
        Assert.Equal(5, snap.Clients[2].Blocked);

        var names = snap.Domains!;
        Assert.Equal(new[] { "ads.example.com", "odd.example.org", "track.example.net" }, names.Select(d => d.Domain));    // most first, ties by name
        Assert.Equal(("Denylist", 2L), (names[0].Reason, names[0].Count));
        Assert.Equal("", names[1].Reason);                           // a block with no reason is still listed
    }

    [Fact]
    public async Task Nextdns_blocks_per_device_are_exact_even_when_they_add_up_to_more_than_the_log_sample_held()
    {
        using var app = new BamfApp();
        var (r, _, _) = SetNextDns(app);
        var snap = await r.Refresh(default);
        // The sample held four blocked lookups; the devices' own totals say 155, and they are what is shown.
        Assert.Equal(155, snap!.Clients.Sum(c => c.Blocked));
    }

    [Fact]
    public async Task If_nextdns_will_not_split_the_totals_by_device_the_sample_is_used_and_the_read_says_so_without_failing()
    {
        using var app = new BamfApp();
        var (r, _, f) = SetNextDns(app);
        f.DeviceStatusStatus = 400;
        var snap = await r.Refresh(default);
        Assert.Null(snap!.Error);
        Assert.True(snap.Approximate);
        Assert.Equal(2125, snap.Total);
        Assert.Equal(new long[] { 2, 1, 0 }, snap.Clients.Select(c => c.Blocked));          // counted from the sample, as before
    }

    [Fact]
    public async Task An_adguard_home_read_is_marked_approximate_and_a_pihole_is_not()
    {
        using var app = new BamfApp();
        Assert.True((await Set(app, "adguard", "pw", "admin").R.Refresh(default))!.Approximate);
        Assert.False((await Set(app).R.Refresh(default))!.Approximate);
    }

    [Fact]
    public async Task Nextdns_without_a_key_says_so_and_asks_nothing()
    {
        using var app = new BamfApp();
        var (r, _, f) = SetNextDns(app, key: "");
        Assert.Contains("API key", (await r.Refresh(default))!.Error);
        Assert.Empty(f.Calls);
    }

    [Theory]
    [InlineData(401, "refused that API key")]
    [InlineData(403, "refused that API key")]
    [InlineData(404, "doesn't know that profile ID")]
    [InlineData(429, "slow down")]
    [InlineData(504, "HTTP 504")]
    public async Task Nextdns_says_why_it_failed_and_what_was_read_before_stays(int status, string said)
    {
        using var app = new BamfApp();
        var (r, _, f) = SetNextDns(app);
        await r.Refresh(default);
        f.NextDnsStatus = status;
        var bad = await r.Refresh(default);
        Assert.Contains(said, bad!.Error);
        Assert.Equal(3, bad.Clients.Count);
        Assert.Equal(2125, bad.Total);
    }

    [Fact]
    public async Task Nextdns_answering_200_with_an_error_in_its_list_is_an_error()
    {
        using var app = new BamfApp();
        var (r, _, f) = SetNextDns(app);
        f.NextDnsBody = """{"errors":[{"code":"invalid"}]}""";
        Assert.Contains("invalid", (await r.Refresh(default))!.Error);
    }

    [Fact]
    public async Task A_nextdns_profile_with_no_lookups_is_an_empty_card_not_an_error()
    {
        using var app = new BamfApp();
        var (r, _, f) = SetNextDns(app);
        f.NextDnsBody = """{"data":[]}""";
        var snap = await r.Refresh(default);
        Assert.Null(snap!.Error);
        Assert.Equal((0L, 0L, 0.0), (snap.Total, snap.Blocked, snap.Percent));
        Assert.Empty(snap.Clients);
        Assert.Empty(snap.Domains!);
    }

    [Fact]
    public async Task Nextdns_is_set_up_through_the_api_never_hands_the_key_back_and_a_device_is_found_by_name()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f) = SetNextDns(app, key: "");
        store.SetSetting("dnsFilter", "pihole"); store.SetSetting("dnsFilterProfile", "");
        store.UpsertSeen("AA:00:00:00:00:50", "192.168.2.50", "kitchen-tablet", "Acme", "192.168.2.0/24");
        var hostId = store.GetAll().First(h => h.Ip == "192.168.2.50").Id;
        store.SetName(hostId, "Kitchen tablet");

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { provider = "nextdns", profile = "../x" })).StatusCode);
        var saved = await c.PostAsJsonAsync("/api/settings/dns-filter", new { provider = "nextdns", profile = "https://my.nextdns.io/c2ke6y/setup", secret = "TOPKEY" });
        var text = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain("TOPKEY", text);
        Assert.Contains("\"profile\":\"c2ke6y\"", text);
        Assert.Contains("\"configured\":true", text);
        Assert.Empty(f.Calls);

        var on = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true })).Content.ReadFromJsonAsync<JsonElement>();
        var clients = on.GetProperty("last").GetProperty("clients");
        Assert.Equal(hostId, clients[1].GetProperty("hostId").GetInt64());                      // "Kitchen tablet" has no address, so BAMF's device of that name
        Assert.Equal(JsonValueKind.Null, clients[2].GetProperty("hostId").ValueKind);          // the unidentified row belongs to no device
        Assert.Equal("ads.example.com", on.GetProperty("last").GetProperty("domains")[0].GetProperty("domain").GetString());
        Assert.DoesNotContain("TOPKEY", await c.GetStringAsync("/api/dns-filter"));
        Assert.DoesNotContain("TOPKEY", await c.GetStringAsync("/api/settings/export"));

        var card = await c.GetStringAsync("/api/connections");
        Assert.Contains("NextDNS at api.nextdns.io", card);

        var forgot = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { url = "", profile = "", secret = "", user = "", enabled = false })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(forgot.GetProperty("enabled").GetBoolean());
        Assert.False(forgot.GetProperty("configured").GetBoolean());
        Assert.False(forgot.GetProperty("hasSecret").GetBoolean());
        Assert.Equal(JsonValueKind.Null, forgot.GetProperty("last").ValueKind);
    }

    [Fact]
    public async Task Switching_filter_forgets_the_old_password_so_it_is_never_sent_to_another_one_and_turns_reading_off()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f) = Set(app, secret: "PIHOLE-PASSWORD");
        await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true });
        Assert.NotNull(r.Last);

        var to = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { provider = "nextdns", profile = "c2ke6y" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(to.GetProperty("hasSecret").GetBoolean());
        Assert.False(to.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, to.GetProperty("last").ValueKind);
        Assert.Equal("", store.GetSetting("dnsFilterSecret"));
        f.Calls.Clear();
        Assert.Contains("API key", (await r.Refresh(default))!.Error);                          // no key yet, and nothing sent
        Assert.DoesNotContain(f.Keys, k => k == "PIHOLE-PASSWORD");

        // Saving the same filter again, with the key typed in the same request, keeps it.
        var again = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { provider = "pihole", url = "http://pi.test", secret = "NEW" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(again.GetProperty("hasSecret").GetBoolean());
    }
}
