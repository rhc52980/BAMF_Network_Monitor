using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// One line of a Zeek JSON ssl.log: a device starting a secure (TLS) connection to a server, and whether the handshake finished. A Firewalla writes two lines
/// for one connection (both with the same uid): the first says established:false, a moment later the second says established:true. The line has the
/// address of the device but not its MAC; the name it asked the server for is what a watchlist matches. It also says where the connection went (the
/// server's address and port) and, once the handshake is done, the TLS version; those are shown with the catch and are blank when the line lacks them.
/// </summary>
public sealed record TlsHandshake(DateTimeOffset At, string Uid, string Domain, string Ip, bool Established, string DestIp = "", int DestPort = 0, string Version = "");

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
            // The four ends of the connection are "id.orig_h" and so on in the flat form, or inside an "id" object.
            var nested = r.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Object;
            var ip = Str(r, "id.orig_h");
            if (ip == "" && nested) ip = Str(id, "orig_h");
            if (ip == "") return null;
            var dest = Str(r, "id.resp_h");
            if (dest == "" && nested) dest = Str(id, "resp_h");
            var port = Port(r, "id.resp_p");
            if (port == 0 && nested) port = Port(id, "resp_p");
            return new TlsHandshake(DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(secs * 1000)), uid, domain, ip, est.GetBoolean(),
                Address(dest), port, VersionWords(Str(r, "version")));
        }
        catch (JsonException) { return null; }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Port(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var p) && p is > 0 and <= 65535 ? p : 0;

    /// <summary>A real address in its usual written form, or nothing. A bare number would otherwise parse as an IPv4 address.</summary>
    private static string Address(string s) =>
        IPAddress.TryParse(s, out var a) && (a.AddressFamily == AddressFamily.InterNetworkV6 || s.Count(c => c == '.') == 3) ? a.ToString() : "";

    /// <summary>Zeek's "TLSv13" as people write it. A version this doesn't know is kept as the log wrote it, if it looks like one.</summary>
    private static string VersionWords(string v) => v switch
    {
        "TLSv10" => "TLS 1.0",
        "TLSv11" => "TLS 1.1",
        "TLSv12" => "TLS 1.2",
        "TLSv13" => "TLS 1.3",
        "SSLv2" => "SSL 2",
        "SSLv3" => "SSL 3",
        "DTLSv10" => "DTLS 1.0",
        "DTLSv12" => "DTLS 1.2",
        "DTLSv13" => "DTLS 1.3",
        _ => v.Length <= 32 && v.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? v : "",
    };
}
