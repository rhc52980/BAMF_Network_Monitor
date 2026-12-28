using System.Net;

namespace LanWatch.Services;

/// <summary>
/// Address ranges: names for stretches of a network's addresses, the way you lay one out on paper. In 192.168.1.0/24, 1-9 is
/// infrastructure, 10-200 is the DHCP pool, 201-240 are static hosts and 241-254 are unreserved. BAMF shows which range each device
/// is in, how full each range is, and the next free address in it, and (a second switch, also off) lists the devices that don't
/// belong where they are. A range of the DHCP pool kind is also what the address pool check reads, so the range is entered once.
/// Off until switched on; it only looks, it moves nothing.
/// </summary>
public sealed class AddressRanges
{
    public sealed record Range(string Id, string Network, string Name, string Start, string End, string Kind);
    /// <summary>A range with what's in it. Derived ones are not stored: the pool a router hands out, shown until you keep it as your own.</summary>
    public sealed record Effective(Range Range, string Source, bool Derived);
    public sealed record Usage(Effective Effective, uint From, uint To, int Size, int Used, int Online, int Percent, string? NextFree);
    public sealed record Finding(string Code, string RangeId, string RangeName, string Kind, long HostId, string Name, string Ip, string Network, string Why);

    public const int MaxRanges = 64;
    public static readonly string[] Kinds = { "infrastructure", "dhcp", "static", "unreserved", "custom" };
    public static string KindLabel(string kind) => kind switch
    {
        "infrastructure" => "Infrastructure", "dhcp" => "DHCP pool", "static" => "Static hosts", "unreserved" => "Unreserved", _ => "Custom",
    };

    private readonly HostStore _store;
    public AddressRanges(HostStore store) { _store = store; }

    public bool Enabled => _store.GetSetting("rangesOn") == "true";
    public bool CheckOn => Enabled && _store.GetSetting("rangesCheck") == "true";
    public bool AlertOn => CheckOn && _store.GetSetting("rangesAlert") == "true";
    public List<Range> Stored => _store.GetJsonList<Range>("addrRanges");

    public static uint Number(IPAddress ip) { var b = ip.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
    public static string Text(uint n) => $"{n >> 24}.{(n >> 16) & 255}.{(n >> 8) & 255}.{n & 255}";

    /// <summary>The first and last address of a network written as 192.168.1.0/24, and how many bits are the host's.</summary>
    public static bool Span(string network, out uint first, out uint last)
    {
        first = last = 0;
        var parts = (network ?? "").Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var ip) || !int.TryParse(parts[1], out var prefix) || prefix is < 0 or > 32) return false;
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        first = Number(ip) & mask; last = first | ~mask;
        return true;
    }

    /// <summary>An address as typed: a full one, or just the last part ("10" on 192.168.1.0/24 is 192.168.1.10).</summary>
    public static bool Resolve(string? input, string network, out uint address)
    {
        address = 0;
        var s = (input ?? "").Trim();
        if (s.Length == 0 || !Span(network, out var first, out _)) return false;
        if (s.All(char.IsDigit))
        {
            if (!uint.TryParse(s, out var offset) || offset > 65535) return false;
            address = first + offset;
            return true;
        }
        if (!IPAddress.TryParse(s, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        address = Number(ip);
        return true;
    }

    /// <summary>The ranges as typed, made safe to keep, or an error to show.</summary>
    public static (List<Range>? Ranges, string? Error) Clean(IEnumerable<Range>? ranges)
    {
        var list = new List<Range>();
        foreach (var r in ranges ?? Array.Empty<Range>())
        {
            if (ScannerService.CheckNetwork(r.Network, out var label) is { } why) return (null, why);
            var kind = (r.Kind ?? "").Trim().ToLowerInvariant();
            if (!Kinds.Contains(kind)) return (null, "Pick what each range is: infrastructure, DHCP pool, static hosts, unreserved or custom.");
            Span(label, out var first, out var last);
            if (!Resolve(r.Start, label, out var a) || !Resolve(r.End, label, out var b))
                return (null, "Give the first and last address of each range, like 10 and 200 (or 192.168.1.10 and 192.168.1.200).");
            if (a > b) return (null, "The first address has to come before the last.");
            if (a < first || b > last) return (null, $"Both addresses have to be inside {label}.");
            var name = (r.Name ?? "").Trim();
            if (name.Length > 40) name = name[..40];
            if (name.Length == 0) name = KindLabel(kind);
            if (name.Any(char.IsControl)) return (null, "A name can't have control characters in it.");
            var id = string.IsNullOrWhiteSpace(r.Id) || r.Id.StartsWith("pool:") ? Guid.NewGuid().ToString("N")[..8] : r.Id.Trim();
            list.Add(new Range(id, label, name, Text(a), Text(b), kind));
        }
        if (list.Count > MaxRanges) return (null, $"At most {MaxRanges} ranges.");
        foreach (var g in list.GroupBy(r => r.Network))
        {
            var sorted = g.OrderBy(r => Number(IPAddress.Parse(r.Start))).ToList();
            for (var i = 1; i < sorted.Count; i++)
                if (Number(IPAddress.Parse(sorted[i].Start)) <= Number(IPAddress.Parse(sorted[i - 1].End)))
                    return (null, $"\"{sorted[i - 1].Name}\" ({sorted[i - 1].Start} to {sorted[i - 1].End}) and \"{sorted[i].Name}\" ({sorted[i].Start} to {sorted[i].End}) overlap. An address belongs to one range.");
            if (sorted.Count(r => r.Kind == "dhcp") > 1) return (null, $"One DHCP pool for each network ({g.Key}).");
        }
        return (list, null);
    }

    /// <summary>The ranges in use: yours, and for a network where you haven't made a DHCP pool, the pool the router hands out, which the address pool check already knows.</summary>
    public List<Effective> EffectiveRanges(IEnumerable<PoolWatch.Pool> pools)
    {
        var stored = Stored;
        var list = stored.Select(r => new Effective(r, "you", false)).ToList();
        var have = stored.Where(r => r.Kind == "dhcp").Select(r => r.Network).ToHashSet();
        foreach (var p in pools)
        {
            if (have.Contains(p.Network) || p.Source == "range") continue;
            var r = new Range("pool:" + p.Network, p.Network, p.Name != "" ? p.Name : "DHCP pool", p.Start, p.End, "dhcp");
            // A derived pool never takes addresses from a range you made.
            if (stored.Any(s => s.Network == p.Network && Overlaps(s, r))) continue;
            list.Add(new Effective(r, p.Source == "unifi" ? "unifi" : "pool", true));
        }
        return list.OrderBy(e => e.Range.Network, StringComparer.Ordinal).ThenBy(e => Number(IPAddress.Parse(e.Range.Start))).ToList();
    }

    private static bool Overlaps(Range a, Range b) =>
        Number(IPAddress.Parse(a.Start)) <= Number(IPAddress.Parse(b.End)) && Number(IPAddress.Parse(b.Start)) <= Number(IPAddress.Parse(a.End));

    /// <summary>The DHCP-pool ranges you made, in the shape the address pool check reads.</summary>
    public List<PoolWatch.Pool> DhcpPools() =>
        !Enabled ? new() : Stored.Where(r => r.Kind == "dhcp").Select(r => new PoolWatch.Pool(r.Network, r.Name == KindLabel("dhcp") ? "" : r.Name, r.Start, r.End, "range")).ToList();

    /// <summary>The range an address is in, among a network's ranges, or null.</summary>
    public static Effective? Find(IReadOnlyList<Effective> ranges, string network, string ip)
    {
        if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;
        var n = Number(addr);
        foreach (var e in ranges)
            if (e.Range.Network.Equals(network, StringComparison.OrdinalIgnoreCase) && n >= Number(IPAddress.Parse(e.Range.Start)) && n <= Number(IPAddress.Parse(e.Range.End))) return e;
        return null;
    }

    /// <summary>Whether a device holds its address: for a DHCP pool a lease outlasts the device being on, so one seen in the last day does; for any other kind, a device BAMF knows of does.</summary>
    private static bool Holds(HostRecord h, string kind, DateTime nowUtc)
    {
        if (h.Forgotten) return false;
        if (kind != "dhcp") return true;
        if (h.Ignored) return false;
        return h.Online || (DateTime.TryParse(h.LastSeen, null, System.Globalization.DateTimeStyles.RoundtripKind, out var seen) && nowUtc - seen.ToUniversalTime() <= PoolWatch.LeaseHeld);
    }

    /// <summary>How full each range is and its next free address. Pure, for the tests.</summary>
    public static List<Usage> Measure(IEnumerable<Effective> ranges, IEnumerable<HostRecord> hosts, DateTime nowUtc)
    {
        var all = hosts.Where(h => IPAddress.TryParse(h.Ip, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).ToList();
        var list = new List<Usage>();
        foreach (var e in ranges)
        {
            var r = e.Range;
            var from = Number(IPAddress.Parse(r.Start)); var to = Number(IPAddress.Parse(r.End));
            Span(r.Network, out var netFirst, out var netLast);
            // The network's own address and its broadcast address can't be given to a device.
            var lo = netLast - netFirst >= 3 ? Math.Max(from, netFirst + 1) : from;
            var hi = netLast - netFirst >= 3 ? Math.Min(to, netLast - 1) : to;
            var size = hi >= lo ? (int)Math.Min(int.MaxValue, (long)hi - lo + 1) : 0;
            var inside = all.Where(h => h.Subnet.Equals(r.Network, StringComparison.OrdinalIgnoreCase) && Holds(h, r.Kind, nowUtc))
                .Select(h => (Host: h, N: Number(IPAddress.Parse(h.Ip)))).Where(x => x.N >= lo && x.N <= hi).ToList();
            var taken = inside.Select(x => x.N).ToHashSet();
            string? next = null;
            if (r.Kind != "dhcp") for (var n = lo; n <= hi && size > 0; n++) { if (!taken.Contains(n)) { next = Text(n); break; } if (n == uint.MaxValue) break; }
            var used = taken.Count;
            list.Add(new Usage(e, from, to, size, used, inside.Count(x => x.Host.Online), size == 0 ? 0 : (int)Math.Round(100.0 * used / size), next));
        }
        return list;
    }

    /// <summary>The first and last address a network's bar covers: the whole network when it is small, else just what the ranges cover.</summary>
    public static (uint From, uint To) BarSpan(string network, IEnumerable<Effective> inNetwork)
    {
        Span(network, out var first, out var last);
        if (last - first <= 1023) return (first, last);
        var list = inNetwork.ToList();
        return (list.Min(e => Number(IPAddress.Parse(e.Range.Start))), list.Max(e => Number(IPAddress.Parse(e.Range.End))));
    }

    /// <summary>Every device that is not where its range says it should be, as of now.</summary>
    public List<Finding> Evaluate(IReadOnlyList<Effective> ranges)
    {
        var found = new List<Finding>();
        if (ranges.Count == 0) return found;
        var details = _store.DeviceDetailsEnabled ? _store.GetAllDetails() : new Dictionary<long, HostStore.DeviceDetails>();
        var routerNames = _store.GetRouterNames();
        foreach (var h in _store.GetAll().Where(h => !h.Forgotten && !h.Ignored && h.Subnet != ""))
        {
            if (Find(ranges, h.Subnet, h.Ip) is not { } e) continue;
            var r = e.Range; var name = DeviceNames.Name(h, routerNames);
            void Add(string code, string why) => found.Add(new Finding(code, r.Id, r.Name, r.Kind, h.Id, name, h.Ip, h.Subnet, why));
            if (r.Kind is "infrastructure" or "static" && !h.Known)
                Add("unknown-fixed", $"is not marked known, and sits in {r.Name} ({KindLabel(r.Kind).ToLowerInvariant()}), where only devices you put there belong");
            if (r.Kind == "unreserved")
                Add("in-unreserved", $"is in {r.Name}, addresses you set aside to leave unused");
            if (details.TryGetValue(h.Id, out var d))
            {
                if (d.Address == "static" && r.Kind == "dhcp")
                    Add("static-in-pool", $"is recorded as having a static address, but it is inside {r.Name}, which the router hands out: the router could give it to another device");
                if (d.Address == "dynamic" && r.Kind is "infrastructure" or "static")
                    Add("dynamic-in-fixed", $"is recorded as getting its address from DHCP, but it is inside {r.Name}, which you keep for fixed addresses");
            }
        }
        return found.OrderBy(f => f.Code, StringComparer.Ordinal).ThenBy(f => f.Ip, StringComparer.Ordinal).ToList();
    }
}
