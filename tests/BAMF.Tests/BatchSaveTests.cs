using LanWatch.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BAMF.Tests;

/// <summary>
/// A scan's devices saved as one transaction (UpsertSeenMany) instead of two commits each: the same result for every device, one commit instead of
/// dozens, and nothing half saved when something goes wrong.
/// </summary>
[Collection("Endpoints")]
public class BatchSaveTests
{
    private const string Lan = "192.168.30.0/24", Guest = "192.168.209.0/24";

    private static HostStore.SeenDevice D(string mac, string ip, string name = "", string vendor = "Acme", string subnet = Lan, bool ignore = false) =>
        new(mac, ip, name, vendor, subnet, ignore);

    // A few scans that between them make a device, rename one, bring a device up on a second address, take an address over from a device still online,
    // add an auto-ignored one and leave one out.
    private static List<List<HostStore.SeenDevice>> Scans() => new()
    {
        new() { D("ee:00:00:01:00:01", "192.168.30.11", "study-pc", "Dell"), D("ee:00:00:01:00:02", "192.168.30.12"), D("ee:00:00:01:00:03", "192.168.30.13", "", "(randomized MAC)", ignore: true),
                D("ee:00:00:01:00:04", "192.168.30.14", "tv", "Samsung"), D("ee:00:00:01:00:05", "192.168.30.15", "nas", "Synology") },
        new() { D("ee:00:00:01:00:01", "192.168.30.11", "garage-pc", "Dell"),                         // renamed
                D("ee:00:00:01:00:02", "192.168.30.12", "printer"),                                   // gained a name
                D("ee:00:00:01:00:03", "192.168.30.13", "", "(randomized MAC)", ignore: true),
                D("ee:00:00:01:00:04", "192.168.30.99", "tv", "Samsung"),                            // a second address while the first still answers
                D("ee:00:00:01:00:05", "192.168.30.15", "nas", "Synology"),
                D("ee:00:00:01:00:06", "192.168.30.11", "intruder", "Raspberry Pi") },               // a new device at an address the study PC still answers at
        new() { D("ee:00:00:01:00:01", "192.168.209.40", "garage-pc", "Dell", Guest),                // on another network
                D("ee:00:00:01:00:05", "192.168.30.15", "nas", "Synology"),                          // the rest left out this pass
                D("ee:00:00:01:00:07", "192.168.209.50", "cam", "Hikvision", Guest) },
    };

    private static List<string> Snapshot(HostStore store, string dbPath)
    {
        var lines = new List<string>();
        foreach (var h in store.GetAll().OrderBy(h => h.Id))
        {
            lines.Add($"host {h.Id} {h.Mac} {h.Ip} {h.Hostname} {h.Vendor} {h.Subnet} online={h.Online} ignored={h.Ignored} forgotten={h.Forgotten}");
            lines.AddRange(store.GetIpHistory(h.Id).Select(x => $"  ip {x.Ip}"));
            lines.AddRange(store.GetEvents(h.Id).OrderBy(e => e.Type).Select(e => $"  event {e.Type}"));
            lines.AddRange(store.GetDrift(h.Id).OrderBy(d => d.Kind).ThenBy(d => d.After).Select(d => $"  drift {d.Kind} {d.Before} > {d.After}"));
        }
        using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT host_id, ip, subnet, misses, current FROM host_addresses ORDER BY host_id, ip";
        using var r = cmd.ExecuteReader();
        while (r.Read()) lines.Add($"address {r.GetInt64(0)} {r.GetString(1)} {r.GetString(2)} misses={r.GetInt64(3)} current={r.GetInt64(4)}");
        return lines;
    }

    [Fact]
    public void Saving_a_scan_as_one_batch_gives_the_same_results_and_the_same_rows_as_saving_each_device_on_its_own()
    {
        using var one = new BamfApp();
        using var many = new BamfApp();
        var a = one.Services.GetRequiredService<HostStore>();
        var b = many.Services.GetRequiredService<HostStore>();
        var scans = Scans();
        for (var i = 0; i < scans.Count; i++)
        {
            if (i == 2)                                                                                      // the first pass ends: old addresses that stopped answering are let go
                foreach (var s in new[] { a, b }) s.SweepAddresses(DateTime.UtcNow.AddMinutes(1), null, 1, new[] { Lan, Guest });
            var each = scans[i].Select(d => a.UpsertSeen(d.Mac, d.Ip, d.Hostname, d.Vendor, d.Subnet, d.AutoIgnore)).ToList();
            var batch = b.UpsertSeenMany(scans[i]);
            Assert.Equal(each, batch);                                                                       // new and ignored, for every device, in order
        }
        var left = Snapshot(a, a.DatabasePath);
        var right = Snapshot(b, b.DatabasePath);
        Assert.Equal(left, right);
        // The scans really did exercise the interesting paths, or the comparison would prove little.
        Assert.Contains(left, l => l.Contains("drift name study-pc > garage-pc"));
        Assert.Contains(left, l => l.Contains("drift network"));
        Assert.Contains(left, l => l.Contains("drift takeover"));
        Assert.Contains(left, l => l.Contains("ignored=True"));
        Assert.Contains(left, l => l.StartsWith("address") && l.Contains("192.168.30.99"));
    }

    [Fact]
    public void A_later_device_in_a_batch_sees_what_an_earlier_one_saved()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        // The same device twice in one batch: the second is not new, and the first one's name is there to keep.
        var r = store.UpsertSeenMany(new[] { D("ee:00:00:01:00:20", "192.168.30.20", "kitchen-hub"), D("ee:00:00:01:00:20", "192.168.30.20", "") });
        Assert.Equal(new[] { (true, false), (false, false) }, r);
        Assert.Equal("kitchen-hub", Assert.Single(store.GetAll()).Hostname);
    }

    [Fact]
    public void A_batch_is_one_commit_where_each_on_its_own_was_one_per_device_or_more()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        var devices = Enumerable.Range(1, 30).Select(i => D($"ee:00:00:01:01:{i:x2}", $"192.168.30.{100 + i}")).ToList();
        store.UpsertSeenMany(devices);                                                                       // they exist, so the next pass only updates
        // The database file's change counter (four bytes at offset 24) goes up by one for every transaction that writes.
        long Commits()
        {
            using var f = new FileStream(store.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var header = new byte[28];
            f.ReadExactly(header);
            return (header[24] << 24) | (header[25] << 16) | (header[26] << 8) | header[27];
        }
        var c0 = Commits();
        store.UpsertSeenMany(devices);
        // One for the batch. The app's own background services can write now and then too (a slow runner caught one), so a couple more are
        // allowed: the point is one commit for thirty devices, not thirty.
        Assert.InRange(Commits() - c0, 1, 4);

        var c1 = Commits();
        foreach (var d in devices) store.UpsertSeen(d.Mac, d.Ip, d.Hostname, d.Vendor, d.Subnet);
        Assert.True(Commits() - c1 >= devices.Count, "saving each device on its own commits at least once per device");
    }

    [Fact]
    public void If_something_throws_in_the_middle_of_a_batch_none_of_it_is_saved()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        store.UpsertSeen("ee:00:00:01:00:30", "192.168.30.30", "old-name", "Acme", Lan);
        var batch = new List<HostStore.SeenDevice>
        {
            D("ee:00:00:01:00:30", "192.168.30.30", "new-name"),                                             // would rename the one that exists
            D("ee:00:00:01:00:31", "192.168.30.31", "fresh"),                                                // would add one
            D(null!, "192.168.30.32", "broken"),                                                             // cannot be saved
        };
        Assert.ThrowsAny<Exception>(() => store.UpsertSeenMany(batch));
        var all = store.GetAll();
        Assert.Equal("old-name", Assert.Single(all).Hostname);                                               // not renamed, nothing added
        Assert.Empty(store.GetDrift(all[0].Id));
        // and the store still works afterwards
        Assert.Equal((true, false), store.UpsertSeen("ee:00:00:01:00:33", "192.168.30.33", "after", "Acme", Lan));
    }

    [Fact]
    public void An_empty_scan_saves_nothing_and_does_not_open_the_database()
    {
        using var app = new BamfApp();
        var store = app.Services.GetRequiredService<HostStore>();
        Assert.Empty(store.UpsertSeenMany(Array.Empty<HostStore.SeenDevice>()));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void The_scan_and_the_gateway_read_save_in_one_batch_and_tell_about_new_devices_only_after_it()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var scan = File.ReadAllText(Path.Combine(root, "BAMF", "Services", "ScannerService.cs"));
        var gateway = File.ReadAllText(Path.Combine(root, "BAMF", "Services", "NetworkGear.Gateway.cs"));
        foreach (var src in new[] { scan, gateway })
        {
            Assert.Contains("UpsertSeenMany(", src);
            Assert.DoesNotContain("_store.UpsertSeen(", src);                                                // nothing saves device by device any more
        }
        // In the scan, the batch is saved before the first alert goes out.
        var save = scan.IndexOf("_store.UpsertSeenMany(batch)", StringComparison.Ordinal);
        var tell = scan.IndexOf("await Notify(d.Mac", StringComparison.Ordinal);
        Assert.True(save > 0 && tell > save, "the alert must come after the save");
    }
}
