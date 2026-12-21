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

    private static string Flow(string mac, string region, string host, string ip, int port, string protocol, long up, long down, bool block = false, int count = 1, string direction = "outbound", double ts = 1797722128.5)
    {
        var far = "{\"id\":\"" + host + "\",\"name\":\"" + host + "\",\"ip\":\"" + ip + "\",\"portInfo\":{\"protocol\":\"" + protocol + "\",\"port\":" + port + "}}";
        var near = "{\"id\":\"" + mac + "\",\"ip\":\"192.168.30.11\",\"name\":\"x\"}";
        var (src, dst) = direction == "inbound" ? (far, near) : (near, far);
        return "{\"ts\":" + ts.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"total\":" + (up + down) + ",\"download\":" + down + ",\"upload\":" + up + ",\"direction\":\"" + direction + "\",\"region\":\"" + region + "\",\"country\":\"" + region + "\",\"block\":" + (block ? "true" : "false") +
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

    // ---------- the span: today, 7 days, 30 days ----------

    [Theory]
    [InlineData("", 1, 0)]
    [InlineData("&days=1", 1, 0)]
    [InlineData("&days=2", 2, 1)]
    [InlineData("&days=7", 7, 6)]
    [InlineData("&days=30", 30, 29)]
    [InlineData("&days=5", 1, 0)]        // anything else is today
    [InlineData("&days=0", 1, 0)]
    [InlineData("&days=-3", 1, 0)]
    public async Task The_span_is_today_or_two_days_or_seven_or_thirty_ending_at_midnight_tonight(string query, int span, int daysBack)
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1) });
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN{query}");
        Assert.Equal(span, d.GetProperty("days").GetInt32());
        Assert.Contains($"ts:{Epoch(Noon.Date.AddDays(-daysBack))}-{Epoch(Noon.Date.AddDays(1))}", Asked(f));
        Assert.Equal(Noon.Date.AddDays(-daysBack).ToString("yyyy-MM-dd"), d.GetProperty("from").GetString());
    }

    [Fact]
    public async Task Each_span_is_its_own_answer_so_a_longer_one_isnt_served_from_a_shorter_ones_five_minutes()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1) });
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=1");
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=7");
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=30");
        Assert.Equal(3, f.Asked.Count);
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=7");                           // the same again is held
        Assert.Equal(3, f.Asked.Count);
    }

    // ---------- how far back the read reached ----------

    [Fact]
    public async Task The_oldest_flow_read_is_reported_across_pages_and_a_flow_with_no_time_is_ignored()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        var a = Epoch(new DateTime(2026, 12, 19, 9, 30, 0, DateTimeKind.Utc));
        var b = Epoch(new DateTime(2026, 12, 12, 4, 0, 0, DateTimeKind.Utc));
        var noTime = Flow(Tv, "CN", "c.example.cn", "3.3.3.3", 443, "tcp", 1, 1).Replace("\"ts\":1797722128.5,", "");
        f.Pages.Add(Enumerable.Range(0, 499).Select(i => Flow(Tv, "CN", $"h{i}.example.cn", "10.0.0.1", 443, "tcp", 1, 1, ts: a + 0.5)).Append(noTime).ToList());   // a full page, so there is a next one
        f.Pages.Add(new() { Flow(Tv, "CN", "b.example.cn", "2.2.2.2", 443, "tcp", 1, 1, ts: b + 0.25), Flow(Tv, "CN", "z.example.cn", "4.4.4.4", 443, "tcp", 1, 1, ts: 0) });
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=30");
        var oldest = DateTime.Parse(d.GetProperty("oldest").GetString()!, null, System.Globalization.DateTimeStyles.RoundtripKind);
        Assert.Equal(DateTimeKind.Utc, oldest.Kind);
        Assert.Equal(b * 1000 + 250, new DateTimeOffset(oldest).ToUnixTimeMilliseconds());                  // fractions kept, ts 0 ignored
    }

    [Fact]
    public async Task With_no_time_on_any_flow_oldest_is_null()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1).Replace("\"ts\":1797722128.5,", "") });
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        Assert.Equal(JsonValueKind.Null, d.GetProperty("oldest").ValueKind);
        var empty = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=7");              // nothing read at all
        f.Pages.Clear();
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("oldest").ValueKind);
    }

    // ---------- what BAMF's own daily totals say for the same span ----------

    [Fact]
    public async Task The_period_totals_are_what_BAMF_kept_for_this_device_and_country_over_the_span_and_nothing_else()
    {
        using var app = new BamfApp();
        var (c, _, store, _, g) = await Ready(app, list: new[] { "CN", "RU" });
        var f = new Flows();
        g.Send = f.Answer;
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1) });
        GearCountry R(string mac, string region, string day, long down, long up) => new("firewalla", day, mac, region, "", "", down, up);
        store.SaveCountryDays("firewalla", new[]
        {
            R(Tv, "CN", "2026-12-19", 10, 100),      // today
            R(Tv, "CN", "2026-12-18", 20, 200),      // yesterday
            R(Tv, "CN", "2026-12-13", 40, 400),      // six days back: inside 7 days
            R(Tv, "CN", "2026-12-12", 80, 800),      // seven days back: outside 7, inside 30
            R(Tv, "CN", "2026-11-20", 160, 1600),    // twenty-nine days back: the first day of 30
            R(Tv, "CN", "2026-11-19", 320, 3200),    // thirty days back: outside 30
            R(Tv, "RU", "2026-12-19", 5, 5000),      // another country
            R(Laptop, "CN", "2026-12-19", 7, 7000),  // another device
        });
        async Task<(long Up, long Down)> Period(int days)
        {
            var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days={days}");
            return (d.GetProperty("periodUp").GetInt64(), d.GetProperty("periodDown").GetInt64());
        }
        Assert.Equal((100L, 10L), await Period(1));
        Assert.Equal((300L, 30L), await Period(2));
        Assert.Equal((700L, 70L), await Period(7));
        Assert.Equal((3100L, 310L), await Period(30));
    }

    [Fact]
    public async Task With_nothing_kept_the_period_totals_are_zero_so_the_dashboard_leaves_the_coverage_out()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1) });
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=7");
        Assert.Equal((0L, 0L), (d.GetProperty("periodUp").GetInt64(), d.GetProperty("periodDown").GetInt64()));
    }

    // ---------- by port ----------

    private static GearDestination G(string host, string ip, int port, string protocol, long up, long down, int connections = 1, int blocked = 0) =>
        new(host, ip, port, protocol, down, up, connections, blocked);

    [Fact]
    public void Ports_fold_the_places_by_protocol_and_port_whatever_the_host_and_whatever_the_case()
    {
        var ports = DestinationPorts.Build(new[]
        {
            G("a.example.cn", "1.1.1.1", 443, "tcp", 600, 100, 3),
            G("b.example.cn", "2.2.2.2", 443, "TCP", 300, 0, 2),          // another host on the same port, written in capitals
            G("ntp.example.cn", "3.3.3.3", 123, "udp", 50, 50, 10, 4),
            G("", "4.4.4.4", 443, "udp", 0, 0, 5, 5),                     // UDP on 443 is its own row, blocked and carrying nothing
        });
        Assert.Equal(new[] { ("tcp", 443), ("udp", 123), ("udp", 443) }, ports.Select(p => (p.Protocol, p.Port)).ToArray());
        var https = ports[0];
        Assert.Equal((5, 0, 900L, 100L), (https.Connections, https.Blocked, https.Up, https.Down));
        Assert.Equal((10, 4), (ports[1].Connections, ports[1].Blocked));
        Assert.Equal((5, 5), (ports[2].Connections, ports[2].Blocked));
    }

    [Fact]
    public void Each_port_has_a_share_of_the_connections_and_of_the_bytes_sent_and_received_and_each_set_adds_up_to_the_whole()
    {
        var ports = DestinationPorts.Build(new[]
        {
            G("a", "1.1.1.1", 443, "tcp", 600, 100, 3),
            G("b", "2.2.2.2", 123, "udp", 100, 100, 1),
        });
        var https = ports.Single(p => p.Port == 443);
        Assert.Equal(0.75, https.ConnectionShare, 6);                      // 3 of 4 connections
        Assert.Equal(0.7777777778, https.ByteShare, 6);                    // 700 of 900 bytes
        Assert.Equal(1.0, ports.Sum(p => p.ConnectionShare), 9);
        Assert.Equal(1.0, ports.Sum(p => p.ByteShare), 9);
    }

    [Fact]
    public void Nothing_to_divide_gives_a_share_of_zero_and_a_port_that_was_only_blocked_still_lists_after_the_ones_with_bytes()
    {
        var blockedOnly = DestinationPorts.Build(new[] { G("a", "1.1.1.1", 23, "tcp", 0, 0, 6, 6), G("b", "2.2.2.2", 80, "tcp", 10, 0, 1) });
        Assert.Equal(new[] { 80, 23 }, blockedOnly.Select(p => p.Port).ToArray());
        Assert.Equal(0, blockedOnly[1].ByteShare);
        Assert.Equal(6.0 / 7, blockedOnly[1].ConnectionShare, 9);
        var none = DestinationPorts.Build(new[] { G("a", "1.1.1.1", 80, "tcp", 0, 0, 0) });
        Assert.Equal((0.0, 0.0), (none[0].ConnectionShare, none[0].ByteShare));
        Assert.Empty(DestinationPorts.Build(Array.Empty<GearDestination>()));
    }

    [Theory]
    [InlineData(443, "tcp", "HTTPS")]
    [InlineData(443, "udp", "QUIC")]
    [InlineData(443, "UDP", "QUIC")]
    [InlineData(123, "udp", "NTP")]
    [InlineData(53, "udp", "DNS")]
    [InlineData(8883, "tcp", "MQTT over TLS")]
    [InlineData(51111, "tcp", "")]
    [InlineData(0, "icmp", "")]
    public void A_well_known_port_has_a_name_and_any_other_has_none(int port, string protocol, string name) =>
        Assert.Equal(name, DestinationPorts.Name(port, protocol));

    [Fact]
    public void Past_the_first_ten_the_rest_fold_into_one_row_that_keeps_the_shares()
    {
        var rows = Enumerable.Range(1, 14).Select(i => G($"h{i}", "9.9.9.9", 9000 + i, "tcp", 1000 - i * 10, 0, 2, i == 14 ? 2 : 0)).ToList();
        var all = DestinationPorts.Build(rows);
        Assert.Equal(14, all.Count);
        var rest = DestinationPorts.Rest(all)!.Value;
        Assert.Equal((4, 8, 2), (rest.Ports, rest.Connections, rest.Blocked));
        Assert.Equal(all.Skip(10).Sum(p => p.Up), rest.Up);
        Assert.Equal(1.0, all.Take(10).Sum(p => p.ByteShare) + rest.ByteShare, 9);
        Assert.Equal(1.0, all.Take(10).Sum(p => p.ConnectionShare) + rest.ConnectionShare, 9);
        Assert.Null(DestinationPorts.Rest(all.Take(10).ToList()));
        Assert.Null(DestinationPorts.Rest(new List<PortShare>()));
    }

    [Fact]
    public async Task The_answer_carries_the_ports_from_every_place_read_not_just_the_busiest_shown()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        // Forty places, all on the same port: the list shows 25 places, but the port is one row holding all forty.
        f.Pages.Add(Enumerable.Range(0, 40).Select(i => Flow(Tv, "CN", $"h{i}.example.cn", "10.0.0.1", 443, "tcp", 100, 100)).Concat(new[] { Flow(Tv, "CN", "ntp.example.cn", "203.107.6.88", 123, "udp", 10, 10, count: 4, block: true) }).ToList());
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        Assert.Equal(25, d.GetProperty("rows").GetArrayLength());
        Assert.Equal(2, d.GetProperty("portCount").GetInt32());
        var ports = d.GetProperty("ports").EnumerateArray().ToList();
        Assert.Equal((443, "tcp", "HTTPS", 40), (ports[0].GetProperty("port").GetInt32(), ports[0].GetProperty("protocol").GetString(), ports[0].GetProperty("name").GetString(), ports[0].GetProperty("connections").GetInt32()));
        Assert.Equal(8_000L, ports[0].GetProperty("up").GetInt64() + ports[0].GetProperty("down").GetInt64());     // all forty places, 200 bytes each
        Assert.Equal(JsonValueKind.Null, d.GetProperty("portsOther").ValueKind);
        var ntp = ports[1];
        Assert.Equal((4, 4), (ntp.GetProperty("connections").GetInt32(), ntp.GetProperty("blocked").GetInt32()));
        Assert.InRange(ports[0].GetProperty("byteShare").GetDouble(), 0.99, 1.0);
        Assert.InRange(ntp.GetProperty("connectionShare").GetDouble(), 0.09, 0.1);       // 4 of 44
    }

    [Fact]
    public async Task More_than_ten_ports_list_ten_and_say_how_many_the_rest_are()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(Enumerable.Range(0, 13).Select(i => Flow(Tv, "CN", $"h{i}.example.cn", "10.0.0.1", 9000 + i, "tcp", 100 - i, 1)).ToList());
        var d = await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN");
        Assert.Equal(13, d.GetProperty("portCount").GetInt32());
        Assert.Equal(10, d.GetProperty("ports").GetArrayLength());
        var other = d.GetProperty("portsOther");
        Assert.Equal((3, 3), (other.GetProperty("ports").GetInt32(), other.GetProperty("connections").GetInt32()));
    }

    // ---------- the downloads ----------

    private static async Task<(System.Net.HttpStatusCode Status, string Body, string? Name, string? Type, byte[] Raw)> Download(HttpClient c, string query)
    {
        var r = await c.GetAsync($"{Url}/export?{query}");
        var raw = await r.Content.ReadAsByteArrayAsync();
        return (r.StatusCode, System.Text.Encoding.UTF8.GetString(raw), r.Content.Headers.ContentDisposition?.FileName, r.Content.Headers.ContentType?.ToString(), raw);
    }

    [Fact]
    public async Task The_places_download_is_every_place_read_with_plain_numbers_a_byte_order_mark_and_a_spreadsheet_safe_name()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new()
        {
            Flow(Tv, "CN", "ntp.example.cn", "203.107.6.88", 123, "udp", 150, 100, count: 3),
            Flow(Tv, "CN", "=SUM(1+1)", "9.9.9.9", 443, "tcp", 9_000, 1_000),
            Flow(Tv, "CN", "a, b host", "8.8.8.8", 80, "tcp", 5, 5),
        });
        var d = await Download(c, $"mac={Tv}&region=CN&days=7");
        Assert.Equal(System.Net.HttpStatusCode.OK, d.Status);
        Assert.Equal("text/csv; charset=utf-8", d.Type);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, d.Raw.Take(3).ToArray());
        Assert.Matches($@"^bamf-places-CN-{Tv.Replace(":", "")}-7d-\d{{8}}\.csv$", d.Name!.Trim('"'));
        var lines = d.Body.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Place,Address,Port,Protocol,Sent (bytes),Received (bytes),Connections,Blocked connections", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Equal("'=SUM(1+1),9.9.9.9,443,TCP,9000,1000,1,0", lines[1]);                                  // a name a spreadsheet could run as a formula gets a quote in front
        Assert.Equal("ntp.example.cn,203.107.6.88,123,UDP,150,100,3,0", lines[2]);
        Assert.Equal("\"a, b host\",8.8.8.8,80,TCP,5,5,1,0", lines[3]);                                       // a comma in a name is quoted
    }

    [Fact]
    public async Task The_ports_download_has_every_port_with_its_service_and_both_shares_to_one_decimal()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new()
        {
            Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 600, 100, count: 3),
            Flow(Tv, "CN", "b.example.cn", "2.2.2.2", 123, "udp", 100, 100, count: 1),
            Flow(Tv, "CN", "c.example.cn", "3.3.3.3", 51111, "tcp", 0, 0, block: true, count: 4),
        });
        var d = await Download(c, $"mac={Tv}&region=CN&view=ports");
        Assert.Matches($@"^bamf-ports-CN-{Tv.Replace(":", "")}-1d-\d{{8}}\.csv$", d.Name!.Trim('"'));
        var lines = d.Body.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Protocol,Port,Service,Connections,Blocked connections,Sent (bytes),Received (bytes),Share of connections (%),Share of bytes (%)", lines[0]);
        Assert.Equal("TCP,443,HTTPS,3,0,600,100,37.5,77.8", lines[1]);         // 3 of 8 connections, 700 of 900 bytes
        Assert.Equal("UDP,123,NTP,1,0,100,100,12.5,22.2", lines[2]);
        Assert.Equal("TCP,51111,,4,4,0,0,50.0,0.0", lines[3]);                  // blocked only: no name, no bytes
    }

    [Fact]
    public async Task A_download_after_the_panel_was_open_is_served_from_the_five_minutes_and_doesnt_ask_Firewalla_again()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1) });
        await c.GetFromJsonAsync<JsonElement>($"{Url}?mac={Tv}&region=CN&days=7");
        Assert.Equal(1, f.Asked.Count);
        await Download(c, $"mac={Tv}&region=CN&days=7&view=places");
        await Download(c, $"mac={Tv}&region=CN&days=7&view=ports");
        Assert.Equal(1, f.Asked.Count);
    }

    [Fact]
    public async Task A_download_is_refused_in_the_same_words_as_the_panel_and_a_failed_read_says_so()
    {
        using var app = new BamfApp();
        var (c, f, _) = await Watching(app);
        async Task<(System.Net.HttpStatusCode, string)> Err(string q) { var r = await c.GetAsync($"{Url}/export?{q}"); return (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!); }
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await Err("mac=nope&region=CN")).Item1);
        Assert.Contains("isn't being watched", (await Err($"mac={Tv}&region=US")).Item2);
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", excludeMacs = new[] { Laptop } });
        Assert.Contains("left out", (await Err($"mac={Laptop}&region=CN")).Item2);
        Assert.Empty(f.Asked);

        f.Fail = () => (401, "");
        f.Pages.Add(new() { Flow(Tv, "CN", "a.example.cn", "1.1.1.1", 443, "tcp", 1, 1) });
        var failed = await c.GetAsync($"{Url}/export?mac={Tv}&region=CN");
        Assert.Equal(System.Net.HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Contains("Read Only token", (await failed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", countries = false });
        var off = await Err($"mac={Tv}&region=CN");
        Assert.Equal(System.Net.HttpStatusCode.Conflict, off.Item1);
        Assert.Contains("switched off", off.Item2);
    }
}
