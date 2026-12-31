using Microsoft.Data.Sqlite;

namespace LanWatch.Services;

/// <summary>
/// The destination watchlists: the lists themselves (JSON in the "watchlists" setting) and the history of what they caught, one row each time a
/// device's lookup matched and wasn't a repeat of one inside the list's wait. The history is kept for 90 days.
/// </summary>
public partial class HostStore
{
    public const int WatchlistKeepDays = 90;

    /// <summary>Kind is one of <see cref="Watchlists.KindLookup"/>, KindSinkholed, KindConnected or KindIncomplete.</summary>
    public sealed record WatchlistHit(long Id, string At, string ListId, string ListName, string Mac, string Ip, string Device, string Domain, string Pattern, bool Alerted, string Kind = Watchlists.KindLookup, string DestIp = "", int DestPort = 0, string Tls = "");

    private static void InitWatchlists(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS watchlist_hits (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                at        TEXT NOT NULL,
                list_id   TEXT NOT NULL,
                list_name TEXT NOT NULL,
                client    TEXT NOT NULL,
                mac       TEXT NOT NULL,
                ip        TEXT NOT NULL,
                device    TEXT NOT NULL,
                domain    TEXT NOT NULL,
                pattern   TEXT NOT NULL,
                alerted   INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS ix_watchlist_hits_at ON watchlist_hits (at);
            CREATE INDEX IF NOT EXISTS ix_watchlist_hits_last ON watchlist_hits (list_id, client, domain, at);
            """;
        cmd.ExecuteNonQuery();

        // Columns added since the table first shipped. Each has a default, so older rows read as before and an older BAMF can still use the table.
        // What the row is (a lookup, a connection and so on) came with 2.89.0; rows from before are lookups. Where a connection went came later.
        using var cols = conn.CreateCommand();
        cols.CommandText = "PRAGMA table_info(watchlist_hits)";
        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var r = cols.ExecuteReader()) while (r.Read()) have.Add(r.GetString(1));
        foreach (var (name, type) in new[]
        {
            ("kind", "TEXT NOT NULL DEFAULT 'lookup'"),
            ("dest_ip", "TEXT NOT NULL DEFAULT ''"),
            ("dest_port", "INTEGER NOT NULL DEFAULT 0"),
            ("tls_version", "TEXT NOT NULL DEFAULT ''"),
        })
        {
            if (have.Contains(name)) continue;
            using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE watchlist_hits ADD COLUMN {name} {type}";
            alter.ExecuteNonQuery();
        }
    }

    public List<Watchlist> GetWatchlists() => GetJsonList<Watchlist>("watchlists");

    public void SaveWatchlists(IEnumerable<Watchlist> lists) => SetJsonList("watchlists", lists);

    public bool WatchlistsOn => GetSetting("watchlistsOn") == "true";

    public void AddWatchlistHit(DateTimeOffset at, Watchlist list, string mac, string ip, string device, string domain, string pattern, bool alerted, string kind = Watchlists.KindLookup, TlsHandshake? to = null)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO watchlist_hits (at, list_id, list_name, client, mac, ip, device, domain, pattern, alerted, kind, dest_ip, dest_port, tls_version)
                VALUES ($at, $l, $ln, $c, $m, $ip, $d, $dom, $p, $a, $k, $di, $dp, $tls)
                """;
            cmd.Parameters.AddWithValue("$k", kind);
            cmd.Parameters.AddWithValue("$di", to?.DestIp ?? "");
            cmd.Parameters.AddWithValue("$dp", to?.DestPort ?? 0);
            cmd.Parameters.AddWithValue("$tls", to?.Version ?? "");
            cmd.Parameters.AddWithValue("$at", at.UtcDateTime.ToString("o"));
            cmd.Parameters.AddWithValue("$l", list.Id);
            cmd.Parameters.AddWithValue("$ln", list.Name);
            cmd.Parameters.AddWithValue("$c", mac != "" ? mac : ip);
            cmd.Parameters.AddWithValue("$m", mac);
            cmd.Parameters.AddWithValue("$ip", ip);
            cmd.Parameters.AddWithValue("$d", device.Length > 200 ? device[..200] : device);
            cmd.Parameters.AddWithValue("$dom", domain.Length > 253 ? domain[..253] : domain);
            cmd.Parameters.AddWithValue("$p", pattern);
            cmd.Parameters.AddWithValue("$a", alerted ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>When this device last caught this list on this name in this way (a lookup, a connection...), or null if it never has.</summary>
    public DateTimeOffset? LastWatchlistHit(string listId, string client, string domain, string kind = Watchlists.KindLookup)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT MAX(at) FROM watchlist_hits WHERE list_id = $l AND client = $c AND domain = $d AND kind = $k";
            cmd.Parameters.AddWithValue("$k", kind);
            cmd.Parameters.AddWithValue("$l", listId);
            cmd.Parameters.AddWithValue("$c", client);
            cmd.Parameters.AddWithValue("$d", domain);
            return cmd.ExecuteScalar() is string s && DateTimeOffset.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : null;
        }
    }

    /// <summary>The most rows a download holds. A row is one per list, device, name and kind in each wait, so 90 days stays far under it.</summary>
    public const int WatchlistExportMost = 100_000;

    /// <summary>The newest catches first, for one list or all of them.</summary>
    public List<WatchlistHit> GetWatchlistHits(string? listId, int limit) => ReadWatchlistHits(listId, Math.Clamp(limit, 1, 1000));

    /// <summary>Everything kept, newest first, for the download.</summary>
    public List<WatchlistHit> GetAllWatchlistHits() => ReadWatchlistHits(null, WatchlistExportMost);

    private List<WatchlistHit> ReadWatchlistHits(string? listId, int limit)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, at, list_id, list_name, mac, ip, device, domain, pattern, alerted, kind, dest_ip, dest_port, tls_version FROM watchlist_hits "
                + (listId is null ? "" : "WHERE list_id = $l ")
                + "ORDER BY at DESC, id DESC LIMIT $n";
            if (listId is not null) cmd.Parameters.AddWithValue("$l", listId);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            var list = new List<WatchlistHit>();
            while (r.Read())
                list.Add(new WatchlistHit(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetInt32(9) != 0, r.GetString(10), r.GetString(11), r.GetInt32(12), r.GetString(13)));
            return list;
        }
    }

    /// <summary>How many catches a list has had since a time, and the time of the newest.</summary>
    public (int Count, string? Last) WatchlistHitSummary(string listId, DateTime sinceUtc)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*), MAX(at) FROM watchlist_hits WHERE list_id = $l AND at >= $s";
            cmd.Parameters.AddWithValue("$l", listId);
            cmd.Parameters.AddWithValue("$s", sinceUtc.ToString("o"));
            using var r = cmd.ExecuteReader();
            return r.Read() ? (r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1)) : (0, null);
        }
    }

    public void DeleteWatchlistHits(string listId)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM watchlist_hits WHERE list_id = $l";
            cmd.Parameters.AddWithValue("$l", listId);
            cmd.ExecuteNonQuery();
        }
    }

    public void PruneWatchlistHits(DateTime beforeUtc)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM watchlist_hits WHERE at < $b";
            cmd.Parameters.AddWithValue("$b", beforeUtc.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }
}
