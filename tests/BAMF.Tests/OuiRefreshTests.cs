using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LanWatch.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BAMF.Tests;

/// <summary>
/// The vendor-name registry: kept next to the database so a new container keeps it, tried again when a download fails, fetched again
/// when it is old, never replaced by something that isn't the registry, and fetched on request. The registry's server is played by a
/// stand-in; nothing here goes to the internet.
/// </summary>
[Collection("Endpoints")]
public class OuiRefreshTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bamf-oui-" + Guid.NewGuid().ToString("N"));

    public OuiRefreshTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Csv(int rows = 150, string name = "Vendor")
    {
        var sb = new StringBuilder("Registry,Assignment,Organization Name,Organization Address\n");
        for (var i = 1; i <= rows; i++) sb.Append($"MA-L,{i:X6},\"{name} {i}\",\"1 Road\"\n");
        return sb.ToString();
    }

    private OuiLookup Make(Func<CancellationToken, Task<string>>? fetch = null, bool auto = true, TimeSpan[]? retry = null, bool start = false)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bamf:DatabasePath"] = Path.Combine(_dir, "data", "bamf.db"), ["Bamf:AutoDownloadOui"] = auto ? "true" : "false",
        }).Build();
        return new OuiLookup(NullLogger<OuiLookup>.Instance, config, null, start, fetch ?? (_ => Task.FromResult(Csv())), retry ?? new[] { TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10) });
    }

    private string CsvPath => Path.Combine(_dir, "data", "oui.csv");

    private static async Task Until(Func<bool> done, int ms = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(20);
    }

    // ---------- where it lives and what it says ----------

    [Fact]
    public async Task The_registry_is_saved_next_to_the_database_and_read_again_by_the_next_start()
    {
        using var first = Make();
        Assert.Equal(("built-in", false), (first.GetStatus().Source, File.Exists(CsvPath)));
        var s = await first.RefreshNow(default);
        Assert.Equal(("registry", 150), (s!.Source, s.Entries));
        Assert.Null(s.LastError);
        Assert.NotNull(s.UpdatedAt);
        Assert.True(File.Exists(CsvPath));
        Assert.Equal("Vendor 1", first.Lookup("00:00:01:AA:BB:CC"));

        using var next = Make(_ => throw new InvalidOperationException("must not be asked"), auto: false);
        Assert.Equal(("registry", 150), (next.GetStatus().Source, next.GetStatus().Entries));
        Assert.Equal("Vendor 2", next.Lookup("00-00-02-11-22-33"));
    }

    [Fact]
    public void A_copy_an_older_bamf_left_next_to_the_exe_is_moved_to_where_the_database_is_and_keeps_its_age()
    {
        var old = Path.Combine(AppContext.BaseDirectory, "oui.csv");
        var existed = File.Exists(old);
        Assert.False(existed, "the test folder already has an oui.csv");
        try
        {
            File.WriteAllText(old, Csv(120, "Old"));
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            using var oui = Make(auto: false);
            Assert.True(File.Exists(CsvPath));
            Assert.Equal(("registry", 120), (oui.GetStatus().Source, oui.GetStatus().Entries));
            Assert.InRange((DateTime.UtcNow - DateTime.Parse(oui.GetStatus().UpdatedAt!).ToUniversalTime()).TotalDays, 2.9, 3.1);
        }
        finally { File.Delete(old); }
    }

    // ---------- failing, and trying again ----------

    [Fact]
    public async Task A_failed_download_says_why_and_keeps_the_built_in_names_and_then_a_good_file_through_a_later_failure()
    {
        var fail = true;
        using var oui = Make(_ => fail ? throw new HttpRequestException("Connection reset by peer") : Task.FromResult(Csv()));
        var s = await oui.RefreshNow(default);
        Assert.Equal("built-in", s!.Source);
        Assert.Contains("Connection reset", s.LastError);
        Assert.NotNull(s.LastAttempt);
        Assert.False(File.Exists(CsvPath));
        Assert.Equal("Raspberry Pi Foundation", oui.Lookup("B8:27:EB:00:00:01"));            // the built-in table still answers

        fail = false;
        s = await oui.RefreshNow(default);
        Assert.Equal(("registry", null), (s!.Source, s.LastError));

        fail = true;                                                                          // and a later failure doesn't take it back
        s = await oui.RefreshNow(default);
        Assert.Equal(("registry", 150), (s!.Source, s.Entries));
        Assert.NotNull(s.LastError);
        Assert.Equal(150, File.ReadLines(CsvPath).Count() - 1);
    }

    [Fact]
    public async Task Something_that_is_not_the_registry_never_replaces_a_good_file()
    {
        var body = Csv(150);
        using var oui = Make(_ => Task.FromResult(body));
        await oui.RefreshNow(default);
        body = "<html>Access denied</html>";
        var s = await oui.RefreshNow(default);
        Assert.Contains("wasn't the vendor registry", s!.LastError);
        Assert.Equal(("registry", 150), (s.Source, s.Entries));
        Assert.Equal(150, File.ReadLines(CsvPath).Count() - 1);
        Assert.False(File.Exists(CsvPath + ".tmp"));
    }

    [Fact]
    public async Task A_download_that_fails_is_tried_again_by_itself_until_it_works()
    {
        var calls = 0;
        using var oui = Make(_ => ++calls < 3 ? throw new HttpRequestException("Connection reset by peer") : Task.FromResult(Csv()), retry: new[] { TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10) });
        oui.Start();
        await Until(() => oui.GetStatus().Source == "registry");
        Assert.Equal(("registry", 3), (oui.GetStatus().Source, calls));
        Assert.Null(oui.GetStatus().LastError);
    }

    // ---------- when it is fetched ----------

    [Fact]
    public async Task A_missing_or_old_registry_is_fetched_and_a_recent_one_is_left_alone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CsvPath)!);
        File.WriteAllText(CsvPath, Csv(120, "Stale"));
        File.SetLastWriteTimeUtc(CsvPath, DateTime.UtcNow - OuiLookup.MaxAge - TimeSpan.FromDays(10));
        var calls = 0;
        using var old = Make(_ => { calls++; return Task.FromResult(Csv(150, "Fresh")); }, start: true);
        await Until(() => old.GetStatus().Entries == 150);
        Assert.Equal(("registry", 150, 1), (old.GetStatus().Source, old.GetStatus().Entries, calls));
        Assert.Equal("Fresh 1", old.Lookup("00:00:01:00:00:00"));

        // That file is new now, so the next start leaves it be.
        var again = 0;
        using var recent = Make(_ => { again++; return Task.FromResult(Csv()); }, start: true);
        await Task.Delay(300);
        Assert.Equal(0, again);
        Assert.Equal(150, recent.GetStatus().Entries);
    }

    [Fact]
    public async Task With_automatic_download_off_nothing_is_fetched_by_itself_but_the_button_still_works()
    {
        var calls = 0;
        using var oui = Make(_ => { calls++; return Task.FromResult(Csv()); }, auto: false, start: true);
        await Task.Delay(300);
        Assert.Equal(0, calls);
        Assert.False(oui.GetStatus().Auto);
        Assert.Equal("registry", (await oui.RefreshNow(default))!.Source);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_second_refresh_while_one_is_running_is_turned_away()
    {
        var gate = new TaskCompletionSource<string>();
        using var oui = Make(_ => gate.Task);
        var first = oui.RefreshNow(default);
        await Until(() => oui.GetStatus().Busy);
        Assert.True(oui.GetStatus().Busy);
        Assert.Null(await oui.RefreshNow(default));
        gate.SetResult(Csv());
        Assert.Equal("registry", (await first)!.Source);
        Assert.False(oui.GetStatus().Busy);
    }

    // ---------- the dashboard's side ----------

    [Fact]
    public async Task The_status_and_the_refresh_button_work_over_the_api_and_the_button_is_limited_to_one_try_every_ten_seconds()
    {
        using var app = new BamfApp();
        LanWatch.Api.OuiEndpoints.ForgetLastRefresh();
        var oui = app.Services.GetRequiredService<OuiLookup>();
        oui.Fetch = _ => Task.FromResult(Csv(130));
        var c = app.Client();

        var before = await c.GetFromJsonAsync<JsonElement>("/api/oui");
        Assert.Equal("built-in", before.GetProperty("source").GetString());
        Assert.False(before.GetProperty("auto").GetBoolean());                                // the test app has the automatic download off

        var done = await c.PostAsync("/api/oui/refresh", null);
        var d = await done.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(done.IsSuccessStatusCode, d.ToString());
        Assert.Equal(("registry", 130), (d.GetProperty("source").GetString(), d.GetProperty("entries").GetInt32()));
        Assert.Equal(JsonValueKind.Null, d.GetProperty("lastError").ValueKind);
        Assert.Equal((HttpStatusCode)429, (await c.PostAsync("/api/oui/refresh", null)).StatusCode);

        LanWatch.Api.OuiEndpoints.ForgetLastRefresh();
        oui.Fetch = _ => throw new HttpRequestException("Connection reset by peer");
        var failed = await (await c.PostAsync("/api/oui/refresh", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Connection reset", failed.GetProperty("lastError").GetString());
        Assert.Equal("registry", failed.GetProperty("source").GetString());                  // the list it has stays
    }
}
