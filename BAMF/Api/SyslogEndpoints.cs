using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>Firewall events from syslog: the switch, port and senders, what the listener is doing, and what the firewall blocked each device from reaching.</summary>
internal static class SyslogEndpoints
{
    private static readonly Regex Dotted = new(@"^\d{1,3}(\.\d{1,3}){3}$", RegexOptions.Compiled);

    internal sealed record SyslogInput(bool? Enabled, int? Port, string? Allow, bool? AlertBlocks);

    private static object BlockRow(HostStore.SyslogBlock b) =>
        new { hour = b.Hour, last = b.Last, mac = b.Mac, ip = b.Ip, device = b.Device, dst = b.Dst, port = b.Port, proto = b.Proto, iface = b.Interface, count = b.Count };

    private static object Payload(HostStore store, SyslogListener listener)
    {
        var s = listener.Snapshot();
        return new
        {
            enabled = store.SyslogOn, port = store.SyslogPort, defaultPort = SyslogListener.DefaultPort, allow = store.SyslogAllow, mostAllowed = SyslogListener.MostAllowed,
            alertBlocks = store.SyslogAlertBlocks, keepDays = HostStore.SyslogKeepDays, alertWaitHours = (int)SyslogListener.AlertWait.TotalHours,
            listening = s.Listening, error = s.Error, since = s.Since,
            stats = new { received = s.Received, refused = s.Refused, lastRefused = s.LastRefused, rateLimited = s.RateLimited, notUnderstood = s.NotUnderstood,
                passed = s.Passed, blocks = s.Blocks, noDevice = s.NoDevice, overflow = s.Overflow },
            unrecognised = s.Unrecognised.Select(o => new { at = o.At, from = o.From, text = o.Text }),
            recent = store.GetSyslogBlocks(null, 50).Select(BlockRow),
        };
    }

    /// <summary>The addresses typed in the box, one per line or separated by commas or spaces. The reason one is wrong, or null.</summary>
    internal static string? CleanAllow(string? text, out List<string> list)
    {
        list = new();
        foreach (var part in (text ?? "").Split(new[] { '\n', '\r', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Dotted.IsMatch(part) || !IPAddress.TryParse(part, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                return $"\"{(part.Length > 40 ? part[..40] + "…" : part)}\" isn't an IPv4 address. Use the address the firewall sends from, such as 192.168.1.1.";
            var norm = ip.ToString();
            if (!list.Contains(norm)) list.Add(norm);
        }
        return list.Count > SyslogListener.MostAllowed ? $"BAMF accepts at most {SyslogListener.MostAllowed} sender addresses." : null;
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/syslog", (HostStore store, SyslogListener listener) => Results.Json(Payload(store, listener)));

        app.MapGet("/api/syslog/blocks", (string? device, int? limit, HostStore store) =>
            Results.Json(store.GetSyslogBlocks(string.IsNullOrWhiteSpace(device) ? null : device.Trim(), limit ?? 200).Select(BlockRow)));

        // For anything that wants to read it (a script, an assistant): what the firewall blocked, per device, over the last few hours.
        app.MapGet("/api/syslog/summary", (int? hours, HostStore store) =>
        {
            var h = Math.Clamp(hours ?? 24, 1, HostStore.SyslogKeepDays * 24);
            var since = DateTime.UtcNow.AddHours(-h);
            return Results.Json(new
            {
                hours = h, since = since.ToString("o"),
                devices = store.SyslogSummary(since).Select(d => new
                {
                    device = d.Device, mac = d.Mac, ip = d.Ip, blocks = d.Count, last = d.Last,
                    top = d.Top.Select(t => new { dst = t.Dst, port = t.Port, proto = t.Proto, count = t.Count, last = t.Last }),
                }),
            });
        });

        app.MapPost("/api/settings/syslog", async (SyslogInput body, HostStore store, SyslogListener listener) =>
        {
            if (body.Port is { } p && p is < 1 or > 65535) return Results.BadRequest(new { error = "Choose a port between 1 and 65535." });
            List<string>? allow = null;
            if (body.Allow is not null)
            {
                var bad = CleanAllow(body.Allow, out var list);
                if (bad is not null) return Results.BadRequest(new { error = bad });
                allow = list;
            }
            if (body.Port is { } port) store.SetSetting("syslogPort", port.ToString());
            if (allow is not null) store.SetSetting("syslogAllow", string.Join("\n", allow));
            if (body.AlertBlocks is { } a) store.SetSetting("syslogAlertBlocks", a ? "true" : "false");
            if (body.Enabled is { } on) store.SetSetting("syslogOn", on ? "true" : "false");
            await listener.Reconcile();          // so the answer already says whether the port opened
            return Results.Json(Payload(store, listener));
        });
    }
}
