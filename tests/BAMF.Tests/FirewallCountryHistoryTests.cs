using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using static BAMF.Tests.FirewallCountriesTests;

namespace BAMF.Tests;

/// <summary>One device's day-by-day traffic to the watched countries, for its History panel.</summary>
[Collection("Endpoints")]
public class FirewallCountryHistoryTests
{
    private static void Day(HostStore store, string day, string mac, string region, long down, long up) =>
        store.SaveCountryDays("firewalla", new[] { new GearCountry("firewalla", day, mac, region, "", "", down, up) });

    private static long IdOf(HostStore store, string mac) => store.GetAll().Single(h => h.Mac == mac).Id;

    [Fact]
    public async Task It_is_a_row_for_every_day_oldest_first_with_the_countries_that_day_and_who_was_read()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 40, 30) } };
        var (c, _, store, _, _) = await Ready(app, f, first: false, list: new[] { "CN", "RU" });
        Day(store, "2026-12-17", Tv, "CN", 10, 100);
        Day(store, "2026-12-17", Tv, "RU", 20, 900);
        Day(store, "2026-12-18", Laptop, "CN", 5, 5);                                                       // another device: the day was read, this one sent nothing
        Day(store, "2026-12-16", Laptop, "US", 1, 1);                                                       // not watched
        Day(store, "2026-12-15", Tv, "US", 7, 7);                                                           // not watched, so not here

        var d = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{IdOf(store, Tv)}/countries?days=7");
        Assert.True(d.GetProperty("enabled").GetBoolean());
        Assert.Equal(7, d.GetProperty("days").GetInt32());
        var series = d.GetProperty("series").EnumerateArray().ToList();
        Assert.Equal(7, series.Count);
        Assert.Equal("2026-12-13", series[0].GetProperty("day").GetString());                               // oldest first, today last
        Assert.Equal("2026-12-19", series[6].GetProperty("day").GetString());

        var seventeenth = series.Single(s => s.GetProperty("day").GetString() == "2026-12-17");
        Assert.Equal(1000, seventeenth.GetProperty("up").GetInt64());
        Assert.Equal(30, seventeenth.GetProperty("down").GetInt64());
        Assert.Equal(new[] { "RU", "CN" }, seventeenth.GetProperty("by").EnumerateArray().Select(b => b.GetProperty("region").GetString()!).ToArray());   // the one that sent most first

        var eighteenth = series.Single(s => s.GetProperty("day").GetString() == "2026-12-18");
        Assert.True(eighteenth.GetProperty("read").GetBoolean());                                           // another device was recorded: BAMF was reading
        Assert.Equal(0, eighteenth.GetProperty("up").GetInt64());
        Assert.Empty(eighteenth.GetProperty("by").EnumerateArray());

        var thirteenth = series[0];
        Assert.False(thirteenth.GetProperty("read").GetBoolean());                                          // nobody was recorded: not read, not "nothing sent"
        Assert.Equal(1000 + 30, d.GetProperty("up").GetInt64());
        Assert.Equal(30 + 40, d.GetProperty("down").GetInt64());
        Assert.Equal(5, d.GetProperty("daysRead").GetInt32());                                              // the 15th to the 19th: any device recorded on them, watched country or not
        var countries = d.GetProperty("countries").EnumerateArray().ToList();
        Assert.Equal(new[] { "RU", "CN" }, countries.Select(x => x.GetProperty("region").GetString()!).ToArray());
        Assert.Equal("Russia (RU)", countries[0].GetProperty("country").GetString());
        Assert.Equal(130, countries[1].GetProperty("up").GetInt64());
    }

    [Fact]
    public async Task The_span_is_seven_fourteen_or_thirty_days_and_anything_else_is_thirty()
    {
        using var app = new BamfApp();
        var (c, _, store, _, _) = await Ready(app, first: false);
        var id = IdOf(store, Tv);
        foreach (var (asked, want) in new[] { (7, 7), (14, 14), (30, 30), (3, 30), (0, 30), (90, 30) })
        {
            var d = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/countries?days={asked}");
            Assert.Equal(want, d.GetProperty("days").GetInt32());
            Assert.Equal(want, d.GetProperty("series").GetArrayLength());
        }
        Assert.Equal(30, (await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/countries")).GetProperty("days").GetInt32());
    }

    [Fact]
    public async Task A_device_left_out_has_nothing_and_so_does_a_firewall_that_is_not_watching_countries_or_a_device_that_isnt_there()
    {
        using var app = new BamfApp();
        var f = new Fake { Today = { Row(Tv, "CN", 1, 2), Row(Laptop, "CN", 3, 4) } };
        var (c, _, store, _, _) = await Ready(app, f, first: false);
        var laptop = IdOf(store, Laptop);
        Assert.Equal(1, (await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{laptop}/countries")).GetProperty("countries").GetArrayLength());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", excludeMacs = new[] { Laptop } });
        var left = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{laptop}/countries");
        Assert.True(left.GetProperty("enabled").GetBoolean());
        Assert.Empty(left.GetProperty("countries").EnumerateArray());
        Assert.Empty(left.GetProperty("series").EnumerateArray());

        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await c.GetAsync("/api/hosts/999999/countries")).StatusCode);

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", countries = false });
        var off = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{IdOf(store, Tv)}/countries");
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Empty(off.GetProperty("series").EnumerateArray());
    }
}
