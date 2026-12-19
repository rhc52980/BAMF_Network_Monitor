using Microsoft.Data.Sqlite;

namespace LanWatch.Services;

/// <summary>
/// A firewall's bandwidth totals, one row per device per day. A firewall counts a rolling 24 hours, not a running total, so readings can't be
/// added together: a day's row is the last reading taken that day, which covers the 24 hours up to then. Seven days of rows therefore tile
/// into a week. A day BAMF wasn't reading has no rows and stays a gap; a device missing from the last reading of a day that was read
/// moved nothing. Ages out with the history retention window.
/// </summary>
public partial class HostStore
{
    /// <summary>What the days asked for add up to: each device's sum, and how many different days had a reading.</summary>
    public sealed record TotalsHistory(int DaysRecorded, string? FirstDay, List<GearTotal> Devices);

    private static void InitTotalsHistory(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS gear_totals_daily (
                source TEXT NOT NULL,
                mac    TEXT NOT NULL,
                day    TEXT NOT NULL,
                name   TEXT NOT NULL DEFAULT '',
                ip     TEXT NOT NULL DEFAULT '',
                down   INTEGER NOT NULL DEFAULT 0,
                up     INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (source, mac, day)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Makes this reading the day's: whatever an earlier reading that day said is replaced, so a device that has gone quiet since drops out.</summary>
    public void SaveTotalsDay(string source, string day, IReadOnlyCollection<GearTotal> devices)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM gear_totals_daily WHERE source = $s AND day = $d";
                del.Parameters.AddWithValue("$s", source);
                del.Parameters.AddWithValue("$d", day);
                del.ExecuteNonQuery();
            }
            foreach (var t in devices)
            {
                if (t.Mac == "") continue;
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR REPLACE INTO gear_totals_daily (source, mac, day, name, ip, down, up)
                    VALUES ($s, $m, $d, $n, $i, $down, $up)
                    """;
                ins.Parameters.AddWithValue("$s", source);
                ins.Parameters.AddWithValue("$m", t.Mac.ToUpperInvariant());
                ins.Parameters.AddWithValue("$d", day);
                ins.Parameters.AddWithValue("$n", t.Name ?? "");
                ins.Parameters.AddWithValue("$i", t.Ip ?? "");
                ins.Parameters.AddWithValue("$down", Math.Max(0, t.DownBytes));
                ins.Parameters.AddWithValue("$up", Math.Max(0, t.UpBytes));
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Each device's download and upload added up over the days from <paramref name="fromDay"/> (yyyy-MM-dd) on, with the name and address of its latest row.</summary>
    public TotalsHistory GetTotalsHistory(string source, string fromDay)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT mac, day, name, ip, down, up FROM gear_totals_daily WHERE source = $s AND day >= $f ORDER BY day";
            cmd.Parameters.AddWithValue("$s", source);
            cmd.Parameters.AddWithValue("$f", fromDay);
            var days = new HashSet<string>(StringComparer.Ordinal);
            var sums = new Dictionary<string, GearTotal>(StringComparer.OrdinalIgnoreCase);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var mac = r.GetString(0);
                days.Add(r.GetString(1));
                var (name, ip, down, up) = (r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5));
                sums.TryGetValue(mac, out var before);
                // Rows come oldest first, so the name and address kept are the newest that had one.
                sums[mac] = new GearTotal(source, mac, name != "" ? name : before?.Name ?? "", ip != "" ? ip : before?.Ip ?? "", (before?.DownBytes ?? 0) + down, (before?.UpBytes ?? 0) + up);
            }
            return new TotalsHistory(days.Count, days.Count == 0 ? null : days.Min(), sums.Values.ToList());
        }
    }

    /// <summary>One device's download and upload on one day, as the firewall's last reading that day counted it.</summary>
    public sealed record DeviceDay(string Day, long Down, long Up);

    /// <summary>
    /// The days from <paramref name="fromDay"/> on that the firewall was read at all, and one device's figure on each (a day it was read
    /// but the device isn't in has no row: it moved nothing). Telling the two apart is what lets a day nobody was reading stay a gap.
    /// </summary>
    public (HashSet<string> DaysRead, List<DeviceDay> Days) GetDeviceTotalsDays(string source, string mac, string fromDay)
    {
        lock (_lock)
        {
            using var conn = Open();
            var read = new HashSet<string>(StringComparer.Ordinal);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT DISTINCT day FROM gear_totals_daily WHERE source = $s AND day >= $f";
                cmd.Parameters.AddWithValue("$s", source);
                cmd.Parameters.AddWithValue("$f", fromDay);
                using var r = cmd.ExecuteReader();
                while (r.Read()) read.Add(r.GetString(0));
            }
            var days = new List<DeviceDay>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT day, down, up FROM gear_totals_daily WHERE source = $s AND mac = $m AND day >= $f ORDER BY day";
                cmd.Parameters.AddWithValue("$s", source);
                cmd.Parameters.AddWithValue("$m", mac.ToUpperInvariant());
                cmd.Parameters.AddWithValue("$f", fromDay);
                using var r = cmd.ExecuteReader();
                while (r.Read()) days.Add(new DeviceDay(r.GetString(0), r.GetInt64(1), r.GetInt64(2)));
            }
            return (read, days);
        }
    }

    /// <summary>How many different days a firewall has a reading kept for.</summary>
    public int TotalsHistoryDays(string source)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(DISTINCT day) FROM gear_totals_daily WHERE source = $s";
            cmd.Parameters.AddWithValue("$s", source);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>Forgets a firewall's whole history: when it is removed.</summary>
    public void ClearTotalsHistory(string source)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM gear_totals_daily WHERE source = $s";
            cmd.Parameters.AddWithValue("$s", source);
            cmd.ExecuteNonQuery();
        }
    }

    private static void PruneTotalsHistory(SqliteConnection conn, string cutoff)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM gear_totals_daily WHERE day < $day";
        cmd.Parameters.AddWithValue("$day", cutoff.Length >= 10 ? cutoff[..10] : cutoff);
        try { cmd.ExecuteNonQuery(); } catch (SqliteException) { /* not created yet on first Init */ }
    }
}
