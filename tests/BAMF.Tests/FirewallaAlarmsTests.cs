using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// Firewalla's alarms as security alerts: which kinds are read, how the list is asked for, that what was already there is history,
/// that one is never told twice, and that nothing claims Firewalla blocked anything. The answers follow Firewalla's documented
/// examples and are played by a stand-in; nothing here has talked to a real Firewalla.
/// </summary>
[Collection("Endpoints")]
public class FirewallaAlarmsTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";

    private static double Ago(int minutes) => Math.Round(DateTimeOffset.UtcNow.AddMinutes(-minutes).ToUnixTimeMilliseconds() / 1000.0, 3);

    // Switching alarms on reads once, which sets where BAMF starts from (now). An alarm that is news has to be later than that.
    private static double Later(int minutes) => Ago(-minutes);
    private static string Alarm(int type, double ts, string message, int aid = 1) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""{"aid":{{aid}},"type":{{type}},"message":"{{message}}","ts":{{ts}},"gid":"g1"}""");
    private static string Page(string[] alarms, string? next = null) =>
        $$"""{"count":{{alarms.Length}},"results":[{{string.Join(",", alarms)}}],"next_cursor":{{(next is null ? "null" : "\"" + next + "\"")}}}""";

    private sealed class Fake
    {
        public readonly List<string> Calls = new();
        public readonly List<string> Queries = new();
        public readonly List<string?> Auth = new();
        public int AlarmStatus = 200, DevicesStatus = 200;
        public string[] First = Array.Empty<string>();
        public string[]? Second;
        public string? NextCursor;
        public string Devices = "[]";

        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            Calls.Add(req.Method + " " + req.RequestUri!.AbsolutePath);
            Queries.Add(req.RequestUri.Query);
            Auth.Add(req.Headers.Authorization?.ToString());
            if (req.RequestUri.AbsolutePath == "/v2/devices") return Task.FromResult((DevicesStatus, DevicesStatus == 200 ? Devices : "{}"));
            if (req.RequestUri.AbsolutePath != "/v2/alarms") return Task.FromResult((404, ""));
            if (AlarmStatus != 200) return Task.FromResult((AlarmStatus, "{}"));
            var cursor = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query)["cursor"];
            return Task.FromResult((200, cursor is null ? Page(First, Second is null ? null : NextCursor) : Page(Second ?? Array.Empty<string>())));
        }
    }

    private static async Task<(HttpClient C, Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G)> Ready(BamfApp app, bool alarms = true, bool threats = true)
    {
        var c = app.Client();
        var f = new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, alarms });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        if (threats) await c.PostAsJsonAsync("/api/settings/gear", new { events = true, eventThreats = true });
        return (c, f, app.Services.GetRequiredService<HostStore>(), app.Services.GetRequiredService<NetworkGear>(), g);
    }

    // ---------- reading the list ----------

    [Fact]
    public void Only_the_kinds_that_are_security_are_kept_and_the_time_is_read_either_way()
    {
        var (events, next) = FirewallaGear.ParseAlarms(Page(new[]
        {
            Alarm(1, 1_800_000_000.5, "Suspicious activity from 203.0.113.9."),
            Alarm(2, 1_800_000_001, "Abnormal upload from My Laptop."),
            Alarm(5, 1_800_000_002, "Found a new device iPhone connected to your network."),      // BAMF tells new devices itself
            Alarm(7, 1_800_000_003, "Device offline."),
            Alarm(10, 1_800_000_004, "Porn activity."),                                           // content filtering, not security
            Alarm(14, 1_800_000_005, "Port 3389 opened by UPnP."),
            Alarm(16, 1_800_000_006, "Large upload."),
            """{"aid":9,"type":1,"message":"ts as text","ts":"1800000007.25"}""",
            """{"aid":10,"type":1,"message":"no time"}""",
        }, "abc"));
        Assert.Equal(new[] { "Security activity", "Abnormal upload", "Open port", "Large upload", "Security activity" }, events.Select(e => e.Title).ToArray());
        Assert.Equal("abc", next);
        Assert.All(events, e => Assert.Equal(("firewalla", "threat", false, false), (e.Source, e.Kind, e.Blocked, e.BlockKnown)));
        Assert.Equal("Suspicious activity from 203.0.113.9.", events[0].Detail);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_500).UtcDateTime.ToString("o"), events[0].At);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_007_250).UtcDateTime.ToString("o"), events[4].At);
    }

    [Fact]
    public void A_long_message_is_cut_and_an_answer_that_is_not_a_list_is_refused()
    {
        var (events, next) = FirewallaGear.ParseAlarms(Page(new[] { Alarm(1, 1_800_000_000, new string('x', 900)) }));
        Assert.Equal(300, events[0].Detail.Length);
        Assert.Null(next);
        Assert.Contains("wasn't what BAMF expected", Assert.Throws<InvalidOperationException>(() => FirewallaGear.ParseAlarms("""{"error":"no"}""")).Message);
    }

    [Fact]
    public async Task The_list_is_asked_for_by_time_and_kind_with_the_token_in_a_header_and_every_page_is_followed()
    {
        using var app = new BamfApp();
        var (_, f, _, _, g) = await Ready(app);
        f.First = new[] { Alarm(1, Ago(30), "first page", 1) };
        f.Second = new[] { Alarm(14, Ago(60), "second page", 2) };
        f.NextCursor = "next=1&x";
        f.Calls.Clear(); f.Queries.Clear(); f.Auth.Clear(); g.Reset();       // switching on has already read once
        var read = await g.ReadAlarms(default);
        Assert.Equal(new[] { "first page", "second page" }, read!.Select(e => e.Detail).ToArray());            // newest first
        var alarmCalls = f.Calls.Select((c, i) => (c, i)).Where(x => x.c == "GET /v2/alarms").Select(x => System.Web.HttpUtility.ParseQueryString(f.Queries[x.i])).ToList();
        Assert.Equal(2, alarmCalls.Count);
        Assert.Matches(@"^ts:>\d+\.\d{3} type:1,2,14,16$", alarmCalls[0]["query"]);
        Assert.Equal("500", alarmCalls[0]["limit"]);
        Assert.Null(alarmCalls[0]["cursor"]);
        Assert.Equal("next=1&x", alarmCalls[1]["cursor"]);                                                     // sent encoded, read back whole
        Assert.All(f.Auth, a => Assert.Equal("Token " + Token, a));
    }

    [Fact]
    public async Task Nothing_is_asked_while_alarms_are_off_and_the_interval_and_a_failure_are_kept_apart_from_the_devices()
    {
        using var app = new BamfApp();
        var (c, f, _, _, g) = await Ready(app, alarms: false);
        Assert.Null(await g.ReadAlarms(default));
        Assert.DoesNotContain(f.Calls, x => x.EndsWith("/v2/alarms"));

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", alarms = true });
        await g.ReadAlarms(default);
        await g.ReadAlarms(default);
        Assert.Single(f.Calls, x => x == "GET /v2/alarms");                                                    // once per interval

        f.DevicesStatus = 500;
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.ReadHosts(default));
        Assert.NotNull(await g.ReadAlarms(default));                                                          // a failing device list doesn't stop the alarms

        g.Reset();
        f.AlarmStatus = 401;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => g.ReadAlarms(default));
        Assert.Contains("Read Only", ex.Message);
        Assert.DoesNotContain(Token, ex.Message);
        f.AlarmStatus = 200;
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.ReadAlarms(default));                     // waits out the interval after a failure
    }

    // ---------- what becomes an alert ----------

    [Fact]
    public async Task What_was_there_when_it_was_switched_on_is_history_and_what_comes_after_is_one_alert_that_claims_no_blocking()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app);
        f.First = new[] { Alarm(1, Ago(300), "Old activity", 1) };
        g.Reset();
        await gear.Refresh(true, default);
        Assert.Empty(store.GetAlerts(50));                                                                    // the first read only sets where it starts from

        f.First = new[] { Alarm(14, Later(2), "Port 3389 opened.", 3), Alarm(2, Later(1), "Abnormal upload from My Laptop.", 2), Alarm(1, Ago(300), "Old activity", 1) };
        g.Reset();
        await gear.Refresh(true, default);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal(("security", "Firewalla raised 2 alarms"), (alert.Kind, alert.Title));
        Assert.Contains("1 x Open port", alert.Detail);
        Assert.Contains("1 x Abnormal upload", alert.Detail);
        Assert.DoesNotContain("Old activity", alert.Detail);
        Assert.DoesNotContain("blocked", alert.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not stopped", alert.Detail, StringComparison.OrdinalIgnoreCase);

        g.Reset();
        await gear.Refresh(true, default);                                                                    // the same list again: nothing new
        Assert.Single(store.GetAlerts(50));
    }

    [Fact]
    public async Task One_alarm_is_told_with_its_own_words_and_the_status_line_says_what_was_read()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app);
        await gear.Refresh(true, default);                                                                    // baseline: an empty list
        f.First = new[] { Alarm(1, Later(1), "Suspicious activity from 203.0.113.9.", 5) };
        g.Reset();
        await gear.Refresh(true, default);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Firewalla raised an alarm: Security activity", alert.Title);
        Assert.Equal("Suspicious activity from 203.0.113.9.", alert.Detail);

        var src = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("ok", src.GetProperty("alarmState").GetString());
        Assert.Contains("1 alarm in the last day", src.GetProperty("alarmDetail").GetString());
    }

    [Fact]
    public async Task Without_gateway_events_threats_nothing_is_read_and_the_card_says_what_to_switch_on()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, _) = await Ready(app, threats: false);
        await gear.Refresh(true, default);
        Assert.DoesNotContain("GET /v2/alarms", f.Calls);
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.True(s.GetProperty("alarms").GetBoolean());
        Assert.Equal("waiting", s.GetProperty("alarmState").GetString());
        Assert.Contains("Gateway events", s.GetProperty("alarmDetail").GetString());
        Assert.False((await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("alertsOn").GetBoolean());
        Assert.Empty(store.GetAlerts(50));
    }

    [Fact]
    public async Task Switching_alarms_off_and_on_again_starts_from_then_not_from_a_backlog()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app);
        await gear.Refresh(true, default);
        f.First = new[] { Alarm(1, Later(1), "First one", 1) };
        g.Reset();
        await gear.Refresh(true, default);
        Assert.Single(store.GetAlerts(50));

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", alarms = false });
        Assert.Equal("", store.GetSetting("gearThreatMark:firewalla"));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", alarms = true });
        await gear.Refresh(true, default);
        Assert.Single(store.GetAlerts(50));                                                                   // "First one" is not told again, nor is anything that was there
    }

    [Fact]
    public async Task Removing_firewalla_forgets_its_alarms_switch_and_place()
    {
        using var app = new BamfApp();
        var (c, f, store, gear, g) = await Ready(app);
        f.First = new[] { Alarm(1, Ago(2), "One", 1) };
        await gear.Refresh(true, default);
        var gone = (await (await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sources")[0];
        Assert.False(gone.GetProperty("alarms").GetBoolean());
        Assert.Equal("", store.GetSetting("gearThreatMark:firewalla"));
        Assert.Equal("off", gone.GetProperty("alarmState").GetString());
    }

    // ---------- the wording ----------

    [Fact]
    public void Intrusion_events_keep_their_wording_and_a_firewalls_alarms_get_theirs()
    {
        var ids = new GearEvent("unifi", "2026-12-19T10:00:00.0000000Z", "threat", "ET SCAN Nmap", "from 203.0.113.9", Blocked: true);
        Assert.Equal("Your gateway blocked a threat: ET SCAN Nmap", GatewayEvents.Summarize(new[] { ids }).Title);
        var alarm = new GearEvent("firewalla", "2026-12-19T10:00:00.0000000Z", "threat", "Open port", "Port 3389 opened.", false, false);
        Assert.Equal("Firewalla raised an alarm: Open port", GatewayEvents.Summarize(new[] { alarm }).Title);
        var many = GatewayEvents.Summarize(new[] { alarm, alarm with { Title = "Large upload" }, alarm });
        Assert.Equal("Firewalla raised 3 alarms", many.Title);
        Assert.StartsWith("Most often: 2 x Open port; 1 x Large upload", many.Detail);
        Assert.Equal("Your firewall raised an alarm: Open port", GatewayEvents.Summarize(new[] { alarm with { Source = "someone-else" } }).Title);
    }
}
