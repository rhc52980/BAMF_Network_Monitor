using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// Firewalla's 24-hour bandwidth totals: read with the device list, kept apart from the traffic BAMF measures, shown for devices on any
/// network by MAC, taken back when switched off, and in the report. Firewalla is played by a stand-in; nothing here has talked to a real one.
/// </summary>
[Collection("Endpoints")]
public class FirewallaTotalsTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string Local = "192.168.30.0/24";

    private const string Devices = """
        [
          {"id":"AA:BB:CC:00:00:01","ip":"192.168.30.11","name":"Living room TV","online":true,"totalDownload":3000000000,"totalUpload":200000000},
          {"id":"AA:BB:CC:00:00:02","ip":"192.168.30.12","name":"Laptop","online":true,"totalDownload":500000000,"totalUpload":900000000},
          {"id":"aa:bb:cc:00:00:03","ip":"192.168.30.13","name":"Old tablet","online":false,"totalDownload":1000,"totalUpload":0},
          {"id":"AA:BB:CC:00:00:04","ip":"192.168.30.14","name":"Idle camera","online":true,"totalDownload":0,"totalUpload":0},
          {"id":"AA:BB:CC:00:00:05","ip":"192.168.30.15","name":"192.168.30.15","online":true,"totalDownload":2.5e6,"totalUpload":-7},
          {"id":"AA:BB:CC:00:00:06","ip":"192.168.30.16","name":"No numbers","online":true},
          {"id":"AA:BB:CC:00:00:07","ip":"192.168.30.17","name":"Text numbers","online":true,"totalDownload":"5000","totalUpload":"5000"},
          {"id":"ovpn:profile-1","ip":"10.8.0.2","name":"Phone over VPN","online":true,"totalDownload":999999,"totalUpload":999999}
        ]
        """;

    private sealed class Fake
    {
        public readonly List<string> Calls = new();
        public string Body = Devices;
        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            Calls.Add(req.RequestUri!.AbsolutePath);
            return Task.FromResult(req.RequestUri.AbsolutePath == "/v2/devices" ? (200, Body) : (404, ""));
        }
    }

    private static async Task<(HttpClient C, Fake F, HostStore Store, NetworkGear Gear, FirewallaGear G)> Ready(BamfApp app, bool totals = true)
    {
        var c = app.Client();
        var f = new Fake();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = f.Answer;
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, totals });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        return (c, f, app.Services.GetRequiredService<HostStore>(), app.Services.GetRequiredService<NetworkGear>(), g);
    }

    private static async Task<JsonElement> Totals(HttpClient c) => await c.GetFromJsonAsync<JsonElement>("/api/firewalls/totals");

    // ---------- what is counted ----------

    [Fact]
    public void A_device_that_moved_data_is_counted_whether_online_or_not_and_odd_numbers_are_made_safe()
    {
        var t = FirewallaGear.ParseDevices(Devices).Totals;
        Assert.Equal(new[] { "AA:BB:CC:00:00:01", "AA:BB:CC:00:00:02", "AA:BB:CC:00:00:03", "AA:BB:CC:00:00:05" }, t.Select(x => x.Mac).ToArray());
        Assert.Equal((3_000_000_000L, 200_000_000L), (t[0].DownBytes, t[0].UpBytes));            // bigger than a 32-bit number
        Assert.Equal((1000L, 0L), (t[2].DownBytes, t[2].UpBytes));                              // offline now, still counted
        Assert.Equal((2_500_000L, 0L), (t[3].DownBytes, t[3].UpBytes));                         // a fraction or an exponent is read, a negative is 0
        Assert.DoesNotContain(t, x => x.Mac.StartsWith("AA:BB:CC:00:00:04"));                  // nothing moved
        Assert.DoesNotContain(t, x => x.Mac.StartsWith("AA:BB:CC:00:00:06") || x.Mac.EndsWith("07"));   // missing or text: no number to show
        Assert.DoesNotContain(t, x => x.Mac.StartsWith("ovpn"));                               // a VPN client has no MAC
        Assert.Equal("", t[3].Name);                                                           // a name that is only the address says nothing
        Assert.Equal("Living room TV", t[0].Name);
    }

    [Fact]
    public async Task Nothing_is_kept_until_totals_are_switched_on_and_one_read_serves_the_devices_names_and_totals()
    {
        using var app = new BamfApp();
        var (c, f, store, _, g) = await Ready(app, totals: false);
        Assert.Null(await g.ReadTotals(default));
        Assert.Empty(f.Calls);
        Assert.False((await Totals(c)).GetProperty("enabled").GetBoolean());
        Assert.Equal("", store.GetSetting("gearTotals:firewalla") ?? "");

        store.SetSetting("firewallaTotals", "true"); store.SetSetting("firewallaNames", "true");
        g.Reset();
        Assert.Equal(4, (await g.ReadTotals(default))!.Count);
        Assert.NotEmpty((await g.ReadNames(default))!);
        await g.ReadHosts(default);
        Assert.Single(f.Calls);                                                                 // one request per interval, shared
    }

    // ---------- what BAMF does with them ----------

    [Fact]
    public async Task Totals_for_devices_on_a_scanned_network_are_shown_busiest_first_with_BAMFs_own_name_and_need_nothing_else_on()
    {
        using var app = new BamfApp();
        var (c, _, store, gear, _) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.UpsertSeen("AA:BB:CC:00:00:02", "192.168.30.12", "laptop-pc", "", Local);
        store.SetName(store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").Id, "Lounge TV");
        Assert.False(store.GearVlansOn);
        Assert.True(gear.AnyOn);                                                                // totals run on their own

        await gear.Refresh(true, default);
        var t = await Totals(c);
        Assert.True(t.GetProperty("enabled").GetBoolean());
        Assert.Equal(4, t.GetProperty("count").GetInt32());
        Assert.Equal(3_000_000_000L + 500_000_000L + 1000L + 2_500_000L, t.GetProperty("down").GetInt64());
        Assert.Equal(200_000_000L + 900_000_000L, t.GetProperty("up").GetInt64());
        var rows = t.GetProperty("devices").EnumerateArray().ToList();
        Assert.Equal(new[] { "Lounge TV", "laptop-pc", "192.168.30.15", "Old tablet" }, rows.Select(r => r.GetProperty("name").GetString()).ToArray());   // BAMF's name, its own name for the device, then the address when Firewalla's name is only that, then Firewalla's name
        Assert.True(rows[0].GetProperty("hostId").GetInt64() > 0);
        Assert.Equal(0, rows[3].GetProperty("hostId").GetInt64());                              // a device BAMF hasn't seen has no record to open
        Assert.Equal(3_200_000_000L, rows[0].GetProperty("down").GetInt64() + rows[0].GetProperty("up").GetInt64());
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("ok", s.GetProperty("totalState").GetString());
        Assert.Contains("4 devices moved data", s.GetProperty("totalDetail").GetString());
    }

    [Fact]
    public async Task Only_the_busiest_twenty_five_are_listed_but_the_count_and_sums_cover_every_device()
    {
        using var app = new BamfApp();
        var (c, f, _, gear, g) = await Ready(app);
        var sb = new StringBuilder("[");
        for (var i = 1; i <= 30; i++) sb.Append($$"""{{(i > 1 ? "," : "")}}{"id":"AA:BB:CC:01:00:{{i:X2}}","ip":"192.168.30.{{100 + i}}","name":"Device {{i}}","online":true,"totalDownload":{{i * 1000}},"totalUpload":1}""");
        f.Body = sb.Append(']').ToString();
        g.Reset();                                                                              // switching on has already read the shorter list
        await gear.Refresh(true, default);
        var t = await Totals(c);
        Assert.Equal(30, t.GetProperty("count").GetInt32());
        Assert.Equal(25, t.GetProperty("devices").GetArrayLength());
        Assert.Equal("Device 30", t.GetProperty("devices")[0].GetProperty("name").GetString());
        Assert.Equal(Enumerable.Range(1, 30).Sum(i => i * 1000L), t.GetProperty("down").GetInt64());
    }

    [Fact]
    public async Task An_unchanged_read_is_not_written_again_and_new_numbers_are()
    {
        using var app = new BamfApp();
        var (_, f, store, gear, g) = await Ready(app);
        await gear.Refresh(true, default);
        var first = store.GetSetting("gearTotals:firewalla");
        Assert.NotNull(first);
        await Task.Delay(30);
        g.Reset();
        await gear.Refresh(true, default);
        Assert.Equal(first, store.GetSetting("gearTotals:firewalla"));                          // same numbers: nothing written

        f.Body = Devices.Replace("3000000000", "3100000000");
        g.Reset();
        await gear.Refresh(true, default);
        Assert.NotEqual(first, store.GetSetting("gearTotals:firewalla"));
    }

    [Fact]
    public async Task Switching_totals_off_or_firewalla_off_or_removing_it_takes_them_back()
    {
        using var app = new BamfApp();
        var (c, _, store, gear, _) = await Ready(app);
        await gear.Refresh(true, default);
        Assert.True((await Totals(c)).GetProperty("enabled").GetBoolean());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totals = false });
        var off = await Totals(c);
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, off.GetProperty("devices").GetArrayLength());
        Assert.Equal("", store.GetSetting("gearTotals:firewalla") ?? "");
        Assert.False((await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0].GetProperty("totals").GetBoolean());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totals = true });
        Assert.True((await Totals(c)).GetProperty("enabled").GetBoolean());                      // on again reads afresh
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = false });
        Assert.Equal("", store.GetSetting("gearTotals:firewalla") ?? "");

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        Assert.True((await Totals(c)).GetProperty("enabled").GetBoolean());
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", remove = true });
        Assert.False((await Totals(c)).GetProperty("enabled").GetBoolean());
        Assert.Equal("", store.GetSetting("gearTotals:firewalla") ?? "");
    }

    [Fact]
    public async Task The_scheduled_report_names_the_three_busiest_and_says_what_the_figure_is_and_is_silent_when_off()
    {
        using var app = new BamfApp();
        var (c, _, store, gear, _) = await Ready(app);
        store.UpsertSeen("AA:BB:CC:00:00:01", "192.168.30.11", "", "", Local);
        store.SetName(store.GetAll().First(h => h.Mac == "AA:BB:CC:00:00:01").Id, "Lounge TV");
        await gear.Refresh(true, default);
        var reports = app.Services.GetRequiredService<ReportService>();
        var (_, text, fields) = reports.Compose(TimeSpan.FromDays(7));
        Assert.Contains("Busiest by Firewalla, last 24 hours: Lounge TV (down 3.00 GB, up 200.0 MB); Laptop (down 500.0 MB, up 900.0 MB); 192.168.30.15 (down 2.5 MB, up 0 B)", text);        // a device nobody named is told by its address
        Assert.Contains(fields, f => f.Name == "Busiest by Firewalla, last 24 hours");

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", totals = false });
        Assert.DoesNotContain("Firewalla", reports.Compose(TimeSpan.FromDays(7)).Text);
    }

    [Fact]
    public async Task A_failed_read_shows_its_reason_and_keeps_the_last_totals()
    {
        using var app = new BamfApp();
        var (c, f, _, gear, g) = await Ready(app);
        await gear.Refresh(true, default);
        f.Body = "<html>not json</html>";
        g.Reset();
        await gear.Refresh(true, default);
        var s = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources")[0];
        Assert.Equal("error", s.GetProperty("totalState").GetString());
        Assert.Equal(4, (await Totals(c)).GetProperty("count").GetInt32());                      // what it had before is still there to show
    }
}
