using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>
/// <c>GET /health</c>: is BAMF up and able to read its database? Open without a password, so a container's HEALTHCHECK, a status
/// page or a monitor can use it whether or not the dashboard has one, and it says nothing else: no version, no counts, nothing about
/// the network. (<c>/api/health</c> is the Disk and database card, and needs the password like the rest of the API.)
/// </summary>
internal static class HealthEndpoints
{
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(2);
    private static readonly object Lock = new();
    private static DateTime _checkedAt = DateTime.MinValue;
    private static bool _ok;

    /// <summary>Reads something small from the database. Swapped out by tests.</summary>
    internal static Func<HostStore, bool> Probe { get; set; } = store => { store.GetSetting("setupPending"); return true; };

    /// <summary>Forgets the last answer, so the next request asks again. For tests.</summary>
    internal static void ForgetLast() { lock (Lock) _checkedAt = DateTime.MinValue; }

    private static bool Healthy(HostStore store, ILogger log)
    {
        // Asked often and by anyone, so the answer is kept for a couple of seconds rather than taking the database's lock every time.
        lock (Lock)
        {
            if (DateTime.UtcNow - _checkedAt < Keep) return _ok;
            try { _ok = Probe(store); }
            catch (Exception ex) { _ok = false; log.LogWarning("Health check: the database didn't answer: {Message}", ex.GetBaseException().Message); }
            _checkedAt = DateTime.UtcNow;
            return _ok;
        }
    }

    public static void Map(WebApplication app)
    {
        var log = app.Logger;
        app.MapMethods("/health", new[] { "GET", "HEAD" }, (HttpContext ctx, HostStore store) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Healthy(store, log)
                ? Results.Json(new { status = "ok" })
                : Results.Json(new { status = "unavailable" }, statusCode: 503);
        });
    }
}
