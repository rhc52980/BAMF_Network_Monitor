using System.Net.Http.Json;
using System.Text.Json;
using LanWatch.Services;

namespace BAMF.Tests;

/// <summary>The list of countries the picker under Watch countries searches: every country BAMF can name, by name, each with its two-letter code.</summary>
[Collection("Endpoints")]
public class CountryListTests
{
    [Fact]
    public async Task The_list_has_every_country_once_with_its_two_letter_code_and_plain_name_ordered_by_name()
    {
        using var app = new BamfApp();
        var rows = await app.Client().GetFromJsonAsync<List<JsonElement>>("/api/countries");
        Assert.NotNull(rows);
        Assert.Equal(CountryNames.All.Count, rows!.Count);
        var codes = rows.Select(r => r.GetProperty("code").GetString()!).ToList();
        var names = rows.Select(r => r.GetProperty("name").GetString()!).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches("^[A-Z]{2}$", c));
        Assert.All(names, n => Assert.False(string.IsNullOrWhiteSpace(n)));
        Assert.Equal(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase), names);
        Assert.Equal("United Kingdom", names[codes.IndexOf("GB")]);           // the page offers it by name, though Firewalla's code is GB
        Assert.Equal("China", names[codes.IndexOf("CN")]);
        Assert.DoesNotContain("UK", codes);
    }
}
