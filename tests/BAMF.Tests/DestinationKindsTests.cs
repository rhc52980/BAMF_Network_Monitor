using System.Net.Http.Json;
using System.Text.Json;

namespace BAMF.Tests;

/// <summary>A notification destination with every category unticked gets nothing, and stays that way after it is saved and read back.</summary>
[Collection("Endpoints")]
public class DestinationKindsTests
{
    private static async Task<JsonElement> Dests(HttpClient c) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/settings")).GetProperty("editable").GetProperty("destinations");

    [Fact]
    public async Task A_destination_with_no_categories_ticked_keeps_none_when_saved_and_read_back_and_when_saved_again()
    {
        using var app = new BamfApp();
        var c = app.Client();
        var made = await c.PostAsJsonAsync("/api/settings/destinations", new { destinations = new[] { new { id = "", name = "Phone", url = "https://ntfy.example/bamf", format = "ntfy", kinds = Array.Empty<string>() } } });
        Assert.True(made.IsSuccessStatusCode, await made.Content.ReadAsStringAsync());
        var back = (await Dests(c))[0];
        Assert.Equal(0, back.GetProperty("kinds").GetArrayLength());

        // Editing it again the way the dashboard does (its list sent back, categories as they were) changes nothing.
        var id = back.GetProperty("id").GetString();
        var again = await c.PostAsJsonAsync("/api/settings/destinations", new { destinations = new[] { new { id, name = "Phone", url = "", format = "ntfy", kinds = Array.Empty<string>() } } });
        Assert.True(again.IsSuccessStatusCode);
        Assert.Equal(0, (await Dests(c))[0].GetProperty("kinds").GetArrayLength());

        // One category, then none again.
        await c.PostAsJsonAsync("/api/settings/destinations", new { destinations = new[] { new { id, name = "Phone", url = "", format = "ntfy", kinds = new[] { "security" } } } });
        Assert.Equal(new[] { "security" }, (await Dests(c))[0].GetProperty("kinds").EnumerateArray().Select(k => k.GetString()).ToArray());
        await c.PostAsJsonAsync("/api/settings/destinations", new { destinations = new[] { new { id, name = "Phone", url = "", format = "ntfy", kinds = Array.Empty<string>() } } });
        Assert.Equal(0, (await Dests(c))[0].GetProperty("kinds").GetArrayLength());
    }
}
