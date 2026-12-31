using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static BAMF.Tests.WatchlistConnectionTests;

namespace BAMF.Tests;

/// <summary>Where a caught connection went: the server's address and port and the TLS version, from the ssl.log line.</summary>
[Collection("Endpoints")]
public class WatchlistDestinationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Fire = "AA:BB:CC:00:01:11";

    private static string Line(string ends, string version = "") =>
        "{\"ts\":1798632000.00,\"uid\":\"C1\",\"server_name\":\"x.example.com\"," + ends + (version == "" ? "" : ",\"version\":" + version) + ",\"established\":true}";

    private const string Flat = "\"id.orig_h\":\"192.168.1.11\",\"id.resp_h\":\"203.0.113.11\",\"id.resp_p\":443";

    [Fact]
    public void A_line_gives_the_server_address_and_port_in_either_form()
    {
        var flat = ZeekSsl.Parse(Line(Flat, "\"TLSv13\""))!;
        Assert.Equal(("203.0.113.11", 443, "TLS 1.3"), (flat.DestIp, flat.DestPort, flat.Version));

        var nested = ZeekSsl.Parse(Line("\"id\":{\"orig_h\":\"192.168.1.11\",\"resp_h\":\"2001:DB8:0:0::11\",\"resp_p\":8443}"))!;
        Assert.Equal(("192.168.1.11", "2001:db8::11", 8443, ""), (nested.Ip, nested.DestIp, nested.DestPort, nested.Version));
    }

    [Theory]
    [InlineData("\"1\"", "0")]
    [InlineData("\"203.0.113\"", "0")]
    [InlineData("\"<b>nowhere</b>\"", "70000")]
    [InlineData("7", "\"443\"")]
    [InlineData("\"\"", "-1")]
    public void An_address_or_port_that_isnt_one_is_left_blank_and_the_line_still_counts(string ip, string port)
    {
        var hello = ZeekSsl.Parse(Line("\"id.orig_h\":\"192.168.1.11\",\"id.resp_h\":" + ip + ",\"id.resp_p\":" + port))!;
        Assert.Equal(("", 0), (hello.DestIp, hello.DestPort));
        Assert.Equal("x.example.com", hello.Domain);
    }

    [Theory]
    [InlineData("\"TLSv10\"", "TLS 1.0")]
    [InlineData("\"TLSv12\"", "TLS 1.2")]
    [InlineData("\"DTLSv12\"", "DTLS 1.2")]
    [InlineData("\"SSLv3\"", "SSL 3")]
    [InlineData("\"unknown-771\"", "unknown-771")]
    [InlineData("\"<script>\"", "")]
    [InlineData("\"123456789012345678901234567890123\"", "")]
    [InlineData("771", "")]
    public void The_version_is_written_the_way_people_write_it_and_nonsense_is_dropped(string version, string words) =>
        Assert.Equal(words, ZeekSsl.Parse(Line(Flat, version))!.Version);

    [Fact]
    public async Task A_connection_keeps_where_it_went_and_says_so_in_the_alert_the_list_and_the_download()
    {
        using var rig = new Rig();
        rig.Device(Fire, "192.168.1.11", "firestick");
        rig.Save(List("a", "Sidewalk", "both", "x.example.com", "y.example.com"));
        rig.AddDns(Dns(Now.AddMinutes(-3), "x.example.com", "192.168.1.11", Fire));
        // As a Firewalla writes it: a first line without a version, then the finished one.
        rig.AddSsl(Ssl(Now.AddMinutes(-3), "C1", "x.example.com", "192.168.1.11", false),
            Ssl(Now.AddMinutes(-3), "C1", "x.example.com", "192.168.1.11", true, "TLSv13"),
            Ssl(Now.AddMinutes(-2), "C2", "y.example.com", "192.168.1.11", false));
        await rig.Run();
        rig.Clock = Now.AddMinutes(3);      // long enough for the unfinished one to count as not completed
        await rig.Run();

        var hits = rig.Store.GetWatchlistHits(null, 50);
        var connected = hits.Single(h => h.Kind == Watchlists.KindConnected);
        Assert.Equal(("203.0.113.11", 443, "TLS 1.3"), (connected.DestIp, connected.DestPort, connected.Tls));
        var incomplete = hits.Single(h => h.Kind == Watchlists.KindIncomplete);
        Assert.Equal(("203.0.113.11", 443, ""), (incomplete.DestIp, incomplete.DestPort, incomplete.Tls));
        var lookup = hits.Single(h => h.Kind == Watchlists.KindLookup);
        Assert.Equal(("", 0, ""), (lookup.DestIp, lookup.DestPort, lookup.Tls));

        var said = rig.Sent.Single(s => s.Title.Contains("connected to"));
        Assert.Contains("The connection went to 203.0.113.11 on port 443, using TLS 1.3. BAMF can see", said.Detail);
        Assert.DoesNotContain("The connection", rig.Sent.Single(s => s.Title.Contains("looked up")).Detail);

        using var client = rig.App.CreateClient();
        var rows = (await client.GetFromJsonAsync<JsonElement>("/api/watchlists/hits")).EnumerateArray().ToList();
        var row = rows.Single(r => r.GetProperty("kind").GetString() == "connected");
        Assert.Equal("203.0.113.11", row.GetProperty("destIp").GetString());
        Assert.Equal(443, row.GetProperty("destPort").GetInt32());
        Assert.Equal("TLS 1.3", row.GetProperty("tls").GetString());
        Assert.Equal(JsonValueKind.Null, rows.Single(r => r.GetProperty("kind").GetString() == "lookup").GetProperty("destPort").ValueKind);

        var csv = await client.GetStringAsync("/api/watchlists/hits.csv");
        Assert.Contains(",Connected,yes,203.0.113.11,443,TLS 1.3\r\n", csv);
        Assert.Contains(",Didn't complete,no,203.0.113.11,443,\r\n", csv);
        Assert.Contains(",Looked up,yes,,,\r\n", csv);
    }

    [Fact]
    public async Task A_line_without_a_server_address_alerts_as_it_did_before()
    {
        using var rig = new Rig();
        rig.Save(List("a", "A", "connections", "x.example.com"));
        rig.AddSsl("{\"ts\":" + Now.AddMinutes(-1).ToUnixTimeSeconds() + ",\"uid\":\"C1\",\"id.orig_h\":\"192.168.1.11\",\"server_name\":\"x.example.com\",\"established\":true}");
        await rig.Run();
        var said = Assert.Single(rig.Sent);
        Assert.Contains("on your watchlist \"A\". BAMF can see", said.Detail);
    }

    [Fact]
    public void A_history_from_2_91_gains_the_columns_and_keeps_its_rows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bamf-dest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = $"Data Source={Path.Combine(dir, "bamf.db")};Pooling=False";
            using (var conn = new SqliteConnection(db))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE watchlist_hits (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, list_id TEXT NOT NULL, list_name TEXT NOT NULL, client TEXT NOT NULL,
                        mac TEXT NOT NULL, ip TEXT NOT NULL, device TEXT NOT NULL, domain TEXT NOT NULL, pattern TEXT NOT NULL, alerted INTEGER NOT NULL DEFAULT 1,
                        kind TEXT NOT NULL DEFAULT 'lookup');
                    INSERT INTO watchlist_hits (at, list_id, list_name, client, mac, ip, device, domain, pattern, alerted, kind)
                    VALUES ('2026-12-29T12:00:00.0000000Z', 'sw', 'Sidewalk', 'AA:BB:CC:00:01:11', '', '192.168.1.11', 'Firestick', 'x.example.com', 'x.example.com', 1, 'connected');
                    """;
                cmd.ExecuteNonQuery();
            }
            using var app = new BamfApp(dir);
            var store = app.Services.GetRequiredService<HostStore>();
            var old = Assert.Single(store.GetWatchlistHits(null, 10));
            Assert.Equal((Watchlists.KindConnected, "", 0, ""), (old.Kind, old.DestIp, old.DestPort, old.Tls));

            store.AddWatchlistHit(Now, List("sw", "Sidewalk", "both", "x.example.com"), Fire, "192.168.1.11", "Firestick", "x.example.com", "x.example.com", true,
                Watchlists.KindConnected, new TlsHandshake(Now, "C1", "x.example.com", "192.168.1.11", true, "203.0.113.11", 443, "TLS 1.3"));
            Assert.Equal("203.0.113.11", store.GetWatchlistHits(null, 1)[0].DestIp);

            // Going back to 2.91.0: it names its own columns, so the ones it doesn't know take their defaults.
            using var back = new SqliteConnection(db);
            back.Open();
            using var insert = back.CreateCommand();
            insert.CommandText = "INSERT INTO watchlist_hits (at, list_id, list_name, client, mac, ip, device, domain, pattern, alerted, kind) VALUES ('2026-12-31T00:00:00.0000000Z','sw','S','c','','1','d','x','x',1,'lookup')";
            Assert.Equal(1, insert.ExecuteNonQuery());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
