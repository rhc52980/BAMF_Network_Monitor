using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LanWatch.Api;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BAMF.Tests;

/// <summary>
/// Firewall events from syslog: reading the two syslog framings and the filter log of OPNsense and pfSense, and the listener that keeps what the firewall
/// BLOCKED that a device of yours sent: only from listed senders, grouped by device, destination and hour, alerted once, and only while switched on.
/// </summary>
[Collection("Endpoints")]
public class SyslogTests
{
    private const string Fw = "192.168.1.1";
    private const string Cam = "192.168.1.50";

    /// <summary>Half past this hour: close to now (the store prunes by the real clock) and away from an hour boundary.</summary>
    private static DateTimeOffset Now()
    {
        var n = DateTimeOffset.UtcNow;
        return new DateTimeOffset(n.Year, n.Month, n.Day, n.Hour, 30, 0, TimeSpan.Zero);
    }

    /// <summary>A line as OPNsense writes it: tcp, rule 83, interface igb1.</summary>
    private static string Filter(string action, string src, string dst, int dport = 443, string proto = "tcp") =>
        $"83,,,fe3fc26d1bf3af0a6d0c0c1dae4ad0ec,igb1,match,{action},in,4,0x0,,64,13425,0,DF,6,{proto},60,{src},{dst},51514,{dport},0,S,12345,,64240,,mss";

    private static byte[] Classic(string msg) => Encoding.UTF8.GetBytes($"<134>Dec 30 12:00:00 fw.lan filterlog[1234]: {msg}");
    private static byte[] Modern(string msg) => Encoding.UTF8.GetBytes($"<134>1 2026-12-30T12:00:00+00:00 fw.lan filterlog 1234 - [meta sequenceId=\"1\"] {msg}");

    private sealed class Rig : IDisposable
    {
        public readonly BamfApp App = new();
        public readonly HostStore Store;
        public readonly SyslogListener Listener;
        public readonly List<(string Title, string Detail, long? Host)> Sent = new();
        public readonly DateTimeOffset Now = SyslogTests.Now();

        public Rig(bool allow = true)
        {
            Store = App.Services.GetRequiredService<HostStore>();
            Listener = App.Services.GetRequiredService<SyslogListener>();
            Listener.Send = (t, d, h, _) => { Sent.Add((t, d, h)); return Task.CompletedTask; };
            if (allow) Store.SetSetting("syslogAllow", Fw);
        }

        public HostRecord Device(string mac, string ip, string name = "")
        {
            Store.UpsertSeen(mac, ip, name, "", "192.168.1.0/24");
            return Store.GetAll().Single(h => h.Mac == mac);
        }

        /// <summary>Sends datagrams from the firewall straight to the handler, without a socket.</summary>
        public async Task Receive(Func<string, byte[]> frame, params string[] lines)
        {
            await Listener.Reconcile();    // takes the list of senders from the settings
            foreach (var l in lines) Listener.Handle(IPAddress.Parse(Fw), frame(l), Now);
        }
        public Task Flush(TimeSpan? later = null) => Listener.Flush(Now + (later ?? TimeSpan.Zero), CancellationToken.None);
        public void Dispose() => App.Dispose();
    }

    private static int FreeUdpPort()
    {
        using var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)u.Client.LocalEndPoint!).Port;
    }

    // ---------- reading the lines ----------

    [Fact]
    public void The_older_syslog_framing_gives_the_program_and_its_message()
    {
        var m = Syslog.Parse("<134>Dec 30 12:00:00 fw.lan filterlog[1234]: 83,,,abc,igb1,match,block,in,4")!;
        Assert.Equal("filterlog", m.App);
        Assert.Equal("83,,,abc,igb1,match,block,in,4", m.Text);
        Assert.Equal("dhcpd", Syslog.Parse("<30>Dec  3 04:05:06 fw dhcpd: DHCPACK on 192.168.1.50 to aa:bb:cc:dd:ee:ff")!.App);
    }

    [Fact]
    public void The_newer_syslog_framing_is_read_with_or_without_structured_data()
    {
        var withData = Syslog.Parse("<134>1 2026-12-30T12:00:00+00:00 fw.lan filterlog 1234 - [meta sequenceId=\"1\" text=\"a ] b\"] 83,,,abc")!;
        Assert.Equal("filterlog", withData.App);
        Assert.Equal("83,,,abc", withData.Text);
        var without = Syslog.Parse("<134>1 2026-12-30T12:00:00Z fw.lan filterlog 1234 - - 83,,,abc")!;
        Assert.Equal("83,,,abc", without.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<x>not a priority")]
    [InlineData("<134>1 too short")]
    [InlineData("just words with no tag")]
    public void Something_that_is_not_syslog_is_not_read(string text) => Assert.Null(Syslog.Parse(text));

    [Fact]
    public void A_blocked_ipv4_packet_gives_who_sent_it_where_to_and_on_which_port()
    {
        var e = FilterLog.Parse(Filter("block", Cam, "203.0.113.9", 8883))!;
        Assert.Equal("block", e.Action);
        Assert.Equal(Cam, e.Src);
        Assert.Equal("203.0.113.9", e.Dst);
        Assert.Equal(8883, e.Port);
        Assert.Equal("tcp", e.Proto);
        Assert.Equal("igb1", e.Interface);
        Assert.Equal("in", e.Direction);
    }

    [Fact]
    public void A_blocked_ipv6_udp_packet_and_a_packet_with_no_port_are_read()
    {
        var v6 = FilterLog.Parse("12,,,abc,igb1,match,block,in,6,0x00,0x00000,64,UDP,17,200,fd00::50,2001:db8::1,5353,5353,200")!;
        Assert.Equal("fd00::50", v6.Src);
        Assert.Equal("2001:db8::1", v6.Dst);
        Assert.Equal(5353, v6.Port);
        Assert.Equal("udp", v6.Proto);
        var icmp = FilterLog.Parse("83,,,abc,igb1,match,reject,in,4,0x0,,64,1,0,none,1,icmp,84,192.168.1.50,203.0.113.9,request,1,2")!;
        Assert.Equal("icmp", icmp.Proto);
        Assert.Equal(0, icmp.Port);
        Assert.Equal("reject", icmp.Action);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1,2,3")]
    [InlineData("83,,,abc,igb1,match,block,in,5,0x0,,64,1,0,DF,6,tcp,60,192.168.1.50,203.0.113.9,1,2")]
    [InlineData("83,,,abc,igb1,match,block,in,4,0x0,,64,1,0,DF,6,tcp,60,not-an-address,203.0.113.9,1,2")]
    public void A_line_that_is_not_a_filter_log_entry_is_not_read(string text) => Assert.Null(FilterLog.Parse(text));

    // ---------- what the listener keeps ----------

    [Fact]
    public async Task Blocks_of_one_device_to_one_destination_in_one_hour_are_one_row_with_a_count()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam, "Garage camera");
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.9"), Filter("block", Cam, "203.0.113.9"), Filter("reject", Cam, "203.0.113.9"), Filter("block", Cam, "203.0.113.10"));
        await r.Flush();
        var rows = r.Store.GetSyslogBlocks(null, 10);
        Assert.Equal(2, rows.Count);
        var row = rows.Single(b => b.Dst == "203.0.113.9");
        Assert.Equal(3, row.Count);
        Assert.Equal(443, row.Port);
        Assert.Equal("tcp", row.Proto);
        Assert.Equal("AA:BB:CC:00:00:50", row.Mac);
        Assert.Contains("Garage camera", row.Device);
        Assert.Equal(4, r.Listener.Snapshot().Blocks);
    }

    [Fact]
    public async Task A_later_flush_in_the_same_hour_adds_to_the_row_and_does_not_start_a_second()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Receive(Modern, Filter("block", Cam, "203.0.113.9"));
        await r.Flush();
        await r.Receive(Modern, Filter("block", Cam, "203.0.113.9"), Filter("block", Cam, "203.0.113.9"));
        await r.Flush();
        var row = Assert.Single(r.Store.GetSyslogBlocks(null, 10));
        Assert.Equal(3, row.Count);
    }

    [Fact]
    public async Task A_block_of_a_packet_that_did_not_come_from_one_of_your_devices_is_counted_and_not_kept()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Receive(Classic, Filter("block", "198.51.100.77", "192.168.1.50", 22), Filter("block", "198.51.100.77", "192.168.1.50", 22));
        await r.Flush();
        Assert.Empty(r.Store.GetSyslogBlocks(null, 10));
        Assert.Equal(2, r.Listener.Snapshot().NoDevice);
    }

    [Fact]
    public async Task Allowed_packets_are_skipped_and_other_programs_are_kept_in_memory_for_teaching_BAMF()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Receive(Classic, Filter("pass", Cam, "203.0.113.9"));
        r.Listener.Handle(IPAddress.Parse(Fw), Encoding.UTF8.GetBytes("<30>Dec 30 12:00:00 fw dhcpd: DHCPACK on 192.168.1.50 to aa:bb:cc:dd:ee:ff"), r.Now);
        r.Listener.Handle(IPAddress.Parse(Fw), Encoding.UTF8.GetBytes("garbage"), r.Now);
        await r.Flush();
        var s = r.Listener.Snapshot();
        Assert.Equal(1, s.Passed);
        Assert.Equal(2, s.NotUnderstood);
        Assert.Equal(2, s.Unrecognised.Count);
        Assert.Contains("DHCPACK", s.Unrecognised.Single(o => o.Text.Contains("dhcpd")).Text);
        Assert.Empty(r.Store.GetSyslogBlocks(null, 10));
    }

    [Fact]
    public async Task Only_the_last_fifty_lines_that_were_not_understood_are_held_and_a_long_one_is_cut()
    {
        using var r = new Rig();
        await r.Listener.Reconcile();
        for (var i = 0; i < 80; i++) r.Listener.Handle(IPAddress.Parse(Fw), Encoding.UTF8.GetBytes($"<30>Dec 30 12:00:00 fw dhcpd: lease {i} " + new string('x', 600)), r.Now);
        var s = r.Listener.Snapshot();
        Assert.Equal(80, s.NotUnderstood);
        Assert.Equal(SyslogListener.RecentLines, s.Unrecognised.Count);
        Assert.Contains("lease 79", s.Unrecognised[0].Text);          // newest first
        Assert.All(s.Unrecognised, o => Assert.True(o.Text.Length <= 300));
    }

    [Fact]
    public async Task A_sender_that_is_not_listed_is_counted_and_dropped_unread()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Listener.Reconcile();
        r.Listener.Handle(IPAddress.Parse("192.168.1.99"), Classic(Filter("block", Cam, "203.0.113.9")), r.Now);
        r.Listener.Handle(IPAddress.Parse("192.168.1.99").MapToIPv6(), Classic(Filter("block", Cam, "203.0.113.9")), r.Now);
        await r.Flush();
        var s = r.Listener.Snapshot();
        Assert.Equal(2, s.Refused);
        Assert.Equal("192.168.1.99", s.LastRefused);
        Assert.Equal(0, s.Received);
        Assert.Empty(r.Store.GetSyslogBlocks(null, 10));
    }

    [Fact]
    public async Task With_no_sender_listed_everything_is_refused()
    {
        using var r = new Rig(allow: false);
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.9"));
        await r.Flush();
        Assert.Equal(1, r.Listener.Snapshot().Refused);
        Assert.Empty(r.Store.GetSyslogBlocks(null, 10));
    }

    [Fact]
    public async Task More_than_a_thousand_lines_in_one_second_are_not_all_read()
    {
        using var r = new Rig();
        await r.Receive(Classic, Enumerable.Range(0, SyslogListener.MostLinesPerSecond + 5).Select(_ => Filter("pass", Cam, "203.0.113.9")).ToArray());
        var s = r.Listener.Snapshot();
        Assert.Equal(SyslogListener.MostLinesPerSecond, s.Received);
        Assert.Equal(5, s.RateLimited);
    }

    [Fact]
    public async Task Too_many_different_blocks_at_once_are_counted_and_the_rest_are_not_held()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Listener.Reconcile();
        // One second apart, so the rate limit does not get in the way.
        for (var i = 0; i < SyslogListener.MostKeys + 3; i++)
            r.Listener.Handle(IPAddress.Parse(Fw), Classic(Filter("block", Cam, $"10.{i / 65025}.{i / 255 % 255}.{i % 255 + 1}")), r.Now.AddSeconds(i));
        Assert.Equal(3, r.Listener.Snapshot().Overflow);
    }

    [Fact]
    public async Task A_device_you_ignore_is_not_recorded()
    {
        using var r = new Rig();
        var h = r.Device("AA:BB:CC:00:00:50", Cam);
        r.Store.SetIgnored(h.Id, true);
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.9"));
        await r.Flush();
        Assert.Empty(r.Store.GetSyslogBlocks(null, 10));
    }

    // ---------- alerts ----------

    [Fact]
    public async Task Alerts_are_off_until_switched_on()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.9"));
        await r.Flush();
        Assert.Empty(r.Sent);
        Assert.Single(r.Store.GetSyslogBlocks(null, 10));
    }

    [Fact]
    public async Task A_block_alerts_once_for_a_device_and_destination_and_again_after_the_wait()
    {
        using var r = new Rig();
        r.Store.SetSetting("syslogAlertBlocks", "true");
        var h = r.Device("AA:BB:CC:00:00:50", Cam, "Garage camera");
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.9"), Filter("block", Cam, "203.0.113.9"));
        await r.Flush();
        var sent = Assert.Single(r.Sent);
        Assert.Contains("was blocked from reaching 203.0.113.9", sent.Title);
        Assert.Contains("a firewall rule stopped it", sent.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(h.Id, sent.Host);

        r.Sent.Clear();
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.9"));
        await r.Flush(TimeSpan.FromHours(1));
        Assert.Empty(r.Sent);                                     // inside the wait
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.10"));
        await r.Flush(TimeSpan.FromHours(1));
        Assert.Single(r.Sent);                                    // a different destination is news

        r.Sent.Clear();
        r.Listener.Handle(IPAddress.Parse(Fw), Classic(Filter("block", Cam, "203.0.113.9")), r.Now.AddHours(7));
        await r.Listener.Flush(r.Now.AddHours(7), CancellationToken.None);
        Assert.Single(r.Sent);                                    // after the wait
    }

    [Fact]
    public async Task A_snoozed_device_is_recorded_and_not_alerted()
    {
        using var r = new Rig();
        r.Store.SetSetting("syslogAlertBlocks", "true");
        var h = r.Device("AA:BB:CC:00:00:50", Cam);
        r.Store.SnoozeHost(h.Id, DateTime.UtcNow.AddHours(2), false);
        await r.Receive(Classic, Filter("block", Cam, "203.0.113.9"));
        await r.Flush();
        Assert.Empty(r.Sent);
        Assert.Single(r.Store.GetSyslogBlocks(null, 10));
    }

    [Fact]
    public async Task Many_new_blocks_at_once_are_sent_as_a_few_alerts_and_a_summary()
    {
        using var r = new Rig();
        r.Store.SetSetting("syslogAlertBlocks", "true");
        r.Device("AA:BB:CC:00:00:50", Cam);
        await r.Receive(Classic, Enumerable.Range(1, 9).Select(i => Filter("block", Cam, $"203.0.113.{i}")).ToArray());
        await r.Flush();
        Assert.Equal(SyslogListener.MostAlertsPerRound + 1, r.Sent.Count);
        Assert.Contains("4 more firewall blocks", r.Sent.Last().Title);
    }

    // ---------- the store ----------

    [Fact]
    public async Task The_summary_names_each_device_with_its_busiest_destinations_and_old_rows_are_pruned()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam, "Garage camera");
        r.Device("AA:BB:CC:00:00:51", "192.168.1.51", "Doorbell");
        var lines = new List<string>();
        for (var i = 1; i <= 7; i++) lines.AddRange(Enumerable.Repeat(Filter("block", Cam, $"203.0.113.{i}"), i));
        lines.Add(Filter("block", "192.168.1.51", "203.0.113.1"));
        await r.Receive(Classic, lines.ToArray());
        await r.Flush();

        var all = r.Store.SyslogSummary(DateTime.UtcNow.AddDays(-1));
        Assert.Equal(2, all.Count);
        var cam = all[0];
        Assert.Contains("Garage camera", cam.Device);
        Assert.Equal(28, cam.Count);
        Assert.Equal(5, cam.Top.Count);
        Assert.Equal("203.0.113.7", cam.Top[0].Dst);
        Assert.Equal(7, cam.Top[0].Count);

        Assert.Single(r.Store.GetSyslogBlocks("AA:BB:CC:00:00:51", 10));
        r.Store.PruneSyslogBlocks(DateTime.UtcNow.AddDays(1));
        Assert.Empty(r.Store.GetSyslogBlocks(null, 10));
    }

    // ---------- the port ----------

    [Fact]
    public async Task It_listens_only_while_switched_on_takes_a_real_datagram_and_lets_go_of_the_port_when_switched_off()
    {
        using var r = new Rig();
        r.Device("AA:BB:CC:00:00:50", Cam);
        r.Store.SetSetting("syslogAllow", "127.0.0.1");
        var port = FreeUdpPort();
        r.Store.SetSetting("syslogPort", port.ToString());

        await r.Listener.Reconcile();
        Assert.False(r.Listener.Snapshot().Listening);                 // off by default: nothing is open
        r.Store.SetSetting("syslogOn", "true");
        await r.Listener.Reconcile();
        var on = r.Listener.Snapshot();
        Assert.True(on.Listening);
        Assert.Null(on.Error);

        using (var sender = new UdpClient())
        {
            var bytes = Classic(Filter("block", Cam, "203.0.113.9"));
            await sender.SendAsync(bytes, bytes.Length, "127.0.0.1", port);
        }
        for (var i = 0; i < 100 && r.Listener.Snapshot().Received == 0; i++) await Task.Delay(50);
        Assert.Equal(1, r.Listener.Snapshot().Received);
        await r.Listener.Flush(DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Single(r.Store.GetSyslogBlocks(null, 10));

        r.Store.SetSetting("syslogOn", "false");
        await r.Listener.Reconcile();
        var off = r.Listener.Snapshot();
        Assert.False(off.Listening);
        Assert.Equal(0, off.Received);                                  // counts and held lines are forgotten
        Assert.Empty(off.Unrecognised);
        using var again = new UdpClient(new IPEndPoint(IPAddress.Any, port));   // the port was let go of
    }

    [Fact]
    public async Task A_port_that_something_else_is_using_is_reported_in_words_and_nothing_listens()
    {
        using var r = new Rig();
        using var taken = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        var port = ((IPEndPoint)taken.Client.LocalEndPoint!).Port;
        r.Store.SetSetting("syslogPort", port.ToString());
        r.Store.SetSetting("syslogOn", "true");
        await r.Listener.Reconcile();
        var s = r.Listener.Snapshot();
        Assert.False(s.Listening);
        Assert.Contains("already in use", s.Error);
        Assert.Contains("Choose another port", s.Error);
    }

    private sealed class CountingLog : ILogger<SyslogListener>
    {
        public int Warnings;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning) Warnings++;
        }
    }

    [Fact]
    public async Task A_taken_port_is_logged_once_not_every_retry_and_listening_starts_when_it_is_free_again()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var log = new CountingLog();
        var listener = new SyslogListener(store, app.Services.GetRequiredService<ScannerService>(), log);
        var taken = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        var port = ((IPEndPoint)taken.Client.LocalEndPoint!).Port;
        store.SetSetting("syslogPort", port.ToString());
        store.SetSetting("syslogOn", "true");
        for (var i = 0; i < 4; i++) await listener.Reconcile();     // what the 5-second loop does
        Assert.False(listener.Snapshot().Listening);
        Assert.Equal(1, log.Warnings);

        taken.Close();
        await listener.Reconcile();
        Assert.True(listener.Snapshot().Listening);
        Assert.Null(listener.Snapshot().Error);
        store.SetSetting("syslogOn", "false");
        await listener.Reconcile();
    }

    // ---------- the settings ----------

    [Theory]
    [InlineData("192.168.1.1", "192.168.1.1")]
    [InlineData("192.168.1.1, 192.168.1.1\n10.0.0.1;10.0.0.2 ", "192.168.1.1|10.0.0.1|10.0.0.2")]
    [InlineData("", "")]
    public void Sender_addresses_are_cleaned_and_duplicates_dropped(string text, string expected)
    {
        Assert.Null(SyslogEndpoints.CleanAllow(text, out var list));
        Assert.Equal(expected, string.Join("|", list));
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("fe80::1")]
    [InlineData("256.1.1.1")]
    [InlineData("1")]
    [InlineData("192.168.1.0/24")]
    public void Anything_that_is_not_a_plain_ipv4_address_is_refused_with_a_reason(string text)
    {
        var bad = SyslogEndpoints.CleanAllow(text, out _);
        Assert.NotNull(bad);
        Assert.Contains("isn't an IPv4 address", bad);
    }

    [Fact]
    public void At_most_twenty_senders_are_accepted()
    {
        Assert.Null(SyslogEndpoints.CleanAllow(string.Join(" ", Enumerable.Range(1, 20).Select(i => "10.0.0." + i)), out _));
        Assert.Contains("at most 20", SyslogEndpoints.CleanAllow(string.Join(" ", Enumerable.Range(1, 21).Select(i => "10.0.0." + i)), out _));
    }

    [Fact]
    public async Task The_switch_and_settings_round_trip_through_the_api_and_the_answer_says_whether_the_port_opened()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var d = await c.GetFromJsonAsync<JsonElement>("/api/syslog");
        Assert.False(d.GetProperty("enabled").GetBoolean());
        Assert.False(d.GetProperty("listening").GetBoolean());
        Assert.Equal(SyslogListener.DefaultPort, d.GetProperty("port").GetInt32());
        Assert.Equal(0, d.GetProperty("allow").GetArrayLength());
        Assert.False(d.GetProperty("alertBlocks").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/syslog", new { port = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/syslog", new { port = 70000 })).StatusCode);
        var bad = await c.PostAsJsonAsync("/api/settings/syslog", new { allow = "banana" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("isn't an IPv4 address", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var port = FreeUdpPort();
        var saved = await (await c.PostAsJsonAsync("/api/settings/syslog", new { port, allow = "192.168.1.1, 192.168.1.1\n10.0.0.1", alertBlocks = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(port, saved.GetProperty("port").GetInt32());
        Assert.Equal(2, saved.GetProperty("allow").GetArrayLength());
        Assert.True(saved.GetProperty("alertBlocks").GetBoolean());
        Assert.False(saved.GetProperty("enabled").GetBoolean());
        Assert.False(saved.GetProperty("listening").GetBoolean());

        var on = await (await c.PostAsJsonAsync("/api/settings/syslog", new { enabled = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(on.GetProperty("enabled").GetBoolean());
        Assert.True(on.GetProperty("listening").GetBoolean());
        Assert.Equal(2, on.GetProperty("allow").GetArrayLength());       // a partial update keeps the rest

        var off = await (await c.PostAsJsonAsync("/api/settings/syslog", new { enabled = false })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(off.GetProperty("listening").GetBoolean());
    }

    [Fact]
    public async Task The_blocks_and_the_summary_are_served_per_device()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var listener = app.Services.GetRequiredService<SyslogListener>();
        listener.Send = (_, _, _, _) => Task.CompletedTask;
        store.SetSetting("syslogAllow", Fw);
        store.UpsertSeen("AA:BB:CC:00:00:50", Cam, "Garage camera", "", "192.168.1.0/24");
        await listener.Reconcile();
        var now = Now();
        listener.Handle(IPAddress.Parse(Fw), Classic(Filter("block", Cam, "203.0.113.9", 8883)), now);
        await listener.Flush(now, CancellationToken.None);

        var c = app.Client();
        var blocks = await c.GetFromJsonAsync<JsonElement>("/api/syslog/blocks?device=AA:BB:CC:00:00:50");
        Assert.Equal(1, blocks.GetArrayLength());
        Assert.Equal(8883, blocks[0].GetProperty("port").GetInt32());
        Assert.Equal(0, (await c.GetFromJsonAsync<JsonElement>("/api/syslog/blocks?device=AA:BB:CC:00:00:99")).GetArrayLength());

        var sum = await c.GetFromJsonAsync<JsonElement>("/api/syslog/summary?hours=24");
        var dev = Assert.Single(sum.GetProperty("devices").EnumerateArray());
        Assert.Equal(1, dev.GetProperty("blocks").GetInt32());
        Assert.Equal("203.0.113.9", dev.GetProperty("top")[0].GetProperty("dst").GetString());
        var state = await c.GetFromJsonAsync<JsonElement>("/api/syslog");
        Assert.Equal(1, state.GetProperty("recent").GetArrayLength());
    }
}
