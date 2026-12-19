using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// A device's day-by-day figures from the firewall's daily history (the chart in its History panel) and the week's busiest in the scheduled
/// report. A day nobody was reading is a gap, not a quiet day. Firewalla is played by a stand-in and the clock is set by the test; nothing
/// here has run for a real week.
/// </summary>
[Collection("Endpoints")]
public class FirewallDeviceDaysTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string Local = "192.168.30.0/24";
    private const string Tv = "AA:BB:CC:00:00:01", Laptop = "AA:BB:CC:00:00:02";

    private const string Devices = """
        [
          {"id":"AA:BB:CC:00:00:01","ip":"192.168.30.11","name":"Living room TV","online":true,"totalDownload":1000,"totalUpload":100},
          {"id":"AA:BB:CC:00:00:02","ip":"192.168.30.12","name":"Laptop","online":true,"totalDownload":500,"totalUpload":50}
        ]
        """;

    private static async Task<(HttpClient C, HostStore Store, NetworkGear Gear)> Ready(BamfApp app, bool history = true)
    {
        var c = app.Client();
        app.Services.GetRequiredService<FirewallaGear>().Send = (req, _) => Task.FromResult(req.RequestUri!.AbsolutePath == "/v2/devices" ? (200, Devices) : (404, ""));
        var gear = app.Services.GetRequiredService<NetworkGear>();
        gear.LocalNow = () => new DateTime(2026, 12, 19, 10, 0, 0);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, totals = true, totalsHistory = history });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        var store = app.Services.GetRequiredService<HostStore>();
        store.ClearTotalsHistory("firewalla");                                                  // switching it on read once; the days below are the test's own
        store.UpsertSeen(Tv, "192.168.30.11", "", "", Local);
        store.UpsertSeen(Laptop, "192.168.30.12", "", "", Local);
        return (c, store, gear);
    }

    private static GearTotal T(string mac, long d, long u) => new("firewalla", mac, "", "", d, u);
    private static long IdOf(HostStore s, string mac) => s.GetAll().Single(h => h.Mac == mac).Id;

    [Fact]
    public async Task A_device_gets_one_figure_per_day_and_a_day_nobody_read_is_a_gap_not_a_quiet_day()
    {
        using var app = new BamfApp();
        var (c, store, _) = await Ready(app);
        store.SaveTotalsDay("firewalla", "2026-12-17", new[] { T(Tv, 3_000_000, 200_000), T(Laptop, 10, 1) });
        // 2026-12-18: BAMF wasn't reading
        store.SaveTotalsDay("firewalla", "2026-12-19", new[] { T(Tv, 1_000_000, 100_000) });                 // read, and the laptop moved nothing

        var d = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{IdOf(store, Tv)}/bandwidth");
        Assert.True(d.GetProperty("enabled").GetBoolean());
        Assert.Equal(14, d.GetProperty("days").GetInt32());
        var s = d.GetProperty("series").EnumerateArray().ToList();
        Assert.Equal(14, s.Count);
        Assert.Equal("2026-12-06", s[0].GetProperty("day").GetString());
        Assert.Equal("2026-12-19", s[13].GetProperty("day").GetString());                                    // today counts as the last day
        var by = s.ToDictionary(x => x.GetProperty("day").GetString()!);
        Assert.Equal((true, 3_000_000L, 200_000L), (by["2026-12-17"].GetProperty("read").GetBoolean(), by["2026-12-17"].GetProperty("down").GetInt64(), by["2026-12-17"].GetProperty("up").GetInt64()));
        Assert.False(by["2026-12-18"].GetProperty("read").GetBoolean());
        Assert.Equal(0, by["2026-12-18"].GetProperty("down").GetInt64());
        Assert.Equal(2, d.GetProperty("daysRead").GetInt32());
        Assert.Equal(4_000_000L, d.GetProperty("down").GetInt64());

        var l = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{IdOf(store, Laptop)}/bandwidth");
        var lby = l.GetProperty("series").EnumerateArray().ToDictionary(x => x.GetProperty("day").GetString()!);
        Assert.True(lby["2026-12-19"].GetProperty("read").GetBoolean());                                     // read that day, and it moved nothing
        Assert.Equal(0, lby["2026-12-19"].GetProperty("down").GetInt64());
        Assert.Equal(10L, l.GetProperty("down").GetInt64());
    }

    [Fact]
    public async Task The_range_is_one_of_three_and_older_days_than_it_are_left_out()
    {
        using var app = new BamfApp();
        var (c, store, _) = await Ready(app);
        store.SaveTotalsDay("firewalla", "2026-12-01", new[] { T(Tv, 5, 5) });
        store.SaveTotalsDay("firewalla", "2026-12-18", new[] { T(Tv, 7, 7) });
        var id = IdOf(store, Tv);
        var week = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/bandwidth?days=7");
        Assert.Equal(7, week.GetProperty("series").GetArrayLength());
        Assert.Equal(7L, week.GetProperty("down").GetInt64());                                               // the 1st is outside seven days
        var odd = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/bandwidth?days=99");
        Assert.Equal(14, odd.GetProperty("days").GetInt32());
        var month = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/bandwidth?days=30");
        Assert.Equal(12L, month.GetProperty("down").GetInt64());
    }

    [Fact]
    public async Task With_the_history_off_or_an_unknown_device_there_is_nothing_to_draw()
    {
        using var app = new BamfApp();
        var (c, store, _) = await Ready(app, history: false);
        var off = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{IdOf(store, Tv)}/bandwidth");
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, off.GetProperty("series").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/hosts/999999/bandwidth")).StatusCode);
    }

    [Fact]
    public async Task The_report_names_the_weeks_busiest_and_says_how_many_days_were_read_and_stays_quiet_with_one_day_or_no_history()
    {
        using var app = new BamfApp();
        var (c, store, gear) = await Ready(app);
        store.SetName(IdOf(store, Tv), "Lounge TV");
        await gear.Refresh(true, default);                                                                   // the snapshot the report's 24-hour line needs
        var reports = app.Services.GetRequiredService<ReportService>();
        store.ClearTotalsHistory("firewalla");
        var day = (int ago) => DateTime.Now.Date.AddDays(-ago).ToString("yyyy-MM-dd");

        store.SaveTotalsDay("firewalla", day(1), new[] { T(Tv, 5_000_000_000, 1_000_000), T(Laptop, 100, 10) });
        Assert.DoesNotContain("Busiest by Firewalla, last 7 days", reports.Compose(TimeSpan.FromDays(7)).Text);                    // one day isn't a week

        store.SaveTotalsDay("firewalla", day(2), new[] { T(Tv, 1_000_000_000, 0), T(Laptop, 200, 20) });
        var (_, text, fields) = reports.Compose(TimeSpan.FromDays(7));
        Assert.Contains("Busiest by Firewalla, last 7 days (2 of 7 days read): Lounge TV (down 5.59 GB, up 977 kB); 192.168.30.12 (down 300 B, up 30 B)", text);
        Assert.Contains(fields, f => f.Name == "Busiest by Firewalla, last 7 days (2 of 7 days read)");

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totalsHistory = false });
        Assert.DoesNotContain("Busiest by Firewalla, last 7 days", reports.Compose(TimeSpan.FromDays(7)).Text);
    }
}
