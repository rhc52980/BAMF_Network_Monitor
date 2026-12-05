using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>Device details: the make, model, serial number, dates and rows of your own kept for a device, and the CSV of them.</summary>
internal static class DetailsEndpoints
{
    /// <summary>The shape the dashboard reads, in /api/hosts and from the endpoint below.</summary>
    public static object Shape(HostStore.DeviceDetails d) => new
    {
        make = d.Make, model = d.Model, serial = d.Serial, firmware = d.Firmware, purchased = d.Purchased, boughtFrom = d.BoughtFrom,
        warranty = d.Warranty, watts = d.Watts, address = d.Address, custom = d.Custom.Select(c => new { label = c.Label, value = c.Value }), updated = d.Updated,
    };

    public static void Map(WebApplication app)
    {
        // Whether the Details section is offered. What was saved stays when it is switched off.
        app.MapPost("/api/settings/device-details", (ActiveArpRequest body, HostStore store) =>
        {
            store.SetSetting("deviceDetails", body.Enabled ? "true" : "false");
            return Results.Json(new { enabled = store.DeviceDetailsEnabled });
        });

        app.MapGet("/api/hosts/{id:long}/details", (long id, HostStore store) =>
            !store.DeviceDetailsEnabled ? Results.Conflict(new { error = "Device details are switched off in Settings." })
            : store.GetDetails(id) is { } d ? Results.Json(Shape(d)) : Results.Json(new { }));

        // Replaces a device's details. Everything empty clears them.
        app.MapPost("/api/hosts/{id:long}/details", (long id, DetailsRequest body, HostStore store) =>
        {
            if (!store.DeviceDetailsEnabled) return Results.Conflict(new { error = "Device details are switched off in Settings." });
            var error = store.SetDetails(id, body.Make, body.Model, body.Serial, body.Firmware, body.Purchased, body.BoughtFrom, body.Warranty, body.Watts, body.Address, body.Custom);
            return error is null ? Results.Ok() : Results.BadRequest(new { error });
        });

        // The details as a CSV for a spreadsheet: devices that have some, or every device with ?all=1 to fill in.
        app.MapGet("/api/details/export", (string? all, HostStore store) =>
            !store.DeviceDetailsEnabled ? Results.Conflict(new { error = "Device details are switched off in Settings." })
            : Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(store.DetailsCsv(all is "1" or "true"))).ToArray(),
                "text/csv; charset=utf-8", $"bamf-device-details-{DateTime.Now:yyyyMMdd}.csv"));
    }
}
