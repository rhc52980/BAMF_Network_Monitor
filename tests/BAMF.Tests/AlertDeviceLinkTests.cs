using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// An alert that was about exactly one device says which: kept with the alert (and old alerts, which have none, read as they were), given
/// to the dashboard so it can open the device, and used by that device's history, exactly, with the alert's detail. Firewalla is played by
/// a stand-in; nothing here has talked to a real one.
/// </summary>
[Collection("Endpoints")]
public class AlertDeviceLinkTests : IDisposable
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string Local = "192.168.30.0/24";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bamf-alertlink-" + Guid.NewGuid().ToString("N"));

    public AlertDeviceLinkTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static double Later(int minutes) => Math.Round(DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeMilliseconds() / 1000.0, 3);

    // ---------- the stored alert ----------

    [Fact]
    public void Alerts_kept_from_before_are_read_as_they_were_and_a_new_one_can_name_a_device()
    {
        var path = Path.Combine(_dir, "bamf.db");
        using (var old = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            old.Open();
            using var cmd = old.CreateCommand();
            // The table as it was before alerts could name a device.
            cmd.CommandText = """
                CREATE TABLE alerts (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, kind TEXT NOT NULL, title TEXT NOT NULL, detail TEXT NOT NULL DEFAULT '');
                INSERT INTO alerts (at, kind, title, detail) VALUES ('2026-12-01T10:00:00.0000000Z', 'security', 'An old alert', 'before the change');
                """;
            cmd.ExecuteNonQuery();
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bamf:DatabasePath"] = path }).Build();
        var store = new HostStore(config);
        var kept = Assert.Single(store.GetAlerts(10));
        Assert.Equal(("An old alert", "before the change", 0L), (kept.Title, kept.Detail, kept.HostId));

        store.AddAlert("security", "About one device", "detail", 42);
        store.AddAlert("security", "About nobody in particular", "detail");
        var all = store.GetAlerts(10);
        Assert.Equal(new long[] { 0, 42, 0 }, all.Select(a => a.HostId).ToArray());
        var again = new HostStore(config);                                                   // opening it again changes nothing
        Assert.Equal(3, again.GetAlerts(10).Count);
        SqliteConnection.ClearAllPools();
    }

    // ---------- a device's history ----------

    [Fact]
    public async Task An_alert_about_a_device_is_in_that_devices_history_with_its_detail_and_not_in_a_neighbours()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.UpsertSeen("AA:BB:CC:00:00:02", "192.168.30.1", "", "", Local);                // its address is the start of the other's
        var a = store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").Id;
        var b = store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:02").Id;
        store.AddAlert("security", "Firewalla raised an alarm: Open port", "Port 3389 opened. Device: Lounge TV (192.168.30.11). Remote: 192.168.30.1.", a);
        store.AddAlert("security", "A rule fired", "The old way: it names 192.168.30.1 in its words and says no device");   // alerts from before, found by text as ever

        var ta = store.Timeline(a).Where(t => t.Kind.StartsWith("alert:")).Select(t => t.Text).ToList();
        Assert.Contains(ta, t => t.StartsWith("Firewalla raised an alarm: Open port. Port 3389 opened. Device: Lounge TV"));
        var tb = store.Timeline(b).Where(t => t.Kind.StartsWith("alert:")).Select(t => t.Text).ToList();
        Assert.Equal(new[] { "A rule fired" }, tb.ToArray());                                   // not the other device's alert, though its words held this address
        var c = app.Client();
        Assert.Contains("Open port", await c.GetStringAsync($"/api/hosts/{a}/timeline"));
        Assert.DoesNotContain("Open port", await c.GetStringAsync($"/api/hosts/{b}/timeline"));
    }

    [Fact]
    public async Task The_alerts_api_gives_the_device_for_the_dashboard_to_open_and_zero_for_the_rest()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        store.AddAlert("security", "About one", "d", 7);
        store.AddAlert("security", "About none", "d");
        var list = (await app.Client().GetFromJsonAsync<JsonElement>("/api/alerts")).EnumerateArray().ToList();
        Assert.Equal(7, list.First(a => a.GetProperty("title").GetString() == "About one").GetProperty("hostId").GetInt64());
        Assert.Equal(0, list.First(a => a.GetProperty("title").GetString() == "About none").GetProperty("hostId").GetInt64());
    }

    // ---------- Firewalla ----------

    private sealed class Fake
    {
        public string[] List = Array.Empty<string>();
        public Dictionary<long, string> Devices = new();
        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/v2/alarms") return Task.FromResult((200, $$"""{"results":[{{string.Join(",", List)}}],"next_cursor":null}"""));
            if (path.StartsWith("/v2/alarms/g1/") && Devices.TryGetValue(long.Parse(path[14..]), out var mac))
                return Task.FromResult((200, $$"""{"device":{"id":"{{mac}}","name":"Linux box","ip":"192.168.30.11"},"remote":{"domain":"examplebotnetdomain.com","region":"us"},"direction":"outbound"}"""));
            return Task.FromResult((404, ""));
        }
    }
    private static string Alarm(long aid, double ts) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""{"aid":{{aid}},"type":1,"message":"Suspicious activity.","ts":{{ts}},"gid":"g1"}""");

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

    [Fact]
    public async Task A_firewalla_alarm_about_one_known_device_is_that_devices_alert_and_one_about_two_is_nobodys()
    {
        using var app = new BamfApp();
        var (f, store, gear, g) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.UpsertSeen("AA:BB:CC:00:00:02", "192.168.30.12", "", "", Local);
        var id = store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").Id;

        f.List = new[] { Alarm(7, Later(1)) };
        f.Devices[7] = "AA:BB:CC:00:00:01";
        g.Reset();
        await gear.Refresh(true, default);
        var alert = Assert.Single(store.GetAlerts(10));
        Assert.Equal(id, alert.HostId);
        Assert.Contains("examplebotnetdomain.com (US), outbound", alert.Detail);
        Assert.Contains(store.Timeline(id), t => t.Kind == "alert:security" && t.Text.Contains("Remote: examplebotnetdomain.com"));

        // A later batch about two devices: told as one alert about neither.
        f.List = new[] { Alarm(8, Later(2)), Alarm(9, Later(3)) };
        f.Devices[8] = "AA:BB:CC:00:00:01"; f.Devices[9] = "AA:BB:CC:00:00:02";
        store.SetSetting("gearThreatAt", "");                                                  // the ten-minute spacing between alerts is not what is under test
        g.Reset();
        await gear.Refresh(true, default);
        var two = store.GetAlerts(10).First(a => a.Title == "Firewalla raised 2 alarms");
        Assert.Equal(0, two.HostId);
    }
}
