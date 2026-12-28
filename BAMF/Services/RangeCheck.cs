namespace LanWatch.Services;

/// <summary>
/// The address range check: the devices that are not where their range says they should be (an unknown device among the static hosts,
/// a device you recorded as static sitting in the DHCP pool, anything in addresses you set aside). Off until switched on, and the alert
/// for a device that newly turns up is a second switch, also off. It only looks: it moves nothing.
/// </summary>
public sealed class RangeCheck : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly HostStore _store;
    private readonly ScannerService _scanner;
    private readonly AddressRanges _ranges;
    private readonly PoolWatch _pools;
    private readonly ILogger<RangeCheck> _log;
    private readonly SemaphoreSlim _busy = new(1, 1);

    public RangeCheck(HostStore store, ScannerService scanner, AddressRanges ranges, PoolWatch pools, ILogger<RangeCheck> log)
    {
        _store = store; _scanner = scanner; _ranges = ranges; _pools = pools; _log = log;
    }

    public List<AddressRanges.Finding> Findings() => _ranges.Evaluate(_ranges.EffectiveRanges(_pools.All()));

    private static string Key(AddressRanges.Finding f) => $"{f.Code}|{f.HostId}|{f.RangeId}";

    /// <summary>Remembers what is already out of place as alerted, so only what turns up afterwards is announced: used when the alert is switched on.</summary>
    public void Baseline() => _store.SetJsonList("rangesAlerted", Findings().Select(Key));

    /// <summary>Looks now; raises one alert for each device that newly turns up out of place (one summary when many do). Returns the findings.</summary>
    public async Task<List<AddressRanges.Finding>> Run(CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            var findings = Findings();
            if (!_ranges.AlertOn) return findings;
            var known = _store.GetJsonList<string>("rangesAlerted").ToHashSet();
            var fresh = findings.Where(f => !known.Contains(Key(f))).ToList();
            _store.SetJsonList("rangesAlerted", findings.Select(Key));      // what has been put right is forgotten, so it alerts again if it comes back
            if (fresh.Count == 0) return findings;
            if (fresh.Count <= 3)
                foreach (var f in fresh) await Raise(f, ct);
            else
            {
                var security = fresh.Any(f => f.Code == "unknown-fixed");
                var title = $"{fresh.Count} devices are not where their address range says";
                var detail = string.Join("; ", fresh.Take(6).Select(f => $"{DeviceNames.WithAddress(f.Name, f.Ip)} {f.Why}")) + (fresh.Count > 6 ? $"; and {fresh.Count - 6} more" : "") +
                             ". Your address ranges are under Settings, Checks on your network.";
                _store.AddAlert(security ? "security" : "rule", title, detail);
                await _scanner.SendGenericAlert(title, detail, security ? "security" : "status", ct);
            }
            return findings;
        }
        finally { _busy.Release(); }
    }

    private async Task Raise(AddressRanges.Finding f, CancellationToken ct)
    {
        var security = f.Code == "unknown-fixed";
        var title = f.Code switch
        {
            "unknown-fixed" => $"An unknown device is in {f.RangeName}: {DeviceNames.WithAddress(f.Name, f.Ip)}",
            "in-unreserved" => $"{f.Name} is in addresses you set aside: {f.Ip}",
            "static-in-pool" => $"{f.Name} has a static address inside the DHCP pool: {f.Ip}",
            _ => $"{f.Name} is on DHCP but inside {f.RangeName}: {f.Ip}",
        };
        var detail = $"{f.Name} ({f.Ip}, {_store.AlertNetName(f.Network)}) {f.Why}.";
        _log.LogWarning("Address ranges: {Title}", title);
        _store.AddAlert(security ? "security" : "rule", title, detail, f.HostId);
        await _scanner.SendGenericAlert(title, detail, security ? "security" : "status", ct, hostId: f.HostId);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try { if (_ranges.CheckOn) await Run(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogWarning(ex, "The address range check failed"); }
            try { await Task.Delay(Every, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
