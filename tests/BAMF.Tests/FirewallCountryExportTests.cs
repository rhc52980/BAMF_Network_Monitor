using System.Text;
using LanWatch.Services;
using static BAMF.Tests.FirewallCountriesTests;

namespace BAMF.Tests;

/// <summary>The country totals as a CSV for a spreadsheet: a row for each device, country and day, the same devices and countries the card shows.</summary>
[Collection("Endpoints")]
public class FirewallCountryExportTests
{
    private const string Export = "/api/firewalls/countries/export";

    private static void Day(HostStore store, string day, string mac, string region, long down, long up, string name = "", string ip = "") =>
        store.SaveCountryDays("firewalla", new[] { new GearCountry("firewalla", day, mac, region, name, ip, down, up) });

    private static async Task<List<string>> Lines(HttpClient c, string url)
    {
        var r = await c.GetAsync(url);
        Assert.Equal(System.Net.HttpStatusCode.OK, r.StatusCode);
        var bytes = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());                             // the mark that makes a spreadsheet read it as UTF-8
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    [Fact]
    public async Task It_is_a_download_with_a_header_and_a_row_for_each_device_country_and_day_in_the_range()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 2_000, 100, "TV", "192.168.30.11"), Row(Laptop, "CN", 5, 7, "", "192.168.30.12") } };
        var (c, _, store, _, _) = await Ready(app, f, first: false);
        Day(store, "2026-12-15", Tv, "CN", 40, 30);                                                         // inside the last 7 days, not today
        Day(store, "2026-11-01", Tv, "CN", 9, 9);                                                           // outside even 30 days
        Day(store, "2026-12-19", Tv, "RU", 1, 1);                                                           // a country that isn't watched

        var r = await c.GetAsync(Export);
        Assert.Equal("text/csv; charset=utf-8", r.Content.Headers.ContentType!.ToString());
        Assert.Matches(@"^bamf-countries-\d{8}\.csv$", r.Content.Headers.ContentDisposition!.FileName!.Trim('"'));

        var today = await Lines(c, Export);
        Assert.Equal("Day,Device,IP address,MAC address,Country code,Country,Sent (bytes),Received (bytes)", today[0]);
        Assert.Equal(new[] { "2026-12-19,192.168.30.12,192.168.30.12,AA:BB:CC:00:00:02,CN,China (CN),7,5", "2026-12-19,Lounge TV,192.168.30.11,AA:BB:CC:00:00:01,CN,China (CN),100,2000" }, today.Skip(1).ToArray());

        var week = await Lines(c, Export + "?days=7");
        Assert.Equal(4, week.Count);                                                                        // header, the 15th, and today's two
        Assert.Equal("2026-12-15,Lounge TV,192.168.30.11,AA:BB:CC:00:00:01,CN,China (CN),30,40", week[1]);   // oldest day first
        Assert.DoesNotContain(week, l => l.Contains("RU") || l.Contains("2026-11-01"));

        var month = await Lines(c, Export + "?days=30");
        Assert.DoesNotContain(month, l => l.Contains("2026-11-01"));
        Assert.Equal(week, month);

        Assert.Equal(today, await Lines(c, Export + "?days=3"));                                            // a range the card doesn't offer is today
        Assert.Equal(today, await Lines(c, Export + "?days=0"));
    }

    [Fact]
    public async Task A_device_is_named_as_the_card_names_it_and_a_cell_that_could_run_as_a_formula_is_quoted()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1), Row(Laptop, "CN", 2, 2), Row(Camera, "CN", 3, 3, "192.168.30.13", "192.168.30.13") } };
        var (c, _, store, _, _) = await Ready(app, f, first: false);
        store.SaveRouterNames(new[] { (Camera, "Hue Bridge", "192.168.30.13") }, "firewalla");              // a name only the firewall has
        store.SetName(store.GetAll().First(h => h.Mac == Laptop).Id, "=HYPERLINK(\"http://x\",\"y\")");
        store.SetName(store.GetAll().First(h => h.Mac == Tv).Id, "Lounge, upstairs");

        var lines = await Lines(c, Export);
        Assert.Contains(lines, l => l.StartsWith("2026-12-19,Hue Bridge,192.168.30.13,"));
        Assert.Contains(lines, l => l.StartsWith("2026-12-19,\"Lounge, upstairs\","));
        Assert.Contains(lines, l => l.StartsWith("2026-12-19,\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")\","));
        Assert.DoesNotContain(lines, l => l.Contains(",=HYPERLINK"));
    }

    [Fact]
    public async Task Devices_left_out_are_not_in_it_and_it_says_so_when_watching_is_off()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 1), Row(Laptop, "CN", 2, 2) } };
        var (c, _, _, _, _) = await Ready(app, f, first: false);
        await c.PostAsync("/api/settings/firewalls", System.Net.Http.Json.JsonContent.Create(new { id = "firewalla", excludeMacs = new[] { Laptop } }));
        var lines = await Lines(c, Export);
        Assert.Equal(2, lines.Count);
        Assert.DoesNotContain(lines, l => l.Contains(Laptop));

        await c.PostAsync("/api/settings/firewalls", System.Net.Http.Json.JsonContent.Create(new { id = "firewalla", countries = false }));
        var off = await c.GetAsync(Export);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, off.StatusCode);
        Assert.Contains("switched off", await off.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task With_nothing_kept_it_is_just_the_header()
    {
        using var app = new BamfApp();
        var (c, _, _, _, _) = await Ready(app, new Fake(), first: false);
        var lines = await Lines(c, Export);
        Assert.Single(lines);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    public void A_csv_cell_is_quoted_when_it_has_to_be_and_a_formula_is_defused(string cell, string expected) =>
        Assert.Equal(expected, CsvText.Cell(cell));
}
