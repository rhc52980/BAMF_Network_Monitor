using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>The public address watch and the new-sign-in alert: their switches.</summary>
internal static class MoreAlertsEndpoints
{
    public static void Map(WebApplication app)
    {
        // Switching the address watch on takes today's address as its starting point and checks straight away.
        app.MapPost("/api/settings/address-watch", async (AddressWatchRequest body, HostStore store, PublicAddressWatch watch, CancellationToken ct) =>
        {
            // How often: one of the choices only; it takes effect within a minute, and the Check now button is always there.
            if (body.Minutes is { } m)
            {
                if (Array.IndexOf(PublicAddressWatch.Choices, m) < 0) return Results.BadRequest(new { error = "Every 15 minutes, 30 minutes, 1 hour, 6, 12 or 24 hours." });
                store.SetSetting("addressWatchMinutes", m.ToString());
            }
            string? error = null;
            if (body.Enabled is { } on)
            {
                store.SetSetting("addressWatch", on ? "true" : "false");
                if (on)
                {
                    watch.Baseline();
                    error = await watch.Check(ct);
                }
            }
            return Results.Json(new { enabled = watch.Enabled, minutes = watch.Minutes, externalIp = store.GetExternalIp(), error });
        });

        app.MapPost("/api/settings/sign-in-alert", (ActiveArpRequest body, HostStore store) =>
        {
            store.SetSetting("signInAlert", body.Enabled ? "true" : "false");
            return Results.Json(new { enabled = body.Enabled });
        });
    }
}
