using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// A Firewalla alarm told with the device it was about: looked up only for alarms that are news, once each and a few at a time, named by
/// BAMF's own name for the device, routed by that device's tags when a batch is about one device, and told plainly when the lookup fails.
/// Firewalla is played by a stand-in built on its documented examples; nothing here has talked to a real one.
/// </summary>
[Collection("Endpoints")]
public class FirewallaAlarmDeviceTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string Mac = "AA:BB:CC:00:00:01";
    private const string Local = "192.168.30.0/24";

    private static double Later(int minutes) => Math.Round(DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeMilliseconds() / 1000.0, 3);
    private static string Alarm(long aid, int type, double ts, string message) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""{"aid":{{aid}},"type":{{type}},"message":"{{message}}","ts":{{ts}},"gid":"g1"}""");

    private const string Detail = """
        {"aid":7,"type":1,"message":"x","ts":1,"gid":"g1",
         "device":{"name":"Linux box","id":"aa:bb:cc:00:00:01","ip":"192.168.30.11","network":{"id":"n1","name":"Lan 1"},"group":{"id":"1","name":"Guest"}},
         "remote":{"ip":"203.0.113.9","domain":"examplebotnetdomain.com","rootDomain":"examplebotnetdomain.com","region":"us","category":"intel"},
         "direction":"outbound","protocol":"tcp"}
        """;

    private sealed class Fake
    {
        public readonly List<string> Calls = new();
        public string[] List = Array.Empty<string>();
        public Func<string, (int, string)>? DetailFor;
        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            var path = req.RequestUri!.AbsolutePath;
            Calls.Add(path);
            if (path == "/v2/alarms") return Task.FromResult((200, $$"""{"count":{{List.Length}},"results":[{{string.Join(",", List)}}],"next_cursor":null}"""));
            if (path.StartsWith("/v2/alarms/")) return Task.FromResult(DetailFor?.Invoke(path) ?? (200, Detail));
            return Task.FromResult((404, ""));
        }
        public int DetailCalls => Calls.Count(c => c.StartsWith("/v2/alarms/"));
    }

    private static async Task<(Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G)> Ready(BamfApp app)
    {
        var c = app.Client();
        var f = new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, alarms = true });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        await c.PostAsJsonAsync("/api/settings/gear", new { events = true, eventThreats = true });
        return (f, app.Services.GetRequiredService<HostStore>(), app.Services.GetRequiredService<NetworkGear>(), g);
    }

    // ---------- reading an alarm's record ----------

    [Fact]
    public void An_alarm_record_gives_the_device_the_remote_end_and_the_direction()
    {
        var d = FirewallaGear.ParseAlarmDetail(Detail)!;
        Assert.Equal(("AA:BB:CC:00:00:01", "Linux box", "192.168.30.11"), (d.Mac, d.Name, d.Ip));
        Assert.Equal(("examplebotnetdomain.com", "203.0.113.9", "US", "outbound"), (d.RemoteDomain, d.RemoteIp, d.Region, d.Direction));
    }

    [Fact]
    public void A_vpn_client_has_no_mac_an_odd_direction_is_dropped_and_a_record_that_says_nothing_is_null()
    {
        var vpn = FirewallaGear.ParseAlarmDetail("""{"device":{"id":"ovpn:profile-1","name":"Phone","ip":"10.8.0.2"},"direction":"sideways"}""")!;
        Assert.Equal(("", "Phone", ""), (vpn.Mac, vpn.Name, vpn.Direction));
        Assert.Null(FirewallaGear.ParseAlarmDetail("{}"));
        Assert.Null(FirewallaGear.ParseAlarmDetail("""{"direction":"outbound"}"""));            // a direction alone names nobody
        Assert.Contains("wasn't what BAMF expected", Assert.Throws<InvalidOperationException>(() => FirewallaGear.ParseAlarmDetail("<html>")).Message);
    }

    [Fact]
    public void The_list_keeps_each_alarms_box_and_number_for_the_lookup()
    {
        var keys = new List<(string Gid, long Aid)>();
        var (events, _) = FirewallaGear.ParseAlarms($$"""{"results":[{{Alarm(41, 1, 1_800_000_000, "a")}},{{Alarm(5, 5, 1_800_000_001, "skipped: a new device")}},{{Alarm(42, 14, 1_800_000_002, "b")}}]}""", keys);
        Assert.Equal(2, events.Count);
        Assert.Equal(new[] { ("g1", 41L), ("g1", 42L) }, keys.ToArray());                      // in step with the alarms that were kept
    }

    [Fact]
    public void The_alert_says_the_device_then_the_remote_end_and_a_long_one_is_cut()
    {
        var d = new FirewallaGear.AlarmDetail(Mac, "Linux box", "192.168.30.11", "examplebotnetdomain.com", "203.0.113.9", "US", "outbound");
        Assert.Equal("Suspicious activity. Device: Lounge TV (192.168.30.11). Remote: examplebotnetdomain.com (US), outbound.", FirewallaGear.Describe("Suspicious activity.", d, "Lounge TV (192.168.30.11)"));
        Assert.Equal("Msg. Remote: 203.0.113.9.", FirewallaGear.Describe("Msg.", new FirewallaGear.AlarmDetail("", "", "", "", "203.0.113.9", "", ""), ""));
        Assert.Equal("Msg. Direction: inbound.", FirewallaGear.Describe("Msg.", new FirewallaGear.AlarmDetail("", "x", "", "", "", "", "inbound"), ""));
        Assert.Equal(500, FirewallaGear.Describe(new string('m', 400), d, new string('w', 300)).Length);
    }

    // ---------- what BAMF does with it ----------

    [Fact]
    public async Task An_alarm_that_is_news_is_looked_up_once_and_the_alert_names_the_device_with_the_name_BAMF_uses_for_it()
    {
        using var app = new BamfApp();
        var (f, store, gear, g) = await Ready(app);
        store.UpsertSeen(Mac, "192.168.30.11", "", "", Local);
        store.SetName(store.GetAll().First(h => h.Mac == Mac).Id, "Lounge TV");
        Assert.True(store.GetSetting("gearThreatMark:firewalla") is { Length: > 0 });        // the first read set where it starts from

        f.List = new[] { Alarm(7, 1, Later(1), "Suspicious activity.") };
        f.Calls.Clear(); g.Reset();
        await gear.Refresh(true, default);
        Assert.Equal(new[] { "/v2/alarms/g1/7" }, f.Calls.Where(c => c.StartsWith("/v2/alarms/")).ToArray());
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Firewalla raised an alarm: Security activity", alert.Title);
        Assert.Equal("Suspicious activity. Device: Lounge TV (192.168.30.11). Remote: examplebotnetdomain.com (US), outbound.", alert.Detail);

        await gear.Refresh(true, default);                                                  // read again: not told again, and not looked up again
        Assert.Equal(1, f.DetailCalls);
        Assert.Single(store.GetAlerts(50));
    }

    [Fact]
    public async Task Alarms_that_were_there_when_it_was_switched_on_are_history_and_cost_no_lookups()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var f = new Fake { List = new[] { Alarm(1, 1, Later(-30), "Old one"), Alarm(2, 2, Later(-20), "Older one") } };
        app.Services.GetRequiredService<FirewallaGear>().Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, alarms = true });
        await c.PostAsJsonAsync("/api/settings/gear", new { events = true, eventThreats = true });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        Assert.Equal(0, f.DetailCalls);
        Assert.Empty(app.Services.GetRequiredService<HostStore>().GetAlerts(50));
    }

    [Fact]
    public async Task No_more_than_twenty_are_looked_up_in_one_read_and_a_lookup_that_fails_leaves_the_alert_as_it_was()
    {
        using var app = new BamfApp();
        var (f, store, gear, g) = await Ready(app);
        f.List = Enumerable.Range(1, 25).Select(i => Alarm(i, 1, Later(1) + i / 1000.0, $"Alarm {i}.")).ToArray();
        f.DetailFor = path => path.EndsWith("/3") ? (500, "{}") : (200, Detail);
        f.Calls.Clear(); g.Reset();
        await gear.Refresh(true, default);
        Assert.Equal(20, f.DetailCalls);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Firewalla raised 25 alarms", alert.Title);                                // told all the same
        Assert.Contains("About: Linux box (192.168.30.11)", alert.Detail);                      // the ones looked up say who it was about
    }

    [Fact]
    public async Task A_failed_lookup_does_not_stop_the_alarm_and_the_alert_has_only_the_message()
    {
        using var app = new BamfApp();
        var (f, store, gear, g) = await Ready(app);
        f.List = new[] { Alarm(9, 14, Later(1), "Port 3389 opened.") };
        f.DetailFor = _ => (503, "{}");
        g.Reset();
        await gear.Refresh(true, default);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal("Port 3389 opened.", alert.Detail);
        Assert.Equal("ok", (await app.Client().GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0].GetProperty("alarmState").GetString());
    }

    // ---------- which device a batch was about ----------

    [Fact]
    public async Task A_batch_about_one_known_device_is_routed_by_that_device_and_any_other_batch_is_not()
    {
        using var app = new BamfApp();
        var (_, store, gear, _) = await Ready(app);
        store.UpsertSeen(Mac, "192.168.30.11", "", "", Local);
        var id = store.GetAll().First(h => h.Mac == Mac).Id;
        GearEvent E(string mac) => new("firewalla", "2026-12-19T10:00:00.0000000Z", "threat", "Open port", "x", false, false, mac, "Lounge TV");
        Assert.Equal(id, gear.DeviceOf(new[] { E(Mac), E(Mac.ToLowerInvariant()) }));           // the same device, however the MAC is written
        Assert.Null(gear.DeviceOf(new[] { E(Mac), E("AA:BB:CC:00:00:02") }));                    // two devices
        Assert.Null(gear.DeviceOf(new[] { E(Mac), E("") }));                                     // one that says nothing
        Assert.Null(gear.DeviceOf(new[] { E("AA:BB:CC:00:00:99") }));                            // a device BAMF hasn't seen
        Assert.Null(gear.DeviceOf(Array.Empty<GearEvent>()));
    }

    [Fact]
    public void A_batch_names_the_devices_it_was_about()
    {
        GearEvent E(string who) => new("firewalla", "2026-12-19T10:00:00.0000000Z", "threat", "Open port", "x", false, false, "", who);
        Assert.Equal("Firewalla raised 3 alarms", GatewayEvents.Summarize(new[] { E("TV (1.1.1.1)"), E("Laptop"), E("TV (1.1.1.1)") }).Title);
        Assert.Contains("About: TV (1.1.1.1), Laptop. Open its app", GatewayEvents.Summarize(new[] { E("TV (1.1.1.1)"), E("Laptop"), E("TV (1.1.1.1)") }).Detail);
        Assert.DoesNotContain("About:", GatewayEvents.Summarize(new[] { E(""), E("") }).Detail);
        Assert.Contains("and 2 more", GatewayEvents.Summarize(Enumerable.Range(1, 7).Select(i => E("Device " + i)).ToArray()).Detail);
    }
}
