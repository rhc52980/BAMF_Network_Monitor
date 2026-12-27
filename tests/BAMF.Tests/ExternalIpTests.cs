using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// The home's public address, learned from the speed test and the GreyNoise check: which answers are
/// taken as an address, how a change is told from a confirmation, and that /api/wan carries it.
/// </summary>
public class ExternalIpTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bamf-extip-" + Guid.NewGuid().ToString("N"));

    public ExternalIpTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private HostStore Store() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Bamf:DatabasePath"] = Path.Combine(_dir, "bamf.db"),
    }).Build());

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("203.0.113.9", true)]
    [InlineData("100.64.1.2", true)]            // a shared (carrier-grade NAT) address is still the one the internet sees
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("192.168.1.20", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.32.0.1", true)]            // just outside 172.16/12
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.3.4", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.251", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    public void Only_a_public_address_counts(string text, bool public_)
    {
        Assert.Equal(public_, HostStore.IsPublicAddress(IPAddress.Parse(text)));
        var store = Store();
        store.RecordExternalIp(text, "speedtest");
        Assert.Equal(public_, store.GetExternalIp() is not null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("1.2.3")]
    public void Anything_else_is_ignored(string? text)
    {
        var store = Store();
        Assert.False(store.RecordExternalIp(text, "greynoise"));
        Assert.Null(store.GetExternalIp());
    }

    [Fact]
    public void The_first_address_is_noted_without_being_a_change()
    {
        var store = Store();
        Assert.False(store.RecordExternalIp("203.0.113.9", "speedtest", new DateTime(2026, 10, 1, 4, 10, 0, DateTimeKind.Utc)));
        var ip = store.GetExternalIp()!;
        Assert.Equal("203.0.113.9", ip.Ip);
        Assert.Equal("speedtest", ip.Source);
        Assert.Equal(ip.At, ip.Since);
        Assert.Null(ip.Previous);
        Assert.Null(ip.ChangedAt);
    }

    [Fact]
    public void The_same_address_again_is_a_confirmation_and_keeps_its_age()
    {
        var store = Store();
        var first = new DateTime(2026, 10, 1, 4, 10, 0, DateTimeKind.Utc);
        var later = first.AddDays(3);
        store.RecordExternalIp("203.0.113.9", "speedtest", first);
        Assert.False(store.RecordExternalIp("203.0.113.9", "greynoise", later));
        var ip = store.GetExternalIp()!;
        Assert.Equal("greynoise", ip.Source);                              // the newest check is the one named
        Assert.Equal(later.ToString("o"), ip.At);
        Assert.Equal(first.ToString("o"), ip.Since);
        Assert.Null(ip.Previous);
    }

    [Fact]
    public void A_different_address_is_a_change_and_remembers_the_old_one()
    {
        var store = Store();
        var first = new DateTime(2026, 10, 1, 4, 10, 0, DateTimeKind.Utc);
        var later = first.AddDays(9);
        store.RecordExternalIp("203.0.113.9", "speedtest", first);
        Assert.True(store.RecordExternalIp("198.51.100.77", "speedtest", later));
        var ip = store.GetExternalIp()!;
        Assert.Equal("198.51.100.77", ip.Ip);
        Assert.Equal("203.0.113.9", ip.Previous);
        Assert.Equal(later.ToString("o"), ip.Since);
        Assert.Equal(later.ToString("o"), ip.ChangedAt);
    }

    [Fact]
    public void A_bad_answer_doesnt_wipe_the_address_already_known()
    {
        var store = Store();
        store.RecordExternalIp("203.0.113.9", "speedtest");
        store.RecordExternalIp("192.168.1.1", "greynoise");
        store.RecordExternalIp("junk", "speedtest");
        Assert.Equal("203.0.113.9", store.GetExternalIp()!.Ip);
    }

    [Fact]
    public async Task The_internet_watchs_answer_carries_the_address()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var empty = await c.GetFromJsonAsync<JsonElement>("/api/wan");
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("externalIp").ValueKind);

        app.Services.GetRequiredService<HostStore>().RecordExternalIp("203.0.113.9", "speedtest");
        var known = (await c.GetFromJsonAsync<JsonElement>("/api/wan")).GetProperty("externalIp");
        Assert.Equal("203.0.113.9", known.GetProperty("ip").GetString());
        Assert.Equal("speedtest", known.GetProperty("source").GetString());
    }

    // ---------- the history of addresses ----------

    private static readonly DateTime H0 = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Every_address_is_kept_with_when_it_was_first_and_last_seen_and_the_same_address_is_one_row()
    {
        var store = Store();
        Assert.Empty(store.GetExternalIpHistory().Rows);
        store.RecordExternalIp("203.0.113.1", "speedtest", H0);
        store.RecordExternalIp("203.0.113.1", "watch", H0.AddHours(2));
        store.RecordExternalIp("192.168.1.1", "watch", H0.AddHours(3));             // not a public address: not a row, not a change
        store.RecordExternalIp("203.0.113.2", "watch", H0.AddHours(5));
        store.RecordExternalIp("203.0.113.2", "watch", H0.AddHours(6));
        var h = store.GetExternalIpHistory(H0.AddHours(10));
        Assert.Equal(new[] { "203.0.113.2", "203.0.113.1" }, h.Rows.Select(r => r.Ip));                // newest first
        Assert.True(h.Rows[0].Current); Assert.False(h.Rows[1].Current);
        Assert.Equal(H0.AddHours(5).ToString("o"), h.Rows[0].FirstSeen);
        Assert.Equal(H0.AddHours(6).ToString("o"), h.Rows[0].LastSeen);
        Assert.Equal(H0.ToString("o"), h.TrackedSince);
    }

    [Fact]
    public void Both_durations_are_there_observed_is_first_to_last_seen_and_in_use_runs_until_the_next_address_or_now()
    {
        var store = Store();
        store.RecordExternalIp("203.0.113.1", "watch", H0);
        store.RecordExternalIp("203.0.113.1", "watch", H0.AddHours(2));
        store.RecordExternalIp("203.0.113.2", "watch", H0.AddHours(5));
        store.RecordExternalIp("203.0.113.2", "watch", H0.AddHours(6));
        var h = store.GetExternalIpHistory(H0.AddHours(10));
        var now = h.Rows[0]; var was = h.Rows[1];
        Assert.Equal((1.0, 5.0), (now.ObservedHours, now.InUseHours));        // seen for an hour; in use since five hours in, so five hours so far
        Assert.Equal((2.0, 5.0), (was.ObservedHours, was.InUseHours));        // seen for two hours; stood until the next one turned up at five
        Assert.True(was.InUseHours >= was.ObservedHours, "in use can only be as long or longer");
    }

    [Fact]
    public void Changes_are_counted_over_30_90_180_and_365_days_and_the_first_address_is_not_a_change()
    {
        var store = Store();
        var now = H0.AddDays(500);
        store.RecordExternalIp("203.0.113.1", "watch", now.AddDays(-480));       // the first: not a change
        store.RecordExternalIp("203.0.113.2", "watch", now.AddDays(-400));       // older than a year
        store.RecordExternalIp("203.0.113.3", "watch", now.AddDays(-200));
        store.RecordExternalIp("203.0.113.4", "watch", now.AddDays(-60));
        store.RecordExternalIp("203.0.113.5", "watch", now.AddDays(-10));
        store.RecordExternalIp("203.0.113.1", "watch", now.AddDays(-2));         // back to an old address is still a change
        var h = store.GetExternalIpHistory(now);
        Assert.Equal((2, 3, 3, 4), (h.Changes30, h.Changes90, h.Changes180, h.Changes365));
        Assert.Equal(6, h.Rows.Count);
    }

    [Fact]
    public void A_server_that_knew_its_address_before_there_was_a_history_starts_it_from_that_address()
    {
        var store = Store();
        store.RecordExternalIp("203.0.113.1", "speedtest", H0);
        store.RecordExternalIp("203.0.113.1", "speedtest", H0.AddHours(4));
        var was = store.GetExternalIp()!;
        // As it was before the table: the address is known, the table is empty.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Path.Combine(_dir, "bamf.db")))
        {
            conn.Open();
            using var cmd = conn.CreateCommand(); cmd.CommandText = "DELETE FROM external_ip_history"; cmd.ExecuteNonQuery();
        }
        var again = Store();       // starting up seeds it
        var seeded = again.GetExternalIpHistory(H0.AddHours(10)).Rows;
        var row = Assert.Single(seeded);
        Assert.Equal(("203.0.113.1", was.Since, was.At), (row.Ip, row.FirstSeen, row.LastSeen));
        // And if it is still empty when a change comes (the seed was missed), what was known is not lost.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Path.Combine(_dir, "bamf.db")))
        {
            conn.Open();
            using var cmd = conn.CreateCommand(); cmd.CommandText = "DELETE FROM external_ip_history"; cmd.ExecuteNonQuery();
        }
        again.RecordExternalIp("203.0.113.2", "watch", H0.AddHours(8));
        Assert.Equal(new[] { "203.0.113.2", "203.0.113.1" }, again.GetExternalIpHistory(H0.AddHours(10)).Rows.Select(r => r.Ip));
    }

    [Fact]
    public async Task The_history_comes_from_the_api_and_as_a_csv_oldest_first()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var store = app.Services.GetRequiredService<HostStore>();
        store.RecordExternalIp("203.0.113.1", "watch", DateTime.UtcNow.AddDays(-40));
        store.RecordExternalIp("203.0.113.2", "watch", DateTime.UtcNow.AddDays(-5));
        var d = await c.GetFromJsonAsync<JsonElement>("/api/externalip/history");
        var rows = d.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(new[] { "203.0.113.2", "203.0.113.1" }, rows.Select(r => r.GetProperty("ip").GetString()));
        Assert.True(rows[0].GetProperty("current").GetBoolean());
        Assert.InRange(rows[1].GetProperty("inUseHours").GetDouble(), 34 * 24 - 1, 36 * 24 + 1);       // stood about 35 days until the next one
        Assert.Equal(1, d.GetProperty("changes").GetProperty("d30").GetInt32());
        Assert.Equal(1, d.GetProperty("changes").GetProperty("d365").GetInt32());

        var res = await c.GetAsync("/api/externalip/history/export");
        Assert.Equal("text/csv", res.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("bamf-public-ip-history-", res.Content.Headers.ContentDisposition!.FileName);
        var lines = System.Text.Encoding.UTF8.GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Address,First seen (UTC),Last seen (UTC),Observed for (hours),In use until the next address (hours),Current", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("203.0.113.1,", lines[1]);                 // oldest first, like a log
        Assert.EndsWith(",no", lines[1]); Assert.EndsWith(",yes", lines[2]);
    }

    [Theory]
    [InlineData(null, 15)]
    [InlineData("", 15)]
    [InlineData("junk", 15)]
    [InlineData("7", 15)]               // not one of the choices: today's behaviour
    [InlineData("15", 15)]
    [InlineData("30", 30)]
    [InlineData("60", 60)]
    [InlineData("360", 360)]
    [InlineData("720", 720)]
    [InlineData("1440", 1440)]
    [InlineData("2880", 15)]
    public void The_interval_is_one_of_the_choices_and_anything_else_is_fifteen_minutes(string? saved, int minutes) =>
        Assert.Equal(minutes, PublicAddressWatch.MinutesFrom(saved));

    [Fact]
    public void It_is_time_to_ask_when_it_never_has_or_the_interval_has_passed()
    {
        var t = H0;
        Assert.True(PublicAddressWatch.Due(null, t, 1440));
        Assert.False(PublicAddressWatch.Due(t, t.AddMinutes(14), 15));
        Assert.True(PublicAddressWatch.Due(t, t.AddMinutes(15), 15));
        Assert.False(PublicAddressWatch.Due(t, t.AddHours(23), 1440));
        Assert.True(PublicAddressWatch.Due(t, t.AddHours(24), 1440));
        Assert.True(PublicAddressWatch.Due(t, t.AddHours(24), 15), "a shorter interval chosen later asks at once");
    }

    [Fact]
    public async Task The_interval_is_saved_on_its_own_without_switching_the_watch_and_a_bad_one_is_refused()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var watch = app.Services.GetRequiredService<PublicAddressWatch>();
        Assert.Equal(15, watch.Minutes);
        Assert.Equal(15, (await c.GetFromJsonAsync<JsonElement>("/api/settings")).GetProperty("editable").GetProperty("addressWatchMinutes").GetInt32());

        var res = await c.PostAsJsonAsync("/api/settings/address-watch", new { minutes = 1440 });
        var d = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((1440, false), (d.GetProperty("minutes").GetInt32(), d.GetProperty("enabled").GetBoolean()));      // saved; the watch is not switched on by it
        Assert.Equal(1440, watch.Minutes);
        Assert.Equal(1440, (await c.GetFromJsonAsync<JsonElement>("/api/settings")).GetProperty("editable").GetProperty("addressWatchMinutes").GetInt32());

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/settings/address-watch", new { minutes = 7 })).StatusCode);
        Assert.Equal(1440, watch.Minutes);

        // The switch alone leaves the interval as chosen, and the interval is carried with the other portable settings.
        await c.PostAsJsonAsync("/api/settings/address-watch", new { enabled = false });
        Assert.Equal(1440, watch.Minutes);
        Assert.Contains("addressWatchMinutes", HostStore.TransferKeys);
    }
}
