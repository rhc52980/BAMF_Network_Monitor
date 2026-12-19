using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>Address ranges: named stretches of a network's addresses, kept only while switched on, each device placed in one, how full each is, the next free address, the devices out of place, and the DHCP pool shared with the pool check.</summary>
[Collection("Endpoints")]
public class AddressRangesTests
{
    private const string Net = "192.168.1.0/24";

    private static AddressRanges.Range R(string kind, string start, string end, string name = "", string net = Net, string id = "") => new(id, net, name, start, end, kind);

    private static object Body(string kind, string start, string end, string name = "", string net = Net) => new { network = net, name, kind, start, end };

    private static long Add(HostStore store, int last, string name = "", bool known = false)
    {
        var mac = $"ee:00:00:00:01:{last:x2}";
        store.UpsertSeen(mac, $"192.168.1.{last}", name == "" ? "dev" + last : name, "Acme", Net);
        var id = store.GetAll().Single(h => h.Mac == mac).Id;
        if (known) store.SetKnown(id, true);
        return id;
    }

    // ---------------------------------------------------------------- what is accepted

    [Fact]
    public void A_range_can_be_given_as_the_last_part_of_the_address_or_in_full()
    {
        var (list, error) = AddressRanges.Clean(new[] { R("infrastructure", "1", "9", "Gear"), R("dhcp", "192.168.1.10", "200"), R("static", "201", "240") });
        Assert.Null(error);
        Assert.Equal(("192.168.1.1", "192.168.1.9", "Gear"), (list![0].Start, list[0].End, list[0].Name));
        Assert.Equal(("192.168.1.10", "192.168.1.200", "DHCP pool"), (list[1].Start, list[1].End, list[1].Name));     // no name: the kind's
        Assert.Equal("192.168.1.240", list[2].End);
        Assert.All(list, r => Assert.NotEqual("", r.Id));
    }

    [Fact]
    public void Ranges_that_cannot_be_kept_are_refused_with_the_reason()
    {
        string? Why(params AddressRanges.Range[] rs) => AddressRanges.Clean(rs).Error;
        Assert.NotNull(Why(R("static", "240", "201")));                                         // backwards
        Assert.NotNull(Why(R("static", "10", "300")));                                          // outside the network
        Assert.NotNull(Why(R("static", "192.168.2.5", "192.168.2.9")));
        Assert.NotNull(Why(R("static", "ten", "20")));
        Assert.NotNull(Why(R("mystery", "1", "9")));                                            // not a kind
        Assert.NotNull(Why(R("static", "1", "9", net: "8.8.8.0/24")));                          // not a private network
        Assert.Contains("overlap", Why(R("static", "1", "20"), R("infrastructure", "20", "30"))!);
        Assert.NotNull(Why(R("dhcp", "1", "9"), R("dhcp", "20", "30")));                       // one pool a network
        Assert.Null(Why(R("dhcp", "1", "9"), R("dhcp", "1", "9", net: "192.168.2.0/24")));      // each network has its own
        Assert.NotNull(AddressRanges.Clean(Enumerable.Range(0, 65).Select(i => R("custom", "1", "1", net: $"10.{i}.0.0/24"))).Error);
    }

    // ---------------------------------------------------------------- how full, and what is free

    [Fact]
    public void A_range_counts_what_is_in_it_and_names_the_next_free_address()
    {
        var hosts = new List<HostRecord>();
        HostRecord H(int last, bool online = true, string seen = "2026-12-12T00:00:00Z") =>
            new(last, $"aa:{last:x2}", $"192.168.1.{last}", "", "", "", Net, online, true, false, false, false, "", seen, seen, "", "", "", "");
        hosts.AddRange(new[] { H(201), H(202, online: false), H(204), H(10), H(11, online: false, seen: "2020-01-01T00:00:00Z"), H(250) });
        var (list, _) = AddressRanges.Clean(new[] { R("dhcp", "10", "200"), R("static", "201", "240"), R("unreserved", "241", "255") });
        var now = DateTime.Parse("2026-12-12T12:00:00Z").ToUniversalTime();
        var u = AddressRanges.Measure(list!.Select(r => new AddressRanges.Effective(r, "you", false)), hosts, now);

        var pool = u.Single(x => x.Effective.Range.Kind == "dhcp");
        Assert.Equal((191, 1, null), (pool.Size, pool.Used, pool.NextFree));                       // a pool has no "next free": the router chooses. Only device 10 holds a lease; 11 went long ago
        var fixedRange = u.Single(x => x.Effective.Range.Kind == "static");
        Assert.Equal((40, 3, 2), (fixedRange.Size, fixedRange.Used, fixedRange.Online));          // the offline static host still has its address
        Assert.Equal("192.168.1.203", fixedRange.NextFree);                                       // 201 and 202 taken, 203 is free
        var rest = u.Single(x => x.Effective.Range.Kind == "unreserved");
        Assert.Equal(14, rest.Size);                                                              // .255 is the broadcast address
        Assert.Equal(("192.168.1.241", 1), (rest.NextFree, rest.Used));
    }

    // ---------------------------------------------------------------- off by default

    [Fact]
    public async Task It_is_off_until_switched_on_and_off_sends_no_range_with_a_device()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        Add(store, 205, "box");
        var c = app.Client();
        var hosts = await c.GetFromJsonAsync<JsonElement>("/api/hosts");
        Assert.False(hosts.GetProperty("rangesEnabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, hosts.GetProperty("hosts")[0].GetProperty("range").ValueKind);

        // Ranges can be saved while it is off, and are kept, but nothing uses them.
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/ranges", new { ranges = new[] { Body("static", "201", "240") } })).StatusCode);
        var off = await c.GetFromJsonAsync<JsonElement>("/api/ranges");
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Equal(1, off.GetProperty("stored").GetArrayLength());
        Assert.Equal(0, off.GetProperty("ranges").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, (await c.GetFromJsonAsync<JsonElement>("/api/hosts")).GetProperty("hosts")[0].GetProperty("range").ValueKind);
    }

    [Fact]
    public async Task A_bad_range_is_refused_and_the_ones_kept_do_not_change()
    {
        using var app = new BamfApp();
        var c = app.Client();
        await c.PostAsJsonAsync("/api/settings/ranges", new { ranges = new[] { Body("static", "201", "240") } });
        var bad = await c.PostAsJsonAsync("/api/settings/ranges", new { ranges = new[] { Body("static", "201", "240"), Body("custom", "230", "250") } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("overlap", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(1, (await c.GetFromJsonAsync<JsonElement>("/api/ranges")).GetProperty("stored").GetArrayLength());
    }

    // ---------------------------------------------------------------- on

    [Fact]
    public async Task A_device_is_placed_in_its_range_and_the_range_says_how_full_it_is()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        Add(store, 205, "printer"); Add(store, 50, "phone");
        var c = app.Client();
        await c.PostAsJsonAsync("/api/settings/ranges", new
        {
            enabled = true,
            ranges = new[] { Body("infrastructure", "1", "9", "Gear"), Body("dhcp", "10", "200", "Pool"), Body("static", "201", "240", "Servers"), Body("unreserved", "241", "254", "Spare") },
        });
        var hosts = (await c.GetFromJsonAsync<JsonElement>("/api/hosts")).GetProperty("hosts").EnumerateArray().ToList();
        var printer = hosts.Single(h => h.GetProperty("ip").GetString() == "192.168.1.205").GetProperty("range");
        Assert.Equal(("Servers", "static"), (printer.GetProperty("name").GetString(), printer.GetProperty("kind").GetString()));
        Assert.Equal("Pool", hosts.Single(h => h.GetProperty("ip").GetString() == "192.168.1.50").GetProperty("range").GetProperty("name").GetString());

        var d = await c.GetFromJsonAsync<JsonElement>("/api/ranges");
        var servers = d.GetProperty("ranges").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "Servers");
        Assert.Equal((40, 1, "192.168.1.201"), (servers.GetProperty("size").GetInt32(), servers.GetProperty("used").GetInt32(), servers.GetProperty("nextFree").GetString()));
        var bar = d.GetProperty("bars").EnumerateArray().Single();
        Assert.Equal((Net, 3232235776L, 3232236031L), (bar.GetProperty("network").GetString(), bar.GetProperty("from").GetInt64(), bar.GetProperty("to").GetInt64()));   // the whole /24
    }

    [Fact]
    public async Task A_device_in_no_range_is_in_none()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        Add(store, 100, "odd");
        var c = app.Client();
        await c.PostAsJsonAsync("/api/settings/ranges", new { enabled = true, ranges = new[] { Body("static", "201", "240") } });
        Assert.Equal(JsonValueKind.Null, (await c.GetFromJsonAsync<JsonElement>("/api/hosts")).GetProperty("hosts")[0].GetProperty("range").ValueKind);
    }

    // ---------------------------------------------------------------- the DHCP pool, once

    [Fact]
    public async Task The_pool_you_entered_for_the_pool_check_becomes_a_range_when_ranges_are_switched_on_and_the_check_reads_the_range()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var pools = app.Services.GetRequiredService<PoolWatch>();
        var c = app.Client();
        await c.PostAsJsonAsync("/api/settings/pools", new { pools = new[] { new { network = Net, name = "Main", start = "192.168.1.100", end = "192.168.1.150" } }, enabled = true });
        Assert.Equal("manual", pools.All().Single().Source);

        await c.PostAsJsonAsync("/api/settings/ranges", new { enabled = true });
        var stored = (await c.GetFromJsonAsync<JsonElement>("/api/ranges")).GetProperty("stored").EnumerateArray().Single();
        Assert.Equal(("dhcp", "192.168.1.100", "192.168.1.150", "Main"), (stored.GetProperty("kind").GetString(), stored.GetProperty("start").GetString(), stored.GetProperty("end").GetString(), stored.GetProperty("name").GetString()));
        Assert.Equal("range", pools.All().Single().Source);

        // Changing the range changes what the pool check measures; switching ranges off gives the pool check its own entry back.
        await c.PostAsJsonAsync("/api/settings/ranges", new { ranges = new[] { Body("dhcp", "100", "199", "Main") } });
        Assert.Equal("192.168.1.199", pools.All().Single().End);
        await c.PostAsJsonAsync("/api/settings/ranges", new { enabled = false });
        Assert.Equal(("manual", "192.168.1.150"), (pools.All().Single().Source, pools.All().Single().End));
    }

    [Fact]
    public async Task A_pool_a_router_hands_out_shows_as_a_range_until_you_keep_it_as_your_own()
    {
        using var app = new BamfApp();
        var c = app.Client();
        await c.PostAsJsonAsync("/api/settings/pools", new { pools = new[] { new { network = Net, name = "Main", start = "192.168.1.100", end = "192.168.1.150" } }, enabled = true });
        // A static range takes part of the pool's addresses: the pool is then not shown as a range of its own (it would overlap).
        await c.PostAsJsonAsync("/api/settings/ranges", new { enabled = true, ranges = new[] { Body("static", "140", "160", "Servers") } });
        var d = await c.GetFromJsonAsync<JsonElement>("/api/ranges");
        Assert.Equal(1, d.GetProperty("ranges").GetArrayLength());
    }

    // ---------------------------------------------------------------- devices out of place

    private static async Task<JsonElement> Findings(HttpClient c) => (await c.GetFromJsonAsync<JsonElement>("/api/ranges")).GetProperty("findings");

    [Fact]
    public async Task An_unknown_device_among_the_static_hosts_is_listed_and_a_known_one_is_not()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var stranger = Add(store, 210, "stranger"); Add(store, 211, "mine", known: true); Add(store, 50, "phone");
        var c = app.Client();
        await c.PostAsJsonAsync("/api/settings/ranges", new { enabled = true, ranges = new[] { Body("static", "201", "240", "Servers"), Body("dhcp", "10", "200", "Pool") } });
        Assert.Equal(0, (await Findings(c)).GetArrayLength());                                    // the check is a switch of its own

        await c.PostAsJsonAsync("/api/settings/ranges", new { check = true });
        var f = (await Findings(c)).EnumerateArray().Single();
        Assert.Equal(("unknown-fixed", "stranger"), (f.GetProperty("code").GetString(), f.GetProperty("name").GetString()));
        Assert.Equal(stranger, f.GetProperty("hostId").GetInt64());
    }

    [Fact]
    public async Task What_you_recorded_about_a_devices_address_is_held_against_its_range()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var a = Add(store, 50, "pinned", known: true); var b = Add(store, 210, "floating", known: true); var r = Add(store, 245, "spare", known: true); var ok = Add(store, 60, "reserved", known: true);
        var c = app.Client();
        await c.PostAsJsonAsync("/api/settings/device-details", new { enabled = true });
        store.SetDetails(a, null, null, null, null, null, null, null, null, "static", null);
        store.SetDetails(b, null, null, null, null, null, null, null, null, "dynamic", null);
        store.SetDetails(ok, null, null, null, null, null, null, null, null, "reserved", null);
        await c.PostAsJsonAsync("/api/settings/ranges", new
        {
            enabled = true, check = true,
            ranges = new[] { Body("dhcp", "10", "200", "Pool"), Body("static", "201", "240", "Servers"), Body("unreserved", "241", "254", "Spare") },
        });
        var codes = (await Findings(c)).EnumerateArray().Select(f => (f.GetProperty("code").GetString()!, f.GetProperty("name").GetString()!)).ToHashSet();
        Assert.Equal(new HashSet<(string, string)> { ("static-in-pool", "pinned"), ("dynamic-in-fixed", "floating"), ("in-unreserved", "spare") }, codes);   // a reservation in the pool is normal
    }

    [Fact]
    public async Task A_new_device_out_of_place_alerts_once_and_what_was_already_there_when_the_alert_went_on_does_not()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var check = app.Services.GetRequiredService<RangeCheck>();
        var c = app.Client();
        Add(store, 210, "old stranger");
        await c.PostAsJsonAsync("/api/settings/ranges", new { enabled = true, check = true, ranges = new[] { Body("static", "201", "240", "Servers") } });
        await c.PostAsJsonAsync("/api/settings/ranges", new { alert = true });
        await check.Run(default);
        Assert.Empty(store.GetAlerts(50));                                                         // already there when the alert went on

        Add(store, 211, "new stranger");
        await check.Run(default);
        var alert = Assert.Single(store.GetAlerts(50));
        Assert.Equal(("security", "An unknown device is in Servers: new stranger (192.168.1.211)"), (alert.Kind, alert.Title));
        Assert.Equal(store.GetAll().Single(h => h.Ip == "192.168.1.211").Id, alert.HostId);
        await check.Run(default);
        Assert.Single(store.GetAlerts(50));                                                        // once
    }
}
