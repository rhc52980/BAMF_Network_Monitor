using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>The vendor-name registry: where the names come from, how many there are and when they were fetched, and fetching them now.</summary>
internal static class OuiEndpoints
{
    private static DateTime _lastRefresh = DateTime.MinValue;

    /// <summary>Lets the next refresh through at once. For tests, which share the limit of one every ten seconds.</summary>
    internal static void ForgetLastRefresh() => _lastRefresh = DateTime.MinValue;

    private static object Json(OuiLookup oui)
    {
        var s = oui.GetStatus();
        return new { source = s.Source, entries = s.Entries, updatedAt = s.UpdatedAt, lastAttempt = s.LastAttempt, lastError = s.LastError, busy = s.Busy, auto = s.Auto };
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/oui", (OuiLookup oui) => Results.Json(Json(oui)));

        // Downloads the registry now, whatever AutoDownloadOui says: pressing the button is the person's own request. Once every ten seconds at most.
        app.MapPost("/api/oui/refresh", async (OuiLookup oui, CancellationToken ct) =>
        {
            if (DateTime.UtcNow - _lastRefresh < TimeSpan.FromSeconds(10)) return Results.Json(new { error = "Just tried. Give it a moment." }, statusCode: 429);
            _lastRefresh = DateTime.UtcNow;
            return await oui.RefreshNow(ct) is null
                ? Results.Json(new { error = "It is already downloading." }, statusCode: 409)
                : Results.Json(Json(oui));
        });
    }
}
