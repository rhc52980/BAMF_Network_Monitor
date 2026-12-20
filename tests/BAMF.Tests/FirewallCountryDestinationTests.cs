using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;
using static BAMF.Tests.FirewallCountriesTests;

namespace BAMF.Tests;

/// <summary>
/// Where one device's traffic to one country went: read from Firewalla's raw flows when asked, folded into destinations, and never kept.
/// Firewalla is played by a stand-in that answers raw flows shaped like the sample a tester sent; nothing here has run against a real box.
/// </summary>
[Collection("Endpoints")]
public class FirewallCountryDestinationTests
{
    private const string Url = "/api/firewalls/countries/destinations";

    private static string Flow(string mac, string region, string host, string ip, int port, string protocol, long up, long down, bool block = false, int count = 1, string direction = "outbound")
    {
        var far = "{\"id\":\"" + host + "\",\"name\":\"" + host + "\",\"ip\":\"" + ip + "\",\"portInfo\":{\"protocol\":\"" + protocol + "\",\"port\":" + port + "}}";
        var near = "{\"id\":\"" + mac + "\",\"ip\":\"192.168.30.11\",\"name\":\"x\"}";
        var (src, dst) = direction == "inbound" ? (far, near) : (near, far);
        return "{\"ts\":1797722128.5,\"total\":" + (up + down) + ",\"download\":" + down + ",\"upload\":" + up + ",\"direction\":\"" + direction + "\",\"region\":\"" + region + "\",\"country\":\"" + region + "\",\"block\":" + (block ? "true" : "false") +
            ",\"protocol\":\"" + protocol + "\",\"domain\":\"" + host + "\",\"count\":" + count + ",\"device\":" + near + ",\"source\":" + src + ",\"destination\":" + dst + "}";
    }

    /// <summary>Answers the raw flow request from a list of pages, and remembers what it was asked.</summary>
    private sealed class Flows
    {
        public readonly List<string> Asked = new();
        public List<List<string>> Pages = new();
        public Func<(int, string)?>? Fail;
        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            Asked.Add(req.RequestUri!.PathAndQuery);
            if (Fail?.Invoke() is { } f) return Task.FromResult(f);
            var qs = System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query);
            var page = qs["cursor"] is { } c && c.StartsWith("p") ? int.Parse(c[1..]) : 0;
            var rows = page < Pages.Count ? Pages[page] : new List<string>();
            var next = page + 1 < Pages.Count ? "\"p" + (page + 1) + "\"" : "null";
            return Task.FromResult((200, $$"""{"count":{{rows.Count}},"results":[{{string.Join(",", rows)}}],"next_cursor":{{next}}}"""));
        }
    }

    private static async Task<(HttpClient C, Flows F, FirewallaGear G)> Watching(BamfApp app, string[]? list = null)
    {
        var (c, _, _, _, g) = await Ready(app, first: false, list: list ?? new[] { "CN", "RU" });
        var f = new Flows();
        g.Send = f.Answer;
        return (c, f, g);
    }

    private static string Asked(Flows f) => Uri.UnescapeDataString(f.Asked[0]);

    [Fact]
    public async Task It_asks_for_the_device_and_country_over_the_day_with_no_grouping_and_folds_the_flows_into_destinations()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new()
        {
            Flow(Tv, "CN", "ntp.example.cn", "203.107.6.88", 123, "udp", 100, 80, count: 3),
            Flow(Tv, "CN", "ntp.example.cn", "203.107.6.88", 123, "udp", 50, 20, count: 2),                  // the same place: one row
            Flow(Tv, "CN", "ntp.example.cn", "203.107.6.88", 123, "udp", 0, 0, block: true, count: 4),       // blocked, counted as such
            Flow(Tv, "CN", "cdn.example.cn", "8.149.241.96", 443, "tcp", 9_000, 1_000),                      // a different place
            Flow(Tv, "CN", "ntp.example.cn", "203.107.6.88", 8123, "udp", 5, 5),                             // same host, another port: its own row
        });
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");

        var asked = Asked(f);
        Assert.StartsWith("/v2/flows?query=", asked);
        Assert.Contains($"ts:{Epoch(Noon.Date)}-{Epoch(Noon.Date.AddDays(1))}", asked);                     // midnight to midnight
        Assert.Contains("region:CN", asked);
        Assert.Contains($"device.id:\"{Tv}\"", asked);
        Assert.Contains("limit=500", asked);
        Assert.DoesNotContain("groupBy", asked);

        Assert.Equal(("CN", "China (CN)", 1), (d.GetProperty("region").GetString(), d.GetProperty("country").GetString(), d.GetProperty("days").GetInt32()));
        Assert.Equal((5, 5, false), (d.GetProperty("scanned").GetInt32(), d.GetProperty("matched").GetInt32(), d.GetProperty("truncated").GetBoolean()));
        var rows = d.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal("cdn.example.cn", rows[0].GetProperty("host").GetString());                            // the one that was sent most first
        Assert.Equal((9_000L, 1_000L, 443, "tcp"), (rows[0].GetProperty("up").GetInt64(), rows[0].GetProperty("down").GetInt64(), rows[0].GetProperty("port").GetInt32(), rows[0].GetProperty("protocol").GetString()));
        var ntp = rows[1];
        Assert.Equal(("ntp.example.cn", "203.107.6.88", 123), (ntp.GetProperty("host").GetString(), ntp.GetProperty("ip").GetString(), ntp.GetProperty("port").GetInt32()));
        Assert.Equal((150L, 100L), (ntp.GetProperty("up").GetInt64(), ntp.GetProperty("down").GetInt64()));
        Assert.Equal((9, 4), (ntp.GetProperty("connections").GetInt32(), ntp.GetProperty("blocked").GetInt32()));   // 3 + 2 + 4 connections, 4 of them blocked
        Assert.Equal(3, d.GetProperty("count").GetInt32());
        Assert.Equal((9_155L, 1_105L), (d.GetProperty("up").GetInt64(), d.GetProperty("down").GetInt64()));
        Assert.Equal((11, 4), (d.GetProperty("connections").GetInt32(), d.GetProperty("blocked").GetInt32()));
    }

    [Fact]
    public async Task Only_this_devices_flows_to_this_country_count_even_if_Firewalla_ignored_the_filter()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new() { Flow(Laptop, "CN", "other.example.cn", "1.1.1.1", 443, "tcp", 999, 999), Flow(Tv, "RU", "ru.example.ru", "2.2.2.2", 443, "tcp", 999, 999), Flow(Tv, "CN", "mine.example.cn", "3.3.3.3", 443, "tcp", 7, 7) });
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv.ToLowerInvariant()}&region=cn");
        Assert.Equal((3, 1), (d.GetProperty("scanned").GetInt32(), d.GetProperty("matched").GetInt32()));
        Assert.Equal("mine.example.cn", Assert.Single(d.GetProperty("rows").EnumerateArray()).GetProperty("host").GetString());
    }

    [Fact]
    public async Task A_flow_that_came_in_names_its_source_as_the_far_end_and_a_missing_name_falls_back_to_the_address()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        var noName = Flow(Tv, "CN", "198.51.100.7", "198.51.100.7", 22, "tcp", 10, 20).Replace("\"domain\":\"198.51.100.7\",", "\"domain\":\"\",");
        f.Pages.Add(new() { Flow(Tv, "CN", "scanner.example.cn", "203.0.113.9", 51000, "tcp", 1, 2, direction: "inbound"), noName });
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        var rows = d.GetProperty("rows").EnumerateArray().ToList();
        var inbound = rows.Single(r => r.GetProperty("ip").GetString() == "203.0.113.9");
        Assert.Equal(("scanner.example.cn", 51000), (inbound.GetProperty("host").GetString(), inbound.GetProperty("port").GetInt32()));
        var bare = rows.Single(r => r.GetProperty("ip").GetString() == "198.51.100.7");
        Assert.Equal("", bare.GetProperty("host").GetString());                                             // the dashboard shows the address
    }

    [Fact]
    public async Task It_reads_page_after_page_up_to_six_and_says_when_it_stopped_with_more_to_read()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        List<string> Page(int p) => Enumerable.Range(0, 500).Select(i => Flow(Tv, "CN", $"h{p}-{i}.example.cn", "10.0.0.1", 443, "tcp", 1, 1)).ToList();
        for (var p = 0; p < 8; p++) f.Pages.Add(Page(p));                                                    // more than it will read
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        Assert.Equal(6, f.Asked.Count);
        Assert.Contains("cursor=p1", f.Asked[1]);
        Assert.Equal(3000, d.GetProperty("scanned").GetInt32());
        Assert.True(d.GetProperty("truncated").GetBoolean());
        Assert.Equal(25, d.GetProperty("rows").GetArrayLength());                                            // the busiest 25 are shown
        Assert.Equal(3000, d.GetProperty("count").GetInt32());                                               // of all there were

        var (c2, f2, _) = (c, new Flows(), (FirewallaGear?)null);
        f2.Pages.Add(Page(0).Take(120).ToList());                                                            // a short page is the last one
        app.Services.GetRequiredService<FirewallaGear>().Send = f2.Answer;
        var short_ = await c2.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=2");
        Assert.Single(f2.Asked);
        Assert.False(short_.GetProperty("truncated").GetBoolean());
        Assert.Equal(2, short_.GetProperty("days").GetInt32());
        Assert.Contains($"ts:{Epoch(Noon.Date.AddDays(-1))}-{Epoch(Noon.Date.AddDays(1))}", Uri.UnescapeDataString(f2.Asked[0]));   // yesterday's midnight to tonight's
    }

    [Fact]
    public async Task An_answer_is_held_for_five_minutes_per_device_country_and_span_and_forgotten_when_settings_change()
    {
        using var app = new BamfApp();
        var (c, f, g) = await Watching(app);
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1), Flow(Tv, "RU", "a.example.ru", "2.2.2.2", 443, "tcp", 1, 1) });
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        Assert.Single(f.Asked);                                                                             // the second came from what it held
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=RU");                                 // another country
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=2");                          // another span
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Laptop}&region=CN");                             // another device
        Assert.Equal(4, f.Asked.Count);
        g.Reset();
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        Assert.Equal(5, f.Asked.Count);
    }

    [Fact]
    public async Task A_failed_read_says_so_plainly_and_is_not_held()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        var fail = true;
        f.Fail = () => fail ? (401, "") : null;
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1) });
        var r = await c.GetAsync($"{Url}?mac={Tv}&region=CN");
        Assert.Equal(System.Net.HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Contains("Read Only token", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        fail = false;
        var again = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");                      // asked again, not served the failure
        Assert.Equal(1, again.GetProperty("matched").GetInt32());
    }

    [Fact]
    public async Task It_refuses_what_it_should_before_asking_Firewalla_anything()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        async Task<(System.Net.HttpStatusCode, string)> Err(string q) { var r = await c.GetAsync($"{Url}?{q}"); return (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!); }
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await Err($"mac=nope&region=CN")).Item1);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await Err($"region=CN")).Item1);
        Assert.Contains("isn't being watched", (await Err($"mac={Tv}&region=US")).Item2);
        Assert.Contains("isn't being watched", (await Err($"mac={Tv}")).Item2);

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", excludeMacs = new[] { Laptop } });
        Assert.Contains("left out", (await Err($"mac={Laptop}&region=CN")).Item2);
        Assert.Empty(f.Asked);

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", countries = false });
        var off = await Err($"mac={Tv}&region=CN");
        Assert.Equal(System.Net.HttpStatusCode.Conflict, off.Item1);
        Assert.Contains("switched off", off.Item2);
        Assert.Empty(f.Asked);
    }

    [Fact]
    public async Task Nothing_is_stored_by_looking()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        var store = app.Services.GetRequiredService<HostStore>();
        var before = store.CountryDaysKept("firewalla");
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1_000_000, 1) });
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        Assert.Equal(before, store.CountryDaysKept("firewalla"));
        Assert.Empty(store.GetAlerts(50));
    }
}
