using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using static BAMF.Tests.FirewallCountriesTests;

namespace BAMF.Tests;

/// <summary>
/// The optional alert on what all devices together send one watched country in a day: its own switch (off until switched on) and amount (1 GB
/// unless set), each country counted on its own, once per country and day, and quiet when a single device that has already had its own upload
/// alert is the whole of it.
/// </summary>
[Collection("Endpoints")]
public class FirewallCountryTotalTests
{
    private const long Mb = 1_000_000, Gb = 1_000_000_000;

    private static async Task Switch(HttpClient c, object body) =>
        Assert.Equal(System.Net.HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/firewalls", body)).StatusCode);

    private static List<HostStore.AlertRow> Totals(HostStore store) => store.GetAlerts(50).Where(a => a.Title.StartsWith("Large total")).ToList();

    // ---------- off, and what it counts ----------

    [Fact]
    public async Task Nothing_is_sent_about_a_total_until_it_is_switched_on_and_the_defaults_are_one_gigabyte()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (_, _, store, gear, g) = await Ready(app, f, first: false);
        f.Today.Add(Row(Laptop, "CN", 0, 3 * Gb));
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));
        Assert.False(gear.CountryTotalOn("firewalla"));
        Assert.Equal(Gb, gear.CountryTotalBytes("firewalla"));
    }

    [Fact]
    public async Task Several_devices_adding_up_to_the_total_is_one_alert_that_names_the_biggest_and_isnt_tied_to_one_device()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryTotal = true });

        f.Today = new() { Row(Tv, "CN", 0, 300 * Mb), Row(Laptop, "CN", 0, 400 * Mb), Row(Camera, "CN", 0, 200 * Mb) };      // 900 MB: under
        await Again(gear, g);
        Assert.Empty(store.GetAlerts(50));

        f.Today = new() { Row(Tv, "CN", 0, 300 * Mb), Row(Laptop, "CN", 0, 600 * Mb), Row(Camera, "CN", 0, 300 * Mb) };      // 1.2 GB
        await Again(gear, g);
        var alert = Assert.Single(Totals(store));
        Assert.Equal("security", alert.Kind);
        Assert.Equal("Large total sent to China (CN)", alert.Title);
        Assert.Equal(0, alert.HostId);                                                                       // about the network, not one device
        Assert.Contains("1.20 GB", alert.Detail);
        Assert.Contains("limit of 1.00 GB", alert.Detail);
        Assert.Contains("The biggest: 192.168.30.12 600.0 MB", alert.Detail);                                // the laptop first
        Assert.True(alert.Detail.IndexOf("Lounge TV", StringComparison.Ordinal) > alert.Detail.IndexOf("192.168.30.12", StringComparison.Ordinal));
        Assert.EndsWith("3 devices sent something.", alert.Detail);
    }

    [Fact]
    public async Task It_is_told_once_a_day_for_a_country_and_counts_afresh_the_next_day()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryTotal = true });
        f.Today = new() { Row(Tv, "CN", 0, 800 * Mb), Row(Laptop, "CN", 0, 800 * Mb) };
        await Again(gear, g);
        f.Today = new() { Row(Tv, "CN", 0, 2 * Gb), Row(Laptop, "CN", 0, 2 * Gb) };                         // much more the same day
        await Again(gear, g);
        await Again(gear, g);
        Assert.Single(Totals(store));

        f.Day = f.Day.AddDays(1);
        gear.LocalNow = () => f.Day.AddHours(12); g.LocalNow = () => f.Day.AddHours(12);
        f.Today = new() { Row(Tv, "CN", 0, 700 * Mb), Row(Laptop, "CN", 0, 700 * Mb) };
        await Again(gear, g);
        Assert.Equal(2, Totals(store).Count);
    }

    [Fact]
    public async Task Each_country_is_counted_on_its_own_not_added_together()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false, list: new[] { "CN", "RU" });
        await Switch(c, new { id = "firewalla", countryTotal = true });
        f.Today = new() { Row(Tv, "CN", 0, 600 * Mb), Row(Laptop, "CN", 0, 600 * Mb), Row(Tv, "RU", 0, 600 * Mb), Row(Laptop, "RU", 0, 300 * Mb) };   // CN 1.2 GB, RU 900 MB
        await Again(gear, g);
        var alert = Assert.Single(Totals(store));
        Assert.Contains("China (CN)", alert.Title);

        f.Today = new() { Row(Tv, "CN", 0, 600 * Mb), Row(Laptop, "CN", 0, 600 * Mb), Row(Tv, "RU", 0, 600 * Mb), Row(Laptop, "RU", 0, 600 * Mb) };    // now RU too
        await Again(gear, g);
        Assert.Equal(new[] { "Large total sent to China (CN)", "Large total sent to Russia (RU)" }, Totals(store).Select(a => a.Title).OrderBy(t => t, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task A_device_left_out_isnt_counted_and_a_lower_amount_set_through_the_API_is_used()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryTotal = true, excludeMacs = new[] { Laptop } });
        f.Today = new() { Row(Tv, "CN", 0, 500 * Mb), Row(Laptop, "CN", 0, 900 * Mb), Row(Camera, "CN", 0, 200 * Mb) };   // 700 MB counted, 1.6 GB all told
        await Again(gear, g);
        Assert.Empty(Totals(store));

        await Switch(c, new { id = "firewalla", countryTotalBytes = 600 * Mb });
        Assert.Equal(600 * Mb, gear.CountryTotalBytes("firewalla"));
        await Again(gear, g);
        var alert = Assert.Single(Totals(store));
        Assert.Contains("700.0 MB", alert.Detail);
        Assert.Contains("limit of 600.0 MB", alert.Detail);
        Assert.DoesNotContain("192.168.30.12", alert.Detail);                                                // the one left out isn't named
        Assert.EndsWith("2 devices sent something.", alert.Detail);
    }

    // ---------- devices that have had their own alert ----------

    [Fact]
    public async Task A_total_that_devices_with_their_own_upload_alert_make_up_between_them_is_left_to_those_alerts()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryLimit = true, countryTotal = true });

        f.Today = new() { Row(Laptop, "CN", 0, (long)(1.5 * Gb)), Row(Camera, "CN", 0, 5 * Mb) };            // one big device and a small one: the big one's alert says it all
        await Again(gear, g);
        Assert.Equal("Large upload to China (CN)", Assert.Single(store.GetAlerts(50)).Title);
        Assert.Empty(Totals(store));

        await Again(gear, g);                                                                                // read again, the laptop already alerted: still quiet
        f.Today = new() { Row(Laptop, "CN", 0, 2 * Gb), Row(Camera, "CN", 0, 50 * Mb) };
        await Again(gear, g);
        Assert.Empty(Totals(store));
    }

    [Fact]
    public async Task It_still_fires_when_the_devices_without_an_alert_of_their_own_bring_the_rest_over_the_total()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryLimit = true, countryTotal = true, countryLimitBytes = 800 * Mb });   // per-device 800 MB, total 1 GB

        f.Today = new() { Row(Laptop, "CN", 0, 900 * Mb), Row(Camera, "CN", 0, 700 * Mb) };                   // the laptop alerts by itself; 900 of 1.6 GB is under the total
        await Again(gear, g);
        Assert.Single(store.GetAlerts(50), a => a.Title.StartsWith("Large upload"));
        var total = Assert.Single(Totals(store));
        Assert.Contains("1.60 GB", total.Detail);
        await Again(gear, g);
        Assert.Single(Totals(store));                                                                        // and only once
    }

    [Fact]
    public async Task One_device_over_the_total_with_no_upload_alert_of_its_own_does_raise_it()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryTotal = true });                                      // the per-device limit is off
        f.Today = new() { Row(Laptop, "CN", 0, (long)(1.5 * Gb)) };
        await Again(gear, g);
        var alert = Assert.Single(Totals(store));
        Assert.EndsWith("1 device sent something.", alert.Detail);
    }

    [Fact]
    public async Task Only_the_five_biggest_are_named_and_the_rest_counted()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 0) } };
        var (c, _, store, gear, g) = await Ready(app, f, first: false);
        await Switch(c, new { id = "firewalla", countryTotal = true });
        f.Today = Enumerable.Range(1, 7).Select(i => Row($"AA:BB:CC:00:01:0{i}", "CN", 0, (200 - i) * Mb, name: $"dev{i}", ip: $"10.0.1.{i}")).ToList();   // 7 x about 195 MB = 1.36 GB
        await Again(gear, g);
        var alert = Assert.Single(Totals(store));
        Assert.Contains("dev1 (10.0.1.1) 199.0 MB", alert.Detail);
        Assert.Contains("dev5 (10.0.1.5) 195.0 MB", alert.Detail);
        Assert.DoesNotContain("dev6", alert.Detail);
        Assert.Contains(", and 2 more.", alert.Detail);
        Assert.EndsWith("7 devices sent something.", alert.Detail);
    }

    // ---------- the settings ----------

    [Fact]
    public async Task The_switch_and_amount_are_saved_returned_and_checked_in_plain_words_without_touching_the_limits()
    {
        using var app = new BamfApp();
        var (c, _, _, gear, _) = await Ready(app, new Fake(), first: false);
        var before = gear.CountryLimitBytes("firewalla");

        var src = (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources").EnumerateArray().First(s => s.GetProperty("id").GetString() == "firewalla");
        Assert.False(src.GetProperty("countryTotal").GetBoolean());
        Assert.Equal((Gb, Gb, 1_000_000_000_000L), (src.GetProperty("countryTotalBytes").GetInt64(), src.GetProperty("countryTotalDefaultBytes").GetInt64(), src.GetProperty("countryTotalMost").GetInt64()));

        await Switch(c, new { id = "firewalla", countryTotal = true, countryTotalBytes = 5 * Gb });
        Assert.True(gear.CountryTotalOn("firewalla"));
        Assert.Equal(5 * Gb, gear.CountryTotalBytes("firewalla"));
        Assert.Equal(before, gear.CountryLimitBytes("firewalla"));

        foreach (var bad in new long[] { 0, 999, 1_000_000_000_001, -5 })
        {
            var r = await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", countryTotalBytes = bad });
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Equal("A total has to be between 1 kB and 1 TB (1000 GB).", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        Assert.Equal(5 * Gb, gear.CountryTotalBytes("firewalla"));                                           // a refused amount changed nothing

        await Switch(c, new { id = "firewalla", countryTotalBytes = 1_000 });                                // the edges are allowed
        await Switch(c, new { id = "firewalla", countryTotalBytes = 1_000_000_000_000L });
        Assert.Equal(1_000_000_000_000L, gear.CountryTotalBytes("firewalla"));
        await Switch(c, new { id = "firewalla", countryTotal = false });
        Assert.False(gear.CountryTotalOn("firewalla"));
    }
}
