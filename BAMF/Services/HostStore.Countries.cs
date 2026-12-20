using Microsoft.Data.Sqlite;

namespace LanWatch.Services;

/// <summary>
/// What a firewall says about traffic to the countries being watched: one row per device, country and day (bytes only, never a flow, an
/// address or a domain), and a short list of which device has ever talked to which country, which is what "first contact" is measured against.
/// A day's row is set from the firewall's total for the whole day so far, not added to, so two reads of overlapping windows can't count the
/// same traffic twice; and it never goes down, so a firewall that remembers less than a day doesn't shrink it.
/// </summary>
public partial class HostStore
{
    /// <summary>The most countries that can be watched at once.</summary>
    public const int MostCountries = 10;

    /// <summary>What a span of days adds up to for one device and country.</summary>
    public sealed record CountryTotal(string Mac, string Region, string Name, string Ip, long Down, long Up);

    /// <summary>One device's day of traffic to one country, and which upload alerts it has already had.</summary>
    public sealed record CountryDay(string Mac, string Region, string Day, string Name, string Ip, long Down, long Up, bool AlertedLimit, bool AlertedUsual);

    private static void InitCountries(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS gear_country_daily (
                source TEXT NOT NULL,
                mac    TEXT NOT NULL,
                region TEXT NOT NULL,
                day    TEXT NOT NULL,
                name   TEXT NOT NULL DEFAULT '',
                ip     TEXT NOT NULL DEFAULT '',
                down   INTEGER NOT NULL DEFAULT 0,
                up     INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (source, mac, region, day)
            );
            CREATE TABLE IF NOT EXISTS gear_country_known (
                source     TEXT NOT NULL,
                mac        TEXT NOT NULL,
                region     TEXT NOT NULL,
                first_seen TEXT NOT NULL,
                PRIMARY KEY (source, mac, region)
            );
            """;
        cmd.ExecuteNonQuery();

        // Whether the upload alerts have already been sent for a row, so each fires once per device, country and day. Added to tables made before.
        using var info = conn.CreateCommand();
        info.CommandText = "PRAGMA table_info(gear_country_daily)";
        var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var r = info.ExecuteReader()) while (r.Read()) have.Add(r.GetString(1));
        foreach (var column in new[] { "alerted_limit", "alerted_usual" })
        {
            if (have.Contains(column)) continue;
            using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE gear_country_daily ADD COLUMN {column} INTEGER NOT NULL DEFAULT 0";
            alter.ExecuteNonQuery();
        }
    }

    /// <summary>Sets each row's day total to the larger of what is kept and what the firewall just said.</summary>
    public void SaveCountryDays(string source, IEnumerable<GearCountry> rows)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            foreach (var r in rows)
            {
                if (r.Mac == "" || r.Region == "") continue;
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO gear_country_daily (source, mac, region, day, name, ip, down, up)
                    VALUES ($s, $m, $r, $d, $n, $i, $down, $up)
                    ON CONFLICT (source, mac, region, day) DO UPDATE SET
                        name = CASE WHEN excluded.name <> '' THEN excluded.name ELSE name END,
                        ip   = CASE WHEN excluded.ip   <> '' THEN excluded.ip   ELSE ip   END,
                        down = MAX(down, excluded.down),
                        up   = MAX(up, excluded.up)
                    """;
                cmd.Parameters.AddWithValue("$s", source);
                cmd.Parameters.AddWithValue("$m", r.Mac.ToUpperInvariant());
                cmd.Parameters.AddWithValue("$r", r.Region.ToUpperInvariant());
                cmd.Parameters.AddWithValue("$d", r.Day);
                cmd.Parameters.AddWithValue("$n", r.Name ?? "");
                cmd.Parameters.AddWithValue("$i", r.Ip ?? "");
                cmd.Parameters.AddWithValue("$down", Math.Max(0, r.DownBytes));
                cmd.Parameters.AddWithValue("$up", Math.Max(0, r.UpBytes));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Records that these devices have talked to these countries, and returns the pairs that were not known before.</summary>
    public List<(string Mac, string Region)> LearnCountryPairs(string source, IEnumerable<(string Mac, string Region)> pairs)
    {
        var fresh = new List<(string, string)>();
        lock (_lock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            foreach (var (mac, region) in pairs.Select(p => (p.Mac.ToUpperInvariant(), p.Region.ToUpperInvariant())).Distinct())
            {
                if (mac == "" || region == "") continue;
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR IGNORE INTO gear_country_known (source, mac, region, first_seen) VALUES ($s, $m, $r, $t)";
                cmd.Parameters.AddWithValue("$s", source);
                cmd.Parameters.AddWithValue("$m", mac);
                cmd.Parameters.AddWithValue("$r", region);
                cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
                if (cmd.ExecuteNonQuery() > 0) fresh.Add((mac, region));
            }
            tx.Commit();
        }
        return fresh;
    }

    /// <summary>The countries whose past week has been read, so a new pair in one of them is news.</summary>
    public HashSet<string> CountryLearned(string source) =>
        (GetSetting("countryLearned:" + source) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

    public void SetCountryLearned(string source, IEnumerable<string> regions) =>
        SetSetting("countryLearned:" + source, string.Join(",", regions.Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal)));

    /// <summary>Each device's traffic to each country, added up over the days from <paramref name="fromDay"/> (yyyy-MM-dd) on, and how many different days had a row.</summary>
    public (int Days, List<CountryTotal> Rows) GetCountryTotals(string source, string fromDay)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT mac, region, day, name, ip, down, up FROM gear_country_daily WHERE source = $s AND day >= $f ORDER BY day";
            cmd.Parameters.AddWithValue("$s", source);
            cmd.Parameters.AddWithValue("$f", fromDay);
            var days = new HashSet<string>(StringComparer.Ordinal);
            var sums = new Dictionary<(string, string), CountryTotal>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var key = (r.GetString(0), r.GetString(1));
                days.Add(r.GetString(2));
                var (name, ip, down, up) = (r.GetString(3), r.GetString(4), r.GetInt64(5), r.GetInt64(6));
                sums.TryGetValue(key, out var before);
                sums[key] = new CountryTotal(key.Item1, key.Item2, name != "" ? name : before?.Name ?? "", ip != "" ? ip : before?.Ip ?? "", (before?.Down ?? 0) + down, (before?.Up ?? 0) + up);
            }
            return (days.Count, sums.Values.ToList());
        }
    }

    /// <summary>Every kept row from <paramref name="fromDay"/> (yyyy-MM-dd) on, one per device, country and day.</summary>
    public List<CountryDay> GetCountryDays(string source, string fromDay)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT mac, region, day, name, ip, down, up, alerted_limit, alerted_usual FROM gear_country_daily WHERE source = $s AND day >= $f";
            cmd.Parameters.AddWithValue("$s", source);
            cmd.Parameters.AddWithValue("$f", fromDay);
            var rows = new List<CountryDay>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add(new CountryDay(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7) != 0, r.GetInt64(8) != 0));
            return rows;
        }
    }

    /// <summary>The earliest day a firewall has a country row for (yyyy-MM-dd), or null when nothing is kept: how long BAMF has been watching.</summary>
    public string? FirstCountryDay(string source)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT MIN(day) FROM gear_country_daily WHERE source = $s";
            cmd.Parameters.AddWithValue("$s", source);
            return cmd.ExecuteScalar() as string;
        }
    }

    /// <summary>Records that the upload alerts were sent for these rows on this day. <paramref name="limit"/> and <paramref name="usual"/> say which.</summary>
    public void MarkCountryAlerted(string source, string day, IEnumerable<(string Mac, string Region)> rows, bool limit, bool usual)
    {
        if (!limit && !usual) return;
        lock (_lock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            foreach (var (mac, region) in rows)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"UPDATE gear_country_daily SET {(limit ? "alerted_limit = 1" : "")}{(limit && usual ? ", " : "")}{(usual ? "alerted_usual = 1" : "")} WHERE source = $s AND mac = $m AND region = $r AND day = $d";
                cmd.Parameters.AddWithValue("$s", source);
                cmd.Parameters.AddWithValue("$m", mac.ToUpperInvariant());
                cmd.Parameters.AddWithValue("$r", region.ToUpperInvariant());
                cmd.Parameters.AddWithValue("$d", day);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>How many different days have a country row kept for a firewall.</summary>
    public int CountryDaysKept(string source)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(DISTINCT day) FROM gear_country_daily WHERE source = $s";
            cmd.Parameters.AddWithValue("$s", source);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>Forgets everything kept about countries for a firewall: when it is removed, or watching is switched off.</summary>
    public void ClearCountries(string source)
    {
        lock (_lock)
        {
            using var conn = Open();
            foreach (var table in new[] { "gear_country_daily", "gear_country_known" })
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"DELETE FROM {table} WHERE source = $s";
                cmd.Parameters.AddWithValue("$s", source);
                cmd.ExecuteNonQuery();
            }
            SetSetting("countryLearned:" + source, "");
        }
    }

    private static void PruneCountries(SqliteConnection conn, string cutoff)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM gear_country_daily WHERE day < $day";
        cmd.Parameters.AddWithValue("$day", cutoff.Length >= 10 ? cutoff[..10] : cutoff);
        try { cmd.ExecuteNonQuery(); } catch (SqliteException) { /* not created yet on first Init */ }
    }
}
