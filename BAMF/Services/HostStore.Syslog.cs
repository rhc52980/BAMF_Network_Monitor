using Microsoft.Data.Sqlite;

namespace LanWatch.Services;

/// <summary>
/// Firewall events from syslog: the switch, port and list of senders (settings), and what the firewall blocked a device from reaching, grouped by device,
/// destination and hour so a chatty device is one row an hour and not one for each packet. Kept for 14 days.
/// </summary>
public partial class HostStore
{
    public const int SyslogKeepDays = 14;
    public const int SyslogMostRows = 50000;

    public sealed record SyslogBlock(string Hour, string Mac, string Ip, string Device, string Dst, int Port, string Proto, string Interface, int Count, string Last);
    public sealed record SyslogDestination(string Dst, int Port, string Proto, int Count, string Last);
    public sealed record SyslogDevice(string Client, string Mac, string Ip, string Device, int Count, string Last, List<SyslogDestination> Top);

    private static void InitSyslog(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS syslog_blocks (
                id     INTEGER PRIMARY KEY AUTOINCREMENT,
                hour   TEXT NOT NULL,
                client TEXT NOT NULL,
                mac    TEXT NOT NULL,
                ip     TEXT NOT NULL,
                device TEXT NOT NULL,
                dst    TEXT NOT NULL,
                port   INTEGER NOT NULL,
                proto  TEXT NOT NULL,
                iface  TEXT NOT NULL,
                n      INTEGER NOT NULL,
                last   TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ux_syslog_blocks_key ON syslog_blocks (hour, client, dst, port, proto);
            CREATE INDEX IF NOT EXISTS ix_syslog_blocks_last ON syslog_blocks (last);
            """;
        cmd.ExecuteNonQuery();
    }

    public bool SyslogOn => GetSetting("syslogOn") == "true";
    public bool SyslogAlertBlocks => GetSetting("syslogAlertBlocks") == "true";
    public int SyslogPort => int.TryParse(GetSetting("syslogPort"), out var p) && p is >= 1 and <= 65535 ? p : SyslogListener.DefaultPort;

    /// <summary>The addresses allowed to send, one per line in the setting.</summary>
    public List<string> SyslogAllow => (GetSetting("syslogAllow") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Adds to the hour's row for this device and destination, or starts it.</summary>
    public void AddSyslogBlock(DateTime hourUtc, string client, string mac, string ip, string device, string dst, int port, string proto, string iface, int count, DateTimeOffset last)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO syslog_blocks (hour, client, mac, ip, device, dst, port, proto, iface, n, last)
                VALUES ($h, $c, $m, $ip, $d, $dst, $p, $pr, $if, $n, $l)
                ON CONFLICT (hour, client, dst, port, proto) DO UPDATE SET
                    n = n + excluded.n, last = max(last, excluded.last), iface = excluded.iface, device = excluded.device, ip = excluded.ip
                """;
            cmd.Parameters.AddWithValue("$h", hourUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$c", client);
            cmd.Parameters.AddWithValue("$m", mac);
            cmd.Parameters.AddWithValue("$ip", ip);
            cmd.Parameters.AddWithValue("$d", device.Length > 200 ? device[..200] : device);
            cmd.Parameters.AddWithValue("$dst", dst);
            cmd.Parameters.AddWithValue("$p", port);
            cmd.Parameters.AddWithValue("$pr", proto);
            cmd.Parameters.AddWithValue("$if", iface);
            cmd.Parameters.AddWithValue("$n", count);
            cmd.Parameters.AddWithValue("$l", last.UtcDateTime.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Whether this device has been blocked from this destination since a time (it decides whether a block is news).</summary>
    public bool SyslogBlockedSince(string client, string dst, int port, string proto, DateTime sinceUtc)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM syslog_blocks WHERE client = $c AND dst = $d AND port = $p AND proto = $pr AND last >= $s LIMIT 1";
            cmd.Parameters.AddWithValue("$c", client);
            cmd.Parameters.AddWithValue("$d", dst);
            cmd.Parameters.AddWithValue("$p", port);
            cmd.Parameters.AddWithValue("$pr", proto);
            cmd.Parameters.AddWithValue("$s", sinceUtc.ToString("o"));
            return cmd.ExecuteScalar() is not null;
        }
    }

    /// <summary>The newest rows first, for one device (its MAC, or its address when it has none) or all.</summary>
    public List<SyslogBlock> GetSyslogBlocks(string? client, int limit)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT hour, mac, ip, device, dst, port, proto, iface, n, last FROM syslog_blocks "
                + (client is null ? "" : "WHERE client = $c ") + "ORDER BY last DESC, id DESC LIMIT $n";
            if (client is not null) cmd.Parameters.AddWithValue("$c", client);
            cmd.Parameters.AddWithValue("$n", Math.Clamp(limit, 1, 1000));
            using var r = cmd.ExecuteReader();
            var list = new List<SyslogBlock>();
            while (r.Read())
                list.Add(new SyslogBlock(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetString(6), r.GetString(7), r.GetInt32(8), r.GetString(9)));
            return list;
        }
    }

    /// <summary>Per device since a time: how many blocks, and the five destinations it was blocked from most. Busiest device first.</summary>
    public List<SyslogDevice> SyslogSummary(DateTime sinceUtc, int most = 100)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT client, MAX(mac), MAX(ip), MAX(device), SUM(n), MAX(last) FROM syslog_blocks WHERE last >= $s
                GROUP BY client ORDER BY SUM(n) DESC LIMIT $m
                """;
            cmd.Parameters.AddWithValue("$s", sinceUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$m", Math.Clamp(most, 1, 500));
            var devices = new List<SyslogDevice>();
            using (var r = cmd.ExecuteReader())
                while (r.Read()) devices.Add(new SyslogDevice(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetString(5), new()));
            if (devices.Count == 0) return devices;

            using var top = conn.CreateCommand();
            top.CommandText = """
                SELECT client, dst, port, proto, total, last FROM (
                    SELECT client, dst, port, proto, SUM(n) AS total, MAX(last) AS last,
                           ROW_NUMBER() OVER (PARTITION BY client ORDER BY SUM(n) DESC, MAX(last) DESC) AS rn
                    FROM syslog_blocks WHERE last >= $s GROUP BY client, dst, port, proto
                ) WHERE rn <= 5 ORDER BY client, rn
                """;
            top.Parameters.AddWithValue("$s", sinceUtc.ToString("o"));
            var byClient = devices.ToDictionary(d => d.Client);
            using var t = top.ExecuteReader();
            while (t.Read())
                if (byClient.TryGetValue(t.GetString(0), out var d))
                    d.Top.Add(new SyslogDestination(t.GetString(1), t.GetInt32(2), t.GetString(3), t.GetInt32(4), t.GetString(5)));
            return devices;
        }
    }

    /// <summary>Drops what is older than the keep time, then the oldest rows past the most it holds.</summary>
    public void PruneSyslogBlocks(DateTime beforeUtc)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM syslog_blocks WHERE last < $b;
                DELETE FROM syslog_blocks WHERE id NOT IN (SELECT id FROM syslog_blocks ORDER BY last DESC, id DESC LIMIT $m);
                """;
            cmd.Parameters.AddWithValue("$b", beforeUtc.ToString("o"));
            cmd.Parameters.AddWithValue("$m", SyslogMostRows);
            cmd.ExecuteNonQuery();
        }
    }
}
