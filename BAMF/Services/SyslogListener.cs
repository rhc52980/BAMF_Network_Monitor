using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LanWatch.Services;

/// <summary>
/// Firewall events from syslog. A firewall (OPNsense, pfSense) can send its filter log to another machine over UDP; this listens for it and keeps one thing:
/// the packets the firewall BLOCKED that a device of yours sent, grouped by device, destination and hour. It keeps no log lines.
///
/// Off by default, and a listening port is a door, so it is narrow: it listens only while switched on, takes datagrams only from the addresses you list (every
/// other sender is counted and dropped, unread), reads at most <see cref="MostLinesPerSecond"/> lines a second, and holds at most <see cref="MostKeys"/> distinct
/// events a minute. What it didn't understand is kept in memory only (the last <see cref="RecentLines"/>), so a new kind of line can be taught to BAMF from a
/// real one; it is gone when the feature is switched off or BAMF restarts. Blocks are written to the database once a minute, not as they come, so a small
/// SD card isn't written to for every packet. A block is a firewall rule stopping the packet: unlike a log line from a DNS filter, the firewall says so.
/// </summary>
public sealed class SyslogListener : BackgroundService
{
    public const int DefaultPort = 5514;
    public const int MostAllowed = 20;
    public const int MostLinesPerSecond = 1000;
    public const int MostKeys = 5000;
    public const int RecentLines = 50;
    public const int MostAlertsPerRound = 5;
    /// <summary>How long a device is not told about again for the same destination.</summary>
    public static readonly TimeSpan AlertWait = TimeSpan.FromHours(6);

    public sealed record Odd(string At, string From, string Text);
    public sealed record Status(bool Listening, string? Error, string? Since, long Received, long Refused, string? LastRefused, long RateLimited, long NotUnderstood, long Passed,
        long Blocks, long NoDevice, long Overflow, List<Odd> Unrecognised);

    private readonly record struct Key(DateTime Hour, string Src, string Dst, int Port, string Proto, string Iface);
    private sealed class Tally { public int Count; public DateTimeOffset Last; }

    private readonly HostStore _store;
    private readonly ScannerService _scanner;
    private readonly ILogger<SyslogListener> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lock = new();

    private UdpClient? _udp;
    private CancellationTokenSource? _stop;
    private int _port, _failedPort;
    private string? _error, _since, _lastRefused;
    private HashSet<string> _allow = new();
    private Dictionary<Key, Tally> _pending = new();
    private readonly Queue<Odd> _odd = new();
    private long _received, _refused, _rateLimited, _notUnderstood, _passed, _blocks, _noDevice, _overflow;
    private long _second, _inSecond;
    private DateTime _pruned = DateTime.MinValue;

    /// <summary>How an alert goes out. Swapped out by tests.</summary>
    internal Func<string, string, long?, CancellationToken, Task> Send { get; set; }

    public SyslogListener(HostStore store, ScannerService scanner, ILogger<SyslogListener> logger)
    {
        _store = store; _scanner = scanner; _logger = logger;
        Send = (title, detail, hostId, ct) => _scanner.SendGenericAlert(title, detail, "firewall", ct, hostId: hostId);
    }

    public Status Snapshot()
    {
        lock (_lock)
            return new Status(_udp is not null, _error, _since, _received, _refused, _lastRefused, _rateLimited, _notUnderstood, _passed, _blocks, _noDevice, _overflow, _odd.Reverse().ToList());
    }

    /// <summary>Makes the listener match the settings: opens the port when it is on, closes it when it is off or the port changed. Cheap when nothing changed.</summary>
    public async Task Reconcile()
    {
        await _gate.WaitAsync();
        try
        {
            _allow = _store.SyslogAllow.ToHashSet();
            if (!_store.SyslogOn) { await Close(); _error = null; _failedPort = 0; return; }
            var port = _store.SyslogPort;
            if (_udp is not null && _port == port) return;
            await Close();
            try
            {
                var udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                // On Windows an unanswered datagram elsewhere would otherwise make the next receive fail.
                try { if (OperatingSystem.IsWindows()) udp.Client.IOControl((IOControlCode)(-1744830452), new byte[4], null); } catch (Exception) { /* only a nicety */ }
                _stop = new CancellationTokenSource();
                lock (_lock) { _udp = udp; _port = port; _error = null; _failedPort = 0; _since = DateTimeOffset.UtcNow.ToString("o"); }
                _ = Task.Run(() => Receive(udp, _stop.Token));
                _logger.LogInformation("Syslog: listening on UDP port {Port}", port);
            }
            catch (SocketException ex)
            {
                _error = ex.SocketErrorCode switch
                {
                    SocketError.AddressAlreadyInUse => $"Port {port} is already in use by something else on this computer. Choose another port.",
                    SocketError.AccessDenied => $"BAMF isn't allowed to listen on port {port}. Ports below 1024 need extra rights; choose a higher one, such as {DefaultPort}.",
                    _ => $"BAMF couldn't listen on port {port}: {ex.Message}",
                };
                // It tries again every few seconds, so say it once and not each time.
                if (_failedPort != port) _logger.LogWarning("Syslog: could not listen on port {Port}: {Reason}", port, ex.Message);
                _failedPort = port;
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Stops listening, writes what was held, and forgets the counts and the lines that weren't understood.</summary>
    private async Task Close()
    {
        UdpClient? udp;
        lock (_lock) { udp = _udp; _udp = null; _since = null; }
        if (udp is null) return;
        try { _stop?.Cancel(); } catch (ObjectDisposedException) { }
        udp.Close();
        await Flush(DateTimeOffset.UtcNow, CancellationToken.None);
        lock (_lock)
        {
            _odd.Clear(); _lastRefused = null;
            _received = _refused = _rateLimited = _notUnderstood = _passed = _blocks = _noDevice = _overflow = 0;
        }
        _logger.LogInformation("Syslog: stopped listening");
    }

    private async Task Receive(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; }
            catch (SocketException ex)
            {
                _logger.LogWarning(ex, "Syslog: receiving failed");
                try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
                continue;
            }
            try { Handle(r.RemoteEndPoint.Address, r.Buffer, DateTimeOffset.UtcNow); }
            catch (Exception ex) { _logger.LogWarning(ex, "Syslog: a line could not be handled"); }
        }
    }

    private bool Allowed(IPAddress from)
    {
        if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
        return _allow.Contains(from.ToString());
    }

    /// <summary>At most <see cref="MostLinesPerSecond"/> lines in any one second, from all senders together.</summary>
    private bool TakeToken(DateTimeOffset now)
    {
        var s = now.ToUnixTimeSeconds();
        lock (_lock)
        {
            if (s != _second) { _second = s; _inSecond = 0; }
            return ++_inSecond <= MostLinesPerSecond;
        }
    }

    private void KeepOdd(IPAddress from, string text, DateTimeOffset now)
    {
        lock (_lock)
        {
            _notUnderstood++;
            _odd.Enqueue(new Odd(now.UtcDateTime.ToString("o"), from.ToString(), text.Length > 300 ? text[..300] : text));
            while (_odd.Count > RecentLines) _odd.Dequeue();
        }
    }

    /// <summary>One datagram: from an allowed sender, within the rate, and then either a blocked packet of a device, a line we pass over, or one we don't understand yet.</summary>
    internal void Handle(IPAddress from, byte[] data, DateTimeOffset now)
    {
        if (!Allowed(from))
        {
            lock (_lock) { _refused++; _lastRefused = (from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from).ToString(); }
            return;
        }
        if (!TakeToken(now)) { lock (_lock) _rateLimited++; return; }
        lock (_lock) _received++;
        var text = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, Syslog.MaxDatagram));
        var msg = Syslog.Parse(text);
        if (msg is null || !msg.App.Equals("filterlog", StringComparison.OrdinalIgnoreCase)) { KeepOdd(from, text, now); return; }
        var entry = FilterLog.Parse(msg.Text);
        if (entry is null) { KeepOdd(from, text, now); return; }
        if (entry.Action is not ("block" or "reject")) { lock (_lock) _passed++; return; }

        var hour = new DateTime(now.UtcDateTime.Year, now.UtcDateTime.Month, now.UtcDateTime.Day, now.UtcDateTime.Hour, 0, 0, DateTimeKind.Utc);
        var key = new Key(hour, entry.Src, entry.Dst, entry.Port, entry.Proto, entry.Interface);
        lock (_lock)
        {
            if (!_pending.TryGetValue(key, out var t))
            {
                if (_pending.Count >= MostKeys) { _overflow++; return; }
                _pending[key] = t = new Tally();
            }
            t.Count++;
            t.Last = now;
        }
    }

    /// <summary>Writes what was held to the database and alerts about blocks that are news. Each held event is one device's blocks to one destination in one hour.</summary>
    internal async Task Flush(DateTimeOffset now, CancellationToken ct)
    {
        Dictionary<Key, Tally> take;
        lock (_lock) { take = _pending; _pending = new(); }
        if (take.Count > 0) await Store(take, now, ct);
        if (DateTime.UtcNow - _pruned > TimeSpan.FromHours(1))
        {
            _store.PruneSyslogBlocks(DateTime.UtcNow.AddDays(-HostStore.SyslogKeepDays));
            _pruned = DateTime.UtcNow;
        }
    }

    private async Task Store(Dictionary<Key, Tally> take, DateTimeOffset now, CancellationToken ct)
    {
        var byIp = _store.GetAll().Where(h => !h.Forgotten && h.Ip != "").GroupBy(h => h.Ip).ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.Online).First());
        var alertOn = _store.SyslogAlertBlocks;
        var pending = new List<(string Title, string Detail, long HostId)>();
        long kept = 0, nobody = 0;

        foreach (var (k, t) in take.OrderBy(x => x.Value.Last))
        {
            // Only what a device of yours sent: a block on a packet from the internet is a scan, and says nothing about a device.
            if (!byIp.TryGetValue(k.Src, out var h)) { nobody += t.Count; continue; }
            if (h.Ignored) continue;
            var mac = ZeekDns.NormalizeMac(h.Mac);
            var client = mac != "" ? mac : h.Ip;
            var news = alertOn && !_store.SyslogBlockedSince(client, k.Dst, k.Port, k.Proto, now.UtcDateTime - AlertWait);
            var label = _store.AlertLabel(h);
            _store.AddSyslogBlock(k.Hour, client, mac, h.Ip, label, k.Dst, k.Port, k.Proto, k.Iface, t.Count, t.Last);
            kept += t.Count;
            if (!news || _store.IsSnoozed(h.Id)) continue;
            var where = k.Port > 0 ? $"{k.Dst} on port {k.Port} ({k.Proto})" : $"{k.Dst} ({k.Proto})";
            pending.Add(($"{_store.AlertName(h)} was blocked from reaching {k.Dst}",
                $"Your firewall blocked {label} from connecting to {where}, {t.Count} time{(t.Count == 1 ? "" : "s")} so far. A firewall rule stopped it, so it did not get through. " +
                $"BAMF won't say it again for this device and destination for {(int)AlertWait.TotalHours} hours; the blocks are on the Firewall events card in Settings.", h.Id));
        }
        lock (_lock) { _blocks += kept; _noDevice += nobody; }

        foreach (var p in pending.Take(MostAlertsPerRound)) await Send(p.Title, p.Detail, p.HostId, ct);
        if (pending.Count > MostAlertsPerRound)
        {
            var more = pending.Count - MostAlertsPerRound;
            await Send($"{more} more firewall block{(more == 1 ? "" : "s")}",
                "Too many were blocked at once to send one alert each. The rest are on the Firewall events card in Settings: " + string.Join("; ", pending.Skip(MostAlertsPerRound).Take(5).Select(p => p.Title)) + (more > 5 ? "…" : "."), null, ct);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Reconcile();
                if (++tick % 12 == 0) await Flush(DateTimeOffset.UtcNow, ct);   // every minute
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogWarning(ex, "The firewall events listener failed"); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { break; }
        }
        try { _stop?.Cancel(); _udp?.Close(); await Flush(DateTimeOffset.UtcNow, CancellationToken.None); }
        catch (Exception ex) { _logger.LogWarning(ex, "Syslog: stopping failed"); }
    }
}
