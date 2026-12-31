using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// Destination watchlists, stage two: a list can also tell you when a device finished a secure connection to a watched name (from the ssl.log beside the
/// DNS log), a lookup the filter answered with 0.0.0.0 is kept and not alerted, and a connection that began and never finished is kept and not alerted.
/// Run against real files written the way a Firewalla writes its Zeek logs, including the two ssl.log lines it writes for one connection.
/// </summary>
[Collection("Endpoints")]
public class WatchlistConnectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Sidewalk = "amzn-sidewalk-events-us-east-1-prod.s3.amazonaws.com";
    private const string Fire = "AA:BB:CC:00:01:11";

    private static string Secs(DateTimeOffset at) => (at.ToUnixTimeMilliseconds() / 1000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    internal static string Ssl(DateTimeOffset at, string uid, string name, string ip, bool established, string version = "") =>
        "{\"ts\":" + Secs(at) + ",\"uid\":\"" + uid + "\",\"id.orig_h\":\"" + ip + "\",\"id.orig_p\":58508,\"id.resp_h\":\"203.0.113.11\",\"id.resp_p\":443,\"proto\":\"tcp\"" +
        (name == "" ? "" : ",\"server_name\":\"" + name + "\"") + ",\"resumed\":false" + (version == "" ? "" : ",\"version\":\"" + version + "\"") + ",\"established\":" + (established ? "true" : "false") + ",\"orig_alpn\":[\"h2\",\"http/1.1\"]}";

    internal static string Dns(DateTimeOffset at, string query, string ip, string mac, string answers = "[\"203.0.113.7\"]") =>
        "{\"ts\":" + Secs(at) + ",\"uid\":\"CZ1\",\"id.orig_h\":\"" + ip + "\",\"id.orig_p\":5353,\"id.resp_h\":\"192.168.1.1\",\"id.resp_p\":53,\"proto\":\"udp\",\"query\":\"" + query +
        "\",\"qclass\":1,\"qtype_name\":\"A\",\"rcode_name\":\"NOERROR\",\"answers\":" + answers + ",\"orig_l2_addr\":\"" + mac.ToLowerInvariant() + "\"}";

    internal static Watchlist List(string id, string name, string alert, params string[] patterns) => new() { Id = id, Name = name, Alert = alert, Patterns = patterns.ToList() };

    internal sealed class Rig : IDisposable
    {
        public readonly BamfApp App = new();
        public readonly HostStore Store;
        public readonly WatchlistWatch Watch;
        public readonly string DnsFile, SslFile;
        public readonly List<(string Title, string Detail, long? Host)> Sent = new();
        public DateTimeOffset Clock = Now;

        public Rig(bool sslFile = true)
        {
            Store = App.Services.GetRequiredService<HostStore>();
            Watch = App.Services.GetRequiredService<WatchlistWatch>();
            DnsFile = Path.Combine(App.Dir, "dns.log");
            SslFile = Path.Combine(App.Dir, "ssl.log");
            File.WriteAllText(DnsFile, "");
            if (sslFile) File.WriteAllText(SslFile, "");
            Store.SetSetting("dnsClientLogPath", DnsFile);
            Store.SetSetting("watchlistsOn", "true");
            Watch.Now = () => Clock;
            Watch.Send = (t, d, h, _) => { Sent.Add((t, d, h)); return Task.CompletedTask; };
        }

        public void AddDns(params string[] lines) => File.AppendAllText(DnsFile, string.Join("\n", lines) + "\n");
        public void AddSsl(params string[] lines) => File.AppendAllText(SslFile, string.Join("\n", lines) + "\n");
        public HostRecord Device(string mac, string ip, string name = "")
        {
            Store.UpsertSeen(mac, ip, name, "", "192.168.1.0/24");
            return Store.GetAll().Single(h => h.Mac == mac);
        }
        public void Save(params Watchlist[] lists) => Store.SaveWatchlists(lists);
        public Task<int?> Run() => Watch.RunOnce(CancellationToken.None);
        public void Dispose() => App.Dispose();
    }

    // ---------- reading the lines ----------

    [Fact]
    public void An_ssl_log_line_gives_the_name_the_device_asked_for_and_whether_the_handshake_finished()
    {
        var done = ZeekSsl.Parse(Ssl(Now, "Cabc", "S0S7.api.amazonvideo.com.", "192.168.1.11", true))!;
        Assert.Equal("s0s7.api.amazonvideo.com", done.Domain);
        Assert.Equal("Cabc", done.Uid);
        Assert.Equal("192.168.1.11", done.Ip);
        Assert.True(done.Established);
        Assert.False(ZeekSsl.Parse(Ssl(Now, "Cabc", "x.example.com", "192.168.1.11", false))!.Established);
        Assert.Equal(Now.ToUnixTimeSeconds(), done.At.ToUnixTimeSeconds());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"ts\":1798508161.07,\"uid\":\"C1\",\"id.orig_h\":\"192.168.1.11\",\"server_name\":\"x.example.com\"}")]         // no yes or no
    [InlineData("{\"ts\":1798508161.07,\"uid\":\"C1\",\"id.orig_h\":\"192.168.1.11\",\"established\":true}")]                         // no name
    [InlineData("{\"ts\":1798508161.07,\"id.orig_h\":\"192.168.1.11\",\"server_name\":\"x.example.com\",\"established\":true}")]       // no uid
    [InlineData("{\"ts\":12,\"uid\":\"C1\",\"id.orig_h\":\"192.168.1.11\",\"server_name\":\"x.example.com\",\"established\":true}")]   // not a time
    public void An_ssl_log_line_that_cannot_be_used_is_skipped(string line) => Assert.Null(ZeekSsl.Parse(line));

    [Theory]
    [InlineData("[\"0.0.0.0\"]", true)]
    [InlineData("[\"::\"]", true)]
    [InlineData("[\"0.0.0.0\",\"::\"]", true)]
    [InlineData("[\"cdn.example.com\",\"0.0.0.0\"]", true)]        // a CNAME on the way does not change what it came to
    [InlineData("[\"203.0.113.7\"]", false)]
    [InlineData("[\"0.0.0.0\",\"203.0.113.7\"]", false)]
    [InlineData("[]", false)]
    [InlineData("[\"cdn.example.com\"]", false)]
    public void A_lookup_answered_with_only_0_0_0_0_or_colon_colon_is_a_sinkholed_one(string answers, bool sinkholed) =>
        Assert.Equal(sinkholed, ZeekDns.Parse(Dns(Now, "x.example.com", "192.168.1.11", Fire, answers))!.Sinkholed);

    [Fact]
    public void A_dns_log_line_without_answers_is_not_called_sinkholed()
    {
        const string line = "{\"ts\":1798508161.07,\"id.orig_h\":\"192.168.1.11\",\"query\":\"x.example.com\",\"qtype_name\":\"A\"}";
        Assert.False(ZeekDns.Parse(line)!.Sinkholed);
    }

    [Fact]
    public void A_list_says_what_it_tells_you_about_and_one_saved_before_connections_existed_tells_about_lookups()
    {
        Assert.True(List("a", "A", Watchlists.AlertLookups, "x.example.com").TellsLookups);
        Assert.False(List("a", "A", Watchlists.AlertLookups, "x.example.com").TellsConnections);
        Assert.False(List("a", "A", Watchlists.AlertConnections, "x.example.com").TellsLookups);
        Assert.True(List("a", "A", Watchlists.AlertConnections, "x.example.com").TellsConnections);
        Assert.True(List("a", "A", Watchlists.AlertBoth, "x.example.com").TellsLookups && List("a", "A", Watchlists.AlertBoth, "x.example.com").TellsConnections);

        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        store.SetSetting("watchlists", "[{\"Id\":\"old\",\"Name\":\"Old\",\"On\":true,\"Patterns\":[\"x.example.com\"],\"Scope\":\"all\",\"Devices\":[],\"Except\":[],\"CooldownHours\":24}]");
        Assert.Equal("lookups", store.GetWatchlists().Single().Alert);
    }

    // ---------- connections ----------

    [Fact]
    public async Task A_connection_the_log_says_twice_is_one_alert_that_says_it_connected_and_not_what_was_sent()
    {
        using var r = new Rig();
        var h = r.Device(Fire, "192.168.1.11", "Ring-Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk));
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", Sidewalk, "192.168.1.11", false), Ssl(Now.AddSeconds(1), "C1", Sidewalk, "192.168.1.11", true));
        await r.Run();

        var alert = Assert.Single(r.Sent);
        Assert.Equal($"Ring-Garage connected to {Sidewalk}", alert.Title);
        Assert.StartsWith("Ring-Garage (192.168.1.11) completed a secure connection to", alert.Detail);
        Assert.Contains("not what was sent", alert.Detail);
        Assert.Contains("watchlist \"Sidewalk\"", alert.Detail);
        Assert.Equal(h.Id, alert.Host);
        var hit = Assert.Single(r.Store.GetWatchlistHits(null, 10));
        Assert.Equal(Watchlists.KindConnected, hit.Kind);
        Assert.Equal(Fire, hit.Mac);                       // found from the address: the ssl.log has no MAC
        Assert.True(hit.Alerted);

        r.Clock = Now.AddMinutes(10);
        await r.Run();
        Assert.Single(r.Sent);                             // nothing new in the log, nothing new said
        Assert.Single(r.Store.GetWatchlistHits(null, 10));
    }

    [Fact]
    public async Task Later_connections_to_the_same_name_wait_for_the_lists_wait_and_another_device_is_told_at_once()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Device("AA:BB:CC:00:01:12", "192.168.1.12", "Doorbell");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk));
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", Sidewalk, "192.168.1.11", true), Ssl(Now.AddMinutes(60), "C2", Sidewalk, "192.168.1.11", true), Ssl(Now.AddMinutes(61), "C3", Sidewalk, "192.168.1.12", true));
        r.Clock = Now.AddMinutes(62);
        await r.Run();
        Assert.Equal(2, r.Sent.Count);
        Assert.StartsWith("Garage connected", r.Sent[0].Title);
        Assert.StartsWith("Doorbell connected", r.Sent[1].Title);
    }

    [Fact]
    public async Task A_connection_that_has_not_finished_is_waited_for_and_one_that_then_finishes_is_only_a_connection()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk));
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", Sidewalk, "192.168.1.11", false));
        r.Clock = Now.AddSeconds(5);
        await r.Run();
        Assert.Empty(r.Sent);
        Assert.Empty(r.Store.GetWatchlistHits(null, 10));          // not yet: it may just be slow

        r.AddSsl(Ssl(Now.AddSeconds(40), "C1", Sidewalk, "192.168.1.11", true));
        r.Clock = Now.AddSeconds(50);
        await r.Run();
        Assert.Single(r.Sent);
        r.Clock = Now.AddMinutes(10);
        await r.Run();
        var hit = Assert.Single(r.Store.GetWatchlistHits(null, 10));
        Assert.Equal(Watchlists.KindConnected, hit.Kind);          // it never became a "did not complete"
    }

    [Fact]
    public async Task A_connection_that_never_finishes_is_kept_in_the_history_as_not_completed_and_never_alerted()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk));
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", Sidewalk, "192.168.1.11", false));
        r.Clock = Now.AddMinutes(1);
        await r.Run();
        Assert.Empty(r.Store.GetWatchlistHits(null, 10));

        r.Clock = Now.AddMinutes(3);
        await r.Run();
        var hit = Assert.Single(r.Store.GetWatchlistHits(null, 10));
        Assert.Equal(Watchlists.KindIncomplete, hit.Kind);
        Assert.False(hit.Alerted);
        Assert.Empty(r.Sent);

        r.Clock = Now.AddMinutes(10);
        await r.Run();
        Assert.Single(r.Store.GetWatchlistHits(null, 10));         // said once
    }

    [Fact]
    public async Task A_list_that_tells_about_lookups_does_not_read_connections_and_a_list_that_tells_about_connections_ignores_lookups()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("lk", "Lookups", Watchlists.AlertLookups, "a.example.com"), List("cn", "Connections", Watchlists.AlertConnections, "b.example.com"));
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", "a.example.com", "192.168.1.11", true));      // a connection to a name only the lookups list has
        r.AddDns(Dns(Now, "b.example.com", "192.168.1.11", Fire));            // a lookup of a name only the connections list has
        await r.Run();
        Assert.Empty(r.Sent);
        Assert.Empty(r.Store.GetWatchlistHits(null, 10));
    }

    [Fact]
    public async Task Nothing_reads_the_ssl_log_unless_a_list_wants_connections()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("lk", "Lookups", Watchlists.AlertLookups, Sidewalk));
        await r.Run();
        Assert.False(r.Watch.Snapshot().ConnectionsReading);
        r.Save(List("lk", "Lookups", Watchlists.AlertBoth, Sidewalk));
        await r.Run();
        Assert.True(r.Watch.Snapshot().ConnectionsReading);
        r.Save(List("lk", "Lookups", Watchlists.AlertLookups, Sidewalk));
        await r.Run();
        Assert.False(r.Watch.Snapshot().ConnectionsReading);
    }

    [Fact]
    public async Task A_list_for_both_says_a_lookup_and_a_connection_each_once_because_they_wait_separately()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertBoth, Sidewalk));
        await r.Run();
        r.AddDns(Dns(Now, Sidewalk, "192.168.1.11", Fire));
        r.AddSsl(Ssl(Now.AddSeconds(1), "C1", Sidewalk, "192.168.1.11", true));
        await r.Run();
        Assert.Equal(2, r.Sent.Count);
        Assert.Contains(r.Sent, s => s.Title == $"Garage looked up {Sidewalk}");
        Assert.Contains(r.Sent, s => s.Title == $"Garage connected to {Sidewalk}");
        Assert.Equal(2, r.Store.GetWatchlistHits(null, 10).Count);
    }

    [Fact]
    public async Task A_list_for_some_devices_applies_to_a_connection_by_the_device_the_address_belongs_to()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Device("AA:BB:CC:00:01:12", "192.168.1.12", "Doorbell");
        var l = List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk); l.Scope = "some"; l.Devices = new List<string> { Fire };
        r.Save(l);
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", Sidewalk, "192.168.1.12", true), Ssl(Now, "C2", Sidewalk, "192.168.1.99", true), Ssl(Now, "C3", Sidewalk, "192.168.1.11", true));
        await r.Run();
        Assert.StartsWith("Garage connected", Assert.Single(r.Sent).Title);
    }

    [Fact]
    public async Task A_wildcard_matches_a_connection_and_an_ssl_line_without_a_name_or_for_another_name_is_passed_over()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, "*.sidewalk.amazon.com"));
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", "", "192.168.1.11", true), Ssl(Now, "C2", "www.example.com", "192.168.1.11", true), Ssl(Now, "C3", "na.sidewalk.amazon.com", "192.168.1.11", true));
        await r.Run();
        var alert = Assert.Single(r.Sent);
        Assert.Contains("(it matches *.sidewalk.amazon.com)", alert.Detail);
    }

    [Fact]
    public async Task Connections_from_before_BAMF_began_following_the_log_are_not_alerted()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk));
        r.AddSsl(Ssl(Now.AddHours(-5), "C1", Sidewalk, "192.168.1.11", true));
        await r.Run();
        r.AddSsl(Ssl(Now.AddSeconds(2), "C2", Sidewalk, "192.168.1.11", true));
        await r.Run();
        Assert.Single(r.Sent);
        Assert.Single(r.Store.GetWatchlistHits(null, 10));
    }

    [Fact]
    public async Task A_missing_ssl_log_is_said_plainly_and_lookups_keep_working()
    {
        using var r = new Rig(sslFile: false);
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertBoth, Sidewalk));
        await r.Run();
        r.AddDns(Dns(Now, Sidewalk, "192.168.1.11", Fire));
        await r.Run();
        Assert.Contains("There is no ssl.log beside the DNS log", r.Watch.Snapshot().ConnectionsError);
        Assert.False(r.Watch.Snapshot().ConnectionsReading);
        Assert.Null(r.Watch.Snapshot().Error);
        Assert.Single(r.Sent);

        File.WriteAllText(r.SslFile, "");                       // it recovers by itself once the file is there
        await r.Run();
        Assert.Null(r.Watch.Snapshot().ConnectionsError);
        Assert.True(r.Watch.Snapshot().ConnectionsReading);
    }

    [Fact]
    public async Task A_snoozed_device_gets_its_connection_in_the_history_without_an_alert()
    {
        using var r = new Rig();
        var h = r.Device(Fire, "192.168.1.11", "Garage");
        r.Store.SnoozeHost(h.Id, DateTime.UtcNow.AddHours(2), false);
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk));
        await r.Run();
        r.AddSsl(Ssl(Now, "C1", Sidewalk, "192.168.1.11", true));
        await r.Run();
        Assert.Empty(r.Sent);
        Assert.False(Assert.Single(r.Store.GetWatchlistHits(null, 10)).Alerted);
    }

    // ---------- a filter's "nowhere" ----------

    [Fact]
    public async Task A_lookup_answered_with_0_0_0_0_is_kept_in_the_history_without_an_alert_and_a_real_answer_after_it_is_still_told()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertLookups, Sidewalk));
        await r.Run();
        r.AddDns(Dns(Now, Sidewalk, "192.168.1.11", Fire, "[\"0.0.0.0\"]"), Dns(Now.AddSeconds(1), Sidewalk, "192.168.1.11", Fire, "[\"0.0.0.0\"]"));
        await r.Run();
        Assert.Empty(r.Sent);
        var hit = Assert.Single(r.Store.GetWatchlistHits(null, 10));          // twice in a second is one row: it waits like any other
        Assert.Equal(Watchlists.KindSinkholed, hit.Kind);
        Assert.False(hit.Alerted);

        r.AddDns(Dns(Now.AddMinutes(1), Sidewalk, "192.168.1.11", Fire, "[\"203.0.113.7\"]"));
        r.Clock = Now.AddMinutes(2);
        await r.Run();
        Assert.StartsWith("Garage looked up", Assert.Single(r.Sent).Title);
        Assert.Equal(2, r.Store.GetWatchlistHits(null, 10).Count);
    }

    [Fact]
    public async Task A_list_for_connections_only_still_keeps_the_filtered_lookups_but_not_the_ordinary_ones()
    {
        using var r = new Rig();
        r.Device(Fire, "192.168.1.11", "Garage");
        r.Save(List("sw", "Sidewalk", Watchlists.AlertConnections, Sidewalk));
        await r.Run();
        r.AddDns(Dns(Now, Sidewalk, "192.168.1.11", Fire, "[\"203.0.113.7\"]"), Dns(Now.AddSeconds(1), Sidewalk, "192.168.1.11", Fire, "[\"0.0.0.0\"]"));
        await r.Run();
        Assert.Empty(r.Sent);
        Assert.Equal(Watchlists.KindSinkholed, Assert.Single(r.Store.GetWatchlistHits(null, 10)).Kind);
    }

    // ---------- the history, the API and the old files ----------

    [Fact]
    public async Task The_api_carries_what_a_list_tells_about_and_what_each_catch_was_and_refuses_anything_else()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var c = app.Client();

        var plain = await c.PostAsJsonAsync("/api/watchlists", new { name = "Plain", patterns = "a.example.com" });
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        var made = await c.PostAsJsonAsync("/api/watchlists", new { name = "Sidewalk", patterns = Sidewalk, alert = "both" });
        var id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var lists = (await c.GetFromJsonAsync<JsonElement>("/api/watchlists")).GetProperty("lists");
        Assert.Equal("lookups", lists[0].GetProperty("alert").GetString());
        Assert.Equal("both", lists[1].GetProperty("alert").GetString());

        var keep = await c.PutAsJsonAsync($"/api/watchlists/{id}", new { name = "Sidewalk", patterns = Sidewalk });      // not saying keeps what it was
        Assert.Equal(HttpStatusCode.OK, keep.StatusCode);
        Assert.Equal("both", store.GetWatchlists().Single(l => l.Id == id).Alert);

        var bad = await c.PostAsJsonAsync("/api/watchlists", new { name = "Odd", patterns = "b.example.com", alert = "everything" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("lookups, connections or both", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        store.AddWatchlistHit(DateTimeOffset.UtcNow, store.GetWatchlists()[1], Fire, "192.168.1.11", "garage", Sidewalk, Sidewalk, true, Watchlists.KindConnected);
        var hits = await c.GetFromJsonAsync<JsonElement>($"/api/watchlists/hits?list={id}");
        Assert.Equal("connected", hits[0].GetProperty("kind").GetString());
        var state = await c.GetFromJsonAsync<JsonElement>("/api/watchlists");
        Assert.False(state.GetProperty("log").GetProperty("connectionsReading").GetBoolean());
    }

    [Fact]
    public void A_history_kept_before_connections_existed_is_all_lookups()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bamf-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using (var conn = new SqliteConnection($"Data Source={Path.Combine(dir, "bamf.db")};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE watchlist_hits (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, list_id TEXT NOT NULL, list_name TEXT NOT NULL, client TEXT NOT NULL,
                        mac TEXT NOT NULL, ip TEXT NOT NULL, device TEXT NOT NULL, domain TEXT NOT NULL, pattern TEXT NOT NULL, alerted INTEGER NOT NULL DEFAULT 1);
                    INSERT INTO watchlist_hits (at, list_id, list_name, client, mac, ip, device, domain, pattern, alerted)
                    VALUES ('2026-12-29T12:00:00.0000000Z', 'sw', 'Sidewalk', 'AA:BB:CC:00:01:11', 'AA:BB:CC:00:01:11', '192.168.1.11', 'Firestick', 'x.example.com', 'x.example.com', 1);
                    """;
                cmd.ExecuteNonQuery();
            }
            using var app = new BamfApp(dir);
            var store = app.Services.GetRequiredService<HostStore>();
            var hit = Assert.Single(store.GetWatchlistHits(null, 10));
            Assert.Equal(Watchlists.KindLookup, hit.Kind);
            Assert.Equal("x.example.com", hit.Domain);
            Assert.NotNull(store.LastWatchlistHit("sw", "AA:BB:CC:00:01:11", "x.example.com"));          // the old row still holds a new lookup off
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ---------- the router's finished files ----------

    [Fact]
    public void The_archive_reads_the_files_with_the_prefix_it_was_given_and_leaves_the_others()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bamf-arch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            void Gz(string name, string text)
            {
                using var fs = File.Create(Path.Combine(dir, name));
                using var gz = new GZipStream(fs, CompressionMode.Compress);
                var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                gz.Write(bytes, 0, bytes.Length);
            }
            Gz("dns.1200-1203.log.gz", "a dns line\n");
            Gz("ssl.1200-1203.log.gz", "an ssl line\n");
            Gz("conn.1200-1203.log.gz", "a conn line\n");

            var got = new List<string>();
            new DnsLogArchive(dir, () => DateTimeOffset.UtcNow.AddMinutes(1), "ssl").ReadNew(got.Add);
            Assert.Equal(new[] { "an ssl line" }, got);

            var dnsGot = new List<string>();
            new DnsLogArchive(dir, () => DateTimeOffset.UtcNow.AddMinutes(1)).ReadNew(dnsGot.Add);       // the default is still the lookups
            Assert.Equal(new[] { "a dns line" }, dnsGot);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
