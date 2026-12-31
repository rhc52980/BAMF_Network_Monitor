using LanWatch.Services;

namespace LanWatch.Api;

/// <summary>Destination watchlists: the lists, what each has caught, the devices to choose from, and the switch. A lookup is not a connection, and the history says which each catch was.</summary>
internal static class WatchlistEndpoints
{
    private static object Row(Watchlist w, HostStore store, DateTime now)
    {
        var (count, last) = store.WatchlistHitSummary(w.Id, now.AddDays(-7));
        return new
        {
            id = w.Id, name = w.Name, on = w.On, patterns = w.Patterns, scope = w.Scope, devices = w.Devices, except = w.Except,
            cooldownHours = w.CooldownHours, alert = w.Alert, hits7d = count, lastHit = last,
        };
    }

    private static object HitRow(HostStore.WatchlistHit h) =>
        new { id = h.Id, at = h.At, listId = h.ListId, list = h.ListName, mac = h.Mac, ip = h.Ip, device = h.Device, domain = h.Domain, pattern = h.Pattern, alerted = h.Alerted, kind = h.Kind,
              destIp = h.DestIp, destPort = h.DestPort == 0 ? (int?)null : h.DestPort, tls = h.Tls };

    /// <summary>What a row of the history was, in the words the card uses.</summary>
    private static string KindWord(string kind) => kind switch
    {
        Watchlists.KindConnected => "Connected",
        Watchlists.KindIncomplete => "Didn't complete",
        Watchlists.KindSinkholed => "Answer blocked",
        _ => "Looked up",
    };

    private static string HistoryCsv(IEnumerable<HostStore.WatchlistHit> hits)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Join(",", new[] { "Time (UTC)", "List", "Device", "IP address", "MAC address", "Domain", "Matched", "What", "Alerted", "Destination IP", "Port", "TLS version" }.Select(CsvText.Cell))).Append("\r\n");
        foreach (var h in hits)
            sb.Append(string.Join(",", new[] { h.At, h.ListName, h.Device, h.Ip, h.Mac, h.Domain, h.Pattern, KindWord(h.Kind), h.Alerted ? "yes" : "no",
                h.DestIp, h.DestPort == 0 ? "" : h.DestPort.ToString(System.Globalization.CultureInfo.InvariantCulture), h.Tls }.Select(CsvText.Cell))).Append("\r\n");
        return sb.ToString();
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/watchlists", (HostStore store, WatchlistWatch watch, DnsClientLog log) =>
        {
            var now = DateTime.UtcNow;
            var names = store.GetRouterNames();
            var state = watch.Snapshot();
            return Results.Json(new
            {
                enabled = store.WatchlistsOn,
                max = Watchlists.Max, maxPatterns = Watchlists.MaxPatterns, defaultCooldownHours = Watchlists.DefaultCooldownHours,
                minCooldownHours = Watchlists.MinCooldownHours, maxCooldownHours = Watchlists.MaxCooldownHours, keepDays = HostStore.WatchlistKeepDays,
                log = new { path = log.Path, set = log.Path != "", reading = state.Reading, error = state.Error, archiveError = state.ArchiveError, lastRead = state.LastRead,
                    connectionsReading = state.ConnectionsReading, connectionsError = state.ConnectionsError, newestDns = state.NewestDns, newestSsl = state.NewestSsl },
                lists = store.GetWatchlists().Select(w => Row(w, store, now)),
                devices = store.GetAll().Where(h => !h.Forgotten && !h.Ignored && ZeekDns.NormalizeMac(h.Mac) != "")
                    .OrderBy(h => DeviceNames.Name(h, names), StringComparer.OrdinalIgnoreCase)
                    .Select(h => new { mac = ZeekDns.NormalizeMac(h.Mac), name = DeviceNames.Name(h, names), ip = h.Ip }),
                recent = store.GetWatchlistHits(null, 50).Select(HitRow),
            });
        });

        app.MapGet("/api/watchlists/hits", (string? list, int? limit, HostStore store) =>
            Results.Json(store.GetWatchlistHits(string.IsNullOrWhiteSpace(list) ? null : list, limit ?? 200).Select(HitRow)));

        app.MapGet("/api/watchlists/hits.csv", (HostStore store) =>
            Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(HistoryCsv(store.GetAllWatchlistHits()))).ToArray(),
                "text/csv; charset=utf-8", $"bamf-watchlist-history-{DateTime.Now:yyyyMMdd}.csv"));

        app.MapPost("/api/settings/watchlists", (ActiveArpRequest body, HostStore store) =>
        {
            store.SetSetting("watchlistsOn", body.Enabled ? "true" : "false");
            return Results.Json(new { enabled = body.Enabled });
        });

        app.MapPost("/api/watchlists", (WatchlistInput body, HostStore store) =>
        {
            var lists = store.GetWatchlists();
            if (lists.Count >= Watchlists.Max) return Results.Conflict(new { error = $"BAMF keeps at most {Watchlists.Max} watchlists." });
            var bad = Watchlists.Build(body, lists, null, out var list);
            if (bad is not null) return Results.BadRequest(new { error = bad });
            list.Id = Guid.NewGuid().ToString("N")[..8];
            lists.Add(list);
            store.SaveWatchlists(lists);
            return Results.Json(new { id = list.Id });
        });

        app.MapPut("/api/watchlists/{id}", (string id, WatchlistInput body, HostStore store) =>
        {
            var lists = store.GetWatchlists();
            var at = lists.FindIndex(l => l.Id == id);
            if (at < 0) return Results.NotFound(new { error = "That list is gone. Reload the page." });
            var bad = Watchlists.Build(body, lists, lists[at], out var list);
            if (bad is not null) return Results.BadRequest(new { error = bad });
            lists[at] = list;
            store.SaveWatchlists(lists);
            return Results.Json(new { id });
        });

        app.MapDelete("/api/watchlists/{id}", (string id, HostStore store) =>
        {
            var lists = store.GetWatchlists();
            if (lists.RemoveAll(l => l.Id == id) == 0) return Results.NotFound();
            store.SaveWatchlists(lists);
            store.DeleteWatchlistHits(id);
            return Results.Ok();
        });
    }
}
