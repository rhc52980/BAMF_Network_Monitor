using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// One line of a Zeek JSON ssl.log: a device starting a secure (TLS) connection to a server, and whether the handshake finished. A Firewalla writes two lines
/// for one connection (both with the same uid): the first says established:false, a moment later the second says established:true. The line has the
/// address of the device but not its MAC; the name it asked the server for is what a watchlist matches.
/// </summary>
public sealed record TlsHandshake(DateTimeOffset At, string Uid, string Domain, string Ip, bool Established);

public static class ZeekSsl
{
    public static TlsHandshake? Parse(string line)
    {
        line = line.Trim();
        if (line.Length < 2 || line[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (!r.TryGetProperty("ts", out var ts) || ts.ValueKind != JsonValueKind.Number || !ts.TryGetDouble(out var secs) || secs < 1e9 || secs > 4e9) return null;
            var uid = Str(r, "uid");
            var domain = ZeekDns.NormalizeDomain(Str(r, "server_name"));
            if (uid == "" || uid.Length > 64 || domain == "") return null;
            // Without a yes or no there is nothing to say about the connection; a missing one is not a "no".
            if (!r.TryGetProperty("established", out var est) || est.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            var ip = Str(r, "id.orig_h");
            if (ip == "" && r.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Object) ip = Str(id, "orig_h");
            if (ip == "") return null;
            return new TlsHandshake(DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(secs * 1000)), uid, domain, ip, est.GetBoolean());
        }
        catch (JsonException) { return null; }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
