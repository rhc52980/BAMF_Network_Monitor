using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// The daily history of Firewalla's bandwidth totals. Firewalla counts a rolling 24 hours, so a day's row is the last reading that day,
/// not a sum of readings. Firewalla is played by a stand-in and the clock is set by the test; nothing here has run for a real week.
/// </summary>
[Collection("Endpoints")]
public class FirewallaTotalsHistoryTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";

    private static string Devices(long tvDown, long laptopDown, bool laptop = true)
    {
        var all = new List<string> { $$"""{"id":"AA:BB:CC:00:00:01","ip":"192.168.30.11","name":"Living room TV","online":true,"totalDownload":{{tvDown}},"totalUpload":100}""" };
        if (laptop) all.Add($$"""{"id":"AA:BB:CC:00:00:02","ip":"192.168.30.12","name":"Laptop","online":true,"totalDownload":{{laptopDown}},"totalUpload":50}""");
        return "[" + string.Join(",", all) + "]";
    }

    private sealed class Fake
    {
        public string Body = Devices(1000, 500);
        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _) =>
            Task.FromResult(req.RequestUri!.AbsolutePath == "/v2/devices" ? (200, Body) : (404, ""));
    }

    private static async Task<(HttpClient C, Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G, DateTime[] Now)> Ready(BamfApp app, bool history = true)
    {
        var c = app.Client();
        var f = new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;
        var gear = app.Services.GetRequiredService<NetworkGear>();
        var now = new[] { new DateTime(2026, 12, 19, 10, 0, 0) };
        gear.LocalNow = () => now[0];
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, totals = true, totalsHistory = history });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        return (c, f, app.Services.GetRequiredService<HostStore>(), gear, g, now);
    }

    private static async Task Read(NetworkGear gear, FirewallaGear g) { g.Reset(); await gear.Refresh(true, default); }
    private static async Task<JsonElement> Totals(HttpClient c, int days) => await c.GetFromJsonAsync<JsonElement>("/api/firewalls/totals?days=" + days);
    private static long Down(JsonElement t, int i) => t.GetProperty("devices")[i].GetProperty("down").GetInt64();

    // ---------- the store ----------

    [Fact]
    public void A_day_keeps_its_last_reading_and_a_device_that_went_quiet_drops_out_of_it()
    {
        var path = Path.Combine(Path.GetTempPath(), "bamf-th-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new HostStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bamf:DatabasePath"] = path }).Build());
            GearTotal T(string mac, long d, long u, string name = "") => new("firewalla", mac, name, "", d, u);
            store.SaveTotalsDay("firewalla", "2026-12-18", new[] { T("aa:bb:cc:00:00:01", 100, 10, "TV"), T("AA:BB:CC:00:00:02", 50, 5, "Laptop") });
            store.SaveTotalsDay("firewalla", "2026-12-19", new[] { T("AA:BB:CC:00:00:01", 300, 30, "TV") });
            store.SaveTotalsDay("firewalla", "2026-12-19", new[] { T("AA:BB:CC:00:00:01", 400, 40, "TV") });       // a later reading the same day replaces the earlier one

            var h = store.GetTotalsHistory("firewalla", "2026-12-18");
            Assert.Equal(2, h.DaysRecorded);
            Assert.Equal("2026-12-18", h.FirstDay);
            var tv = h.Devices.Single(d => d.Mac == "AA:BB:CC:00:00:01");                                     // the MAC is kept upper case
            Assert.Equal((500L, 50L, "TV"), (tv.DownBytes, tv.UpBytes, tv.Name));                              // 100 + 400, not 100 + 300 + 400
            Assert.Equal((50L, 5L), (h.Devices.Single(d => d.Mac.EndsWith("02")).DownBytes, h.Devices.Single(d => d.Mac.EndsWith("02")).UpBytes));

            var today = store.GetTotalsHistory("firewalla", "2026-12-19");
            Assert.Equal(1, today.DaysRecorded);
            Assert.Single(today.Devices);                                                                       // the laptop moved nothing that day
            Assert.Equal(0, store.GetTotalsHistory("firewalla", "2026-12-20").DaysRecorded);
            Assert.Equal(0, store.GetTotalsHistory("someone-else", "2026-12-01").DaysRecorded);                 // each firewall has its own
            Assert.Equal(2, store.TotalsHistoryDays("firewalla"));

            store.ClearTotalsHistory("firewalla");
            Assert.Equal(0, store.TotalsHistoryDays("firewalla"));
        }
        finally { SqliteConnection.ClearAllPools(); try { File.Delete(path); } catch { /* temp file */ } }
    }

    [Fact]
    public void An_older_database_gets_the_table_without_losing_anything_and_old_days_age_out()
    {
        var path = Path.Combine(Path.GetTempPath(), "bamf-th-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var old = new SqliteConnection($"Data Source={path}"))
            {
                old.Open();
                using var cmd = old.CreateCommand();
                cmd.CommandText = "CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL); INSERT INTO settings VALUES ('keep', 'me');";
                cmd.ExecuteNonQuery();
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bamf:DatabasePath"] = path }).Build();
            var store = new HostStore(config);
            Assert.Equal("me", store.GetSetting("keep"));
            store.SaveTotalsDay("firewalla", "2020-01-01", new[] { new GearTotal("firewalla", "AA:BB:CC:00:00:01", "", "", 1, 1) });
            store.SaveTotalsDay("firewalla", DateTime.Now.ToString("yyyy-MM-dd"), new[] { new GearTotal("firewalla", "AA:BB:CC:00:00:01", "", "", 1, 1) });
            store.PruneEvents();                                                                               // the history window clears what is older
            Assert.Equal(1, store.TotalsHistoryDays("firewalla"));
            Assert.Equal(1, new HostStore(config).TotalsHistoryDays("firewalla"));                              // and opening it again changes nothing
        }
        finally { SqliteConnection.ClearAllPools(); try { File.Delete(path); } catch { /* temp file */ } }
    }

    // ---------- recording ----------

    [Fact]
    public async Task Nothing_is_kept_while_the_history_is_off_and_the_card_is_the_last_24_hours_whatever_range_is_asked_for()
    {
        using var app = new BamfApp();
        var (c, _, store, gear, g, _) = await Ready(app, history: false);
        await Read(gear, g);
        Assert.Equal(0, store.TotalsHistoryDays("firewalla"));
        var t = await Totals(c, 7);
        Assert.True(t.GetProperty("enabled").GetBoolean());
        Assert.False(t.GetProperty("history").GetBoolean());
        Assert.Equal(1, t.GetProperty("days").GetInt32());                                                      // asked for 7, got what it has
        Assert.Equal(1000L, Down(t, 0));
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.False(s.GetProperty("totalsHistory").GetBoolean());
        Assert.Equal(0, s.GetProperty("totalsHistoryDays").GetInt32());
    }

    [Fact]
    public async Task Switching_it_on_reads_at_once_and_the_card_adds_up_the_days_kept()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g, now) = await Ready(app);
        Assert.Equal(1, store.TotalsHistoryDays("firewalla"));                                                  // the first reading was kept as soon as it was switched on

        now[0] = new DateTime(2026, 12, 20, 9, 0, 0);
        f.Body = Devices(2000, 700);
        await Read(gear, g);
        now[0] = new DateTime(2026, 12, 20, 22, 0, 0);
        f.Body = Devices(2500, 900);                                                                            // the same day, later: this replaces the 2000
        await Read(gear, g);

        var day1 = await Totals(c, 1);
        Assert.Equal(2500L, Down(day1, 0));                                                                     // the 24-hour view is Firewalla's latest
        var week = await Totals(c, 7);
        Assert.True(week.GetProperty("history").GetBoolean());
        Assert.Equal(7, week.GetProperty("days").GetInt32());
        Assert.Equal(2, week.GetProperty("daysRecorded").GetInt32());
        Assert.Equal("2026-12-19", week.GetProperty("since").GetString());
        Assert.Equal(1000L + 2500L, Down(week, 0));                                                             // the 19th's reading plus the 20th's last, not all three
        Assert.Equal(500L + 900L, Down(week, 1));
        Assert.Equal(2, week.GetProperty("count").GetInt32());
        Assert.Equal(1000L + 2500L + 500L + 900L, week.GetProperty("down").GetInt64());
        Assert.Equal(2, (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0].GetProperty("totalsHistoryDays").GetInt32());
    }

    [Fact]
    public async Task A_reading_that_says_what_the_last_one_did_is_not_written_again_so_midnight_cannot_copy_a_day()
    {
        using var app = new BamfApp();
        var (_, _, store, gear, g, now) = await Ready(app);
        now[0] = new DateTime(2026, 12, 20, 0, 5, 0);
        await Read(gear, g);                                                                                    // nothing has changed since 10:00 yesterday
        Assert.Equal(1, store.TotalsHistoryDays("firewalla"));
        Assert.Equal(1, store.GetTotalsHistory("firewalla", "2026-12-01").DaysRecorded);
        Assert.Equal("2026-12-19", store.GetTotalsHistory("firewalla", "2026-12-01").FirstDay);
    }

    [Fact]
    public async Task A_range_counts_today_as_its_first_day_and_leaves_out_days_before_it()
    {
        using var app = new BamfApp();
        var (c, f, _, gear, g, now) = await Ready(app);                                                         // the 19th: 1000
        for (var day = 20; day <= 26; day++)
        {
            now[0] = new DateTime(2026, 12, day, 12, 0, 0);
            f.Body = Devices(100 * day, 1, laptop: false);
            await Read(gear, g);
        }
        // Today is the 26th: the last seven days are the 20th to the 26th, so the 19th's 1000 is out.
        var week = await Totals(c, 7);
        Assert.Equal(7, week.GetProperty("daysRecorded").GetInt32());
        Assert.Equal(Enumerable.Range(20, 7).Sum(d => 100L * d), Down(week, 0));
        var month = await Totals(c, 30);
        Assert.Equal(8, month.GetProperty("daysRecorded").GetInt32());
        Assert.Equal(1000L + Enumerable.Range(20, 7).Sum(d => 100L * d), Down(month, 0));
        Assert.Equal(7, (await Totals(c, 7)).GetProperty("days").GetInt32());
        Assert.Equal(1, (await Totals(c, 3)).GetProperty("days").GetInt32());                                   // a range it doesn't offer is the 24 hours
    }

    [Fact]
    public async Task Turning_the_history_off_stops_recording_keeps_the_days_and_brings_the_chips_back_when_it_is_on_again()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g, now) = await Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totalsHistory = false });
        now[0] = new DateTime(2026, 12, 20, 12, 0, 0);
        f.Body = Devices(9999, 1);
        await Read(gear, g);
        Assert.Equal(1, store.TotalsHistoryDays("firewalla"));                                                  // the 20th wasn't kept
        Assert.False((await Totals(c, 7)).GetProperty("history").GetBoolean());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totalsHistory = true });
        Assert.Equal(2, store.TotalsHistoryDays("firewalla"));                                                  // on again: it reads at once, and the old day is still there
        Assert.True((await Totals(c, 7)).GetProperty("history").GetBoolean());
    }

    [Fact]
    public async Task The_history_needs_the_totals_and_removing_Firewalla_forgets_it()
    {
        using var app = new BamfApp();
        var (c, _, store, gear, g, _) = await Ready(app);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totals = false });
        var off = await Totals(c, 7);
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.False(off.GetProperty("history").GetBoolean());
        Assert.Equal(0, off.GetProperty("devices").GetArrayLength());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totals = true });
        Assert.True(store.TotalsHistoryDays("firewalla") >= 1);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true });
        Assert.Equal(0, store.TotalsHistoryDays("firewalla"));
        Assert.Equal("false", store.GetSetting("firewallaTotalsHistory"));
        _ = gear; _ = g;
    }

    [Fact]
    public async Task The_ranges_are_open_to_signed_in_people_only()
    {
        using var app = new BamfApp(settings: new() { ["Bamf:Password"] = "main-pass" });
        var anon = app.Client();
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/firewalls/totals?days=30")).StatusCode);
    }
}
