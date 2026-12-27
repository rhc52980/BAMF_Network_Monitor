using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// The home's public address, as the internet sees it. BAMF never goes looking for it on its own: it
/// learns it from two things it already does, the speed test (Cloudflare says which address a request
/// came from) and the daily GreyNoise check (which has to learn the address to look it up). Whichever
/// is newest wins. What's kept is the address, where it came from, when it was last confirmed, since
/// when it has been this address, and what it was before it changed. Every address it has ever been is kept as well, in a small table that
/// is never trimmed: a change happens a few times a year at most, and "how often does my provider move me" is only answerable from all of them.
/// </summary>
public partial class HostStore
{
    public sealed record ExternalIp(string Ip, string Source, string At, string Since, string? Previous, string? ChangedAt);

    /// <summary>One address the internet has seen this network at: when it was first and last seen, how long that was, and how long it stood until the next one.</summary>
    public sealed record IpHistoryRow(string Ip, string FirstSeen, string LastSeen, double ObservedHours, double InUseHours, bool Current);

    /// <summary>Every address, newest first, and how many times it changed in the last 30, 90, 180 and 365 days. The first address learned is not a change.</summary>
    public sealed record IpHistory(List<IpHistoryRow> Rows, int Changes30, int Changes90, int Changes180, int Changes365, string? TrackedSince);

    private static void InitExternalIpHistory(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS external_ip_history (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                ip         TEXT NOT NULL,
                first_seen TEXT NOT NULL,
                last_seen  TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
        // A server that knew its address before the table existed starts the history from that one: the most that can honestly be said.
        using var have = conn.CreateCommand();
        have.CommandText = "SELECT COUNT(*) FROM external_ip_history";
        if ((long)have.ExecuteScalar()! > 0) return;
        using var cur = conn.CreateCommand();
        cur.CommandText = "SELECT value FROM settings WHERE key = 'externalIp'";
        if (cur.ExecuteScalar() is not string json) return;
        ExternalIp? x;
        try { x = JsonSerializer.Deserialize<ExternalIp>(json); } catch (JsonException) { return; }
        if (x is null || x.Ip == "") return;
        using var ins = conn.CreateCommand();
        ins.CommandText = "INSERT INTO external_ip_history (ip, first_seen, last_seen) VALUES ($ip, $f, $l)";
        ins.Parameters.AddWithValue("$ip", x.Ip);
        ins.Parameters.AddWithValue("$f", x.Since);
        ins.Parameters.AddWithValue("$l", x.At);
        ins.ExecuteNonQuery();
    }

    /// <summary>Keeps the history in step with what was just learned: the same address as the last one moves its last-seen on, a different one is a new row.</summary>
    private void RecordIpHistory(string address, ExternalIp? was, string now)
    {
        lock (_lock)
        {
            using var conn = Open();
            string? lastIp = null; long lastId = 0;
            using (var q = conn.CreateCommand())
            {
                q.CommandText = "SELECT id, ip FROM external_ip_history ORDER BY id DESC LIMIT 1";
                using var r = q.ExecuteReader();
                if (r.Read()) { lastId = r.GetInt64(0); lastIp = r.GetString(1); }
            }
            void Insert(string ip, string first, string last)
            {
                using var c = conn.CreateCommand();
                c.CommandText = "INSERT INTO external_ip_history (ip, first_seen, last_seen) VALUES ($ip, $f, $l)";
                c.Parameters.AddWithValue("$ip", ip); c.Parameters.AddWithValue("$f", first); c.Parameters.AddWithValue("$l", last);
                c.ExecuteNonQuery();
            }
            // Known before there was a history (and not seeded): start it from what was known.
            if (lastIp is null && was is not null) Insert(was.Ip, was.Since, was.At);
            if (lastIp is not null && lastIp == address)
            {
                using var u = conn.CreateCommand();
                u.CommandText = "UPDATE external_ip_history SET last_seen = $l WHERE id = $id";
                u.Parameters.AddWithValue("$l", now); u.Parameters.AddWithValue("$id", lastId);
                u.ExecuteNonQuery();
            }
            else if (lastIp is null && was is not null && was.Ip == address)
            {
                using var u = conn.CreateCommand();
                u.CommandText = "UPDATE external_ip_history SET last_seen = $l WHERE id = (SELECT MAX(id) FROM external_ip_history)";
                u.Parameters.AddWithValue("$l", now);
                u.ExecuteNonQuery();
            }
            else Insert(address, now, now);
        }
    }

    public IpHistory GetExternalIpHistory(DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        var all = new List<(string Ip, DateTime First, DateTime Last, string FirstText, string LastText)>();
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ip, first_seen, last_seen FROM external_ip_history ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var f = r.GetString(1); var l = r.GetString(2);
                if (!DateTime.TryParse(f, null, System.Globalization.DateTimeStyles.RoundtripKind, out var fd)) continue;
                if (!DateTime.TryParse(l, null, System.Globalization.DateTimeStyles.RoundtripKind, out var ld)) ld = fd;
                all.Add((r.GetString(0), fd.ToUniversalTime(), ld.ToUniversalTime(), f, l));
            }
        }
        var rows = new List<IpHistoryRow>();
        for (var i = 0; i < all.Count; i++)
        {
            var a = all[i];
            var current = i == all.Count - 1;
            // Observed: first to last time it was actually seen. In use: until the next one was seen (or until now, for the one it is).
            var inUse = ((current ? now : all[i + 1].First) - a.First).TotalHours;
            rows.Add(new IpHistoryRow(a.Ip, a.FirstText, a.LastText, Math.Max(0, (a.Last - a.First).TotalHours), Math.Max(0, inUse), current));
        }
        rows.Reverse();
        int Changes(int days) => all.Skip(1).Count(a => a.First >= now.AddDays(-days));
        return new IpHistory(rows, Changes(30), Changes(90), Changes(180), Changes(365), all.Count > 0 ? all[0].FirstText : null);
    }

    public ExternalIp? GetExternalIp()
    {
        try { return JsonSerializer.Deserialize<ExternalIp>(GetSetting("externalIp") ?? "null"); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Notes the public address a check just learned. Anything that isn't a public address is ignored.
    /// True if it's a different address from the one before (the first one learned doesn't count).
    /// </summary>
    public bool RecordExternalIp(string? text, string source, DateTime? at = null)
    {
        text = (text ?? "").Trim();
        // .NET reads "1.2.3" as an address; an IPv4 answer has to be four numbers.
        if (!IPAddress.TryParse(text, out var ip) || (ip.AddressFamily == AddressFamily.InterNetwork && text.Count(c => c == '.') != 3) || !IsPublicAddress(ip)) return false;
        var now = (at ?? DateTime.UtcNow).ToString("o");
        var was = GetExternalIp();
        var address = ip.ToString();
        ExternalIp next;
        bool changed;
        if (was is null) { next = new ExternalIp(address, source, now, now, null, null); changed = false; }
        else if (was.Ip == address) { next = was with { Source = source, At = now }; changed = false; }
        else { next = new ExternalIp(address, source, now, now, was.Ip, now); changed = true; }
        SetSetting("externalIp", JsonSerializer.Serialize(next));
        RecordIpHistory(address, was, now);
        return changed;
    }

    /// <summary>A public address: not private, loopback, link-local, unspecified or multicast. A shared (carrier-grade NAT) address counts.</summary>
    internal static bool IsPublicAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.None)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC);
        var b = ip.GetAddressBytes();
        return !(b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || b[0] >= 224);
    }
}
