using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>Device details: off until switched on, kept per device, refused when they can't be kept, searched by the dashboard from /api/hosts, and exported as a CSV a spreadsheet can't be fooled by.</summary>
[Collection("Endpoints")]
public class DeviceDetailsTests
{
    private static long Add(HostStore store, int n, string name = "")
    {
        var mac = $"dd:00:00:00:00:{n:x2}";
        store.UpsertSeen(mac, $"192.168.30.{50 + n}", name == "" ? "dev" + n : name, "Acme", "192.168.30.0/24");
        return store.GetAll().Single(h => h.Mac == mac).Id;
    }

    private static async Task<HttpClient> On(BamfApp app)
    {
        var c = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/settings/device-details", new { enabled = true })).StatusCode);
        return c;
    }

    private static object Body(string model = "UniFi U7 Pro", string serial = "SN-1234", object[]? custom = null) => new
    {
        make = "Ubiquiti", model, serial, firmware = "8.0.7", purchased = "2025-11-02", boughtFrom = "Amazon", warranty = "2027-11-02",
        watts = 15.5, address = "reserved", custom = custom ?? new object[] { new { label = "Asset tag", value = "NET-007" } },
    };

    [Fact]
    public async Task It_is_off_until_switched_on_and_off_means_nothing_is_offered_or_sent()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var id = Add(store, 1);
        var c = app.Client();
        var hosts = await c.GetFromJsonAsync<JsonElement>("/api/hosts");
        Assert.False(hosts.GetProperty("deviceDetailsEnabled").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"/api/hosts/{id}/details", Body())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.GetAsync($"/api/hosts/{id}/details")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.GetAsync("/api/details/export")).StatusCode);
    }

    [Fact]
    public async Task Details_are_kept_per_device_and_sent_with_the_list_while_it_is_on()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var a = Add(store, 1); var b = Add(store, 2);
        var c = await On(app);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"/api/hosts/{a}/details", Body())).StatusCode);

        var one = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{a}/details");
        Assert.Equal("SN-1234", one.GetProperty("serial").GetString());
        Assert.Equal(15.5, one.GetProperty("watts").GetDouble());
        Assert.Equal("Asset tag", one.GetProperty("custom")[0].GetProperty("label").GetString());

        var hosts = (await c.GetFromJsonAsync<JsonElement>("/api/hosts")).GetProperty("hosts").EnumerateArray().ToList();
        Assert.Equal("UniFi U7 Pro", hosts.Single(h => h.GetProperty("id").GetInt64() == a).GetProperty("details").GetProperty("model").GetString());
        Assert.Equal(JsonValueKind.Null, hosts.Single(h => h.GetProperty("id").GetInt64() == b).GetProperty("details").ValueKind);   // nothing saved for it
    }

    [Fact]
    public async Task Saving_again_replaces_it_and_empty_clears_it_and_switching_off_hides_but_keeps_it()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var id = Add(store, 1);
        var c = await On(app);
        await c.PostAsJsonAsync($"/api/hosts/{id}/details", Body());
        await c.PostAsJsonAsync($"/api/hosts/{id}/details", Body(model: "U7 Pro XG", custom: Array.Empty<object>()));
        var d = await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/details");
        Assert.Equal("U7 Pro XG", d.GetProperty("model").GetString());
        Assert.Equal(0, d.GetProperty("custom").GetArrayLength());

        await c.PostAsJsonAsync("/api/settings/device-details", new { enabled = false });
        var off = (await c.GetFromJsonAsync<JsonElement>("/api/hosts")).GetProperty("hosts")[0];
        Assert.Equal(JsonValueKind.Null, off.GetProperty("details").ValueKind);                       // hidden while off
        await c.PostAsJsonAsync("/api/settings/device-details", new { enabled = true });
        Assert.Equal("U7 Pro XG", (await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/details")).GetProperty("model").GetString());   // and still there

        await c.PostAsJsonAsync($"/api/hosts/{id}/details", new { });                                  // all empty
        Assert.Equal(JsonValueKind.Object, (await c.GetFromJsonAsync<JsonElement>($"/api/hosts/{id}/details")).ValueKind);
        Assert.Null(store.GetDetails(id));
    }

    [Fact]
    public async Task Details_that_cannot_be_kept_are_refused_and_nothing_changes()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var id = Add(store, 1);
        var c = await On(app);
        await c.PostAsJsonAsync($"/api/hosts/{id}/details", Body());
        var rows = (int n) => Enumerable.Range(0, n).Select(i => (object)new { label = "L" + i, value = "v" }).ToArray();
        foreach (var bad in new object[]
        {
            new { purchased = "02/11/2025" }, new { warranty = "2025-13-40" }, new { watts = -1.0 }, new { watts = 1e9 }, new { address = "maybe" },
            new { serial = new string('x', 81) }, new { model = "bad\u0007char" },
            new { custom = new object[] { new { label = "", value = "no label" } } },
            new { custom = new object[] { new { label = "GPU", value = "a" }, new { label = "gpu", value = "b" } } },
            new { custom = new object[] { new { label = new string('l', 41), value = "a" } } },
            new { custom = rows(21) },
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/hosts/{id}/details", bad)).StatusCode);
        Assert.Equal("SN-1234", store.GetDetails(id)!.Serial);                                         // the good one is untouched
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/hosts/999999/details", Body())).StatusCode);   // no such device
    }

    [Fact]
    public async Task Deleting_a_device_for_good_takes_its_details_with_it()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var id = Add(store, 1);
        var c = await On(app);
        await c.PostAsJsonAsync($"/api/hosts/{id}/details", Body());
        Assert.Equal(HttpStatusCode.OK, (await c.DeleteAsync($"/api/hosts/{id}")).StatusCode);
        Assert.Null(store.GetDetails(id));
    }

    [Fact]
    public async Task The_csv_has_a_column_for_each_label_in_use_and_defuses_what_a_spreadsheet_would_run()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var a = Add(store, 1, "Switch, lab"); var b = Add(store, 2, "Printer"); Add(store, 3, "Bare");
        var c = await On(app);
        await c.PostAsJsonAsync($"/api/hosts/{a}/details", Body(serial: "=HYPERLINK(\"http://x\")", custom: new object[] { new { label = "GPU", value = "RTX \"4070\"" } }));
        await c.PostAsJsonAsync($"/api/hosts/{b}/details", Body(custom: new object[] { new { label = "Asset tag", value = "P-1" } }));

        var withDetails = Encoding.UTF8.GetString(await c.GetByteArrayAsync("/api/details/export")).TrimStart('﻿');
        var lines = withDetails.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);                                                                   // header and the two devices that have details
        Assert.EndsWith(",Asset tag,GPU", lines[0]);                                                     // a column for each label, sorted
        Assert.Contains("\"Switch, lab\"", withDetails);                                                // a comma is quoted
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", withDetails);                              // a formula gets a quote in front
        Assert.Contains("\"RTX \"\"4070\"\"\"", withDetails);                                           // a quote is doubled
        Assert.DoesNotContain("Bare", withDetails);

        var all = Encoding.UTF8.GetString(await c.GetByteArrayAsync("/api/details/export?all=1"));
        Assert.Contains("Bare", all);                                                                    // every device, to fill in
    }
}
