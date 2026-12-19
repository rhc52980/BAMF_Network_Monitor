using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BAMF.Tests;

/// <summary>
/// GET /health: open without a password so a container's HEALTHCHECK works whether or not the dashboard has one, says only that BAMF is up,
/// and says so honestly when the database can't be read.
/// </summary>
[Collection("Endpoints")]
public class HealthEndpointTests
{
    private static void Fresh() { LanWatch.Api.HealthEndpoints.Probe = s => { s.GetSetting("setupPending"); return true; }; LanWatch.Api.HealthEndpoints.ForgetLast(); }

    [Fact]
    public async Task It_answers_ok_with_nothing_else_and_is_never_cached()
    {
        Fresh();
        using var app = new BamfApp();
        var res = await app.Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("""{"status":"ok"}""", await res.Content.ReadAsStringAsync());          // no version, no counts, nothing about the network
        Assert.Contains("no-store", res.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task It_works_without_a_password_while_the_rest_of_the_api_still_needs_one()
    {
        Fresh();
        using var app = new BamfApp(settings: new() { ["Bamf:Password"] = "main-pass" });
        var c = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/hosts")).StatusCode);       // what the old HEALTHCHECK asked for
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/health")).StatusCode);      // the Disk and database card stays locked
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/gear")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health?x=1")).StatusCode);
    }

    [Fact]
    public async Task Head_requests_work_for_monitors_that_use_them_and_nothing_can_change_anything_through_it()
    {
        Fresh();
        using var app = new BamfApp(settings: new() { ["Bamf:Password"] = "main-pass" });
        var c = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/health"))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await c.PostAsync("/health", null)).StatusCode);   // it is only ever read
    }

    [Fact]
    public async Task A_database_that_cannot_be_read_is_a_503_that_says_nothing_about_why_and_it_recovers()
    {
        Fresh();
        using var app = new BamfApp();
        var c = app.Client();
        try
        {
            LanWatch.Api.HealthEndpoints.Probe = _ => throw new InvalidOperationException("disk I/O error at C:\\secret\\place");
            LanWatch.Api.HealthEndpoints.ForgetLast();
            var down = await c.GetAsync("/health");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
            var text = await down.Content.ReadAsStringAsync();
            Assert.Equal("""{"status":"unavailable"}""", text);
            Assert.DoesNotContain("secret", text);

            LanWatch.Api.HealthEndpoints.Probe = _ => true;
            LanWatch.Api.HealthEndpoints.ForgetLast();
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health")).StatusCode);
        }
        finally { Fresh(); }
    }

    [Fact]
    public async Task Asked_again_within_a_moment_it_does_not_ask_the_database_again()
    {
        Fresh();
        var asked = 0;
        using var app = new BamfApp();
        var c = app.Client();
        try
        {
            LanWatch.Api.HealthEndpoints.Probe = _ => { asked++; return true; };
            LanWatch.Api.HealthEndpoints.ForgetLast();
            for (var i = 0; i < 5; i++) await c.GetAsync("/health");
            Assert.Equal(1, asked);
        }
        finally { Fresh(); }
    }

    [Fact]
    public void The_container_checks_this_and_not_a_route_that_needs_the_password()
    {
        var dockerfile = File.ReadAllText(Path.Combine(FindRepoRoot(), "Dockerfile"));
        Assert.Contains("HEALTHCHECK", dockerfile);
        Assert.Contains("http://127.0.0.1:8840/health ", dockerfile);
        Assert.DoesNotContain("/api/hosts >/dev/null", dockerfile);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dockerfile"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The Dockerfile wasn't found above the test folder.");
    }
}
