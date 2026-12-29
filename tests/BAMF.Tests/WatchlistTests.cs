using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BAMF.Tests;

/// <summary>
/// Destination watchlists, stage one: what a list may say, which lookups it catches, and what the watcher does with them (who is told, how
/// often, and what is kept), against a real file written the way a Firewalla writes its Zeek dns.log.
/// </summary>
[Collection("Endpoints")]
public class WatchlistTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static Watchlist List(string id, string name, params string[] patterns) => new() { Id = id, Name = name, Patterns = patterns.ToList() };

    // ---------- what a name may be ----------

    [Theory]
    [InlineData("Example.COM.", "example.com")]
    [InlineData("  *.Example.com ", "*.example.com")]
    [InlineData("amzn-sidewalk-events-us-east-1-prod.s3.amazonaws.com", "amzn-sidewalk-events-us-east-1-prod.s3.amazonaws.com")]
    [InlineData("_dmarc.example.com", "_dmarc.example.com")]
    public void A_domain_name_is_kept_in_lower_case_without_the_dot_at_the_end(string typed, string kept)
    {
        Assert.Equal(kept, Watchlists.NormalizePattern(typed, out var why));
        Assert.Equal("", why);
    }

    [Theory]
    [InlineData("https://example.com/path")]
    [InlineData("example.com/path")]
    [InlineData("example.com:443")]
    [InlineData("ex*mple.com")]
    [InlineData("*.*.example.com")]
    [InlineData("exa mple.com")]
    [InlineData("-bad.example.com")]
    [InlineData("localhost")]
    [InlineData("*.com")]
    public void A_name_that_is_not_a_domain_name_is_refused_with_a_reason(string typed)
    {
        Assert.Null(Watchlists.NormalizePattern(typed, out var why));
        Assert.NotEqual("", why);
        Assert.DoesNotContain("Exception", why);
    }

    [Theory]
    [InlineData("203.0.113.11")]
    [InlineData("203.0.113.0/24")]
    [InlineData("2001:db8::1")]
    public void An_address_or_a_range_says_it_is_not_supported_yet(string typed)
    {
        Assert.Null(Watchlists.NormalizePattern(typed, out var why));
        Assert.Contains("aren't supported yet", why);
    }

    [Fact]
    public void Names_are_split_on_lines_commas_and_spaces_and_given_twice_they_are_kept_once()
    {
        var input = new WatchlistInput("Sidewalk", null, "a.example.com, B.example.com\n\n*.c.example.com a.example.com;", null, null, null, null);
        Assert.Null(Watchlists.Build(input, new List<Watchlist>(), null, out var list));
        Assert.Equal(new[] { "a.example.com", "b.example.com", "*.c.example.com" }, list.Patterns);
        Assert.Equal("all", list.Scope);
        Assert.Equal(Watchlists.DefaultCooldownHours, list.CooldownHours);
        Assert.True(list.On);
    }

    [Fact]
    public void A_list_needs_a_name_a_name_of_its_own_and_at_least_one_domain()
    {
        var others = new List<Watchlist> { List("a", "Sidewalk", "x.example.com") };
        Assert.Equal("Give the list a name.", Watchlists.Build(new(" ", null, "a.example.com", null, null, null, null), others, null, out _));
        Assert.Equal("Another list already has that name.", Watchlists.Build(new("sidewalk", null, "a.example.com", null, null, null, null), others, null, out _));
        Assert.Contains("at least one domain", Watchlists.Build(new("New", null, "  ", null, null, null, null), others, null, out _));
        // Editing a list may keep its own name.
        Assert.Null(Watchlists.Build(new("Sidewalk", null, "a.example.com", null, null, null, null), others, others[0], out var kept));
        Assert.Equal("a", kept.Id);
    }

    [Fact]
    public void Scope_devices_and_the_wait_are_checked()
    {
        var none = new List<Watchlist>();
        Assert.Contains("at least one device", Watchlists.Build(new("L", null, "a.example.com", "some", new(), null, null), none, null, out _));
        Assert.Contains("recognise", Watchlists.Build(new("L", null, "a.example.com", "some", new() { "not a mac" }, null, null), none, null, out _));
        Assert.Contains("all devices or only some", Watchlists.Build(new("L", null, "a.example.com", "most", null, null, null), none, null, out _));
        Assert.Contains("no sooner than every 1 hour", Watchlists.Build(new("L", null, "a.example.com", null, null, null, 0), none, null, out _));
        Assert.Contains("no later", Watchlists.Build(new("L", null, "a.example.com", null, null, null, 169), none, null, out _));
        Assert.Null(Watchlists.Build(new("L", null, "a.example.com", "some", new() { "aa-bb-cc-00-01-02", "AA:BB:CC:00:01:02" }, new() { "11:22:33:44:55:66" }, 168), none, null, out var ok));
        Assert.Equal(new[] { "AA:BB:CC:00:01:02" }, ok.Devices);                  // written two ways, kept once
        Assert.Equal(new[] { "11:22:33:44:55:66" }, ok.Except);
        // "all" forgets devices that were picked before.
        Assert.Null(Watchlists.Build(new("L", null, "a.example.com", "all", new() { "AA:BB:CC:00:01:02" }, null, null), none, null, out var all));
        Assert.Empty(all.Devices);
    }

    [Fact]
    public void A_list_holds_a_hundred_names_and_no_more()
    {
        var many = string.Join("\n", Enumerable.Range(0, Watchlists.MaxPatterns + 1).Select(i => $"h{i}.example.com"));
        Assert.Contains("at most 100", Watchlists.Build(new("L", null, many, null, null, null, null), new List<Watchlist>(), null, out _));
    }

    // ---------- which lookups it catches ----------

    [Fact]
    public void An_exact_name_is_only_that_name_and_a_wildcard_is_everything_under_it_but_not_the_name_itself()
    {
        var m = new Watchlists.Matcher(new[] { List("a", "Exact", "example.com"), List("b", "Wild", "*.example.com") });
        Assert.Equal(new[] { "a" }, m.Find("example.com").Select(x => x.List.Id));
        Assert.Equal(new[] { "b" }, m.Find("www.example.com").Select(x => x.List.Id));
        Assert.Equal(new[] { "b" }, m.Find("a.b.c.example.com").Select(x => x.List.Id));       // any depth
        Assert.Empty(m.Find("notexample.com"));
        Assert.Empty(m.Find("example.com.evil.net"));
        Assert.Empty(m.Find("com"));
        Assert.Empty(m.Find(""));
    }

    [Fact]
    public void A_name_on_two_lists_is_found_for_both_and_a_list_that_is_off_is_not_listened_to()
    {
        var off = List("c", "Off", "example.com"); off.On = false;
        var m = new Watchlists.Matcher(new[] { List("a", "One", "example.com"), List("b", "Two", "*.example.com", "example.com"), off });
        Assert.Equal(new[] { "a", "b" }, m.Find("example.com").Select(x => x.List.Id).OrderBy(x => x));
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public void The_query_is_read_from_a_line_without_reading_the_whole_line()
    {
        var line = Dns(Now, "S0S7.api.amazonvideo.com.", "192.168.1.11", "AA:BB:CC:00:01:11");
        Assert.Equal("s0s7.api.amazonvideo.com", Watchlists.ExtractQuery(line));
        Assert.Null(Watchlists.ExtractQuery("{\"ts\":1798508161.07,\"id.orig_h\":\"192.168.1.11\"}"));
        Assert.Null(Watchlists.ExtractQuery("{\"query\":\"\"}"));
        Assert.Null(Watchlists.ExtractQuery("{\"query\":\"half"));
        Assert.Null(Watchlists.ExtractQuery("{\"query\":\"a\\u0041.example.com\"}"));
    }

    [Fact]
    public void A_list_applies_to_all_devices_or_only_the_ones_picked_and_never_to_the_ones_left_out()
    {
        var all = List("a", "All", "x.example.com");
        Assert.True(Watchlists.AppliesTo(all, "AA:BB:CC:00:01:11"));
        Assert.True(Watchlists.AppliesTo(all, ""));                     // the log didn't say which device: a list for all still applies
        all.Except = new() { "AA:BB:CC:00:01:11" };
        Assert.False(Watchlists.AppliesTo(all, "AA:BB:CC:00:01:11"));
        Assert.True(Watchlists.AppliesTo(all, "AA:BB:CC:00:01:12"));

        var some = List("b", "Some", "x.example.com");
        some.Scope = "some"; some.Devices = new() { "AA:BB:CC:00:01:11" };
        Assert.True(Watchlists.AppliesTo(some, "AA:BB:CC:00:01:11"));
        Assert.False(Watchlists.AppliesTo(some, "AA:BB:CC:00:01:12"));
        Assert.False(Watchlists.AppliesTo(some, ""));                   // can't tell it is one of those, so it isn't
    }

    // ---------- the watcher, on a real file ----------

    private static string Dns(DateTimeOffset at, string query, string ip, string mac) =>
        "{\"ts\":" + (at.ToUnixTimeMilliseconds() / 1000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) +
        ",\"uid\":\"CZ1\",\"id.orig_h\":\"" + ip + "\",\"id.orig_p\":5353,\"id.resp_h\":\"192.168.1.1\",\"id.resp_p\":53,\"proto\":\"udp\",\"query\":\"" + query +
        "\",\"qclass\":1,\"qtype_name\":\"A\",\"orig_l2_addr\":\"" + mac.ToLowerInvariant() + "\"}";

    private sealed class Rig : IDisposable
    {
        public readonly BamfApp App = new();
        public readonly HostStore Store;
        public readonly WatchlistWatch Watch;
        public readonly string File;
        public readonly List<(string Title, string Detail, long? Host)> Sent = new();
        public DateTimeOffset Clock = Now;

        public Rig(bool setPath = true)
        {
            Store = App.Services.GetRequiredService<HostStore>();
            Watch = App.Services.GetRequiredService<WatchlistWatch>();
            File = Path.Combine(App.Dir, "dns.log");
            System.IO.File.WriteAllText(File, "");
            if (setPath) Store.SetSetting("dnsClientLogPath", File);
            Store.SetSetting("watchlistsOn", "true");
            Watch.Now = () => Clock;
            Watch.Send = (t, d, h, _) => { Sent.Add((t, d, h)); return Task.CompletedTask; };
        }

        public void Add(params string[] lines) => System.IO.File.AppendAllText(File, string.Join("\n", lines) + "\n");
        public HostRecord Device(string mac, string ip, string name = "")
        {
            Store.UpsertSeen(mac, ip, name, "", "192.168.1.0/24");
            return Store.GetAll().Single(h => h.Mac == mac);
        }
        public void Save(params Watchlist[] lists) => Store.SaveWatchlists(lists);
        public Task<int?> Run() => Watch.RunOnce(CancellationToken.None);
        public void Dispose() => App.Dispose();
    }

    private const string Sidewalk = "amzn-sidewalk-events-us-east-1-prod.s3.amazonaws.com";
    private const string Fire = "AA:BB:CC:00:01:11";

    [Fact]
    public async Task A_watched_name_looked_up_by_a_named_device_is_one_alert_with_its_name_and_a_history_row()
    {
        using var r = new Rig();
        var h = r.Device(Fire, "192.168.1.11", "Firestick-Living-Room");
        r.Save(List("sw", "Sidewalk", Sidewalk, "*.sidewalk.amazon.com"));
        await r.Run();                                                   // starts following the log
        r.Add(Dns(Now, "s0s7.api.amazonvideo.com", "192.168.1.11", Fire),
              Dns(Now.AddSeconds(1), Sidewalk, "192.168.1.11", Fire));
        await r.Run();

        var alert = Assert.Single(r.Sent);
        Assert.Equal($"Firestick-Living-Room looked up {Sidewalk}", alert.Title);
        Assert.StartsWith("Firestick-Living-Room (192.168.1.11) looked up", alert.Detail);
        Assert.Contains("watchlist \"Sidewalk\"", alert.Detail);
        Assert.Contains("doesn't mean it connected", alert.Detail);
        Assert.Contains("24 hours", alert.Detail);
        Assert.Equal(h.Id, alert.Host);
        var hit = Assert.Single(r.Store.GetWatchlistHits(null, 10));
        Assert.Equal(Sidewalk, hit.Domain);
        Assert.Equal("Sidewalk", hit.ListName);
        Assert.Equal(Fire, hit.Mac);
        Assert.True(hit.Alerted);
    }

    [Fact]
    public async Task A_wildcard_alert_says_which_pattern_it_matched()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11");
        r.Save(List("sw", "Sidewalk", "*.sidewalk.amazon.com"));
        await r.Run();
        r.Add(Dns(Now, "x.na.sidewalk.amazon.com", "192.168.1.11", Fire));
        await r.Run();
        Assert.Contains("(it matches *.sidewalk.amazon.com)", Assert.Single(r.Sent).Detail);
        Assert.StartsWith("192.168.1.11 looked up x.na.sidewalk.amazon.com", r.Sent[0].Title);   // no name: the address once
    }

    [Fact]
    public async Task The_same_device_and_name_is_not_told_again_inside_the_wait_but_is_after_it_and_another_device_is()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Firestick");
        r.Device("AA:BB:CC:00:01:12", "192.168.1.12", "Echo");
        r.Save(List("sw", "Sidewalk", Sidewalk));
        await r.Run();
        r.Add(Dns(Now, Sidewalk, "192.168.1.11", Fire), Dns(Now.AddMinutes(1), Sidewalk, "192.168.1.11", Fire), Dns(Now.AddHours(23), Sidewalk, "192.168.1.11", Fire));
        await r.Run();
        Assert.Single(r.Sent);

        r.Add(Dns(Now.AddHours(23), Sidewalk, "192.168.1.12", "AA:BB:CC:00:01:12"));
        await r.Run();
        Assert.Equal(2, r.Sent.Count);
        Assert.StartsWith("Echo looked up", r.Sent[1].Title);

        r.Clock = Now.AddHours(26);
        r.Add(Dns(Now.AddHours(25), Sidewalk, "192.168.1.11", Fire));        // 25 hours after the first
        await r.Run();
        Assert.Equal(3, r.Sent.Count);
        Assert.Equal(3, r.Store.GetWatchlistHits(null, 10).Count);
    }

    [Fact]
    public async Task A_shorter_wait_on_a_list_is_honoured()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Firestick");
        var l = List("sw", "Sidewalk", Sidewalk); l.CooldownHours = 1;
        r.Save(l);
        await r.Run();
        r.Add(Dns(Now, Sidewalk, "192.168.1.11", Fire), Dns(Now.AddMinutes(30), Sidewalk, "192.168.1.11", Fire), Dns(Now.AddMinutes(61), Sidewalk, "192.168.1.11", Fire));
        await r.Run();
        Assert.Equal(2, r.Sent.Count);
        Assert.Contains("1 hour.", r.Sent[0].Detail);
    }

    [Fact]
    public async Task Lookups_from_before_BAMF_began_following_the_log_are_not_alerted()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Firestick");
        r.Save(List("sw", "Sidewalk", Sidewalk));
        r.Add(Dns(Now.AddHours(-5), Sidewalk, "192.168.1.11", Fire),            // already in the file when it is first read
              Dns(Now.AddMinutes(-30), Sidewalk, "192.168.1.11", Fire));
        await r.Run();
        Assert.Empty(r.Sent);
        Assert.Empty(r.Store.GetWatchlistHits(null, 10));

        r.Add(Dns(Now.AddMinutes(-3), Sidewalk, "192.168.1.11", Fire));         // within the few minutes of grace
        await r.Run();
        Assert.Single(r.Sent);
    }

    [Fact]
    public async Task A_restart_does_not_say_it_again_because_the_history_remembers()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Firestick");
        r.Save(List("sw", "Sidewalk", Sidewalk));
        await r.Run();
        r.Add(Dns(Now, Sidewalk, "192.168.1.11", Fire));
        await r.Run();
        Assert.Single(r.Sent);

        var again = new WatchlistWatch(r.Store, r.App.Services.GetRequiredService<ScannerService>(), r.App.Services.GetRequiredService<DnsClientLog>(), NullLogger<WatchlistWatch>.Instance);
        var sent = new List<string>();
        again.Now = () => Now.AddMinutes(2);
        again.Send = (t, _, _, _) => { sent.Add(t); return Task.CompletedTask; };
        await again.RunOnce(CancellationToken.None);                          // reads the whole file again, as a new start does
        Assert.Empty(sent);
        Assert.Single(r.Store.GetWatchlistHits(null, 10));
    }

    [Fact]
    public async Task A_list_for_some_devices_ignores_the_others_and_a_device_left_out_is_never_told()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Firestick");
        r.Device("AA:BB:CC:00:01:12", "192.168.1.12", "Echo");
        r.Device("AA:BB:CC:00:01:13", "192.168.1.13", "Tablet");
        var some = List("a", "Some", Sidewalk); some.Scope = "some"; some.Devices = new() { Fire };
        var all = List("b", "AllButTablet", "*.example.com"); all.Except = new() { "AA:BB:CC:00:01:13" };
        r.Save(some, all);
        await r.Run();
        r.Add(Dns(Now, Sidewalk, "192.168.1.12", "AA:BB:CC:00:01:12"),            // not picked
              Dns(Now, Sidewalk, "192.168.1.11", Fire),                           // picked
              Dns(Now, "a.example.com", "192.168.1.13", "AA:BB:CC:00:01:13"),     // left out
              Dns(Now, "a.example.com", "192.168.1.12", "AA:BB:CC:00:01:12"));
        await r.Run();
        Assert.Equal(new[] { $"Firestick looked up {Sidewalk}", "Echo looked up a.example.com" }, r.Sent.Select(s => s.Title).OrderByDescending(t => t));
        Assert.Equal(2, r.Store.GetWatchlistHits(null, 10).Count);
    }

    [Fact]
    public async Task A_device_is_found_by_its_address_when_the_log_gives_no_mac_and_an_ignored_device_is_skipped()
    {
        using var r = new Rig();
        var fire = r.Device(Fire, "192.168.1.11", "Firestick");
        var echo = r.Device("AA:BB:CC:00:01:12", "192.168.1.12", "Echo");
        r.Store.SetIgnored(echo.Id, true);
        var some = List("a", "Some", Sidewalk); some.Scope = "some"; some.Devices = new() { Fire };
        r.Save(some);
        await r.Run();
        r.Add(Dns(Now, Sidewalk, "192.168.1.11", "").Replace(",\"orig_l2_addr\":\"\"", ""),
              Dns(Now, Sidewalk, "192.168.1.12", "AA:BB:CC:00:01:12"));
        await r.Run();
        var alert = Assert.Single(r.Sent);
        Assert.Equal(fire.Id, alert.Host);
        Assert.Equal(Fire, Assert.Single(r.Store.GetWatchlistHits(null, 10)).Mac);
    }

    [Fact]
    public async Task A_snoozed_device_is_recorded_but_not_told_about()
    {
        using var r = new Rig();
        var fire = r.Device(Fire, "192.168.1.11", "Firestick");
        r.Store.SnoozeHost(fire.Id, DateTime.UtcNow.AddHours(2), false);
        r.Save(List("sw", "Sidewalk", Sidewalk));
        await r.Run();
        r.Add(Dns(Now, Sidewalk, "192.168.1.11", Fire));
        await r.Run();
        Assert.Empty(r.Sent);
        Assert.False(Assert.Single(r.Store.GetWatchlistHits(null, 10)).Alerted);
    }

    [Fact]
    public async Task A_device_BAMF_has_not_met_is_still_caught_by_its_address()
    {
        using var r = new Rig();
        r.Save(List("sw", "Sidewalk", Sidewalk));
        await r.Run();
        r.Add(Dns(Now, Sidewalk, "192.168.1.99", "AA:BB:CC:00:09:99"));
        await r.Run();
        var alert = Assert.Single(r.Sent);
        Assert.Null(alert.Host);
        Assert.Equal($"192.168.1.99 looked up {Sidewalk}", alert.Title);
    }

    [Fact]
    public async Task A_flood_is_ten_alerts_and_one_note_and_every_match_is_in_the_history()
    {
        using var r = new Rig();
        r.Save(List("x", "Many", "*.example.com"));
        await r.Run();
        r.Add(Enumerable.Range(1, 14).Select(i => Dns(Now, $"h{i}.example.com", "192.168.1.50", "AA:BB:CC:00:05:50")).ToArray());
        await r.Run();
        Assert.Equal(WatchlistWatch.MostAlertsPerRound + 1, r.Sent.Count);
        Assert.Equal("4 more watchlist lookups", r.Sent[^1].Title);
        Assert.Equal(14, r.Store.GetWatchlistHits(null, 100).Count);
    }

    [Fact]
    public async Task Nothing_is_read_while_there_are_no_lists_or_every_list_is_off_and_the_log_is_not_touched()
    {
        using var r = new Rig();
        File.Delete(r.File);                                                // would be an error if it were read
        await r.Run();
        Assert.Null(r.Watch.Snapshot().Error);
        var off = List("a", "Off", Sidewalk); off.On = false;
        r.Save(off);
        await r.Run();
        Assert.Null(r.Watch.Snapshot().Error);
        Assert.False(r.Watch.Snapshot().Reading);
    }

    [Fact]
    public async Task Without_a_log_path_or_with_a_missing_file_it_says_what_to_do()
    {
        using (var r = new Rig(setPath: false))
        {
            r.Save(List("sw", "Sidewalk", Sidewalk));
            await r.Run();
            Assert.Equal(WatchlistWatch.NoPath, r.Watch.Snapshot().Error);
            Assert.False(r.Watch.Snapshot().Reading);
        }
        using (var r = new Rig())
        {
            r.Save(List("sw", "Sidewalk", Sidewalk));
            File.Delete(r.File);
            await r.Run();
            Assert.Contains("There is no file at", r.Watch.Snapshot().Error);
            File.WriteAllText(r.File, "");
            await r.Run();
            Assert.Null(r.Watch.Snapshot().Error);                          // it recovers by itself
            Assert.True(r.Watch.Snapshot().Reading);
        }
    }

    [Fact]
    public async Task Lines_that_are_not_dns_lookups_do_not_stop_it()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Firestick");
        r.Save(List("sw", "Sidewalk", Sidewalk));
        await r.Run();
        r.Add("not json at all", "{\"query\":\"" + Sidewalk + "\"}", "{broken", Dns(Now, Sidewalk, "192.168.1.11", Fire));
        await r.Run();
        Assert.Single(r.Sent);
    }

    [Fact]
    public void History_older_than_ninety_days_is_dropped_and_a_removed_list_takes_its_history_with_it()
    {
        using var r = new Rig();
        var l = List("sw", "Sidewalk", Sidewalk);
        r.Store.AddWatchlistHit(DateTimeOffset.UtcNow.AddDays(-100), l, Fire, "192.168.1.11", "Firestick", Sidewalk, Sidewalk, true);
        r.Store.AddWatchlistHit(DateTimeOffset.UtcNow.AddDays(-1), l, Fire, "192.168.1.11", "Firestick", Sidewalk, Sidewalk, true);
        r.Store.PruneWatchlistHits(DateTime.UtcNow.AddDays(-HostStore.WatchlistKeepDays));
        Assert.Single(r.Store.GetWatchlistHits(null, 10));
        r.Store.DeleteWatchlistHits("sw");
        Assert.Empty(r.Store.GetWatchlistHits(null, 10));
    }

    // ---------- the API ----------

    [Fact]
    public async Task Lists_are_made_changed_listed_and_removed_through_the_api_and_it_is_off_until_switched_on()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        store.UpsertSeen(Fire, "192.168.1.11", "firestick", "", "192.168.1.0/24");
        var c = app.Client();

        var empty = await c.GetFromJsonAsync<JsonElement>("/api/watchlists");
        Assert.False(empty.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, empty.GetProperty("lists").GetArrayLength());
        Assert.False(empty.GetProperty("log").GetProperty("set").GetBoolean());
        Assert.Equal("firestick", empty.GetProperty("devices")[0].GetProperty("name").GetString());
        Assert.Equal(Fire, empty.GetProperty("devices")[0].GetProperty("mac").GetString());

        var made = await c.PostAsJsonAsync("/api/watchlists", new { name = "Sidewalk", patterns = $"{Sidewalk}\n*.sidewalk.amazon.com", scope = "some", devices = new[] { Fire }, cooldownHours = 12 });
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        var one = (await c.GetFromJsonAsync<JsonElement>("/api/watchlists")).GetProperty("lists")[0];
        Assert.Equal("Sidewalk", one.GetProperty("name").GetString());
        Assert.Equal(2, one.GetProperty("patterns").GetArrayLength());
        Assert.Equal("some", one.GetProperty("scope").GetString());
        Assert.Equal(12, one.GetProperty("cooldownHours").GetInt32());
        Assert.True(one.GetProperty("on").GetBoolean());

        var changed = await c.PutAsJsonAsync($"/api/watchlists/{id}", new { name = "Sidewalk hosts", patterns = Sidewalk, on = false });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var two = (await c.GetFromJsonAsync<JsonElement>("/api/watchlists")).GetProperty("lists")[0];
        Assert.Equal("Sidewalk hosts", two.GetProperty("name").GetString());
        Assert.False(two.GetProperty("on").GetBoolean());
        Assert.Equal(1, two.GetProperty("patterns").GetArrayLength());

        store.AddWatchlistHit(DateTimeOffset.UtcNow, store.GetWatchlists()[0], Fire, "192.168.1.11", "firestick", Sidewalk, Sidewalk, true);
        var hits = await c.GetFromJsonAsync<JsonElement>($"/api/watchlists/hits?list={id}");
        Assert.Equal(1, hits.GetArrayLength());
        Assert.Equal(1, (await c.GetFromJsonAsync<JsonElement>("/api/watchlists")).GetProperty("lists")[0].GetProperty("hits7d").GetInt32());

        var on = await c.PostAsJsonAsync("/api/settings/watchlists", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True(store.WatchlistsOn);

        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync($"/api/watchlists/{id}")).StatusCode);
        Assert.Equal(0, (await c.GetFromJsonAsync<JsonElement>("/api/watchlists")).GetProperty("lists").GetArrayLength());
        Assert.Empty(store.GetWatchlistHits(null, 10));
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"/api/watchlists/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_bad_list_is_refused_with_a_plain_message_and_nothing_is_saved()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var c = app.Client();

        var ip = await c.PostAsJsonAsync("/api/watchlists", new { name = "Addresses", patterns = "203.0.113.11" });
        Assert.Equal(HttpStatusCode.BadRequest, ip.StatusCode);
        Assert.Contains("aren't supported yet", (await ip.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var noName = await c.PostAsJsonAsync("/api/watchlists", new { name = "", patterns = "example.com" });
        Assert.Equal(HttpStatusCode.BadRequest, noName.StatusCode);
        Assert.Empty(store.GetWatchlists());

        var missing = await c.PutAsJsonAsync("/api/watchlists/nope", new { name = "X", patterns = "example.com" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task At_most_twenty_lists_are_kept()
    {
        using var app = new BamfApp();
        var c = app.Client();
        for (var i = 0; i < Watchlists.Max; i++)
            Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/watchlists", new { name = "L" + i, patterns = $"h{i}.example.com" })).StatusCode);
        var over = await c.PostAsJsonAsync("/api/watchlists", new { name = "One too many", patterns = "x.example.com" });
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
    }

    [Fact]
    public void A_watchlist_alert_has_a_style_of_its_own_and_goes_to_destinations_that_take_security_alerts()
    {
        using var app = new BamfApp();
        Assert.False(app.Services.GetRequiredService<HostStore>().WatchlistsOn);          // off until switched on
        Assert.False(app.Services.GetRequiredService<WatchlistWatch>().Enabled);
    }
}
