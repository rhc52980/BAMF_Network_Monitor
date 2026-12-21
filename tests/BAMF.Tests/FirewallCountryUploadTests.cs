using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static BAMF.Tests.FirewallCountriesTests;

namespace BAMF.Tests;

/// <summary>
/// The two optional alerts on how much a device sends to a watched country: an upload limit (one for everything, lower ones per device or
/// tag) and "more than usual". Each is sent once per device, country and day and has its own switch, off until switched on.
/// </summary>
[Collection("Endpoints")]
public class FirewallCountryUploadTests
{
    private const long Mb = 1_000_000;

    private static long Up(long mb) => mb * Mb;

    private static async Task Switch(HttpClient c, object body) =>
        Assert.Equal(System.Net.HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/firewalls", body)).StatusCode);

    private static void Past(HostStore store, string day, string mac, long up, string region = "CN") =>
        store.SaveCountryDays("firewalla", new[] { new GearCountry("firewalla", day, mac, region, "", "", 0, up) });

    // ---------- the limit ----------

    [Fact]
    public async Task Nothing_is_sent_about_a_big_upload_until_the_limit_is_switched_on()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (_, _, store, gear, g) = await Ready(app, f, first: false);
        f.Today.Add(Row(Laptop, "CN", 0, Up(500)));
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));
        Assert.False(gear.CountryLimitOn("firewalla"));
        Assert.Equal(100, gear.CountryLimitMb("firewalla"));
    }

    [Fact]
    public async Task A_device_over_the_limit_is_one_alert_that_names_it_and_comes_once_a_day()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryLimit = true });

        f.Today.Add(Row(Laptop, "CN", 5, Up(50)));                                                          // under the default 100 MB
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));

        f.Today[1] = Row(Laptop, "CN", 5, Up(150));
        await Again(gear, g);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("security", alert.Kind);
        Assert.Equal("Large upload to China (CN)", alert.Title);
        Assert.Contains("192.168.30.12", alert.Detail);
        Assert.Contains("150.0 MB", alert.Detail);
        Assert.Contains("limit of 100.0 MB", alert.Detail);
        Assert.Equal(store.GetAll().Single(h => h.Mac == Laptop).Id, alert.HostId);                         // kept with the device

        f.Today[1] = Row(Laptop, "CN", 5, Up(300));                                                         // more the same day: told once
        await Again(gear, g);
        await Again(gear, g);
        Assert.Single(store.GetAlerts(50));

        f.Day = f.Day.AddDays(1);                                                                           // the next day it counts afresh
        gear.LocalNow = () => f.Day.AddHours(12); g.LocalNow = () => f.Day.AddHours(12);
        f.Today = new() { Row(Laptop, "CN", 5, Up(120)) };
        await Again(gear, g);
        Assert.Equal(2, store.GetAlerts(50).Count);
    }

    [Fact]
    public async Task A_device_its_own_limit_wins_then_the_lowest_tag_then_the_one_for_everything()
    {
        var rules = new List<NetworkGear.CountryLimitRule> { new("device", "aa:bb:cc:00:00:02", 5), new("tag", "IoT", 20), new("tag", "cams", 10) };
        Assert.Equal(5 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:02", new[] { "iot" }, rules, 100));      // its own, whatever its tags say
        Assert.Equal(10 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:03", new[] { "iot", "Cams" }, rules, 100)); // lowest tag, any case
        Assert.Equal(20 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:03", new[] { "iot" }, rules, 100));
        Assert.Equal(100 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:01", new[] { "lounge" }, rules, 100));
        Assert.Equal(100 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:01", Array.Empty<string>(), Array.Empty<NetworkGear.CountryLimitRule>(), 100));
    }

    [Fact]
    public void A_country_limit_comes_after_a_device_and_a_tag_and_before_the_one_for_everything()
    {
        var rules = new List<NetworkGear.CountryLimitRule> { new("country", "cn", 20), new("country", "RU", 40), new("device", "AA:BB:CC:00:00:02", 50), new("tag", "iot", 30) };
        Assert.Equal(20 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:01", new[] { "lounge" }, rules, 100, "CN"));   // the country's, any case
        Assert.Equal(40 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:01", Array.Empty<string>(), rules, 100, "RU"));
        Assert.Equal(100 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:01", Array.Empty<string>(), rules, 100, "US")); // no limit for that country: the one for everything
        Assert.Equal(100 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:01", Array.Empty<string>(), rules, 100));      // no country given
        Assert.Equal(30 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:03", new[] { "IoT" }, rules, 100, "CN"));       // a tag beats the country
        Assert.Equal(50 * Mb, NetworkGear.LimitBytesFor("AA:BB:CC:00:00:02", new[] { "iot" }, rules, 100, "CN"));       // and a device beats both, even when it is higher
    }

    [Fact]
    public async Task A_limit_for_one_country_applies_only_to_what_is_sent_there()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false, list: new[] { "CN", "RU" });
        await Switch(c, new { id = "firewalla", countryLimit = true, countryLimitMb = 100, countryLimits = new[] { new { kind = "country", key = "cn", mb = 20 } } });
        f.Today.Add(Row(Laptop, "CN", 0, Up(25)));                                                          // over the 20 MB for China
        f.Today.Add(Row(Laptop, "RU", 0, Up(25)));                                                          // the same to Russia is under the 100 MB for everything
        await Again(gear, g);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Large upload to China (CN)", alert.Title);
        Assert.Contains("limit of 20.0 MB", alert.Detail);

        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        var rule = Assert.Single(s.GetProperty("countryLimits").EnumerateArray());
        Assert.Equal(("country", "CN", "China (CN)", 20), (rule.GetProperty("kind").GetString(), rule.GetProperty("key").GetString(), rule.GetProperty("name").GetString(), rule.GetProperty("mb").GetInt32()));
    }

    [Fact]
    public async Task Lower_limits_for_a_device_and_a_tag_apply_and_several_devices_in_one_read_are_one_alert()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        Assert.Null(store.SetTags(store.GetAll().Single(h => h.Mac == Camera).Id, new[] { "iot" }));
        await Switch(c, new
        {
            id = "firewalla", countryLimit = true, countryLimitMb = 100,
            countryLimits = new[] { new { kind = "device", key = Laptop.ToLowerInvariant(), mb = 5 }, new { kind = "tag", key = "IoT", mb = 10 } },
        });
        f.Today.Add(Row(Laptop, "CN", 0, Up(6)));                                                           // over its own 5 MB
        f.Today.Add(Row(Camera, "CN", 0, Up(12)));                                                          // over the iot tag's 10 MB
        f.Today[0] = Row(Tv, "CN", 0, Up(20));                                                              // under the 100 MB for everything
        await Again(gear, g);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("2 devices sent a lot to a watched country", alert.Title);
        Assert.Contains("limit of 5.0 MB", alert.Detail);
        Assert.Contains("limit of 10.0 MB", alert.Detail);
        Assert.DoesNotContain("Lounge TV", alert.Detail);
        Assert.Equal(0, alert.HostId);
    }

    [Fact]
    public async Task A_device_left_out_never_raises_the_upload_alerts()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryLimit = true, excludeMacs = new[] { Laptop } });
        f.Today.Add(Row(Laptop, "CN", 0, Up(900)));
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));
    }

    // ---------- more than usual ----------

    private static async Task<(HttpClient C, Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G)> Watching(BamfApp app, string firstDay = "2026-12-05", long usualUp = 2, bool limit = false, string usualDay = "2026-12-10")
    {
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var r = await Ready(app, f, first: false);
        await Switch(r.C, new { id = "firewalla", countryUsual = true, countryLimit = limit });
        Past(r.Store, firstDay, Tv, Up(1));                                                                 // how long it has been watching
        Past(r.Store, usualDay, Tv, Up(usualUp));
        return r;
    }

    [Fact]
    public async Task A_device_sending_far_more_than_its_usual_is_one_alert_once_a_day()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Watching(app);
        f.Today[0] = Row(Tv, "CN", 0, Up(10));                                                              // over three times the 2 MB it has done
        await Again(gear, g);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("More than usual sent to China (CN)", alert.Title);
        Assert.Contains("Lounge TV", alert.Detail);
        Assert.Contains("10.0 MB", alert.Detail);
        Assert.Contains("biggest day in the past 14 was 2.0 MB", alert.Detail);
        Assert.Equal(store.GetAll().Single(h => h.Mac == Tv).Id, alert.HostId);

        f.Today[0] = Row(Tv, "CN", 0, Up(40));
        await Again(gear, g);
        Assert.Single(store.GetAlerts(50));
    }

    [Fact]
    public async Task It_stays_quiet_for_the_first_week_while_it_learns_what_is_usual()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Watching(app, firstDay: "2026-12-14", usualDay: "2026-12-16");                           // only five days of totals
        f.Today[0] = Row(Tv, "CN", 0, Up(50));
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));
    }

    [Fact]
    public async Task Small_amounts_a_normal_swing_and_a_pair_with_no_recent_days_are_not_news()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Watching(app);
        Past(store, "2026-12-10", Tv, 100_000);                                                             // MAX keeps the 2 MB day
        f.Today[0] = Row(Tv, "CN", 0, 800_000);                                                             // under the 1 MB floor
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));

        f.Today[0] = Row(Tv, "CN", 0, Up(5));                                                               // 2.5 times its 2 MB: a normal swing
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));

        f.Today.Add(Row(Laptop, "CN", 0, Up(50)));                                                          // nothing to compare with: that is first contact's business
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));
    }

    [Fact]
    public async Task A_row_that_is_over_the_limit_and_unusual_is_one_alert_not_two()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Watching(app, limit: true);
        f.Today[0] = Row(Tv, "CN", 0, Up(150));
        await Again(gear, g);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Large upload to China (CN)", alert.Title);
        f.Today[0] = Row(Tv, "CN", 0, Up(400));
        await Again(gear, g);
        Assert.Single(store.GetAlerts(50));
    }

    // ---------- settings ----------

    [Fact]
    public async Task The_limits_are_checked_saved_and_shown_with_the_device_names()
    {
        using var app = new BamfApp();
        var (c, _, store, _, _) = await Ready(app, first: false);
        async Task<string> Err(object body) => (await (await c.PostAsJsonAsync("/api/settings/firewalls", body)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
        Assert.Contains("between 1 and 100,000 MB", await Err(new { id = "firewalla", countryLimitMb = 0 }));
        Assert.Contains("between 1 and 100,000 MB", await Err(new { id = "firewalla", countryLimitMb = 100_001 }));
        Assert.Contains("a device, a tag or a country", await Err(new { id = "firewalla", countryLimits = new[] { new { kind = "group", key = "x", mb = 5 } } }));
        Assert.Contains("isn't a device", await Err(new { id = "firewalla", countryLimits = new[] { new { kind = "device", key = "nope", mb = 5 } } }));
        Assert.Contains("isn't a tag", await Err(new { id = "firewalla", countryLimits = new[] { new { kind = "tag", key = "a,b", mb = 5 } } }));
        Assert.Contains("GB for the United Kingdom", await Err(new { id = "firewalla", countryLimits = new[] { new { kind = "country", key = "UK", mb = 5 } } }));
        Assert.Contains("isn't a country code", await Err(new { id = "firewalla", countryLimits = new[] { new { kind = "country", key = "China", mb = 5 } } }));
        Assert.Contains("between 1 and", await Err(new { id = "firewalla", countryLimits = new[] { new { kind = "tag", key = "iot", mb = 0 } } }));
        Assert.Contains("at most 100", await Err(new { id = "firewalla", countryLimits = Enumerable.Range(0, 101).Select(i => new { kind = "tag", key = "t" + i, mb = 5 }).ToArray() }));

        await Switch(c, new
        {
            id = "firewalla", countryLimit = true, countryUsual = true, countryLimitMb = 250,
            countryLimits = new[] { new { kind = "device", key = Tv.ToLowerInvariant(), mb = 3 }, new { kind = "tag", key = "iot", mb = 8 }, new { kind = "tag", key = "IOT", mb = 9 } },
        });
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.True(s.GetProperty("countryLimit").GetBoolean());
        Assert.True(s.GetProperty("countryUsual").GetBoolean());
        Assert.Equal(250, s.GetProperty("countryLimitMb").GetInt32());
        var rules = s.GetProperty("countryLimits").EnumerateArray().ToList();
        Assert.Equal(2, rules.Count);                                                                       // the same tag twice: the last one counts
        Assert.Equal(("device", Tv, "Lounge TV", 3), (rules[0].GetProperty("kind").GetString(), rules[0].GetProperty("key").GetString(), rules[0].GetProperty("name").GetString(), rules[0].GetProperty("mb").GetInt32()));
        Assert.Equal(("tag", "IOT", 9), (rules[1].GetProperty("kind").GetString(), rules[1].GetProperty("key").GetString(), rules[1].GetProperty("mb").GetInt32()));

        await Switch(c, new { id = "firewalla", countryLimits = Array.Empty<object>(), countryLimit = false });
        s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Empty(s.GetProperty("countryLimits").EnumerateArray());
        Assert.False(s.GetProperty("countryLimit").GetBoolean());
        Assert.Equal(250, s.GetProperty("countryLimitMb").GetInt32());                                      // switching off keeps what you set
    }

    [Fact]
    public async Task Removing_the_firewall_clears_the_limits_and_the_switches()
    {
        using var app = new BamfApp();
        var (c, _, _, gear, _) = await Ready(app, first: false);
        await Switch(c, new { id = "firewalla", countryLimit = true, countryUsual = true, countryLimitMb = 7, countryLimits = new[] { new { kind = "tag", key = "iot", mb = 2 } } });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true });
        Assert.False(gear.CountryLimitOn("firewalla"));
        Assert.False(gear.CountryUsualOn("firewalla"));
        Assert.Equal(100, gear.CountryLimitMb("firewalla"));
        Assert.Empty(gear.CountryLimitRules("firewalla"));
    }

    [Fact]
    public void Totals_kept_before_the_alerts_existed_are_read_as_they_were_and_can_be_marked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bamf-ctylimit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "bamf.db");
            using (var old = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                old.Open();
                using var cmd = old.CreateCommand();
                // The table as it was in 2.60.0, before it knew which alerts had gone out.
                cmd.CommandText = """
                    CREATE TABLE gear_country_daily (source TEXT NOT NULL, mac TEXT NOT NULL, region TEXT NOT NULL, day TEXT NOT NULL, name TEXT NOT NULL DEFAULT '', ip TEXT NOT NULL DEFAULT '', down INTEGER NOT NULL DEFAULT 0, up INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (source, mac, region, day));
                    INSERT INTO gear_country_daily (source, mac, region, day, down, up) VALUES ('firewalla', 'AA:BB:CC:00:00:01', 'CN', '2026-12-19', 10, 20);
                    """;
                cmd.ExecuteNonQuery();
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bamf:DatabasePath"] = path }).Build();
            var store = new HostStore(config);
            var row = Assert.Single(store.GetCountryDays("firewalla", "2026-12-01"));
            Assert.Equal((10L, 20L, false, false), (row.Down, row.Up, row.AlertedLimit, row.AlertedUsual));
            store.MarkCountryAlerted("firewalla", "2026-12-19", new[] { ("aa:bb:cc:00:00:01", "cn") }, limit: true, usual: false);
            store.SaveCountryDays("firewalla", new[] { new GearCountry("firewalla", "2026-12-19", "AA:BB:CC:00:00:01", "CN", "", "", 30, 40) });   // a later read keeps the mark
            row = Assert.Single(store.GetCountryDays("firewalla", "2026-12-01"));
            Assert.Equal((30L, 40L, true, false), (row.Down, row.Up, row.AlertedLimit, row.AlertedUsual));
            Assert.Equal("2026-12-19", store.FirstCountryDay("firewalla"));
            var again = new HostStore(config);                                                              // opening it again changes nothing
            Assert.True(Assert.Single(again.GetCountryDays("firewalla", "2026-12-01")).AlertedLimit);
        }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
