using Microsoft.Data.Sqlite;

namespace LanWatch.Services;

/// <summary>
/// A firewall's alarms as BAMF read them, one row each, kept for a month: what it was, which device, where it was going, and whether BAMF
/// told you about it, held it back as a repeat, or only found it already there when it started reading. Nothing else is kept of an alarm.
/// </summary>
public partial class HostStore
{
    /// <summary>How long an alarm is kept.</summary>
    public const int AlarmHistoryDays = 30;

    /// <summary>The most rows one read of the history returns.</summary>
    public const int MostAlarmRows = 1000;

    /// <summary>One alarm. Status is "told", "held" (a repeat BAMF didn't alert on) or "earlier" (already there when BAMF began reading).</summary>
    public sealed record AlarmLogRow(string At, string Title, string Mac, string Who, string Remote, string Region, string Message, string Status);

    private static void InitAlarmLog(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS gear_alarm_log (
                source  TEXT NOT NULL,
                ref     TEXT NOT NULL,
                at      TEXT NOT NULL,
                title   TEXT NOT NULL,
                mac     TEXT NOT NULL DEFAULT '',
                who     TEXT NOT NULL DEFAULT '',
                remote  TEXT NOT NULL DEFAULT '',
                region  TEXT NOT NULL DEFAULT '',
                message TEXT NOT NULL DEFAULT '',
                status  TEXT NOT NULL,
                PRIMARY KEY (source, ref)
            );
            CREATE INDEX IF NOT EXISTS gear_alarm_log_at ON gear_alarm_log (source, at);
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Keeps these alarms. One already kept (the same alarm read again) is left as it was, so the status it had stays true.</summary>
    public void SaveAlarmLog(string source, IEnumerable<(GearEvent Event, string Status)> alarms)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            foreach (var (e, status) in alarms)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR IGNORE INTO gear_alarm_log (source, ref, at, title, mac, who, remote, region, message, status)
                    VALUES ($s, $ref, $at, $t, $m, $w, $rem, $reg, $msg, $st)
                    """;
                cmd.Parameters.AddWithValue("$s", source);
                cmd.Parameters.AddWithValue("$ref", e.Id != "" ? e.Id : $"{e.At}|{e.Title}|{e.Mac}");
                cmd.Parameters.AddWithValue("$at", e.At);
                cmd.Parameters.AddWithValue("$t", e.Title);
                cmd.Parameters.AddWithValue("$m", e.Mac);
                cmd.Parameters.AddWithValue("$w", e.Who);
                cmd.Parameters.AddWithValue("$rem", e.Remote);
                cmd.Parameters.AddWithValue("$reg", e.Region);
                cmd.Parameters.AddWithValue("$msg", e.Detail.Length > 600 ? e.Detail[..600] : e.Detail);
                cmd.Parameters.AddWithValue("$st", status);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>The alarms since a time, newest first, and how many there were in all (the list stops at <see cref="MostAlarmRows"/>).</summary>
    public (List<AlarmLogRow> Rows, int Total) GetAlarmLog(string source, string sinceIso)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var count = conn.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM gear_alarm_log WHERE source = $s AND at >= $since";
            count.Parameters.AddWithValue("$s", source);
            count.Parameters.AddWithValue("$since", sinceIso);
            var total = Convert.ToInt32(count.ExecuteScalar());
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT at, title, mac, who, remote, region, message, status FROM gear_alarm_log WHERE source = $s AND at >= $since ORDER BY at DESC, ref LIMIT {MostAlarmRows}";
            cmd.Parameters.AddWithValue("$s", source);
            cmd.Parameters.AddWithValue("$since", sinceIso);
            var rows = new List<AlarmLogRow>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add(new AlarmLogRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7)));
            return (rows, total);
        }
    }

    /// <summary>How many alarms are kept.</summary>
    public int CountAlarmLog(string source)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM gear_alarm_log WHERE source = $s";
            cmd.Parameters.AddWithValue("$s", source);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>Forgets the alarms older than the keeping time.</summary>
    public void PruneAlarmLog(string source, DateTime nowUtc)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM gear_alarm_log WHERE source = $s AND at < $before";
            cmd.Parameters.AddWithValue("$s", source);
            cmd.Parameters.AddWithValue("$before", nowUtc.AddDays(-AlarmHistoryDays).ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearAlarmLog(string source)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM gear_alarm_log WHERE source = $s";
            cmd.Parameters.AddWithValue("$s", source);
            cmd.ExecuteNonQuery();
        }
    }
}
