using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LanWatch.Services;

/// <summary>
/// Device details: what you know about a device that BAMF can't see from the network. Make, model, serial number, firmware,
/// when and where it was bought, when its warranty ends, what it draws, whether its address is fixed, and any rows of your own
/// (a GPU, an asset tag). Kept per device, switched on in Settings, searched with the rest of the list and exported as a CSV.
/// </summary>
public partial class HostStore
{
    public const int MaxDetailCustomRows = 20, MaxDetailLabel = 40, MaxDetailValue = 200, MaxDetailText = 80;
    public static readonly string[] DetailAddressKinds = { "", "static", "reserved", "dynamic" };

    /// <summary>Whether the Details section is offered. Off by default; what was saved stays when it is off.</summary>
    public bool DeviceDetailsEnabled => GetSetting("deviceDetails") == "true";

    public record DetailRow(string Label, string Value);

    public record DeviceDetails(string Make, string Model, string Serial, string Firmware, string Purchased, string BoughtFrom,
        string Warranty, double? Watts, string Address, List<DetailRow> Custom, string Updated);

    private static void InitDetails(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS host_details (
                host_id    INTEGER PRIMARY KEY,
                make       TEXT NOT NULL DEFAULT '',
                model      TEXT NOT NULL DEFAULT '',
                serial     TEXT NOT NULL DEFAULT '',
                firmware   TEXT NOT NULL DEFAULT '',
                purchased  TEXT NOT NULL DEFAULT '',
                bought_from TEXT NOT NULL DEFAULT '',
                warranty   TEXT NOT NULL DEFAULT '',
                watts      REAL,
                address    TEXT NOT NULL DEFAULT '',
                custom     TEXT NOT NULL DEFAULT '[]',
                updated    TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private static DeviceDetails ReadDetails(SqliteDataReader r)
    {
        var custom = new List<DetailRow>();
        try { custom = JsonSerializer.Deserialize<List<DetailRow>>(r.GetString(10)) ?? new(); } catch (JsonException) { }
        return new(r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
            r.GetString(7), r.IsDBNull(8) ? null : r.GetDouble(8), r.GetString(9), custom, r.GetString(11));
    }

    private const string DetailColumns = "host_id, make, model, serial, firmware, purchased, bought_from, warranty, watts, address, custom, updated";

    /// <summary>Everything saved, by device.</summary>
    public Dictionary<long, DeviceDetails> GetAllDetails()
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {DetailColumns} FROM host_details";
            var map = new Dictionary<long, DeviceDetails>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) map[r.GetInt64(0)] = ReadDetails(r);
            return map;
        }
    }

    public DeviceDetails? GetDetails(long hostId)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT {DetailColumns} FROM host_details WHERE host_id = $h";
            cmd.Parameters.AddWithValue("$h", hostId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadDetails(r) : null;
        }
    }

    private static string? CleanDetailText(string? raw, string what, int max, out string clean)
    {
        clean = string.Join(' ', (raw ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > max) return $"{what} can be at most {max} characters.";
        if (clean.Any(char.IsControl)) return $"{what} has a character that can't be kept.";
        return null;
    }

    private static string? CleanDetailDate(string? raw, string what, out string clean)
    {
        clean = (raw ?? "").Trim();
        if (clean.Length == 0) return null;
        if (!DateTime.TryParseExact(clean, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || d.Year < 1980 || d.Year > 2100)
            return $"{what} needs to be a date like 2026-12-05.";
        return null;
    }

    /// <summary>Saves a device's details, replacing what was there. All empty clears them. Returns an error for the user, or null.</summary>
    public string? SetDetails(long hostId, string? make, string? model, string? serial, string? firmware, string? purchased, string? boughtFrom,
        string? warranty, double? watts, string? address, IEnumerable<DetailRow>? custom)
    {
        string? e;
        if ((e = CleanDetailText(make, "Make", MaxDetailText, out var mk)) is not null) return e;
        if ((e = CleanDetailText(model, "Model", MaxDetailText, out var md)) is not null) return e;
        if ((e = CleanDetailText(serial, "Serial number", MaxDetailText, out var sn)) is not null) return e;
        if ((e = CleanDetailText(firmware, "Firmware", MaxDetailText, out var fw)) is not null) return e;
        if ((e = CleanDetailText(boughtFrom, "Where it was bought", MaxDetailText, out var bf)) is not null) return e;
        if ((e = CleanDetailDate(purchased, "The purchase date", out var pd)) is not null) return e;
        if ((e = CleanDetailDate(warranty, "The warranty date", out var wd)) is not null) return e;
        double? w = null;
        if (watts is double wv)
        {
            if (double.IsNaN(wv) || double.IsInfinity(wv) || wv < 0 || wv > 100000) return "Power draw needs to be between 0 and 100000 watts.";
            w = Math.Round(wv, 1);
        }
        var ak = (address ?? "").Trim().ToLowerInvariant();
        if (!DetailAddressKinds.Contains(ak)) return "The address type is static, reserved or dynamic.";
        var rows = new List<DetailRow>();
        foreach (var row in custom ?? Enumerable.Empty<DetailRow>())
        {
            if ((e = CleanDetailText(row?.Label, "A label", MaxDetailLabel, out var lb)) is not null) return e;
            if ((e = CleanDetailText(row?.Value, "A value", MaxDetailValue, out var vl)) is not null) return e;
            if (lb.Length == 0 && vl.Length == 0) continue;
            if (lb.Length == 0) return "Give each of your own rows a label.";
            if (rows.Any(x => string.Equals(x.Label, lb, StringComparison.OrdinalIgnoreCase))) return $"There are two rows called \"{lb}\".";
            rows.Add(new(lb, vl));
        }
        if (rows.Count > MaxDetailCustomRows) return $"At most {MaxDetailCustomRows} rows of your own on a device.";

        lock (_lock)
        {
            using var conn = Open();
            if (GetByIdInternal(conn, hostId) is null) return "That device no longer exists.";
            using var cmd = conn.CreateCommand();
            if (mk.Length + md.Length + sn.Length + fw.Length + bf.Length + pd.Length + wd.Length + ak.Length == 0 && w is null && rows.Count == 0)
            {
                cmd.CommandText = "DELETE FROM host_details WHERE host_id = $h";
                cmd.Parameters.AddWithValue("$h", hostId);
                cmd.ExecuteNonQuery();
                return null;
            }
            cmd.CommandText = """
                INSERT INTO host_details (host_id, make, model, serial, firmware, purchased, bought_from, warranty, watts, address, custom, updated)
                VALUES ($h, $mk, $md, $sn, $fw, $pd, $bf, $wd, $w, $ak, $c, $u)
                ON CONFLICT(host_id) DO UPDATE SET make = $mk, model = $md, serial = $sn, firmware = $fw, purchased = $pd, bought_from = $bf,
                    warranty = $wd, watts = $w, address = $ak, custom = $c, updated = $u
                """;
            cmd.Parameters.AddWithValue("$h", hostId);
            cmd.Parameters.AddWithValue("$mk", mk); cmd.Parameters.AddWithValue("$md", md); cmd.Parameters.AddWithValue("$sn", sn);
            cmd.Parameters.AddWithValue("$fw", fw); cmd.Parameters.AddWithValue("$pd", pd); cmd.Parameters.AddWithValue("$bf", bf);
            cmd.Parameters.AddWithValue("$wd", wd); cmd.Parameters.AddWithValue("$ak", ak);
            cmd.Parameters.AddWithValue("$w", (object?)w ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$c", JsonSerializer.Serialize(rows));
            cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
            return null;
        }
    }

    private static void ForgetDetails(SqliteConnection conn, long hostId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM host_details WHERE host_id = $h";
        cmd.Parameters.AddWithValue("$h", hostId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The details as a CSV, one row a device, with a column for each of the labels people used. Cells that a spreadsheet would
    /// read as a formula get a quote in front. Only devices with details, or every device when <paramref name="all"/> is set.</summary>
    public string DetailsCsv(bool all)
    {
        var details = GetAllDetails();
        var tags = GetTags();
        var hosts = GetAll().Where(h => !h.Forgotten && (all || details.ContainsKey(h.Id)))
            .OrderBy(h => h.Subnet, StringComparer.Ordinal).ThenBy(h => h.Ip, StringComparer.Ordinal).ToList();
        var labels = hosts.Where(h => details.ContainsKey(h.Id)).SelectMany(h => details[h.Id].Custom.Select(c => c.Label))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
        static string Cell(string? s)
        {
            s ??= "";
            if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
        var sb = new System.Text.StringBuilder();
        var head = new List<string> { "Name", "IP address", "MAC address", "Network", "Online", "Make", "Model", "Serial number", "Firmware", "Purchased",
            "Bought from", "Warranty until", "Power (W)", "Address type", "Tags", "Note", "HW specs saved" };
        head.AddRange(labels);
        sb.Append(string.Join(",", head.Select(Cell))).Append("\r\n");
        foreach (var h in hosts)
        {
            details.TryGetValue(h.Id, out var d);
            var name = h.CustomName != "" ? h.CustomName : h.Hostname != "" ? h.Hostname : h.Mac;
            var row = new List<string> { name, h.Ip, h.Mac, h.Subnet, h.Online ? "yes" : "no", d?.Make ?? "", d?.Model ?? "", d?.Serial ?? "", d?.Firmware ?? "",
                d?.Purchased ?? "", d?.BoughtFrom ?? "", d?.Warranty ?? "", d?.Watts?.ToString("0.#", CultureInfo.InvariantCulture) ?? "", d?.Address ?? "",
                tags.TryGetValue(h.Id, out var tg) ? string.Join("; ", tg) : "", h.Note, d?.Updated ?? "" };
            foreach (var l in labels) row.Add(d?.Custom.FirstOrDefault(c => string.Equals(c.Label, l, StringComparison.OrdinalIgnoreCase))?.Value ?? "");
            sb.Append(string.Join(",", row.Select(Cell))).Append("\r\n");
        }
        return sb.ToString();
    }
}
