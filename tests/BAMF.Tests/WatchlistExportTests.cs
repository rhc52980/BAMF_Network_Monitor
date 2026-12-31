using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LanWatch.Services;
using static BAMF.Tests.WatchlistConnectionTests;

namespace BAMF.Tests;

/// <summary>The watchlist history as a CSV download, and how old the newest entry in each of the router's logs is.</summary>
[Collection("Endpoints")]
public class WatchlistExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Fire = "AA:BB:CC:00:01:11";

    private static async Task<(byte[] Bytes, string Text, HttpResponseMessage Response)> Download(Rig rig)
    {
        using var client = rig.App.CreateClient();
        var response = await client.GetAsync("/api/watchlists/hits.csv");
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync();
        return (bytes, Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), response);
    }

    private static async Task<JsonElement> Log(Rig rig)
    {
        using var client = rig.App.CreateClient();
        return (await client.GetFromJsonAsync<JsonElement>("/api/watchlists")).GetProperty("log");
    }

    private static DateTimeOffset? Time(JsonElement log, string name) =>
        log.GetProperty(name).ValueKind == JsonValueKind.Null ? null : log.GetProperty(name).GetDateTimeOffset();

    [Fact]
    public async Task The_download_holds_every_catch_newest_first_in_the_words_the_card_uses()
    {
        using var rig = new Rig();
        var list = List("a", "Sidewalk, \"Ring\"", "both", "x.example.com");
        rig.Store.AddWatchlistHit(Now.AddHours(-4), list, Fire, "192.168.1.11", "Garage", "x.example.com", "x.example.com", true, Watchlists.KindLookup);
        rig.Store.AddWatchlistHit(Now.AddHours(-3), list, "", "192.168.1.11", "Garage", "x.example.com", "x.example.com", true, Watchlists.KindConnected);
        rig.Store.AddWatchlistHit(Now.AddHours(-2), list, "", "192.168.1.11", "Garage", "x.example.com", "x.example.com", false, Watchlists.KindIncomplete);
        rig.Store.AddWatchlistHit(Now.AddHours(-1), list, Fire, "192.168.1.11", "=cmd()", "x.example.com", "*.example.com", false, Watchlists.KindSinkholed);

        var (bytes, text, response) = await Download(rig);

        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes.Take(3));
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Matches(@"^bamf-watchlist-history-\d{8}\.csv$", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Time (UTC),List,Device,IP address,MAC address,Domain,Matched,What,Alerted,Destination IP,Port,TLS version", lines[0]);
        Assert.Equal("2026-12-30T11:00:00.0000000Z,\"Sidewalk, \"\"Ring\"\"\",'=cmd(),192.168.1.11,AA:BB:CC:00:01:11,x.example.com,*.example.com,Answer blocked,no,,,", lines[1]);
        Assert.EndsWith(",Didn't complete,no,,,", lines[2]);
        Assert.EndsWith(",Connected,yes,,,", lines[3]);
        Assert.EndsWith(",Looked up,yes,,,", lines[4]);
        Assert.Equal(5, lines.Length);
    }

    [Fact]
    public async Task The_download_is_not_cut_at_the_thousand_rows_the_page_stops_at()
    {
        using var rig = new Rig();
        var list = List("a", "Many", "lookups", "x.example.com");
        for (var i = 0; i < 1005; i++)
            rig.Store.AddWatchlistHit(Now.AddSeconds(-i), list, Fire, "192.168.1.11", "Garage", $"n{i}.example.com", "*.example.com", true);

        var (_, text, _) = await Download(rig);

        Assert.Equal(1006, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(1000, rig.Store.GetWatchlistHits(null, 5000).Count);
    }

    [Fact]
    public async Task With_nothing_caught_the_download_is_just_the_column_names()
    {
        using var rig = new Rig();
        var (_, text, _) = await Download(rig);
        Assert.Single(text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task The_newest_entry_of_each_log_is_the_time_in_its_last_line_whether_or_not_it_is_watched()
    {
        using var rig = new Rig();
        rig.Save(List("a", "A", "both", "watched.example.com"));
        rig.AddDns(Dns(Now.AddMinutes(-9), "one.example.com", "192.168.1.11", Fire), Dns(Now.AddMinutes(-2), "two.example.com", "192.168.1.11", Fire));
        rig.AddSsl(Ssl(Now.AddMinutes(-5), "C1", "three.example.com", "192.168.1.11", true));

        await rig.Run();
        var log = await Log(rig);

        Assert.Equal(Now.AddMinutes(-2), Time(log, "newestDns"));
        Assert.Equal(Now.AddMinutes(-5), Time(log, "newestSsl"));

        // A round that finds nothing new leaves them where they were: that is how a quiet log ages.
        rig.Clock = Now.AddHours(2);
        await rig.Run();
        log = await Log(rig);
        Assert.Equal(Now.AddMinutes(-2), Time(log, "newestDns"));
        Assert.Equal(Now.AddMinutes(-5), Time(log, "newestSsl"));
    }

    [Fact]
    public async Task A_router_clock_that_is_ahead_counts_as_now()
    {
        using var rig = new Rig();
        rig.Save(List("a", "A", "lookups", "watched.example.com"));
        rig.AddDns(Dns(Now.AddDays(3), "one.example.com", "192.168.1.11", Fire));
        await rig.Run();
        Assert.Equal(Now, Time(await Log(rig), "newestDns"));
    }

    [Fact]
    public async Task There_is_no_ssl_time_when_no_list_wants_connections_and_no_dns_time_from_an_empty_log()
    {
        using var rig = new Rig();
        rig.Save(List("a", "A", "lookups", "watched.example.com"));
        rig.AddSsl(Ssl(Now.AddMinutes(-5), "C1", "three.example.com", "192.168.1.11", true));
        await rig.Run();
        var log = await Log(rig);
        Assert.Null(Time(log, "newestDns"));
        Assert.Null(Time(log, "newestSsl"));
    }

    [Theory]
    [InlineData("{\"ts\":1798632000.25,\"query\":\"x\"}", true)]
    [InlineData("{\"query\":\"x\"}", false)]
    [InlineData("{\"ts\":\"yesterday\"}", false)]
    [InlineData("{\"ts\":12}", false)]
    [InlineData("{\"ts\":1798632000.25", false)]
    [InlineData("[1]", false)]
    public void A_log_line_gives_its_time_only_when_it_really_has_one(string line, bool has) =>
        Assert.Equal(has, Watchlists.ExtractTime(line) is not null);
}
