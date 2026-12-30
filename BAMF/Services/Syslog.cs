using System.Net;
using System.Text.RegularExpressions;

namespace LanWatch.Services;

/// <summary>One syslog message, taken apart: the program that wrote it (filterlog, dhcpd...) and what it said. When it was sent isn't kept: BAMF uses the time it arrived.</summary>
public sealed record SyslogMessage(string App, string Text);

/// <summary>
/// Reads the two syslog framings routers send over UDP: the older one (RFC 3164, "&lt;134&gt;Dec 30 12:00:00 host filterlog[123]: ...") and the newer one
/// (RFC 5424, "&lt;134&gt;1 2026-12-30T12:00:00Z host filterlog 123 - - ..."). The sender's own clock is ignored, since the older form has no year or zone and
/// a wrong clock should not move events around.
/// </summary>
public static class Syslog
{
    /// <summary>Longer datagrams are cut here: a firewall log line is a few hundred bytes.</summary>
    public const int MaxDatagram = 4096;

    private static readonly Regex Classic = new(
        @"^(?:[A-Z][a-z]{2} [ \d]\d \d\d:\d\d:\d\d )?(?:(?<host>[^\s:]+) )?(?<tag>[A-Za-z0-9_.\-/]+)(?:\[\d+\])?: ?(?<msg>.*)$",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    public static SyslogMessage? Parse(string datagram)
    {
        var s = datagram.Trim('\0', '\r', '\n', ' ');
        if (s.Length == 0) return null;
        if (s[0] == '<')
        {
            var close = s.IndexOf('>');
            if (close < 2 || close > 5 || !s.AsSpan(1, close - 1).ToString().All(char.IsDigit)) return null;
            s = s[(close + 1)..];
        }
        // RFC 5424: a version number, then timestamp, host, app, process id, message id, structured data, message.
        if (s.StartsWith("1 ", StringComparison.Ordinal)) return ParseModern(s[2..]);
        var m = Classic.Match(s);
        return m.Success ? new SyslogMessage(m.Groups["tag"].Value, m.Groups["msg"].Value) : null;
    }

    private static SyslogMessage? ParseModern(string s)
    {
        // timestamp host app procid msgid
        var parts = new List<string>();
        var at = 0;
        for (var i = 0; i < 5; i++)
        {
            var sp = s.IndexOf(' ', at);
            if (sp < 0) return null;
            parts.Add(s[at..sp]);
            at = sp + 1;
        }
        var rest = s[at..];
        if (rest.StartsWith('-')) rest = rest.Length > 1 ? rest[1..].TrimStart() : "";
        else if (rest.StartsWith('['))
        {
            // Structured data: one or more [..] groups, in which a quote may be escaped with a backslash.
            var i = 0;
            while (i < rest.Length && rest[i] == '[')
            {
                var inQuote = false;
                i++;
                while (i < rest.Length && (inQuote || rest[i] != ']'))
                {
                    if (rest[i] == '\\') i++;
                    else if (rest[i] == '"') inQuote = !inQuote;
                    i++;
                }
                i++;
            }
            rest = i < rest.Length ? rest[i..].TrimStart() : "";
        }
        else return null;
        var app = parts[2];
        return app is "" or "-" ? null : new SyslogMessage(app, rest);
    }
}

/// <summary>One line of a firewall's filter log. Action is pass, block or reject.</summary>
public sealed record FilterEntry(string Action, string Direction, string Interface, string Proto, string Src, string Dst, int Port);

/// <summary>
/// The filter log of OPNsense and pfSense ("filterlog"): one comma separated line for each packet a rule logged. The first nine fields are always the rule, the
/// interface, the action (pass, block, reject), the direction and the IP version; the rest depend on the version and the protocol.
/// </summary>
public static class FilterLog
{
    public static FilterEntry? Parse(string text)
    {
        var f = text.Split(',');
        if (f.Length < 17) return null;
        var action = f[6].Trim().ToLowerInvariant();
        if (action.Length == 0 || action.Length > 12) return null;
        string proto, src, dst, port = "";
        if (f[8] == "4")
        {
            if (f.Length < 20) return null;
            proto = f[16]; src = f[18]; dst = f[19];
            if (f.Length > 21 && IsPorted(proto)) port = f[21];
        }
        else if (f[8] == "6")
        {
            proto = f[12]; src = f[15]; dst = f[16];
            if (f.Length > 18 && IsPorted(proto)) port = f[18];
        }
        else return null;
        if (!IPAddress.TryParse(src.Trim(), out var s) || !IPAddress.TryParse(dst.Trim(), out var d)) return null;
        var number = int.TryParse(port, out var p) && p is >= 0 and <= 65535 ? p : 0;
        var iface = f[4].Trim();
        return new FilterEntry(action, f[7].Trim().ToLowerInvariant(), iface.Length > 20 ? iface[..20] : iface, proto.Trim().ToLowerInvariant(), s.ToString(), d.ToString(), number);
    }

    private static bool IsPorted(string proto) => proto.Trim().ToLowerInvariant() is "tcp" or "udp";
}
