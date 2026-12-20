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
}
