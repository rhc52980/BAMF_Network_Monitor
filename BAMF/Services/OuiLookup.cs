namespace LanWatch.Services;

/// <summary>
/// Resolves MAC address prefixes (OUI) to vendor names.
///
/// Load order:
///   1. oui.csv (the IEEE registry) in the folder the database is in, which is the folder of the exe on a Windows or Linux
///      install and /data in a container, so it survives a new container. A copy left next to the exe by an older BAMF is
///      moved there the first time.
///   2. Otherwise a small built-in table is used straight away, and - unless Bamf:AutoDownloadOui is false - the full
///      list is downloaded in the background from https://standards-oui.ieee.org/oui/oui.csv. Vendors on existing hosts
///      fill in on the next scan after it arrives.
///
/// A download that fails is tried again after a minute, five, fifteen and sixty, then once a day while it keeps failing; a
/// registry more than 30 days old is fetched again. A new file is only kept once it has been read back, so a failed or broken
/// download never replaces a good one. "Refresh now" in Settings tries once whatever AutoDownloadOui says: it is the person's
/// own request.
/// </summary>
public class OuiLookup : IDisposable
{
    /// <summary>What Settings shows: where the names come from, how many, when, and how the last try went.</summary>
    public sealed record Status(string Source, int Entries, string? UpdatedAt, string? LastAttempt, string? LastError, bool Busy, bool Auto);

    private const string OuiUrl = "https://standards-oui.ieee.org/oui/oui.csv";
    internal static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan[] DefaultRetryDelays = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60) };
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    private Dictionary<string, string> _map;   // reference-swapped atomically
    private readonly string _csvPath;
    private readonly bool _auto;
    private readonly ILogger<OuiLookup> _log;
    /// <summary>Fetches the registry's text. Tests swap it for a stand-in for the registry's server.</summary>
    internal Func<CancellationToken, Task<string>> Fetch { get; set; }
    private readonly TimeSpan[] _retryDelays;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private string _source = "built-in";
    private DateTime? _updatedAt, _lastAttempt;
    private string? _lastError;

    public OuiLookup(ILogger<OuiLookup> log, IConfiguration config, IHttpClientFactory httpFactory) : this(log, config, httpFactory, true) { }

    /// <summary>Tests give it a stand-in for the registry's server and short waits, and start it themselves.</summary>
    internal OuiLookup(ILogger<OuiLookup> log, IConfiguration config, IHttpClientFactory? httpFactory, bool start, Func<CancellationToken, Task<string>>? fetch = null, TimeSpan[]? retryDelays = null)
    {
        _log = log;
        _auto = config.GetValue("Bamf:AutoDownloadOui", true);
        _retryDelays = retryDelays ?? DefaultRetryDelays;
        Fetch = fetch ?? (async ct =>
        {
            var client = httpFactory!.CreateClient();
            client.Timeout = TimeSpan.FromMinutes(2);
            return await client.GetStringAsync(OuiUrl, ct);
        });

        // Next to the database: the exe's folder on a normal install, the data volume in a container.
        var db = config["Bamf:DatabasePath"] ?? "bamf.db";
        if (!Path.IsPathRooted(db)) db = Path.Combine(AppContext.BaseDirectory, db);
        _csvPath = Path.Combine(Path.GetDirectoryName(db) ?? AppContext.BaseDirectory, "oui.csv");
        MoveOldCopy();

        var fromFile = File.Exists(_csvPath) ? TryParseCsv(_csvPath) : null;
        if (fromFile is { Count: > 100 })
        {
            _map = fromFile; _source = "registry"; _updatedAt = File.GetLastWriteTimeUtc(_csvPath);
            _log.LogInformation("Loaded {Count} OUI entries from {Path}", fromFile.Count, _csvPath);
        }
        else
        {
            _map = new Dictionary<string, string>(BuiltIn);
            _log.LogInformation("Using built-in OUI table ({Count} entries)", _map.Count);
        }

        if (start) Start();
    }

    /// <summary>Begins the background work: fetch a missing or old registry, with retries, and look again once a day.</summary>
    internal void Start() => _ = Task.Run(() => KeepFresh(_stop.Token));

    public void Dispose() { _stop.Cancel(); _stop.Dispose(); }

    /// <summary>An older BAMF kept oui.csv next to the exe. In a container that is not a folder that lasts, so a copy there is moved to where the database is.</summary>
    private void MoveOldCopy()
    {
        try
        {
            var old = Path.Combine(AppContext.BaseDirectory, "oui.csv");
            if (Path.GetFullPath(old) == Path.GetFullPath(_csvPath) || File.Exists(_csvPath) || !File.Exists(old)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_csvPath)!);
            File.Copy(old, _csvPath);                       // the copy keeps the old file's time, so its age still counts
            _log.LogInformation("Copied oui.csv to {Path}, where it will survive a new container", _csvPath);
        }
        catch (Exception ex) { _log.LogWarning("Couldn't copy oui.csv to {Path}: {Message}", _csvPath, ex.Message); }
    }

    public Status GetStatus()
    {
        lock (_lock)
            return new Status(_source, _map.Count, _updatedAt?.ToString("o"), _lastAttempt?.ToString("o"), _lastError, _busy.CurrentCount == 0, _auto);
    }

    private bool Wanted()
    {
        if (!_auto) return false;
        lock (_lock) return _source != "registry" || _updatedAt is null || DateTime.UtcNow - _updatedAt.Value > MaxAge;
    }

    private async Task KeepFresh(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (Wanted()) await DownloadWithRetries(ct);
                await Task.Delay(CheckEvery, ct);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private async Task DownloadWithRetries(CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (await TryDownload(ct)) return;
            if (attempt >= _retryDelays.Length) return;      // tried the lot: the next look is tomorrow
            _log.LogInformation("Trying the OUI registry again in {Wait}", _retryDelays[attempt]);
            await Task.Delay(_retryDelays[attempt], ct);
        }
    }

    /// <summary>One download now, whatever AutoDownloadOui says. Returns the status after it, or null if one is already running.</summary>
    public async Task<Status?> RefreshNow(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) return null;
        _busy.Release();
        await TryDownload(ct);
        return GetStatus();
    }

    private async Task<bool> TryDownload(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) return false;
        try
        {
            lock (_lock) _lastAttempt = DateTime.UtcNow;
            _log.LogInformation("Downloading IEEE OUI registry...");
            var csv = await Fetch(ct);

            var tmp = _csvPath + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(_csvPath)!);
            await File.WriteAllTextAsync(tmp, csv, ct);
            var parsed = TryParseCsv(tmp);
            if (parsed is { Count: > 100 })
            {
                File.Move(tmp, _csvPath, overwrite: true);
                lock (_lock) { _map = parsed; _source = "registry"; _updatedAt = DateTime.UtcNow; _lastError = null; }   // readers see the old map or the new one, never part of one
                _log.LogInformation("OUI registry downloaded: {Count} vendors. Names fill in on the next scan.", parsed.Count);
                return true;
            }
            File.Delete(tmp);
            Fail("What came back wasn't the vendor registry.");
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Fail(ex.GetBaseException().Message);
            return false;
        }
        finally { _busy.Release(); }
    }

    private void Fail(string why)
    {
        lock (_lock) _lastError = why;
        _log.LogWarning("OUI registry download failed ({Message}); keeping what BAMF has. You can place oui.csv next to the database manually.", why);
    }

    public string Lookup(string mac)
    {
        var map = _map; // snapshot the reference
        var clean = mac.Replace(":", "").Replace("-", "").ToUpperInvariant();
        if (clean.Length < 6) return "";

        // A hypervisor's or container runtime's own prefix first: QEMU/KVM and
        // Docker use locally administered MACs, and without this their VMs
        // would be taken for randomising phones (and auto-ignored with them).
        if (clean.StartsWith("525400", StringComparison.Ordinal)) return "QEMU/KVM virtual NIC";
        if (clean.StartsWith("0242", StringComparison.Ordinal)) return "Docker virtual NIC";

        // Locally administered bit set => randomized MAC (phones doing privacy randomization)
        if (int.TryParse(clean[..2], System.Globalization.NumberStyles.HexNumber, null, out var firstByte)
            && (firstByte & 0x02) != 0 && (firstByte & 0x01) == 0)
            return "(randomized MAC)";

        return map.TryGetValue(clean[..6], out var vendor) ? vendor : "";
    }

    private Dictionary<string, string>? TryParseCsv(string path)
    {
        try
        {
            var map = new Dictionary<string, string>();
            foreach (var line in File.ReadLines(path).Skip(1))
            {
                // Registry,Assignment,"Organization Name",Organization Address
                var parts = SplitCsv(line);
                if (parts.Count >= 3 && parts[1].Length == 6)
                    map[parts[1].ToUpperInvariant()] = parts[2].Trim();
            }
            return map;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed to parse {Path}", path);
            return null;
        }
    }

    private static List<string> SplitCsv(string line)
    {
        var result = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool inQuotes = false;
        foreach (var c in line)
        {
            if (c == '"') inQuotes = !inQuotes;
            else if (c == ',' && !inQuotes) { result.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        result.Add(cur.ToString());
        return result;
    }

    private static readonly Dictionary<string, string> BuiltIn = new()
    {
        ["00155D"] = "Microsoft (Hyper-V)",
        ["000C29"] = "VMware",
        ["005056"] = "VMware",
        ["080027"] = "Oracle VirtualBox",
        ["B827EB"] = "Raspberry Pi Foundation",
        ["DCA632"] = "Raspberry Pi Trading",
        ["E45F01"] = "Raspberry Pi Trading",
        ["001132"] = "Synology",
        ["0011D8"] = "ASUSTek",
        ["3C5282"] = "HP Inc.",
        ["F0272D"] = "Amazon Technologies",
        ["747548"] = "Amazon Technologies",
        ["18B430"] = "Nest Labs",
        ["641666"] = "Nest Labs",
        ["AC84C6"] = "TP-Link",
        ["50C7BF"] = "TP-Link",
        ["9C532E"] = "TP-Link",
        ["F4F26D"] = "TP-Link",
        ["001A11"] = "Google",
        ["F4F5D8"] = "Google",
        ["30FD38"] = "Google",
        ["A47733"] = "Google",
        ["3C22FB"] = "Apple",
        ["F0189E"] = "Apple",
        ["A85C2C"] = "Apple",
        ["BC9FEF"] = "Apple",
        ["D89E3F"] = "Apple",
        ["286D97"] = "Samsung",
        ["8C7712"] = "Samsung",
        ["5C497D"] = "Samsung",
        ["FCA621"] = "Samsung",
        ["D8BBC1"] = "Micro-Star International",
        ["309C23"] = "Micro-Star International",
        ["1C697A"] = "EliteGroup",
        ["4CCC6A"] = "Micro-Star International",
        ["00D861"] = "Micro-Star International",
        ["745D22"] = "Ubiquiti",
        ["788A20"] = "Ubiquiti",
        ["FCECDA"] = "Ubiquiti",
        ["24A43C"] = "Ubiquiti",
        ["B4FBE4"] = "Ubiquiti",
        ["0018DD"] = "Silicondust (HDHomeRun)",
        ["001CC0"] = "Intel",
        ["3C7C3F"] = "ASUSTek",
        ["04421A"] = "ASUSTek",
        ["2CF05D"] = "Micro-Star International",
        ["9C6B00"] = "ASRock",
        ["7085C2"] = "ASRock",
        ["E0D55E"] = "GIGA-BYTE",
        ["1C1B0D"] = "GIGA-BYTE",
        ["18C04D"] = "GIGA-BYTE",
        ["B42E99"] = "GIGA-BYTE",
        ["001B21"] = "Intel",
        ["A0369F"] = "Intel",
        ["3497F6"] = "ASUSTek",
        ["708BCD"] = "ASUSTek",
        ["C87F54"] = "ASUSTek",
    };
}
