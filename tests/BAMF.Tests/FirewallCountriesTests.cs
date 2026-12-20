using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// Watching traffic to a few countries: the daily totals kept per device and country, a day's figure set (never added) so overlapping reads
/// can't count traffic twice, what already exists being learned quietly, and the alert for a first contact. Firewalla is played by a stand-in
/// that answers the grouped flow request the way a real box did for a tester; nothing here has run for a real day.
/// </summary>
[Collection("Endpoints")]
public class FirewallCountriesTests
{
    internal const string Token = "TOP-SECRET-TOKEN-123";
    internal const string Local = "192.168.30.0/24";
    internal const string Tv = "AA:BB:CC:00:00:01", Laptop = "AA:BB:CC:00:00:02", Camera = "AA:BB:CC:00:00:03";
    internal static readonly DateTime Noon = new(2026, 12, 19, 12, 0, 0);

    internal static long Epoch(DateTime t) => new DateTimeOffset(t).ToUnixTimeSeconds();

    internal static string Row(string mac, string region, long down, long up, string name = "", string ip = "") =>
        "{\"country\":\"" + region + "\",\"region\":\"" + region + "\",\"total\":" + (down + up) + ",\"download\":" + down + ",\"upload\":" + up +
        ",\"count\":9,\"device\":{\"id\":\"" + mac + "\",\"ip\":\"" + ip + "\",\"name\":\"" + name + "\",\"deviceType\":\"\"}}";

    /// <summary>Plays Firewalla's flow list. The test says what each window holds: today, yesterday, or the learning week.</summary>
    internal sealed class Fake
    {
        public readonly List<(long From, long To, string Query, string Path)> Asked = new();
        public List<string> Today = new(), Yesterday = new(), Week = new();
        public Func<long, (int, string)?>? Fail;
        public DateTime Day = Noon.Date;

        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path != "/v2/flows") return Task.FromResult((404, ""));
            var qs = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
            var query = qs["query"] ?? "";
            var m = System.Text.RegularExpressions.Regex.Match(query, @"ts:(\d+)-(\d+)");
            long from = long.Parse(m.Groups[1].Value), to = long.Parse(m.Groups[2].Value);
            Asked.Add((from, to, query, req.RequestUri.PathAndQuery));
            if (Fail?.Invoke(from) is { } f) return Task.FromResult(f);
            var rows = from == Epoch(Day) ? Today : from == Epoch(Day.AddDays(-1)) ? Yesterday : Week;
            return Task.FromResult((200, $$"""{"count":{{rows.Count}},"results":[{{string.Join(",", rows)}}],"next_cursor":"abc"}"""));
        }
        public int WeekReads => Asked.Count(a => a.From < Epoch(Day.AddDays(-2)));
    }

    internal static async Task<(HttpClient C, Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G)> Ready(BamfApp app, Fake? fake = null, bool first = true, string[]? list = null, bool on = true)
    {
        var c = app.Client();
        var f = fake ?? new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;
        g.LocalNow = () => f.Day.AddHours(12);
        var gear = app.Services.GetRequiredService<NetworkGear>();
        gear.LocalNow = () => f.Day.AddHours(12);
        var store = app.Services.GetRequiredService<HostStore>();
        store.UpsertSeen(Tv, "192.168.30.11", "", "", Local);
        store.UpsertSeen(Laptop, "192.168.30.12", "", "", Local);
        store.UpsertSeen(Camera, "192.168.30.13", "", "", Local);
        store.SetName(store.GetAll().First(h => h.Mac == Tv).Id, "Lounge TV");
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, countries = true, countryList = list ?? new[] { "CN" }, countryFirst = first });
        if (on) await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        return (c, f, store, gear, g);
    }

    internal static async Task Again(NetworkGear gear, FirewallaGear g) { g.Reset(); await gear.Refresh(true, default); }

    private static (long Down, long Up) Of(HostStore s, string mac, string region = "CN", int days = 1)
    {
        var r = s.GetCountryTotals("firewalla", "2000-01-01").Rows.FirstOrDefault(x => x.Mac == mac && x.Region == region);
        return r is null ? (0, 0) : (r.Down, r.Up);
    }

    // ---------- the parts ----------

    [Fact]
    public void The_question_is_a_window_in_seconds_and_the_countries_in_one_list()
    {
        var q = FirewallaGear.CountryQuery(new DateTime(2026, 12, 19), new DateTime(2026, 12, 20), new[] { "CN", "RU" });
        Assert.Equal($"ts:{Epoch(new DateTime(2026, 12, 19))}-{Epoch(new DateTime(2026, 12, 20))} region:CN,RU", q);
    }

    [Fact]
    public void An_answer_gives_a_row_per_device_and_country_and_leaves_out_what_is_not_wanted()
    {
        var body = $$"""
            {"results":[
              {{Row(Tv, "CN", 40_000_000, 7_455_200_585, "Lounge TV", "192.168.30.11")}},
              {{Row("ovpn:profile-1", "CN", 5, 5)}},
              {{Row(Laptop, "RU", 100, 100)}},
              {{Row(Camera, "CN", 0, 0)}},
              {{Row("aa:bb:cc:00:00:09", "cn", 10, 20, "192.168.30.19", "192.168.30.19")}}
            ],"next_cursor":"next"}
            """;
        var (rows, next, count) = FirewallaGear.ParseCountries(body, "2026-12-19", "firewalla", new[] { "CN" });
        Assert.Equal("next", next);
        Assert.Equal(5, count);
        Assert.Equal(2, rows.Count);                                                                        // a VPN client, another country and a silent device are left out
        var tv = rows.Single(r => r.Mac == Tv);
        Assert.Equal((7_455_200_585L, "Lounge TV", "2026-12-19"), (tv.UpBytes, tv.Name, tv.Day));            // more than 32 bits
        var odd = rows.Single(r => r.Mac == "AA:BB:CC:00:00:09");
        Assert.Equal(("CN", ""), (odd.Region, odd.Name));                                                   // a lower-case code is read, and a name that is only the address says nothing
        Assert.Contains("wasn't what BAMF expected", Assert.Throws<InvalidOperationException>(() => FirewallaGear.ParseCountries("<html>", "d", "firewalla", new[] { "CN" })).Message);
    }

    [Fact]
    public void Country_codes_are_two_letters_and_the_united_kingdom_is_GB()
    {
        Assert.Equal(new[] { "CN", "RU", "KP" }, FirewallaGear.CleanRegions(new[] { "cn, ru", "KP", "cn" }).Regions);
        Assert.Contains("GB", FirewallaGear.CleanRegions(new[] { "uk" }).Error);
        Assert.Contains("isn't a country code", FirewallaGear.CleanRegions(new[] { "china" }).Error);
        Assert.Contains("at most 10", FirewallaGear.CleanRegions(new[] { "AA,BB,CC,DD,EE,FF,GG,HH,II,JJ,KK" }).Error);
        Assert.Empty(FirewallaGear.CleanRegions(Array.Empty<string>()).Regions!);
    }

    [Fact]
    public void A_days_figure_is_set_never_added_and_never_goes_down()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        GearCountry R(long d, long u, string day = "2026-12-19") => new("firewalla", day, Tv, "CN", "", "", d, u);
        store.SaveCountryDays("firewalla", new[] { R(100, 1000) });
        store.SaveCountryDays("firewalla", new[] { R(100, 1000) });                                         // the same window read again
        Assert.Equal((100L, 1000L), Of(store, Tv));
        store.SaveCountryDays("firewalla", new[] { R(150, 4000) });                                         // more by the next read
        Assert.Equal((150L, 4000L), Of(store, Tv));
        store.SaveCountryDays("firewalla", new[] { R(50, 10) });                                            // a firewall that remembers less than a day
        Assert.Equal((150L, 4000L), Of(store, Tv));
        store.SaveCountryDays("firewalla", new[] { R(1, 1, "2026-12-18") });                                // another day adds up
        Assert.Equal((151L, 4001L), Of(store, Tv));
        Assert.Equal(2, store.CountryDaysKept("firewalla"));
    }

    [Fact]
    public void A_pair_is_new_once()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        Assert.Single(store.LearnCountryPairs("firewalla", new[] { (Tv, "CN"), (Tv, "CN") }));
        Assert.Empty(store.LearnCountryPairs("firewalla", new[] { (Tv, "CN") }));
        Assert.Single(store.LearnCountryPairs("firewalla", new[] { (Tv, "RU") }));
    }

    // ---------- what BAMF does with it ----------

    [Fact]
    public async Task It_asks_once_for_today_grouped_by_firewalla_and_once_for_the_past_week_and_stores_one_total_per_device_and_country()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1_000, 2_000, "TV", "192.168.30.11") } };
        var (_, _, store, _, _) = await Ready(app, f);
        Assert.Equal(2, f.Asked.Count);                                                                     // today, and the week for a country not watched before
        var today = f.Asked.Single(a => a.From == Epoch(Noon.Date));
        Assert.Equal(Epoch(Noon.Date.AddDays(1)), today.To);
        Assert.Contains("region:CN", today.Query);
        Assert.Contains("groupBy=device%2Cregion", today.Path);
        Assert.Contains("sortBy=total%3Adesc", today.Path);
        Assert.Contains("limit=500", today.Path);
        Assert.Equal(Epoch(Noon.Date.AddDays(-7)), f.Asked.Single(a => a.From != today.From).From);
        Assert.Equal((1_000L, 2_000L), Of(store, Tv));
        Assert.Equal(1, store.CountryDaysKept("firewalla"));
    }

    [Fact]
    public async Task What_is_already_there_when_watching_starts_is_learned_quietly_and_a_new_device_afterwards_is_an_alert()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 10, 20) }, Week = { Row(Tv, "CN", 10, 20), Row(Laptop, "CN", 5, 5) } };
        var (_, _, store, gear, g) = await Ready(app, f);
        Assert.Empty(store.GetAlerts(50));                                                                  // the first read told nobody anything
        f.Today.Add(Row(Laptop, "CN", 3, 3));                                                               // it talked to China last week, so it isn't news
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));
        Assert.Equal(1, f.WeekReads);                                                                       // the week is only read for a country not learned yet

        f.Today.Add(Row(Camera, "CN", 700_000, 4_200_000, "Garage camera", "192.168.30.13"));
        await Again(gear, g);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("security", alert.Kind);
        Assert.Equal("First contact with China (CN)", alert.Title);
        Assert.Contains("192.168.30.13", alert.Detail);
        Assert.Contains("for the first time", alert.Detail);
        Assert.Contains("4.0 MB sent", alert.Detail);
        Assert.Equal(store.GetAll().Single(h => h.Mac == Camera).Id, alert.HostId);                         // kept with the device, so Activity can open it

        await Again(gear, g);                                                                               // the same again: told once
        Assert.Single(store.GetAlerts(50));
    }

    [Fact]
    public async Task A_device_only_the_firewall_has_a_name_for_shows_that_name_on_the_card_in_the_alert_and_in_the_leave_out_list()
    {
        // A tester's Hue Bridge: Firewalla calls it by its address in the flow list, and the name only comes from the device names it hands over.
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, store, gear, g) = await Ready(app, f);
        store.SaveRouterNames(new[] { (Camera, "Hue Bridge", "192.168.30.13") }, "firewalla");
        f.Today.Add(Row(Camera, "CN", 900, 1_100, "192.168.30.13", "192.168.30.13"));
        await Again(gear, g);

        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Contains("Hue Bridge (192.168.30.13)", alert.Detail);
        var card = await c.GetFromJsonAsync<JsonElement>("/api/firewalls/countries");
        var row = card.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("mac").GetString() == Camera);
        Assert.Equal("Hue Bridge", row.GetProperty("name").GetString());
        Assert.Equal("192.168.30.13", row.GetProperty("ip").GetString());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", excludeMacs = new[] { Camera } });
        var set = await c.GetFromJsonAsync<JsonElement>("/api/firewalls");
        var left = set.GetProperty("sources")[0].GetProperty("countryExcludedDevices").EnumerateArray().Single();
        Assert.Equal("Hue Bridge", left.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Several_new_devices_in_one_read_are_one_alert_that_lists_them()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (_, _, store, gear, g) = await Ready(app, f);
        f.Today.Add(Row(Laptop, "CN", 10, 20)); f.Today.Add(Row(Camera, "CN", 30, 40));
        await Again(gear, g);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("2 devices talked to a watched country for the first time", alert.Title);
        Assert.Contains("192.168.30.12", alert.Detail); Assert.Contains("192.168.30.13", alert.Detail);
        Assert.Equal(0, alert.HostId);
    }

    [Fact]
    public async Task A_country_added_later_is_learned_quietly_and_the_first_contact_alert_has_its_own_switch()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        f.Today.Add(Row(Laptop, "CN", 1, 1));
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));                                                                  // the alert is off, but the laptop is now known

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", countryFirst = true });
        f.Today.Add(Row(Laptop, "RU", 7, 7));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", countryList = new[] { "CN", "RU" } });
        Assert.Empty(store.GetAlerts(50));                                                                  // RU is new to the list: learned, not news
        Assert.Contains("RU", store.CountryLearned("firewalla"));

        f.Today.Add(Row(Camera, "RU", 1, 1));
        await Again(gear, g);
        Assert.Equal("First contact with Russia (RU)", Assert.Single(store.GetAlerts(50)).Title);
        await Again(gear, g);
        Assert.Single(store.GetAlerts(50));
    }

    [Fact]
    public async Task A_device_or_a_tag_left_out_is_never_an_alert_and_never_on_the_card_but_is_still_learned()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, store, gear, g) = await Ready(app, f);
        var camera = store.GetAll().Single(h => h.Mac == Camera);
        Assert.Null(store.SetTags(camera.Id, new[] { "iot" }));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", excludeMacs = new[] { Laptop.ToLowerInvariant() }, excludeTags = new[] { "IoT" } })).StatusCode);
        f.Today.Add(Row(Laptop, "CN", 100, 100)); f.Today.Add(Row(Camera, "CN", 200, 200));
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));
        var card = await c.GetFromJsonAsync<JsonElement>("/api/firewalls/countries");
        Assert.Equal(new[] { Tv }, card.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("mac").GetString()!).ToArray());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", excludeMacs = Array.Empty<string>(), excludeTags = Array.Empty<string>() });
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));                                                                  // counting them again isn't news: they were known all along
        card = await c.GetFromJsonAsync<JsonElement>("/api/firewalls/countries");
        Assert.Equal(3, card.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task The_same_window_read_twice_counts_once_and_the_next_reading_replaces_it()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 100, 1_000) } };
        var (_, _, store, gear, g) = await Ready(app, f);
        await Again(gear, g); await Again(gear, g);
        Assert.Equal((100L, 1_000L), Of(store, Tv));
        f.Today = new() { Row(Tv, "CN", 300, 5_000) };
        await Again(gear, g);
        Assert.Equal((300L, 5_000L), Of(store, Tv));
    }

    [Fact]
    public async Task After_midnight_yesterday_is_read_once_more_so_its_last_stretch_counts_and_today_starts_fresh()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 100, 1_000) } };
        var (_, _, store, gear, g) = await Ready(app, f);
        f.Asked.Clear();
        var yesterday = f.Day;
        f.Day = yesterday.AddDays(1);
        f.Yesterday = new() { Row(Tv, "CN", 150, 1_500) };                                                  // the evening BAMF hadn't read yet
        f.Today = new() { Row(Tv, "CN", 5, 6) };
        await Again(gear, g);
        Assert.Contains(f.Asked, a => a.From == Epoch(yesterday) && a.To == Epoch(f.Day));                 // yesterday's whole window
        Assert.Contains(f.Asked, a => a.From == Epoch(f.Day));
        var rows = store.GetCountryTotals("firewalla", "2026-12-20");
        Assert.Equal((5L, 6L), (rows.Rows.Single().Down, rows.Rows.Single().Up));                           // today on its own
        Assert.Equal((155L, 1_506L), Of(store, Tv));                                                        // both days together
        f.Asked.Clear();
        await Again(gear, g);
        Assert.DoesNotContain(f.Asked, a => a.From == Epoch(yesterday));                                    // and only the once
    }

    [Fact]
    public async Task A_week_that_cannot_be_read_is_tried_again_and_after_a_few_tries_the_day_alone_is_what_there_is()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        f.Fail = from => from < Epoch(f.Day.AddDays(-2)) ? (500, "") : null;
        var (_, _, store, gear, g) = await Ready(app, f);
        Assert.DoesNotContain("CN", store.CountryLearned("firewalla"));                                     // not learned: the week failed
        Assert.Equal((1L, 1L), Of(store, Tv));                                                              // the day itself was still kept
        await Again(gear, g);
        Assert.DoesNotContain("CN", store.CountryLearned("firewalla"));
        await Again(gear, g);
        Assert.Contains("CN", store.CountryLearned("firewalla"));                                           // third try: it goes on without
    }

    [Fact]
    public async Task A_failed_read_says_so_and_a_read_that_works_says_what_it_found()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1) } };
        var (c, _, _, gear, g) = await Ready(app, f);
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("ok", s.GetProperty("countryState").GetString());
        Assert.Equal("1 device talked to CN today", s.GetProperty("countryDetail").GetString());
        Assert.False(string.IsNullOrEmpty(s.GetProperty("countriesLastRead").GetString()));
        Assert.Equal(900, s.GetProperty("countryEvery").GetInt32());

        f.Fail = _ => (401, "");
        await Again(gear, g);
        s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("error", s.GetProperty("countryState").GetString());
        Assert.Contains("refused that token", s.GetProperty("countryDetail").GetString());
    }

    // ---------- the settings and the card ----------

    [Fact]
    public async Task The_settings_are_checked_and_a_bad_one_changes_nothing()
    {
        using var app = new BamfApp();
        var (c, _, store, _, _) = await Ready(app, on: false);
        async Task<string> Err(object body) { var r = await c.PostAsJsonAsync("/api/settings/firewalls", body); Assert.Equal(System.Net.HttpStatusCode.BadRequest, r.StatusCode); return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!; }
        Assert.Contains("GB", await Err(new { id = "firewalla", countryList = new[] { "UK" } }));
        Assert.Contains("isn't a country code", await Err(new { id = "firewalla", countryList = new[] { "C1" } }));
        Assert.Contains("can leave out", await Err(new { id = "firewalla", excludeMacs = new[] { "not a mac" } }));
        Assert.Contains("isn't a tag", await Err(new { id = "firewalla", excludeTags = new[] { "a,b" } }));
        Assert.Equal("CN", store.GetSetting("firewallaCountryList"));
    }

    [Fact]
    public async Task The_card_shows_the_busiest_first_for_the_watched_countries_only_and_adds_up_the_days()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 10, 20), Row(Laptop, "CN", 1_000, 90_000) } };
        var (c, _, store, _, _) = await Ready(app, f);
        store.SaveCountryDays("firewalla", new[] { new GearCountry("firewalla", "2026-12-18", Tv, "CN", "", "", 5, 5), new GearCountry("firewalla", "2026-12-18", Tv, "RU", "", "", 9, 9) });
        var d = await c.GetFromJsonAsync<JsonElement>("/api/firewalls/countries");
        Assert.True(d.GetProperty("enabled").GetBoolean());
        Assert.Equal(new[] { Laptop, Tv }, d.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("mac").GetString()!).ToArray());
        Assert.Equal("Lounge TV", d.GetProperty("rows")[1].GetProperty("name").GetString());                // BAMF's own name first
        Assert.Equal("China (CN)", d.GetProperty("rows")[0].GetProperty("country").GetString());
        var week = await c.GetFromJsonAsync<JsonElement>("/api/firewalls/countries?days=7");
        Assert.Equal(2, week.GetProperty("daysKept").GetInt32());
        Assert.Equal(25L, week.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("mac").GetString() == Tv).GetProperty("up").GetInt64());      // 20 today and 5 yesterday; the 9 to RU isn't watched
        Assert.DoesNotContain(week.GetProperty("rows").EnumerateArray(), r => r.GetProperty("region").GetString() == "RU");
    }

    [Fact]
    public async Task Switching_it_off_forgets_what_it_kept_and_the_card_goes()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 10, 20) } };
        var (c, _, store, _, _) = await Ready(app, f);
        Assert.Equal(1, store.CountryDaysKept("firewalla"));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", countries = false });
        Assert.Equal(0, store.CountryDaysKept("firewalla"));
        Assert.Empty(store.CountryLearned("firewalla"));
        Assert.False((await c.GetFromJsonAsync<JsonElement>("/api/firewalls/countries")).GetProperty("enabled").GetBoolean());
        var asked = f.Asked.Count;
        await app.Services.GetRequiredService<NetworkGear>().Refresh(true, default);
        Assert.Equal(asked, f.Asked.Count);                                                                 // and nothing is asked
    }

    [Fact]
    public async Task Removing_the_firewall_forgets_the_countries_too()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 10, 20) } };
        var (c, _, store, _, g) = await Ready(app, f);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true });
        Assert.Equal(0, store.CountryDaysKept("firewalla"));
        Assert.False(g.Countries);
        Assert.Empty(g.CountryList);
    }

    [Fact]
    public async Task Nothing_is_asked_while_it_is_off_or_has_no_country()
    {
        using var app = new BamfApp();
        var f = new Fake();
        var (c, _, _, gear, g) = await Ready(app, f, list: Array.Empty<string>());
        await Again(gear, g);
        Assert.Empty(f.Asked);                                                                              // switched on, but nothing to watch
        Assert.Equal("waiting", (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0].GetProperty("countryState").GetString());
    }
}
