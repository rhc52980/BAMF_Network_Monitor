using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// The "last read" time on the Firewalls card: when a firewall was last really asked and answered, not when BAMF last looked at the
/// answer it was holding (BAMF looks every minute, a Firewalla is asked every five), so a firewall that has gone quiet shows. The firewalls
/// are played by stand-ins; nothing here has talked to a real one.
/// </summary>
[Collection("Endpoints")]
public class FirewallLastReadTests
{
    private const string Token = "TOP-SECRET-TOKEN-123";
    private const string PfArp = """{"code":200,"status":"ok","data":[{"hostname":"tv","ip_address":"192.168.10.51","mac_address":"dd:00:00:00:00:51","interface":"opt1","type":"ethernet","permanent":false}]}""";

    private static async Task<JsonElement> Source(HttpClient c, string id) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/firewalls")).GetProperty("sources").EnumerateArray().First(s => s.GetProperty("id").GetString() == id);

    [Fact]
    public async Task Firewalla_says_when_it_was_really_read_and_a_held_answer_does_not_move_it()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        var calls = 0;
        g.Send = (req, _) => { calls++; return Task.FromResult(req.RequestUri!.AbsolutePath == "/v2/devices" ? (200, """[{"id":"AA:BB:CC:00:00:01","ip":"192.168.30.11","name":"TV","online":true}]""") : (404, "")); };
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });

        var before = await Source(c, "firewalla");
        Assert.Equal(JsonValueKind.Null, before.GetProperty("lastRead").ValueKind);              // asked nothing yet
        Assert.Equal(300, before.GetProperty("every").GetInt32());

        var start = DateTime.UtcNow;
        await g.ReadHosts(default);
        var first = (await Source(c, "firewalla")).GetProperty("lastRead").GetDateTime().ToUniversalTime();
        Assert.InRange(first, start.AddSeconds(-2), DateTime.UtcNow.AddSeconds(2));

        await Task.Delay(1100);
        await g.ReadHosts(default);                                                              // inside the five minutes: the held answer
        Assert.Equal(1, calls);
        Assert.Equal(first, (await Source(c, "firewalla")).GetProperty("lastRead").GetDateTime().ToUniversalTime());

        g.Reset();                                                                               // a new address or token: nothing has been read from it
        Assert.Equal(JsonValueKind.Null, (await Source(c, "firewalla")).GetProperty("lastRead").ValueKind);
    }

    [Fact]
    public async Task The_alarm_list_has_its_own_last_read()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var g = app.Services.GetRequiredService<FirewallaGear>();
        g.Send = (req, _) => Task.FromResult(req.RequestUri!.AbsolutePath switch
        {
            "/v2/devices" => (200, "[]"),
            "/v2/alarms" => (200, """{"results":[],"next_cursor":null}"""),
            _ => (404, ""),
        });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", url = "https://mydomain.firewalla.net", token = Token, alarms = true });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "firewalla", on = true });
        await g.ReadHosts(default);
        Assert.Equal(JsonValueKind.Null, (await Source(c, "firewalla")).GetProperty("alarmsLastRead").ValueKind);
        await g.ReadAlarms(default);
        Assert.NotEqual(JsonValueKind.Null, (await Source(c, "firewalla")).GetProperty("alarmsLastRead").ValueKind);
    }

    [Fact]
    public async Task A_pfSense_that_was_never_read_says_so_and_one_that_was_gives_the_time_of_the_real_read()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var pf = app.Services.GetRequiredService<PfSenseGear>();
        var status = 200;
        pf.Send = (_, _) => Task.FromResult((status, status == 200 ? PfArp : "{}"));
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", url = "https://192.168.1.1", key = "PF-KEY-ABC123" });
        await c.PostAsJsonAsync("/api/settings/firewalls", new { id = "pfsense", on = true });

        status = 500;
        await Assert.ThrowsAsync<InvalidOperationException>(() => pf.ReadHosts(default));
        Assert.Equal(JsonValueKind.Null, (await Source(c, "pfsense")).GetProperty("lastRead").ValueKind);   // a failed read is not a read

        pf.Reset();
        status = 200;
        await pf.ReadHosts(default);
        var s = await Source(c, "pfsense");
        Assert.InRange(s.GetProperty("lastRead").GetDateTime().ToUniversalTime(), DateTime.UtcNow.AddSeconds(-10), DateTime.UtcNow.AddSeconds(2));
        Assert.Equal(60, s.GetProperty("every").GetInt32());
    }

    [Fact]
    public async Task OPNsense_has_no_last_read_until_it_has_been_read_fine()
    {
        using var app = new BamfApp();
        var s = await Source(app.Client(), "opnsense");
        Assert.Equal(JsonValueKind.Null, s.GetProperty("lastRead").ValueKind);
        Assert.Null(app.Services.GetRequiredService<NetworkGear>().LastOk("opnsense"));
    }
}
