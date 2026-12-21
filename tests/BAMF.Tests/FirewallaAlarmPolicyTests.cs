using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// The two optional things done with Firewalla's alarms: quiet repeats (the first alarm of a kind for a device and a destination in a day is
/// told, the same again that day is only counted) and a history (every alarm read is kept for a month, told or not). Both off is how it
/// always worked. Firewalla is played by a stand-in built on its documented examples; nothing here has talked to a real one.
/// </summary>
[Collection("Endpoints")]
public class FirewallaAlarmPolicyTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string Mac = "AA:BB:CC:00:00:01";
    private const string OtherMac = "AA:BB:CC:00:00:02";

    // An alarm keeps its own time, so a test fixes the moment once: the same alarm read again must look the same.
    private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;
    private double Later(int minutes) => Math.Round(_start.AddMinutes(minutes).ToUnixTimeMilliseconds() / 1000.0, 3);
    private static string Alarm(long aid, int type, double ts, string message = "Suspicious activity.") =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""{"aid":{{aid}},"type":{{type}},"message":"{{message}}","ts":{{ts}},"gid":"g1"}""");

    private static string Detail(string mac, string domain) =>
        $$"""{"aid":1,"type":1,"message":"x","ts":1,"gid":"g1","device":{"name":"Box","id":"{{mac.ToLowerInvariant()}}","ip":"192.168.30.11"},"remote":{"ip":"203.0.113.9","domain":"{{domain}}","region":"us"},"direction":"outbound"}""";

    private sealed class Fake
    {
        public string[] List = Array.Empty<string>();
        public Func<long, (int, string)> DetailFor = _ => (200, Detail(Mac, "a.example.com"));
        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/v2/alarms") return Task.FromResult((200, $$"""{"count":{{List.Length}},"results":[{{string.Join(",", List)}}],"next_cursor":null}"""));
            if (path.StartsWith("/v2/alarms/g1/")) return Task.FromResult(DetailFor(long.Parse(path[(path.LastIndexOf('/') + 1)..])));
            return Task.FromResult((404, ""));
        }
    }

    private static async Task<(HttpClient C, Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G)> Ready(BamfApp app, bool quiet, bool history)
    {
        var c = app.Client();
        var f = new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, alarms = true, alarmQuiet = quiet, alarmHistory = history });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        await c.PostAsJsonAsync("/api/settings/gear", new { events = true, eventThreats = true });
        return (c, f, app.Services.GetRequiredService<HostStore>(), app.Services.GetRequiredService<NetworkGear>(), g);
    }

    /// <summary>One more read with these alarms in the list, past the ten-minute wait between alerts.</summary>
    private static async Task Read(Fake f, HostStore store, NetworkGear gear, FirewallaGear g, params string[] alarms)
    {
        f.List = alarms;
        g.Reset();
        store.SetSetting("gearThreatAt", "");
        await gear.Refresh(true, default);
    }

    // ---------- both off: as it always was ----------

    [Fact]
    public async Task With_both_off_every_alarm_is_told_and_nothing_is_kept()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: false, history: false);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)), Alarm(9, 1, Later(3)));
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Firewalla raised 3 alarms", alert.Title);
        Assert.DoesNotContain("held back", alert.Detail);
        Assert.Equal(0, store.CountAlarmLog("firewalla"));
        Assert.True(string.IsNullOrEmpty(store.GetSetting("firewallaAlarmQuietSeen")));
        Assert.False(gear.AlarmQuietOn("firewalla"));
        Assert.False(gear.AlarmHistoryOn("firewalla"));
    }

    // ---------- quiet repeats ----------

    [Fact]
    public async Task A_repeat_of_the_same_kind_for_the_same_device_and_destination_is_held_and_counted_in_the_alert()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: true, history: false);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)), Alarm(9, 1, Later(3)));
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Firewalla raised an alarm: Security activity", alert.Title);         // one told, two held
        Assert.Contains("Plus 2 repeats of alarms already told, held back since the last alert.", alert.Detail);
    }

    [Fact]
    public async Task A_new_destination_a_new_kind_or_a_new_device_is_told_again()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: true, history: false);
        f.DetailFor = aid => aid switch
        {
            9 => (200, Detail(Mac, "b.example.com")),            // the same device and kind, somewhere new
            11 => (200, Detail(OtherMac, "a.example.com")),      // another device
            _ => (200, Detail(Mac, "a.example.com")),
        };
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)), Alarm(9, 1, Later(3)), Alarm(10, 2, Later(4)), Alarm(11, 1, Later(5)));
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Firewalla raised 4 alarms", alert.Title);                             // 7, 9, 10 and 11; 8 is the only repeat
        Assert.Contains("Plus 1 repeat of alarms", alert.Detail);
    }

    [Fact]
    public async Task An_alarm_whose_device_could_not_be_looked_up_is_always_told_never_held()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: true, history: false);
        f.DetailFor = _ => (500, "");
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));
        Assert.Equal("Firewalla raised 2 alarms", Assert.Single(store.GetAlerts(50)).Title);
    }

    [Fact]
    public async Task The_next_day_the_same_kind_is_told_again()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: true, history: false);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)));
        Assert.Single(store.GetAlerts(50));
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));         // the same day: held
        Assert.Single(store.GetAlerts(50));
        gear.LocalNow = () => DateTime.Now.AddDays(1);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)), Alarm(9, 1, Later(3)));
        Assert.Equal(2, store.GetAlerts(50).Count);                                          // a new day, a new first
        gear.LocalNow = () => DateTime.Now;
    }

    [Fact]
    public async Task Held_repeats_with_nothing_else_to_say_send_nothing_and_are_counted_in_the_next_alert()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: true, history: false);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)));
        Assert.Single(store.GetAlerts(50));
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));         // a repeat: no alert
        Assert.Single(store.GetAlerts(50));
        f.DetailFor = aid => aid == 9 ? (200, Detail(Mac, "b.example.com")) : (200, Detail(Mac, "a.example.com"));
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)), Alarm(9, 1, Later(3)));
        var latest = store.GetAlerts(50)[0];
        Assert.Equal("Firewalla raised an alarm: Security activity", latest.Title);
        Assert.Contains("Plus 1 repeat of alarms already told", latest.Detail);
        await Read(f, store, gear, g, Alarm(10, 2, Later(4)));                                // told once, then the count starts again
        Assert.DoesNotContain("held back", store.GetAlerts(50)[0].Detail);
    }

    [Fact]
    public async Task Switching_quiet_repeats_off_forgets_the_day_and_the_count()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app, quiet: true, history: false);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));
        Assert.False(string.IsNullOrEmpty(store.GetSetting("firewallaAlarmQuietSeen")));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", alarmQuiet = false });
        Assert.True(string.IsNullOrEmpty(store.GetSetting("firewallaAlarmQuietSeen")));
        Assert.True(string.IsNullOrEmpty(store.GetSetting("firewallaAlarmHeld")));
    }

    // ---------- history ----------

    [Fact]
    public async Task The_history_keeps_every_alarm_told_or_held_once_each_and_read_again_adds_nothing()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app, quiet: true, history: true);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));
        Assert.Equal(2, store.CountAlarmLog("firewalla"));
        var a = await c.GetFromJsonAsync<JsonElement>("/api/firewalls/alarms?days=1");
        Assert.Equal(2, a.GetProperty("total").GetInt32());
        var rows = a.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(new[] { "held", "told" }, rows.Select(r => r.GetProperty("status").GetString()).ToArray());   // newest first
        var told = rows[1];
        Assert.Equal(("Security activity", Mac, "a.example.com", "US"), (told.GetProperty("title").GetString(), told.GetProperty("mac").GetString(), told.GetProperty("remote").GetString(), told.GetProperty("region").GetString()));
        Assert.Equal("United States (US)", told.GetProperty("regionName").GetString());
    }

    [Fact]
    public async Task With_only_the_history_on_everything_is_told_as_before_and_kept_as_told()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: false, history: true);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));
        Assert.Equal("Firewalla raised 2 alarms", Assert.Single(store.GetAlerts(50)).Title);
        Assert.All(store.GetAlarmLog("firewalla", DateTime.UtcNow.AddDays(-1).ToString("o")).Rows, r => Assert.Equal("told", r.Status));
    }

    [Fact]
    public async Task Alarms_already_there_when_it_started_are_kept_as_earlier_with_no_alert_and_no_lookup()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var f = new Fake { List = new[] { Alarm(1, 1, Later(-30)), Alarm(2, 2, Later(-20)) } };
        app.Services.GetRequiredService<FirewallaGear>().Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, alarms = true, alarmHistory = true });
        await c.PostAsJsonAsync("/api/settings/gear", new { events = true, eventThreats = true });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        var store = app.Services.GetRequiredService<HostStore>();
        Assert.Empty(store.GetAlerts(50));
        var rows = store.GetAlarmLog("firewalla", DateTime.UtcNow.AddDays(-1).ToString("o")).Rows;
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(("earlier", ""), (r.Status, r.Mac)));
    }

    [Fact]
    public async Task The_history_forgets_what_is_over_thirty_days_old()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app, quiet: false, history: true);
        store.SaveAlarmLog("firewalla", new[] { (new GearEvent("firewalla", DateTime.UtcNow.AddDays(-31).ToString("o"), "threat", "Old", "", Id: "g1:1"), "told"), (new GearEvent("firewalla", DateTime.UtcNow.AddDays(-29).ToString("o"), "threat", "Recent", "", Id: "g1:2"), "told") });
        Assert.Equal(2, store.CountAlarmLog("firewalla"));
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)));
        Assert.Equal(2, store.CountAlarmLog("firewalla"));                                   // the recent one and the new one; the 31-day-old one went
        Assert.DoesNotContain(store.GetAlarmLog("firewalla", "0001").Rows, r => r.Title == "Old");
    }

    [Fact]
    public async Task Switching_the_history_off_forgets_it_and_the_card_data_is_refused_until_it_is_on_again()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app, quiet: false, history: true);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)));
        Assert.Equal(1, store.CountAlarmLog("firewalla"));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", alarmHistory = false });
        Assert.Equal(0, store.CountAlarmLog("firewalla"));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await c.GetAsync("/api/firewalls/alarms")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, (await c.GetAsync("/api/firewalls/alarms/export")).StatusCode);
    }

    [Fact]
    public async Task Removing_the_firewall_forgets_the_history_the_day_and_both_switches()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app, quiet: true, history: true);
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 1, Later(2)));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true });
        Assert.Equal(0, store.CountAlarmLog("firewalla"));
        Assert.False(gear.AlarmQuietOn("firewalla"));
        Assert.False(gear.AlarmHistoryOn("firewalla"));
        Assert.True(string.IsNullOrEmpty(store.GetSetting("firewallaAlarmQuietSeen")));
    }

    // ---------- the API ----------

    [Fact]
    public async Task The_firewalls_answer_carries_the_two_switches_and_how_much_is_kept()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app, quiet: false, history: false);
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.False(s.GetProperty("alarmQuiet").GetBoolean());
        Assert.False(s.GetProperty("alarmHistory").GetBoolean());
        Assert.Equal(30, s.GetProperty("alarmHistoryDays").GetInt32());
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", alarmQuiet = true, alarmHistory = true });
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)));
        s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.True(s.GetProperty("alarmQuiet").GetBoolean());
        Assert.True(s.GetProperty("alarmHistory").GetBoolean());
        Assert.Equal(1, s.GetProperty("alarmHistoryCount").GetInt32());
    }

    [Fact]
    public async Task The_csv_has_a_header_every_alarm_in_the_range_oldest_first_and_cells_that_cannot_run_as_formulas()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app, quiet: true, history: true);
        f.DetailFor = aid => (200, Detail(Mac, aid == 8 ? "=cmd|' /C calc'!A0" : "a.example.com"));
        await Read(f, store, gear, g, Alarm(7, 1, Later(1)), Alarm(8, 2, Later(2)));
        var csv = await (await c.GetAsync("/api/firewalls/alarms/export?days=7")).Content.ReadAsStringAsync();
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("Time (UTC),Alarm,Device,MAC address,Remote,Country code,Told,Message", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Contains("Security activity", lines[1]);
        Assert.DoesNotContain(",=cmd", csv);                                                   // a leading = is made harmless
        Assert.Contains("told", lines[1]);
    }
}
