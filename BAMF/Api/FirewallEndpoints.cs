using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>
/// Firewalls: the ones BAMF can ask what they know (Firewalla so far). Each has its own switch, an address and a login that
/// is kept and never shown again, and is off until switched on. BAMF only reads. The token is only ever sent in.
/// </summary>
internal static class FirewallEndpoints
{
    private static DateTime _lastTest = DateTime.MinValue;

    private static object Json(HostStore store, NetworkGear gear, FirewallaGear firewalla)
    {
        var status = gear.Statuses().FirstOrDefault(s => s.Id == firewalla.Id);
        var alarmStatus = gear.Statuses().FirstOrDefault(s => s.Id == firewalla.Id + ":alarms");
        var waiting = firewalla.Enabled && status is null;
        var alarmsWaiting = firewalla.Enabled && firewalla.Alarms && alarmStatus is null;
        return new
        {
            available = new[] { new { id = firewalla.Id, name = firewalla.Name } },
            // Devices are only used for networks read from the gateway, so that switch has to be on for a firewall to be read at all.
            devicesOn = store.GearVlansOn,
            // Alarms are sent as security alerts through Gateway events, so its threats switch has to be on too.
            alertsOn = store.GearEventThreats,
            intervals = FirewallaGear.IntervalChoices,
            sources = new[]
            {
                new
                {
                    id = firewalla.Id, name = firewalla.Name, configured = firewalla.Url != "" || firewalla.Token != "",
                    on = firewalla.On, url = firewalla.Url, hasToken = firewalla.Token != "", minutes = firewalla.Minutes,
                    state = status?.State ?? (waiting ? "waiting" : "off"),
                    detail = status?.Detail ?? (waiting && !store.GearVlansOn ? "Waiting for Devices on other networks to be switched on." : waiting ? "Not read yet." : ""),
                    at = status?.At,
                    alarms = firewalla.Alarms,
                    alarmState = alarmStatus?.State ?? (alarmsWaiting ? "waiting" : "off"),
                    alarmDetail = alarmStatus?.Detail ?? (alarmsWaiting && !store.GearEventThreats ? "Waiting for Gateway events, Threats to be switched on." : alarmsWaiting ? "Not read yet." : ""),
                    alarmAt = alarmStatus?.At,
                },
            },
        };
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/firewalls", (HostStore store, NetworkGear gear, FirewallaGear firewalla) => Results.Json(Json(store, gear, firewalla)));

        // Any of it can be left out. The token is only ever sent in; "" forgets it. Remove forgets all of it.
        app.MapPost("/api/settings/firewalls", async (FirewallRequest body, HostStore store, NetworkGear gear, FirewallaGear firewalla, CancellationToken ct) =>
        {
            if (body.Id != firewalla.Id) return Results.BadRequest(new { error = "That firewall isn't one BAMF can read yet." });

            if (body.Remove == true)
            {
                foreach (var key in new[] { "firewallaUrl", "firewallaToken", "firewallaMinutes", "gearThreatMark:firewalla" }) store.SetSetting(key, "");
                store.SetSetting("firewallaOn", "false"); store.SetSetting("firewallaAlarms", "false");
                firewalla.Reset(); gear.ForgetSource(firewalla.Id);
                return Results.Json(Json(store, gear, firewalla));
            }

            var changed = false;
            if (body.Url is { } u)
            {
                if (u.Trim() == "") { store.SetSetting("firewallaUrl", ""); store.SetSetting("firewallaOn", "false"); }
                else
                {
                    var (clean, error) = FirewallaGear.CleanUrl(u);
                    if (clean is null) return Results.BadRequest(new { error });
                    store.SetSetting("firewallaUrl", clean);
                }
                changed = true;
            }
            if (body.Token is { } t)
            {
                if (t.Trim() == "") { store.SetSetting("firewallaToken", ""); store.SetSetting("firewallaOn", "false"); }
                else
                {
                    var (clean, error) = FirewallaGear.CleanToken(t);
                    if (clean is null) return Results.BadRequest(new { error });
                    store.SetSetting("firewallaToken", clean);
                }
                changed = true;
            }
            if (body.Minutes is { } m)
            {
                if (!FirewallaGear.IntervalChoices.Contains(m)) return Results.BadRequest(new { error = $"Choose {string.Join(", ", FirewallaGear.IntervalChoices)} minutes." });
                store.SetSetting("firewallaMinutes", m.ToString());
            }
            if (body.Alarms is { } alarms)
            {
                var was = store.GetSetting("firewallaAlarms") == "true";
                store.SetSetting("firewallaAlarms", alarms ? "true" : "false");
                // Switched off, it forgets where it had got to; on again it starts from then, not from a backlog.
                if (!alarms) store.SetSetting("gearThreatMark:firewalla", "");
                if (alarms != was) changed = true;
            }
            if (body.On is { } on)
            {
                if (on && (firewalla.Url == "" || firewalla.Token == "")) return Results.BadRequest(new { error = "Give it the address and the token first." });
                var was = store.GetSetting("firewallaOn") == "true";
                store.SetSetting("firewallaOn", on ? "true" : "false");
                if (on != was) changed = true;
                if (!on) { gear.ForgetSource(firewalla.Id); store.SetSetting("gearThreatMark:firewalla", ""); }
            }
            if (changed) { firewalla.Reset(); gear.ForgetSource(firewalla.Id); }
            // Switched on, or changed while on, reads at once so there is an answer to show.
            if (changed && firewalla.Enabled && (store.GearVlansOn || store.GearEventThreats)) await gear.Refresh(true, ct);
            return Results.Json(Json(store, gear, firewalla));
        });

        // Tries an address and token without saving them (an empty one uses the saved one), once every ten seconds at most.
        app.MapPost("/api/firewalls/test", async (FirewallTestRequest body, FirewallaGear firewalla, CancellationToken ct) =>
        {
            if (body.Id != firewalla.Id) return Results.BadRequest(new { error = "That firewall isn't one BAMF can read yet." });
            if (DateTime.UtcNow - _lastTest < TimeSpan.FromSeconds(10)) return Results.Json(new { error = "Just tried. Give it a moment." }, statusCode: 429);
            _lastTest = DateTime.UtcNow;
            try
            {
                var r = await firewalla.Test(body.Url, body.Token, ct);
                return Results.Json(new { ok = true, boxes = r.Boxes, boxNames = r.BoxNames, devices = r.Devices, online = r.Online });
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { return Results.BadRequest(new { error = ex.Message }); }
        });
    }
}

internal sealed record FirewallRequest(string? Id, bool? On, string? Url, string? Token, int? Minutes, bool? Remove, bool? Alarms = null);
internal sealed record FirewallTestRequest(string? Id, string? Url, string? Token);
