namespace LanWatch.Services;

/// <summary>
/// The name BAMF shows for a device, in the same order the dashboard does
/// (dispName in devices.js): the one you gave it, the one it calls itself, the
/// one the router or firewall knows it by, then one it announced over mDNS.
/// Empty when none of them is set, so the caller can fall back to an address.
/// </summary>
internal static class DeviceNames
{
    public static string Own(HostRecord h, IReadOnlyDictionary<string, string> routerNames) =>
        h.CustomName != "" ? h.CustomName
        : h.Hostname is { Length: > 0 } and not "—" ? h.Hostname
        : routerNames.TryGetValue(h.Mac, out var rn) && rn != "" ? rn
        : h.MdnsName ?? "";

    /// <summary>The name an alert uses: <see cref="Own"/>, or the address when the device has no name, or the MAC when it has neither.</summary>
    public static string Name(HostRecord h, IReadOnlyDictionary<string, string> routerNames)
    {
        var own = Own(h, routerNames);
        return own != "" ? own : h.Ip != "" ? h.Ip : h.Mac;
    }

    /// <summary>A name with its address after it in brackets, but the address only once when the name is the address.</summary>
    public static string WithAddress(string name, string ip) =>
        ip != "" && !string.Equals(name, ip, StringComparison.OrdinalIgnoreCase) ? $"{name} ({ip})" : name;

    /// <summary>How a notification says which device: its name and address, or just the address.</summary>
    public static string Label(HostRecord h, IReadOnlyDictionary<string, string> routerNames) => WithAddress(Name(h, routerNames), h.Ip);
}
