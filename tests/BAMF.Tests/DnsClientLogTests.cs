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

    // ---- what each device had blocked, lookup by lookup ----

    [Fact]
    public void A_device_keeps_the_lookups_it_asked_for_newest_first_with_what_blocked_each_and_only_those_one_device_asked_for()
    {
        var a = "AA:00:00:00:00:01"; var b = "AA:00:00:00:00:02";
        var i = Index(qs: new[]
        {
            Q(T0, "one.example.com", a, ip: "192.0.2.1"), Q(T0.AddSeconds(60), "two.example.com", a, "AAAA", ip: "192.0.2.1"), Q(T0.AddSeconds(90), "other.example.com", b, ip: "192.0.2.2"),
            Q(T0.AddSeconds(120), "both.example.com", a), Q(T0.AddSeconds(120), "both.example.com", b),
        });
        var res = i.Attribute(new[]
        {
            new BlockedRow(T0.AddMilliseconds(4), "one.example.com", "A", "Denylist"), new BlockedRow(T0.AddSeconds(60), "two.example.com", "AAAA", "Some list", 2),
            new BlockedRow(T0.AddSeconds(90), "other.example.com", "A"),
            new BlockedRow(T0.AddSeconds(120), "both.example.com", "A", "x"),            // either device: given to neither
            new BlockedRow(T0.AddSeconds(200), "nolog.example.com", "A", "x"),            // not in the log
        });
        var mine = res.Clients.Single(c => c.Mac == a);
        Assert.Equal(2, mine.Blocked);
        Assert.Equal(new[] { "two.example.com", "one.example.com" }, mine.Events!.Select(e => e.Domain));                            // newest first
        Assert.Equal(("AAAA", "Some list", 2), (mine.Events![0].Type, mine.Events[0].Reason, mine.Events[0].MoreReasons));
        Assert.Equal("Denylist", mine.Events[1].Reason);
        Assert.Single(res.Clients.Single(c => c.Mac == b).Events!);                                                                    // its own one, and not "both"
        Assert.Equal(res.Matched, res.Clients.Sum(c => c.Events!.Count));                                                              // nothing listed that isn't counted
    }

    [Fact]
    public void Only_the_newest_lookups_of_a_device_are_listed_but_its_count_is_the_whole_of_it()
    {
        var n = Attribution.MostEventsPerDevice + 100;
        var qs = Enumerable.Range(0, n).Select(k => Q(T0.AddSeconds(k * 5), $"d{k}.example.com", "AA:00:00:00:00:01")).ToArray();
        var i = Index(max: 10_000, qs: qs);
        var res = i.Attribute(qs.Select(q => new BlockedRow(q.At, q.Domain, "A", "Denylist")));
        var c = Assert.Single(res.Clients);
        Assert.Equal(n, c.Blocked);
        Assert.Equal(Attribution.MostEventsPerDevice, c.Events!.Count);
        Assert.Equal($"d{n - 1}.example.com", c.Events[0].Domain);                    // the newest stayed
        Assert.Equal($"d{n - Attribution.MostEventsPerDevice}.example.com", c.Events[^1].Domain);
    }

    [Fact]
    public void What_blocked_a_lookup_is_the_first_list_it_names_and_how_many_more()
    {
        static (string, int) R(string json) { using var d = JsonDocument.Parse(json); return DnsFilterReader.FirstReason(d.RootElement); }
        Assert.Equal(("Steven Black", 2), R("{\"reasons\":[{\"id\":\"sb\",\"name\":\"Steven Black\"},{\"id\":\"x\",\"name\":\"Y\"},{\"id\":\"z\"}]}"));
        Assert.Equal(("denylist", 0), R("{\"reasons\":[{\"id\":\"denylist\"}]}"));        // no name: its id
        Assert.Equal(("", 0), R("{\"reasons\":[]}"));
        Assert.Equal(("", 0), R("{\"domain\":\"a.example.com\"}"));
        Assert.Equal(120, R("{\"reasons\":[{\"name\":\"" + new string('x', 500) + "\"}]}").Item1.Length);                // a name can't be a page
    }

    [Fact]
    public async Task A_devices_blocked_lookups_come_from_the_api_by_mac_or_address_and_go_when_the_log_is_switched_off()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f, b) = Set(app, logOn: false, gateway: "");
        store.SetSetting("dnsClientLogPath", "");
        WriteLog(b);
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(60).AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(30), "two.example.com"), Row(b.AddSeconds(150), "both.example.com") }, null);
        await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true, clientLogPath = File_(), clientLogGateway = "firewalla" });

        // Off until switched on: nothing is kept or shown.
        var off = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks?mac=AA:00:00:00:00:01");
        Assert.False(off.GetProperty("on").GetBoolean());
        Assert.Equal(0, off.GetProperty("events").GetArrayLength());

        await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = true });
        var byMac = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks?mac=aa-00-00-00-00-01");               // any way of writing a MAC
        Assert.True(byMac.GetProperty("on").GetBoolean());
        Assert.Equal(2, byMac.GetProperty("blocked").GetInt64());
        var ev = byMac.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(new[] { "one.example.com", "one.example.com" }, ev.Select(e => e.GetProperty("domain").GetString()));
        Assert.Equal("Denylist", ev[0].GetProperty("reason").GetString());
        Assert.Equal("A", ev[0].GetProperty("type").GetString());
        Assert.True(DateTimeOffset.Parse(ev[0].GetProperty("at").GetString()!) > DateTimeOffset.Parse(ev[1].GetProperty("at").GetString()!));

        var byIp = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks?ip=192.168.2.51");
        Assert.Equal(1, byIp.GetProperty("events").GetArrayLength());                                                     // the other device's one ("both" is given to neither)
        var nobody = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks?mac=AA:00:00:00:00:99");
        Assert.True(nobody.GetProperty("on").GetBoolean());
        Assert.Equal(0, nobody.GetProperty("events").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/dns-filter/blocks")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/dns-filter/blocks?mac=nonsense")).StatusCode);

        await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = false });
        var gone = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks?mac=AA:00:00:00:00:01");
        Assert.False(gone.GetProperty("on").GetBoolean());
        Assert.Null(r.Blocks);
        await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = true });                                  // reads at once, so it is back
        Assert.Equal(2, (await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks?mac=AA:00:00:00:00:01")).GetProperty("blocked").GetInt64());
    }

    [Fact]
    public async Task The_blocked_lookups_download_as_a_csv_for_one_device_or_all_and_a_name_cannot_run_in_a_spreadsheet()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f, b) = Set(app, logOn: false, gateway: "");
        store.SetSetting("dnsClientLogPath", "");
        WriteLog(b);
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com", reason: "=HYPERLINK(\"x\")"), Row(b.AddSeconds(60).AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(30), "two.example.com") }, null);
        await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true, clientLogPath = File_(), clientLogGateway = "firewalla" });

        Assert.Equal(HttpStatusCode.Conflict, (await c.GetAsync("/api/dns-filter/blocks/export")).StatusCode);        // the log is off: nothing is held

        await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = true });
        async Task<(HttpResponseMessage Res, string[] Lines)> Get(string url)
        {
            var res = await c.GetAsync(url);
            var text = System.Text.Encoding.UTF8.GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('\uFEFF');
            return (res, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        }

        var all = await Get("/api/dns-filter/blocks/export");
        Assert.Equal(HttpStatusCode.OK, all.Res.StatusCode);
        Assert.Equal("text/csv", all.Res.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("bamf-blocked-lookups-all-", all.Res.Content.Headers.ContentDisposition!.FileName);
        Assert.Equal("Time (UTC),Device,MAC address,IP address,Domain,Query type,Blocked by,More lists", all.Lines[0]);
        Assert.Equal(4, all.Lines.Length);                                                                                  // the header and the three lookups one device asked for
        Assert.Equal(2, all.Lines.Count(l => l.Contains(",AA:00:00:00:00:01,192.168.2.50,one.example.com,")));
        Assert.Contains(all.Lines, l => l.Contains("\"'=HYPERLINK(\"\"x\"\")\""));                                          // a cell that starts like a formula is made text

        var one = await Get("/api/dns-filter/blocks/export?mac=aa-00-00-00-00-01");                                         // any way of writing a MAC
        Assert.Equal(3, one.Lines.Length);
        Assert.All(one.Lines.Skip(1), l => Assert.Contains(",AA:00:00:00:00:01,192.168.2.50,one.example.com,", l));
        Assert.True(string.CompareOrdinal(one.Lines[1][..24], one.Lines[2][..24]) >= 0, "newest first");
        Assert.Contains("aa0000000001", one.Res.Content.Headers.ContentDisposition!.FileName!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, (await Get("/api/dns-filter/blocks/export?ip=192.168.2.51")).Lines.Length);                          // by address, as the list finds it
        Assert.Single((await Get("/api/dns-filter/blocks/export?mac=AA:00:00:00:00:99")).Lines);                              // nobody: the header alone, still a file
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/dns-filter/blocks/export?mac=nonsense")).StatusCode);

        // The card's rows say how many names each device's lookups are.
        var card = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter");
        var row = card.GetProperty("last").GetProperty("clients").EnumerateArray().First(x => x.GetProperty("mac").GetString() == "AA:00:00:00:00:01");
        Assert.Equal(1, row.GetProperty("domains").GetInt32());
        Assert.False(row.GetProperty("domainsPartial").GetBoolean());
    }

    [Fact]
    public void Names_are_told_apart_without_case_or_a_trailing_dot_and_a_type_does_not_make_another()
    {
        var at = DateTimeOffset.UtcNow;
        BlockedEvent E(string d, string t) => new(at, d, t, "", 0);
        Assert.Equal(2, DnsClientLog.DistinctDomains(new[] { E("a.example.com", "A"), E("A.Example.com.", "AAAA"), E(" a.example.com ", "HTTPS"), E("b.example.com", "A") }));
        Assert.Equal(0, DnsClientLog.DistinctDomains(Array.Empty<BlockedEvent>()));
    }

    [Fact]
    public void The_lookups_that_could_not_be_given_to_a_device_are_kept_with_why_and_who_could_have_asked_and_the_counts_do_not_change()
    {
        var i = Index(qs: new[]
        {
            Q(T0, "one.example.com", "AA:00:00:00:00:01", ip: "192.168.2.50"),
            Q(T0, "both.example.com", "AA:00:00:00:00:01", ip: "192.168.2.50"), Q(T0, "both.example.com", "AA:00:00:00:00:02", ip: "192.168.2.51"), Q(T0, "both.example.com", "AA:00:00:00:00:01", ip: "192.168.2.50"),
        });
        var rows = new[]
        {
            new BlockedRow(T0.AddMilliseconds(4), "one.example.com", "A", "Denylist"),
            new BlockedRow(T0.AddMilliseconds(4), "both.example.com", "A", "Steven Black", 2),
            new BlockedRow(T0.AddSeconds(30), "ghost.example.com", "A", "Denylist"),
            new BlockedRow(T0.AddHours(-2), "old.example.com", "AAAA", ""),
        };
        var r = i.Attribute(rows);

        // What was counted is what it was before: one device got one, and the rest are in their buckets.
        Assert.Equal(1, r.Matched);
        Assert.Equal((1L, 1L, 1L), (r.Several, r.NotFound, r.Before));
        // Every one that was not given to a device is listed once, with the reason it was left, so nothing is lost between the count and the list.
        var left = r.Unattributed!;
        Assert.Equal(r.Several + r.NotFound + r.Before, left.Count);
        Assert.Equal(new[] { "ghost.example.com", "both.example.com", "old.example.com" }, left.Select(e => e.Domain));          // newest first
        var both = left.Single(e => e.Why == Why.Several);
        Assert.Equal(("Steven Black", 2, "A"), (both.Reason, both.MoreReasons, both.Type));
        Assert.Equal(new[] { "AA:00:00:00:00:01", "AA:00:00:00:00:02" }, both.Candidates.Select(c => c.Mac));                      // each device once, though one asked twice
        Assert.Equal(new[] { "192.168.2.50", "192.168.2.51" }, both.Candidates.Select(c => c.Ip));
        Assert.Empty(left.Single(e => e.Why == Why.NotFound).Candidates);
        Assert.Equal("old.example.com", left.Single(e => e.Why == Why.Before).Domain);
    }

    [Fact]
    public void The_list_of_lookups_not_given_to_a_device_is_the_newest_few_hundred_and_the_candidates_are_few()
    {
        var qs = new List<DnsQuestion>();
        for (var d = 0; d < Attribution.MostCandidates + 4; d++) qs.Add(Q(T0, "busy.example.com", $"AA:00:00:00:01:{d:X2}"));
        var i = Index(qs: qs.ToArray());
        Assert.Equal(Attribution.MostCandidates, i.Candidates(new BlockedRow(T0, "busy.example.com", "A")).Count);                 // a name every device asked for does not become a page
        var many = Enumerable.Range(0, Attribution.MostUnattributed + 25).Select(n => new BlockedRow(T0.AddSeconds(n + 10), $"ghost{n}.example.com", "A")).ToArray();
        var r = i.Attribute(many);
        Assert.Equal(many.Length, r.NotFound);                                                                                     // all of them are counted
        Assert.Equal(Attribution.MostUnattributed, r.Unattributed!.Count);                                                         // the newest are listed
        Assert.Equal($"ghost{many.Length - 1}.example.com", r.Unattributed[0].Domain);
    }

    [Fact]
    public async Task The_lookups_not_given_to_a_device_come_from_the_api_and_as_a_csv_and_go_when_the_log_is_switched_off()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f, b) = Set(app, logOn: false, gateway: "");
        store.SetSetting("dnsClientLogPath", "");
        WriteLog(b);
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(150), "both.example.com", reason: "=HYPERLINK(\"x\")"), Row(b.AddSeconds(45), "ghost.example.com"), Row(b.AddHours(-3), "old.example.com") }, null);
        await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true, clientLogPath = File_(), clientLogGateway = "firewalla" });

        Assert.Equal(HttpStatusCode.Conflict, (await c.GetAsync("/api/dns-filter/blocks/unattributed/export")).StatusCode);          // off: nothing is held
        var off = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks/unattributed");
        Assert.False(off.GetProperty("on").GetBoolean());

        await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = true });
        var d = await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks/unattributed");
        Assert.True(d.GetProperty("on").GetBoolean());
        Assert.Equal(3, d.GetProperty("held").GetInt32());
        var t = d.GetProperty("totals");
        Assert.Equal((1, 1, 1), (t.GetProperty("several").GetInt32(), t.GetProperty("notFound").GetInt32(), t.GetProperty("before").GetInt32()));
        var ev = d.GetProperty("events").EnumerateArray().ToList();
        var both = ev.Single(e => e.GetProperty("why").GetString() == "several");
        Assert.Equal("both.example.com", both.GetProperty("domain").GetString());
        Assert.Equal(new[] { "AA:00:00:00:00:01", "AA:00:00:00:00:02" }, both.GetProperty("candidates").EnumerateArray().Select(x => x.GetProperty("mac").GetString()).OrderBy(x => x));
        Assert.Equal(new[] { "ghost.example.com", "old.example.com" }, ev.Where(e => e.GetProperty("why").GetString() != "several").Select(e => e.GetProperty("domain").GetString()).OrderBy(x => x));

        var res = await c.GetAsync("/api/dns-filter/blocks/unattributed/export");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/csv", res.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("bamf-unattributed-lookups-", res.Content.Headers.ContentDisposition!.FileName);
        var lines = System.Text.Encoding.UTF8.GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Time (UTC),Domain,Query type,Blocked by,More lists,Why it was not given to a device,Could have been", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Contains(lines, l => l.Contains("both.example.com") && l.Contains("More than one device asked") && l.Contains("AA:00:00:00:00:01, 192.168.2.50; ") && l.Contains("AA:00:00:00:00:02, 192.168.2.51"));
        Assert.Contains(lines, l => l.Contains("\"'=HYPERLINK(\"\"x\"\")\""));                                                           // a reason that starts like a formula is made text
        Assert.Contains(lines, l => l.Contains("ghost.example.com") && l.Contains("Not in the router's log"));
        Assert.Contains(lines, l => l.Contains("old.example.com") && l.Contains("Older than the router's log"));

        await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = false });
        Assert.False((await c.GetFromJsonAsync<JsonElement>("/api/dns-filter/blocks/unattributed")).GetProperty("on").GetBoolean());
    }

    [Fact]
    public async Task The_lists_of_lookups_are_never_saved_with_the_snapshot()
    {
        using var app = new BamfApp();
        var (r, store, f, b) = Set(app);
        store.SetSetting("dnsFilterOn", "true");
        WriteLog(b);
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "secret-looking.example.com"), Row(b.AddSeconds(45), "ghost-looking.example.com") }, null);
        await r.Refresh(default);
        Assert.NotNull(r.Blocks);
        Assert.DoesNotContain("secret-looking.example.com", store.GetSetting("dnsFilterSnapshot") ?? "");     // what is kept across a restart has no lookups of a device
        Assert.DoesNotContain("ghost-looking.example.com", store.GetSetting("dnsFilterSnapshot") ?? "");      // nor the ones no device could be given
    }

    [Fact]
    public void The_log_begins_at_the_earliest_question_even_when_that_one_arrived_last()
    {
        // The newest came first (the live file), the older ones after (the router's folder, set later): arrival order is not time order.
        var i = Index(qs: new[] { Q(T0.AddMinutes(9), "live.example.com", "AA:00:00:00:00:01"), Q(T0.AddHours(-5), "old.example.com", "AA:00:00:00:00:02") });
        Assert.Equal(T0.AddHours(-5), i.Oldest);
        var res = i.Attribute(new[] { new BlockedRow(T0.AddHours(-5).AddMilliseconds(4), "old.example.com", "A") });
        Assert.Equal((1L, 0L), (res.Matched, res.Before));                    // found, not written off as older than the log
    }

    [Fact]
    public void When_there_are_too_many_the_earliest_go_even_if_they_arrived_last()
    {
        var i = Index(max: 3, qs: new[]
        {
            Q(T0.AddMinutes(8), "n1.example.com", "AA:00:00:00:00:01"), Q(T0.AddMinutes(9), "n2.example.com", "AA:00:00:00:00:01"),
            Q(T0.AddHours(-2), "o1.example.com", "AA:00:00:00:00:01"), Q(T0.AddHours(-1), "o2.example.com", "AA:00:00:00:00:01"),
        });
        Assert.Equal(3, i.Count);
        Assert.Equal(T0.AddHours(-1), i.Oldest);                              // o1 went; the newest two stayed
        Assert.Equal(DnsClientIndex.Found.One, i.Match(new BlockedRow(T0.AddMinutes(9), "n2.example.com", "A"), out _));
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

    private static string Row(DateTimeOffset at, string domain, string type = "A", string device = "GW1", string name = "firewalla", string reason = "Denylist") =>
        "{\"timestamp\":\"" + at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + "\",\"domain\":\"" + domain + "\",\"type\":\"" + type + "\",\"status\":\"blocked\","
        + "\"reasons\":[{\"id\":\"denylist\",\"name\":\"" + reason.Replace("\"", "\\\"") + "\"}],\"device\":{\"id\":\"" + device + "\",\"name\":\"" + name + "\"}}";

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

    // ---- the router's older log files ----

    private string Arch(string sub = "") { var d = Path.Combine(_dir, "archive", sub); Directory.CreateDirectory(d); return d; }

    /// <summary>A gzipped log file such as the router keeps, with the time it was finished written on it.</summary>
    private static string Gz(string folder, string name, DateTimeOffset written, params string[] lines)
    {
        var p = Path.Combine(folder, name);
        using (var fs = File.Create(p))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        {
            var b = Encoding.UTF8.GetBytes(string.Concat(lines.Select(l => l + "\n")));
            gz.Write(b, 0, b.Length);
        }
        File.SetLastWriteTimeUtc(p, written.UtcDateTime);
        return p;
    }

    private static List<string> ReadAll(DnsLogArchive a)
    {
        var got = new List<string>();
        a.ReadNew(got.Add);
        return got;
    }

    [Fact]
    public void Finished_files_are_read_oldest_first_each_once_and_a_new_one_is_picked_up_next_time()
    {
        var day = Arch("2026-12-23");
        var now = DateTimeOffset.UtcNow;
        Gz(day, "dns.18.45.00-18.48.00.log.gz", now.AddMinutes(-20), "b1", "b2");
        Gz(day, "dns.18.42.00-18.45.00.log.gz", now.AddMinutes(-23), "a1", "a2");
        var a = new DnsLogArchive(Arch());
        Assert.Equal(new[] { "a1", "a2", "b1", "b2" }, ReadAll(a));            // by when each was finished, not by name
        Assert.Equal(2, a.Files);
        Assert.Empty(ReadAll(a));                                              // nothing twice

        Gz(day, "dns.18.48.00-18.51.00.log.gz", now.AddMinutes(-17), "c1");
        Assert.Equal(new[] { "c1" }, ReadAll(a));
        Assert.Equal(3, a.Files);
    }

    [Fact]
    public void Only_gzipped_dns_files_from_the_last_day_in_the_newest_dated_folders_are_read()
    {
        var now = DateTimeOffset.UtcNow;
        var day = Arch("2026-12-23");
        Gz(day, "dns.18.42.00-18.45.00.log.gz", now.AddMinutes(-20), "wanted");
        Gz(day, "conn.18.42.00-18.45.00.log.gz", now.AddMinutes(-20), "not-dns");
        File.WriteAllText(Path.Combine(day, "dns.18.45.00-18.48.00.log"), "plain\n");        // not gzipped
        File.WriteAllText(Path.Combine(day, "notes.txt"), "text\n");
        Gz(day, "dns.01.00.00-01.03.00.log.gz", now.AddHours(-30), "too-old");               // outside the last day
        Gz(Arch("not-a-date"), "dns.1.log.gz", now.AddMinutes(-20), "wrong-folder");
        // Three dated folders are looked in, the newest; a fourth is not.
        Gz(Arch("2026-12-22"), "dns.1.log.gz", now.AddMinutes(-19), "yesterday");
        Gz(Arch("2026-12-21"), "dns.1.log.gz", now.AddMinutes(-18), "day-before");
        Gz(Arch("2026-12-20"), "dns.1.log.gz", now.AddMinutes(-17), "too-far-back");
        Gz(Arch(), "dns.flat.log.gz", now.AddMinutes(-16), "flat");                          // a router with no dated folders
        var got = ReadAll(new DnsLogArchive(Arch()));
        Assert.Equal(new[] { "day-before", "flat", "wanted", "yesterday" }, got.OrderBy(x => x, StringComparer.Ordinal));
        Assert.DoesNotContain("not-dns", got); Assert.DoesNotContain("plain", got); Assert.DoesNotContain("too-old", got);
        Assert.DoesNotContain("wrong-folder", got); Assert.DoesNotContain("too-far-back", got);
    }

    [Fact]
    public void A_file_that_cannot_be_unpacked_is_skipped_and_the_others_are_still_read()
    {
        var day = Arch("2026-12-23");
        var now = DateTimeOffset.UtcNow;
        File.WriteAllText(Path.Combine(day, "dns.1.log.gz"), "this is not gzip");
        File.SetLastWriteTimeUtc(Path.Combine(day, "dns.1.log.gz"), now.AddMinutes(-20).UtcDateTime);
        Gz(day, "dns.2.log.gz", now.AddMinutes(-10), "good");
        var a = new DnsLogArchive(Arch());
        Assert.Equal(new[] { "good" }, ReadAll(a));
        Assert.Equal(1, a.Bad);
        Assert.Empty(ReadAll(a));                                              // not tried over and over
        Assert.Equal(0, a.Bad);
    }

    [Fact]
    public void A_file_written_a_moment_ago_waits_until_it_has_settled()
    {
        var day = Arch("2026-12-23");
        var clock = DateTimeOffset.UtcNow;
        var p = Gz(day, "dns.1.log.gz", clock, "x");
        var a = new DnsLogArchive(Arch(), () => clock.AddSeconds(2));
        Assert.Empty(ReadAll(a));
        var later = new DnsLogArchive(Arch(), () => clock.AddSeconds(30));
        Assert.Equal(new[] { "x" }, ReadAll(later));
    }

    [Fact]
    public void A_file_that_unpacks_to_far_too_much_or_has_an_endless_line_cannot_use_up_the_memory()
    {
        var day = Arch("2026-12-23");
        var p = Path.Combine(day, "dns.1.log.gz");
        using (var fs = File.Create(p))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        {
            var chunk = new byte[1024 * 1024];
            Array.Fill(chunk, (byte)'a');
            for (var i = 0; i < 70; i++) gz.Write(chunk, 0, chunk.Length);       // 70 million characters and no line break
        }
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-10));
        Assert.Empty(ReadAll(new DnsLogArchive(Arch())));

        // A line over the limit is dropped; the one after it is read.
        var q = Path.Combine(day, "dns.2.log.gz");
        using (var fs = File.Create(q))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        {
            var big = Encoding.UTF8.GetBytes(new string('b', DnsLogArchive.MostLineChars + 10) + "\nok\n");
            gz.Write(big, 0, big.Length);
        }
        File.SetLastWriteTimeUtc(q, DateTime.UtcNow.AddMinutes(-9));
        Assert.Equal(new[] { "ok" }, ReadAll(new DnsLogArchive(Arch())));
    }

    [Fact]
    public void A_folder_that_is_not_there_says_so()
    {
        Assert.Throws<DirectoryNotFoundException>(() => new DnsLogArchive(Path.Combine(_dir, "nope")).ReadNew(_ => { }));
    }

    [Fact]
    public void The_same_question_read_twice_is_kept_once_but_another_device_or_another_moment_is_kept()
    {
        var i = Index();
        Assert.True(i.Add(Q(T0, "a.example.com", "AA:00:00:00:00:01")));
        Assert.False(i.Add(Q(T0, "a.example.com", "AA:00:00:00:00:01")));       // what reading a rotated file again gives
        Assert.True(i.Add(Q(T0, "a.example.com", "AA:00:00:00:00:02")));
        Assert.True(i.Add(Q(T0.AddMilliseconds(10), "a.example.com", "AA:00:00:00:00:01")));
        Assert.True(i.Add(Q(T0, "a.example.com", "AA:00:00:00:00:01", "AAAA")));
        Assert.Equal(4, i.Count);
    }

    private DnsClientLog Follow(BamfApp app, string live, string? archive)
    {
        var store = app.Services.GetRequiredService<HostStore>();
        store.SetSetting("dnsClientLogPath", live); store.SetSetting("dnsClientLogOn", "true"); store.SetSetting("dnsClientLogArchive", archive ?? "");
        return app.Services.GetRequiredService<DnsClientLog>();
    }

    /// <summary>
    /// The case from a real Firewalla: it starts a new log every three minutes and BAMF looks every five, so a question asked 3.5 seconds before a rotation
    /// was only ever in the file that had been moved away. BAMF reads the live file, then the router writes one more question, gzips the file away and starts
    /// a new one; then BAMF looks again.
    /// </summary>
    private (DnsClientLog Log, DateTimeOffset Base) AfterARotation(BamfApp app, bool withFolder)
    {
        var b = DateTimeOffset.UtcNow.AddMinutes(-10);
        var early = Line(b, "early.example.com", "AA:00:00:00:00:01", "192.168.2.50");
        var late = Line(b.AddSeconds(176.5), "late.example.com", "AA:00:00:00:00:02", "192.168.2.51");
        File.WriteAllLines(File_(), new[] { early });
        var clog = Follow(app, File_(), withFolder ? Arch() : null);
        Assert.Null(clog.Refresh());
        Assert.Equal(1, clog.Index.Count);

        Gz(Arch("2026-12-23"), "dns.1.log.gz", DateTimeOffset.UtcNow.AddMinutes(-5), early, late);
        File.WriteAllLines(File_(), new[] { Line(b.AddSeconds(190), "new.example.com", "AA:00:00:00:00:03", "192.168.2.52") });
        Assert.Null(clog.Refresh());
        return (clog, b);
    }

    [Fact]
    public void What_was_asked_just_before_the_router_started_a_new_file_is_found_in_the_older_file()
    {
        using var app = new BamfApp();
        var (clog, b) = AfterARotation(app, withFolder: true);
        Assert.Equal(3, clog.Index.Count);                                      // the early one only once, though it was in both
        Assert.Equal(3, clog.Lines);
        var res = clog.Index.Attribute(new[] { new BlockedRow(b.AddSeconds(176.5).AddMilliseconds(6), "late.example.com", "A") });
        Assert.Equal(1, res.Matched);
        Assert.Equal("AA:00:00:00:00:02", res.Clients[0].Mac);
        Assert.Equal(1, clog.Rotations);
    }

    [Fact]
    public void Without_the_folder_that_question_is_lost_as_it_was_before()
    {
        using var app = new BamfApp();
        var (clog, b) = AfterARotation(app, withFolder: false);
        Assert.Equal(2, clog.Index.Count);
        var res = clog.Index.Attribute(new[] { new BlockedRow(b.AddSeconds(176.5).AddMilliseconds(6), "late.example.com", "A") });
        Assert.Equal((0L, 1L), (res.Matched, res.NotFound));
    }

    [Fact]
    public void A_restart_is_filled_in_from_the_last_day_of_older_files()
    {
        using var app = new BamfApp();
        var now = DateTimeOffset.UtcNow;
        var old = now.AddHours(-20);
        Gz(Arch("2026-12-22"), "dns.1.log.gz", now.AddHours(-19.9), Line(old, "old.example.com", "AA:00:00:00:00:01", "192.168.2.50"));
        File.WriteAllLines(File_(), new[] { Line(now.AddMinutes(-1), "now.example.com", "AA:00:00:00:00:02", "192.168.2.51") });
        var clog = Follow(app, File_(), Arch());
        Assert.Null(clog.Refresh());
        Assert.True(clog.Index.Oldest <= old.AddSeconds(1));                    // the log reaches back twenty hours, not a few minutes
        var res = clog.Index.Attribute(new[] { new BlockedRow(old.AddMilliseconds(5), "old.example.com", "A") });
        Assert.Equal((1L, 0L), (res.Matched, res.Before));
    }

    [Fact]
    public void A_folder_set_after_the_live_file_was_read_still_reaches_back_a_day()
    {
        // What buddy 1 did: BAMF was already reading the live file, then the folder was added. The log must begin at the oldest file, not at the first look.
        using var app = new BamfApp();
        var now = DateTimeOffset.UtcNow;
        var old = now.AddHours(-20);
        File.WriteAllLines(File_(), new[] { Line(now.AddMinutes(-1), "now.example.com", "AA:00:00:00:00:02", "192.168.2.51") });
        var clog = Follow(app, File_(), null);
        Assert.Null(clog.Refresh());                                            // live file only, so far
        Gz(Arch("2026-12-22"), "dns.1.log.gz", now.AddHours(-19.9), Line(old, "old.example.com", "AA:00:00:00:00:01", "192.168.2.50"));
        app.Services.GetRequiredService<HostStore>().SetSetting("dnsClientLogArchive", Arch());
        Assert.Null(clog.Refresh());
        Assert.Equal(2, clog.Index.Count);
        Assert.True(clog.Index.Oldest <= old.AddSeconds(1));
        var res = clog.Index.Attribute(new[] { new BlockedRow(old.AddMilliseconds(5), "old.example.com", "A") });
        Assert.Equal((1L, 0L), (res.Matched, res.Before));
    }

    [Fact]
    public async Task A_device_from_the_log_is_shown_by_the_name_the_dashboard_shows_not_only_its_own_hostname()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (r, store, f, b) = Set(app, logOn: false, gateway: "");
        store.SetSetting("dnsClientLogPath", "");
        WriteLog(b);
        f.Page = n => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com"), Row(b.AddSeconds(30), "two.example.com") }, null);
        // Neither device has a hostname or a name of yours; the router knows one of them, and the other is plain.
        store.UpsertSeen("AA:00:00:00:00:01", "192.168.2.50", "", "Acme", "192.168.2.0/24");
        store.UpsertSeen("AA:00:00:00:00:02", "192.168.2.51", "", "Acme", "192.168.2.0/24");
        store.SaveRouterNames(new[] { ("AA:00:00:00:00:01", "Firestick - Workout", "192.168.2.50") }, "test");

        await c.PostAsJsonAsync("/api/settings/dns-filter", new { enabled = true, clientLogPath = File_(), clientLogGateway = "firewalla" });
        var on = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogOn = true })).Content.ReadFromJsonAsync<JsonElement>();
        var rows = on.GetProperty("last").GetProperty("clients").EnumerateArray().Where(x => x.GetProperty("viaLog").GetBoolean()).ToList();
        Assert.Equal("Firestick - Workout", rows[0].GetProperty("name").GetString());       // the router's name for it
        Assert.NotEqual(JsonValueKind.Null, rows[0].GetProperty("hostId").ValueKind);
        Assert.Equal("AA:00:00:00:00:02", rows[1].GetProperty("name").GetString());         // nothing known: its MAC, as before
    }

    [Fact]
    public void A_folder_that_cannot_be_read_is_noted_but_the_live_file_is_still_read()
    {
        using var app = new BamfApp();
        File.WriteAllLines(File_(), new[] { Line(DateTimeOffset.UtcNow.AddMinutes(-1), "a.example.com", "AA:00:00:00:00:01", "192.168.2.50") });
        var clog = Follow(app, File_(), Path.Combine(_dir, "not-mounted"));
        Assert.Null(clog.Refresh());                                            // the live file is fine
        Assert.Contains("There is no folder at", clog.ArchiveError);
        Assert.Equal(1, clog.Index.Count);

        Directory.CreateDirectory(Path.Combine(_dir, "not-mounted"));
        Assert.Null(clog.Refresh());
        Assert.Null(clog.ArchiveError);                                         // fixed once it is there
    }

    [Fact]
    public void Following_another_file_starts_over_so_the_older_files_are_read_into_the_new_index()
    {
        using var app = new BamfApp();
        var now = DateTimeOffset.UtcNow;
        Gz(Arch("2026-12-23"), "dns.1.log.gz", now.AddMinutes(-10), Line(now.AddMinutes(-12), "a.example.com", "AA:00:00:00:00:01", "192.168.2.50"));
        File.WriteAllLines(File_(), new[] { Line(now.AddMinutes(-1), "b.example.com", "AA:00:00:00:00:02", "192.168.2.51") });
        File.WriteAllLines(File_("other.log"), new[] { Line(now.AddMinutes(-1), "c.example.com", "AA:00:00:00:00:03", "192.168.2.52") });
        var clog = Follow(app, File_(), Arch());
        clog.Refresh();
        Assert.Equal(2, clog.Index.Count);
        Follow(app, File_("other.log"), Arch());
        clog.Refresh();
        Assert.Equal(2, clog.Index.Count);                                      // the older file again, and the other file's line
    }

    [Fact]
    public async Task A_rotation_with_no_folder_of_older_files_is_said_on_the_card_and_with_one_it_is_not()
    {
        using var app = new BamfApp();
        var (r, store, f, b) = Set(app);
        File.WriteAllLines(File_(), Enumerable.Range(0, 5).Select(n => Line(b.AddSeconds(n), "one.example.com", "AA:00:00:00:00:01", "192.168.2.50")));
        f.Page = _ => Page(new[] { Row(b.AddMilliseconds(4), "one.example.com") }, null);
        var first = (await r.Refresh(default))!;
        Assert.False(first.Log!.Gaps);                                          // nothing has been replaced yet

        File.WriteAllLines(File_(), new[] { Line(b.AddSeconds(30), "one.example.com", "AA:00:00:00:00:01", "192.168.2.50") });   // a shorter file: the router started a new one
        f.Pages = 0;
        var second = (await r.Refresh(default))!;
        Assert.True(second.Log!.Gaps);

        store.SetSetting("dnsClientLogArchive", Arch());
        f.Pages = 0;
        var third = (await r.Refresh(default))!;
        Assert.False(third.Log!.Gaps);                                          // a folder is set: nothing to tell
        Assert.Null(third.Log.ArchiveError);
    }

    [Theory]
    [InlineData("/dns-archive", true)]
    [InlineData("/dns-archive/", true)]
    [InlineData("C:\\logs\\archive", true)]
    [InlineData("archive", false)]
    [InlineData("../archive", false)]
    [InlineData("", false)]
    public void Only_the_whole_path_of_a_folder_is_accepted(string path, bool ok)
    {
        var expected = ok && Path.IsPathRooted(path);
        Assert.Equal(expected, DnsClientLog.CheckFolder(path) is null);
    }

    [Fact]
    public void A_file_is_not_accepted_as_the_folder()
    {
        File.WriteAllText(File_("afile"), "x");
        Assert.Contains("is a file", DnsClientLog.CheckFolder(File_("afile")));
    }

    [Fact]
    public async Task The_folder_of_older_files_is_set_through_the_api_and_empty_forgets_it()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var (_, store, _, _) = Set(app, logOn: false);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogArchive = "archive" })).StatusCode);
        File.WriteAllText(File_("afile"), "x");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogArchive = File_("afile") })).StatusCode);
        Assert.Null(store.GetSetting("dnsClientLogArchive") is { Length: > 0 } s ? s : null);

        var saved = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogArchive = "/not/mounted/yet" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("/not/mounted/yet", saved.GetProperty("clientLog").GetProperty("archive").GetString());   // it may be mounted later
        var gone = await (await c.PostAsJsonAsync("/api/settings/dns-filter", new { clientLogArchive = "  " })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("", gone.GetProperty("clientLog").GetProperty("archive").GetString());
    }
}
