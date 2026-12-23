using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// The gateway's own DNS log, used to say which device asked for what NextDNS blocked when the gateway forwards every question under its own name:
/// reading a Zeek line, the day's questions kept in memory, matching a blocked lookup to who asked, following a log file as it is written and rotated,
/// and the whole thing through the NextDNS reader. The line in the first test is the one a Firewalla wrote in a real test, with its addresses changed.
/// </summary>
[Collection("Endpoints")]
public class DnsClientLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bamf-dnslog-" + Guid.NewGuid().ToString("N"));
    public DnsClientLogTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 17, 31, 50, TimeSpan.Zero);

    private static string Line(DateTimeOffset at, string domain, string mac, string ip, string type = "A") =>
        "{\"ts\":" + (at.ToUnixTimeMilliseconds() / 1000.0).ToString("F3", CultureInfo.InvariantCulture) + ",\"id.orig_h\":\"" + ip + "\",\"id.orig_p\":43723,\"id.resp_h\":\"192.0.2.1\",\"id.resp_p\":53,\"proto\":\"udp\",\"trans_id\":1,"
        + "\"query\":\"" + domain + "\",\"qtype\":1,\"qtype_name\":\"" + type + "\",\"rcode\":0,\"rcode_name\":\"NOERROR\",\"answers\":[\"0.0.0.0\"],\"orig_l2_addr\":\"" + mac + "\",\"resp_l2_addr\":\"02:00:00:00:00:02\"}";

    private static DnsQuestion Q(DateTimeOffset at, string domain, string mac, string type = "A", string ip = "") => new(at, domain, type, mac, ip);

    // ---- one line of the log ----

    [Fact]
    public void A_real_firewalla_line_is_read()
    {
        const string line = """{"ts":1798047110.99,"id.orig_h":"192.0.2.146","id.orig_p":43723,"id.resp_h":"192.0.2.1","id.resp_p":53,"proto":"udp","trans_id":26782,"query":"bamf-correlation-20261223-01.example.com","qtype":1,"qtype_name":"A","rcode":0,"rcode_name":"NOERROR","answers":["0.0.0.0"],"orig_l2_addr":"02:00:00:00:00:01","resp_l2_addr":"02:00:00:00:00:02"}""";
        var q = ZeekDns.Parse(line)!;
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798047110990), q.At);
        Assert.Equal(("bamf-correlation-20261223-01.example.com", "A", "02:00:00:00:00:01", "192.0.2.146"), (q.Domain, q.Type, q.Mac, q.Ip));
        Assert.Equal("02:00:00:00:00:01", q.Client);              // the MAC is who asked, when the log has one
    }

    [Fact]
    public void The_address_nested_under_id_is_read_too_and_a_client_with_no_mac_is_known_by_its_address()
    {
        var q = ZeekDns.Parse("""{"ts":1798047110.5,"id":{"orig_h":"192.0.2.9"},"query":"Example.COM.","qtype_name":"aaaa"}""")!;
        Assert.Equal(("example.com", "AAAA", "", "192.0.2.9"), (q.Domain, q.Type, q.Mac, q.Ip));      // lower case, no dot at the end
        Assert.Equal("192.0.2.9", q.Client);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"ts":1798047110.5,"id.orig_h":"192.0.2.9"}""")]                      // no question
    [InlineData("""{"id.orig_h":"192.0.2.9","query":"a.example.com"}""")]                // no time
    [InlineData("""{"ts":12,"id.orig_h":"192.0.2.9","query":"a.example.com"}""")]        // a time that isn't one
    [InlineData("""{"ts":1798047110.5,"query":"a.example.com"}""")]                      // nobody asked
    [InlineData("""{"ts":"1798047110.5","id.orig_h":"192.0.2.9","query":"a.example.com"}""")]
    public void A_line_that_is_not_a_question_with_an_asker_is_skipped(string line) => Assert.Null(ZeekDns.Parse(line));

    [Theory]
    [InlineData("aa:bb:cc:dd:ee:ff", "AA:BB:CC:DD:EE:FF")]
    [InlineData("AA-BB-CC-DD-EE-FF", "AA:BB:CC:DD:EE:FF")]
    [InlineData("aabbccddeeff", "AA:BB:CC:DD:EE:FF")]
    [InlineData("aa:bb:cc:dd:ee", "")]
    [InlineData("zz:bb:cc:dd:ee:ff", "")]
    [InlineData("", "")]
    public void A_mac_address_is_written_one_way(string typed, string expected) => Assert.Equal(expected, ZeekDns.NormalizeMac(typed));

    // ---- matching a blocked lookup to who asked ----

    private static DnsClientIndex Index(int max = 1000, params DnsQuestion[] qs)
    {
        var i = new DnsClientIndex(max, () => T0.AddMinutes(10));
        foreach (var q in qs) i.Add(q);
        return i;
    }

    [Fact]
    public void A_lookup_goes_to_the_one_device_that_asked_for_that_name_at_that_time()
    {
        var i = Index(qs: new[] { Q(T0, "ads.example.com", "AA:00:00:00:00:01"), Q(T0, "other.example.com", "AA:00:00:00:00:02") });
        Assert.Equal(DnsClientIndex.Found.One, i.Match(new BlockedRow(T0.AddMilliseconds(4), "ads.example.com", "A"), out var who));
        Assert.Equal("AA:00:00:00:00:01", who!.Mac);
        Assert.Equal(DnsClientIndex.Found.None, i.Match(new BlockedRow(T0, "nobody-asked.example.com", "A"), out _));
    }

    [Fact]
    public void The_window_is_two_seconds_either_way_and_the_filters_record_may_come_first()
    {
        var i = Index(qs: new[] { Q(T0, "a.example.com", "AA:00:00:00:00:01") });
        DnsClientIndex.Found At(double s) => i.Match(new BlockedRow(T0.AddSeconds(s), "a.example.com", "A"), out _);
        Assert.Equal(DnsClientIndex.Found.One, At(-0.004));       // NextDNS's clock was 4 ms ahead of the gateway's in a real test
        Assert.Equal(DnsClientIndex.Found.One, At(2));
        Assert.Equal(DnsClientIndex.Found.One, At(-2));
        Assert.Equal(DnsClientIndex.Found.None, At(2.001));
        Assert.Equal(DnsClientIndex.Found.None, At(-2.001));
    }

    [Fact]
    public void Two_devices_asking_for_the_same_name_at_the_same_time_are_not_guessed_between_but_one_device_asking_twice_is_one()
    {
        var i = Index(qs: new[]
        {
            Q(T0, "both.example.com", "AA:00:00:00:00:01"), Q(T0.AddMilliseconds(500), "both.example.com", "AA:00:00:00:00:02"),
            Q(T0, "twice.example.com", "AA:00:00:00:00:01"), Q(T0.AddMilliseconds(300), "twice.example.com", "AA:00:00:00:00:01"),
        });
        Assert.Equal(DnsClientIndex.Found.Several, i.Match(new BlockedRow(T0, "both.example.com", "A"), out _));
        Assert.Equal(DnsClientIndex.Found.One, i.Match(new BlockedRow(T0, "twice.example.com", "A"), out var who));
        Assert.Equal("AA:00:00:00:00:01", who!.Mac);
    }

    [Fact]
    public void The_type_of_the_question_must_agree_unless_one_side_does_not_say()
    {
        var i = Index(qs: new[] { Q(T0, "a.example.com", "AA:00:00:00:00:01", "A"), Q(T0, "b.example.com", "AA:00:00:00:00:02", "") });
        Assert.Equal(DnsClientIndex.Found.None, i.Match(new BlockedRow(T0, "a.example.com", "AAAA"), out _));
        Assert.Equal(DnsClientIndex.Found.One, i.Match(new BlockedRow(T0, "a.example.com", "A"), out _));
        Assert.Equal(DnsClientIndex.Found.One, i.Match(new BlockedRow(T0, "a.example.com", ""), out _));       // the filter didn't say
        Assert.Equal(DnsClientIndex.Found.One, i.Match(new BlockedRow(T0, "b.example.com", "HTTPS"), out _));   // the log line had no type
    }

    [Fact]
    public void Questions_that_arrive_out_of_order_are_still_found()
    {
        var i = Index(qs: new[] { Q(T0.AddSeconds(30), "a.example.com", "AA:00:00:00:00:02"), Q(T0, "a.example.com", "AA:00:00:00:00:01"), Q(T0.AddSeconds(60), "a.example.com", "AA:00:00:00:00:03") });
        i.Match(new BlockedRow(T0, "a.example.com", "A"), out var a);
        i.Match(new BlockedRow(T0.AddSeconds(30), "a.example.com", "A"), out var b);
        i.Match(new BlockedRow(T0.AddSeconds(60), "a.example.com", "A"), out var c);
        Assert.Equal(new[] { "AA:00:00:00:00:01", "AA:00:00:00:00:02", "AA:00:00:00:00:03" }, new[] { a!.Mac, b!.Mac, c!.Mac });
    }

    [Fact]
    public void The_oldest_questions_go_first_when_there_are_too_many_or_they_are_over_a_day_old()
    {
        var i = Index(max: 3, qs: Enumerable.Range(0, 5).Select(n => Q(T0.AddSeconds(n * 10), $"d{n}.example.com", "AA:00:00:00:00:01")).ToArray());
        Assert.Equal(3, i.Count);
        Assert.Equal(T0.AddSeconds(20), i.Oldest);
        Assert.Equal(DnsClientIndex.Found.None, i.Match(new BlockedRow(T0, "d0.example.com", "A"), out _));
        Assert.Equal(DnsClientIndex.Found.One, i.Match(new BlockedRow(T0.AddSeconds(40), "d4.example.com", "A"), out _));

        var old = new DnsClientIndex(1000, () => T0);
        old.Add(Q(T0.AddHours(-25), "stale.example.com", "AA:00:00:00:00:01"));
        old.Add(Q(T0.AddHours(-1), "fresh.example.com", "AA:00:00:00:00:01"));
        Assert.Equal(1, old.Count);
    }

    [Fact]
    public void Every_blocked_lookup_ends_up_in_exactly_one_place_so_the_parts_add_up_to_the_whole()
    {
        var a = "AA:00:00:00:00:01"; var b = "AA:00:00:00:00:02";
        var i = Index(qs: new[]
        {
            Q(T0, "one.example.com", a, ip: "192.0.2.1"), Q(T0.AddSeconds(60), "one.example.com", a, ip: "192.0.2.1"), Q(T0.AddSeconds(120), "two.example.com", b, ip: "192.0.2.2"),
            Q(T0.AddSeconds(180), "both.example.com", a), Q(T0.AddSeconds(180), "both.example.com", b),
        });
        var rows = new[]
        {
            new BlockedRow(T0.AddMilliseconds(4), "one.example.com", "A"), new BlockedRow(T0.AddSeconds(60), "one.example.com", "A"),     // a, twice
            new BlockedRow(T0.AddSeconds(120), "two.example.com", "A"),                                                                     // b
            new BlockedRow(T0.AddSeconds(180), "both.example.com", "A"),                                                                    // either
            new BlockedRow(T0.AddSeconds(200), "nolog.example.com", "A"),                                                                   // the log has nothing
            new BlockedRow(T0.AddHours(-3), "one.example.com", "A"),                                                                        // from before the log begins
        };
        var r = i.Attribute(rows);
        Assert.Equal(new[] { (a, 2L), (b, 1L) }, r.Clients.Select(c => (c.Mac, c.Blocked)));
        Assert.Equal("192.0.2.1", r.Clients[0].Ip);
        Assert.Equal((1L, 1L, 1L), (r.Several, r.NotFound, r.Before));
        Assert.Equal(rows.Length, r.Matched + r.Several + r.NotFound + r.Before);
    }

    [Fact]
    public void With_nothing_read_from_the_log_everything_is_before_it_rather_than_a_miss()
    {
        var r = new DnsClientIndex().Attribute(new[] { new BlockedRow(T0, "a.example.com", "A") });
        Assert.Equal((0L, 0L, 1L), (r.Several, r.NotFound, r.Before));
        Assert.Empty(r.Clients);
    }

    // ---- following the log file ----

    private string File_(string name = "dns.log") => Path.Combine(_dir, name);

    [Fact]
    public void Only_whole_lines_are_read_and_only_once()
    {
        var p = File_();
        File.WriteAllText(p, "one\r\ntwo\nthree-half");
        var tail = new DnsLogTail(p);
        Assert.Equal(new[] { "one", "two" }, tail.ReadNew());                 // the last line isn't finished, so it waits
        Assert.Empty(tail.ReadNew());
        File.AppendAllText(p, "-done\nfour\n");
        Assert.Equal(new[] { "three-half-done", "four" }, tail.ReadNew());
        Assert.Empty(tail.ReadNew());
    }

    [Fact]
    public void A_file_that_is_emptied_or_replaced_is_read_again_from_the_top()
    {
        var p = File_();
        File.WriteAllText(p, string.Join("\n", Enumerable.Range(1, 20).Select(n => $"first-file-line-{n:00}")) + "\n");
        var tail = new DnsLogTail(p);
        Assert.Equal(20, tail.ReadNew().Count);

        File.WriteAllText(p, "short\n");                                      // rotated: shorter than where it had got to
        Assert.Equal(new[] { "short" }, tail.ReadNew());

        File.WriteAllText(p, string.Join("\n", Enumerable.Range(1, 40).Select(n => $"second-file-line-{n:00}")) + "\n");   // replaced by a longer one that starts differently
        var again = tail.ReadNew();
        Assert.Equal(40, again.Count);
        Assert.Equal("second-file-line-01", again[0]);

        File.WriteAllText(p, "");                                             // emptied
        Assert.Empty(tail.ReadNew());
        File.AppendAllText(p, "after\n");
        Assert.Equal(new[] { "after" }, tail.ReadNew());
    }

    [Fact]
    public void A_file_that_is_not_there_says_so()
    {
        Assert.Throws<FileNotFoundException>(() => new DnsLogTail(File_("missing.log")).ReadNew());
        Assert.Throws<DirectoryNotFoundException>(() => new DnsLogTail(Path.Combine(_dir, "nope", "dns.log")).ReadNew());
    }

    [Fact]
    public void A_file_another_program_is_writing_to_can_be_read()
    {
        var p = File_();
        using var writer = new FileStream(p, FileMode.Create, FileAccess.Write, FileShare.Read);
        writer.Write(Encoding.UTF8.GetBytes("line\n"));
        writer.Flush();
        Assert.Equal(new[] { "line" }, new DnsLogTail(p).ReadNew());
    }

    // ---- the log and the reader together ----

    [Theory]
    [InlineData("/dns-log/current/dns.log", true)]
    [InlineData("C:\\logs\\dns.log", true)]
    [InlineData("dns.log", false)]
    [InlineData("../dns.log", false)]
    [InlineData("/dns-log/", false)]
    [InlineData("", false)]
    public void Only_the_whole_path_of_a_file_is_accepted(string path, bool ok)
    {
        // A Windows path is only a whole path on Windows, and a Linux one only on Linux; the others are refused on both.
        var rooted = Path.IsPathRooted(path);
        var expected = ok && rooted;
        Assert.Equal(expected, DnsClientLog.CheckPath(path) is null);
    }

    private sealed class NextFake
    {
        public readonly List<string> Calls = new();
        public Func<int, string>? Page;                       // page number (0 based) to its body
        public int Pages;

        public Task<(int, string)> Answer(HttpRequestMessage req, CancellationToken _)
        {
            var path = req.RequestUri!.PathAndQuery;
            Calls.Add(path);
            if (path.Contains("/analytics/status") && path.Contains("device=")) return Task.FromResult((200, path.Contains("device=GW1")
                ? """{"data":[{"status":"default","queries":800},{"status":"blocked","queries":10}]}"""
                : """{"data":[{"status":"default","queries":290},{"status":"blocked","queries":4}]}"""));
            if (path.Contains("/analytics/status")) return Task.FromResult((200, """{"data":[{"status":"default","queries":1186},{"status":"blocked","queries":14}]}"""));
            if (path.Contains("/analytics/devices")) return Task.FromResult((200, """{"data":[{"id":"GW1","name":"firewalla","queries":810},{"id":"AND1","name":"android","queries":294}]}"""));
            if (path.Contains("/logs") && path.Contains("raw=1"))
            {
                var n = Pages++;
                return Task.FromResult((200, Page!(n)));
            }
            if (path.Contains("/logs")) return Task.FromResult((200, """{"data":[{"domain":"one.example.com","status":"blocked","reasons":[{"id":"denylist","name":"Denylist"}],"device":{"id":"GW1","name":"firewalla"}}]}"""));
            return Task.FromResult((404, ""));
        }
    }

    private static string Row(DateTimeOffset at, string domain, string type = "A", string device = "GW1", string name = "firewalla") =>
        "{\"timestamp\":\"" + at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + "\",\"domain\":\"" + domain + "\",\"type\":\"" + type + "\",\"status\":\"blocked\","
        + "\"reasons\":[{\"id\":\"denylist\",\"name\":\"Denylist\"}],\"device\":{\"id\":\"" + device + "\",\"name\":\"" + name + "\"}}";

    private static string Page(string[] rows, string? cursor) => "{\"data\":[" + string.Join(",", rows) + "],\"meta\":{\"pagination\":{\"cursor\":" + (cursor is null ? "null" : "\"" + cursor + "\"") + "}}}";

    private (DnsFilterReader R, HostStore Store, NextFake F, DateTimeOffset Base) Set(BamfApp app, bool logOn = true, string gateway = "firewalla")
    {
        var r = app.Services.GetRequiredService<DnsFilterReader>();
        var store = app.Services.GetRequiredService<HostStore>();
        var f = new NextFake();
        r.Send = f.Answer;
        store.SetSetting("dnsFilter", "nextdns"); store.SetSetting("dnsFilterProfile", "c2ke6y"); store.SetSetting("dnsFilterSecret", "KEY123"); store.SetSetting("dnsFilterUrl", "");
        store.SetSetting("dnsClientLogPath", File_()); store.SetSetting("dnsClientLogGateway", gateway); store.SetSetting("dnsClientLogOn", logOn ? "true" : "false");
        return (r, store, f, DateTimeOffset.UtcNow.AddMinutes(-30));
    }

    private void WriteLog(DateTimeOffset b)
    {
        var a = "AA:00:00:00:00:01"; var c = "AA:00:00:00:00:02";
        File.WriteAllLines(File_(), new[]
        {
            Line(b, "one.example.com", a, "192.168.2.50"), Line(b.AddSeconds(60), "one.example.com", a, "192.168.2.50"), Line(b.AddSeconds(120), "one.example.com", a, "192.168.2.50"),
            Line(b.AddSeconds(30), "two.example.com", c, "192.168.2.51"), Line(b.AddSeconds(90), "two.example.com", c, "192.168.2.51"),
            Line(b.AddSeconds(150), "both.example.com", a, "192.168.2.50"), Line(b.AddSeconds(150), "both.example.com", c, "192.168.2.51"),
        });
    }

    [Fact]
    public async Task The_gateways_blocks_are_given_to_the_devices_that_asked_and_every_row_still_adds_up_to_the_total()
    {
        using var app = new BamfApp();
        var (r, store, f, b) = Set(app);
        WriteLog(b);
        f.Page = n => n == 0
            ? Page(new[]
            {
                Row(b.AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(60).AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(120), "one.example.com"),
                Row(b.AddSeconds(30), "two.example.com"), Row(b.AddSeconds(150), "both.example.com"),
                Row(b.AddSeconds(5), "android-only.example.com", "A", "AND1", "android"),                    // not the gateway: already known by NextDNS, left alone
            }, "CUR2")
            : Page(new[] { Row(b.AddSeconds(200), "nolog.example.com"), Row(b.AddHours(-3), "one.example.com") }, null);

        var snap = (await r.Refresh(default))!;
        Assert.Null(snap.Error);
        var log = snap.Log!;
        Assert.Null(log.Error);
        Assert.Equal(("firewalla", 4L, 1L, 1L, 1L, false), (log.Gateway, log.Attributed, log.Several, log.NotFound, log.Before, log.Capped));
        Assert.NotNull(log.Since);

        var gw = snap.Clients.Single(c => c.Name == "firewalla");
        Assert.Equal(6, gw.Blocked);                                           // NextDNS counted 10 for it; 4 were given away
        var viaLog = snap.Clients.Where(c => c.ViaLog).ToList();
        Assert.Equal(new[] { ("AA:00:00:00:00:01", "192.168.2.50", 3L), ("AA:00:00:00:00:02", "192.168.2.51", 1L) }, viaLog.Select(c => (c.Mac, c.Ip, c.Blocked)));
        Assert.All(viaLog, c => Assert.Equal(0, c.Queries));
        Assert.Equal(snap.Blocked, snap.Clients.Sum(c => c.Blocked));          // 6 + 3 + 1 + android's 4 = the 14 NextDNS blocked in all

        Assert.Equal(2, f.Calls.Count(c => c.Contains("raw=1")));              // two pages
        Assert.Contains(f.Calls, c => c.Contains("raw=1") && c.Contains("cursor=CUR2"));
        Assert.All(f.Calls.Where(c => c.Contains("raw=1")), c => Assert.Contains("status=blocked", c));
    }

    [Fact]
    public async Task With_the_log_switched_off_nothing_is_read_or_asked_for_and_the_card_is_as_it_was()
    {
        using var app = new BamfApp();
        var (r, _, f, b) = Set(app, logOn: false);
        WriteLog(b);
        var snap = (await r.Refresh(default))!;
        Assert.Null(snap.Log);
        Assert.DoesNotContain(snap.Clients, c => c.ViaLog);
        Assert.DoesNotContain(f.Calls, c => c.Contains("raw=1"));
        Assert.Equal(10L, snap.Clients.Single(c => c.Name == "firewalla").Blocked);
        Assert.Equal(0, app.Services.GetRequiredService<DnsClientLog>().Index.Count);
    }

    [Fact]
    public async Task A_log_that_cannot_be_read_changes_nothing_but_a_note_saying_why()
    {
        using var app = new BamfApp();
        var (r, _, f, _) = Set(app);                                           // no file written
        var snap = (await r.Refresh(default))!;
        Assert.Null(snap.Error);                                               // NextDNS itself was read fine
        Assert.Contains("There is no file at", snap.Log!.Error);
        Assert.DoesNotContain(snap.Clients, c => c.ViaLog);
        Assert.Equal(10L, snap.Clients.Single(c => c.Name == "firewalla").Blocked);
        Assert.DoesNotContain(f.Calls, c => c.Contains("raw=1"));              // and it doesn't page through a day of blocks for nothing

        File.WriteAllText(File_(), "this is not a zeek log\n");
        Assert.Contains("no DNS questions BAMF can read", (await r.Refresh(default))!.Log!.Error);
    }

    [Fact]
    public async Task Without_a_gateway_chosen_or_one_that_is_not_in_the_list_it_says_so_and_changes_nothing()
    {
        using var app = new BamfApp();
        var (r, _, f, b) = Set(app, gateway: "");
        WriteLog(b);
        Assert.Contains("Choose which NextDNS device", (await r.Refresh(default))!.Log!.Error);

        app.Services.GetRequiredService<HostStore>().SetSetting("dnsClientLogGateway", "no-such-device");
        var snap = (await r.Refresh(default))!;
        Assert.Contains("no device called no-such-device", snap.Log!.Error);
        Assert.DoesNotContain(f.Calls, c => c.Contains("raw=1"));
    }

    [Fact]
    public async Task The_gateway_can_be_named_by_its_id_or_in_any_case_and_a_day_with_too_many_blocks_stops_at_the_page_limit_and_says_so()
    {
        using var app = new BamfApp();
        var (r, store, f, b) = Set(app, gateway: "gw1");                       // not its ID's case, not its name: nothing is found
        WriteLog(b);
        Assert.Contains("no device called gw1", (await r.Refresh(default))!.Log!.Error);

        store.SetSetting("dnsClientLogGateway", "GW1");                        // by ID
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com") }, "MORE" + n);   // there is always another page
        var snap = (await r.Refresh(default))!;
        Assert.True(snap.Log!.Capped);
        Assert.Equal(DnsFilterReader.MostLogPages, f.Calls.Count(c => c.Contains("raw=1")));
        Assert.Equal(DnsFilterReader.MostLogPages, snap.Log.Attributed);       // one a page, all to the one device
    }

    [Fact]
    public async Task The_log_is_followed_between_reads_so_a_later_read_sees_new_questions_and_a_restart_reads_the_file_again()
    {
        using var app = new BamfApp();
        var (r, _, f, b) = Set(app);
        File.WriteAllLines(File_(), new[] { Line(b, "one.example.com", "AA:00:00:00:00:01", "192.168.2.50") });
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(60), "one.example.com") }, null);
        var first = (await r.Refresh(default))!;
        Assert.Equal((1L, 1L), (first.Log!.Attributed, first.Log.NotFound));   // the second one's question hasn't been written yet

        File.AppendAllText(File_(), Line(b.AddSeconds(60), "one.example.com", "AA:00:00:00:00:01", "192.168.2.50") + "\n");
        f.Pages = 0;
        var second = (await r.Refresh(default))!;
        Assert.Equal((2L, 0L), (second.Log!.Attributed, second.Log.NotFound));
        Assert.Equal(2, app.Services.GetRequiredService<DnsClientLog>().Lines);   // each line was read once
    }

    [Fact]
    public async Task The_log_is_set_up_through_the_api_and_a_device_from_it_is_found_by_its_mac_address()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f, b) = Set(app, logOn: false, gateway: "");
        store.SetSetting("dnsClientLogPath", "");
        WriteLog(b);
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(30), "two.example.com") }, null);
        store.UpsertSeen("AA:00:00:00:00:01", "192.168.2.50", "kitchen-tablet", "Acme", "192.168.2.0/24");
        var hostId = store.GetAll().First(h => h.Mac == "AA:00:00:00:00:01").Id;

        var start = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(start.GetProperty("clientLog").GetProperty("on").GetBoolean());                  // off unless switched on
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = true })).StatusCode);          // it needs the path first
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogPath = "dns.log" })).StatusCode);   // and a whole path
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogPath = "/x/\u0000y" })).StatusCode);

        await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogPath = File_(), clientLogGateway = "firewalla" });
        var on = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(on.GetProperty("clientLog").GetProperty("on").GetBoolean());
        Assert.Equal("firewalla", on.GetProperty("clientLog").GetProperty("gateway").GetString());
        var log = on.GetProperty("last").GetProperty("log");                                           // switching on reads at once
        Assert.Equal(2, log.GetProperty("attributed").GetInt64());
        var rows = on.GetProperty("last").GetProperty("clients").EnumerateArray().Where(x => x.GetProperty("viaLog").GetBoolean()).ToList();
        Assert.Equal(hostId, rows[0].GetProperty("hostId").GetInt64());                               // BAMF's own device, found by MAC
        Assert.Equal("kitchen-tablet", rows[0].GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("hostId").ValueKind);                    // a device BAMF has not met stays its MAC
        Assert.Equal("AA:00:00:00:00:02", rows[1].GetProperty("name").GetString());

        var off = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogPath = "" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(off.GetProperty("clientLog").GetProperty("on").GetBoolean());                    // forgetting the path switches it off
    }
}
