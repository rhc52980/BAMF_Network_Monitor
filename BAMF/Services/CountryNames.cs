namespace LanWatch.Services;

/// <summary>
/// Country names for the two-letter codes a firewall uses, for alerts and the Activity card. Written out rather than asked of the system,
/// because a container without ICU data can't name them. A code not listed is shown as itself.
/// </summary>
public static class CountryNames
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["AE"] = "United Arab Emirates", ["AF"] = "Afghanistan", ["AL"] = "Albania", ["AM"] = "Armenia", ["AR"] = "Argentina", ["AT"] = "Austria",
        ["AU"] = "Australia", ["AZ"] = "Azerbaijan", ["BD"] = "Bangladesh", ["BE"] = "Belgium", ["BG"] = "Bulgaria", ["BR"] = "Brazil",
        ["BY"] = "Belarus", ["CA"] = "Canada", ["CH"] = "Switzerland", ["CL"] = "Chile", ["CN"] = "China", ["CO"] = "Colombia",
        ["CU"] = "Cuba", ["CZ"] = "Czechia", ["DE"] = "Germany", ["DK"] = "Denmark", ["EE"] = "Estonia", ["EG"] = "Egypt",
        ["ES"] = "Spain", ["FI"] = "Finland", ["FR"] = "France", ["GB"] = "United Kingdom", ["GE"] = "Georgia", ["GR"] = "Greece",
        ["HK"] = "Hong Kong", ["HU"] = "Hungary", ["ID"] = "Indonesia", ["IE"] = "Ireland", ["IL"] = "Israel", ["IN"] = "India",
        ["IQ"] = "Iraq", ["IR"] = "Iran", ["IT"] = "Italy", ["JP"] = "Japan", ["KP"] = "North Korea", ["KR"] = "South Korea",
        ["KZ"] = "Kazakhstan", ["LT"] = "Lithuania", ["LV"] = "Latvia", ["MD"] = "Moldova", ["MX"] = "Mexico", ["MY"] = "Malaysia",
        ["NG"] = "Nigeria", ["NL"] = "Netherlands", ["NO"] = "Norway", ["NZ"] = "New Zealand", ["PH"] = "Philippines", ["PK"] = "Pakistan",
        ["PL"] = "Poland", ["PT"] = "Portugal", ["RO"] = "Romania", ["RS"] = "Serbia", ["RU"] = "Russia", ["SA"] = "Saudi Arabia",
        ["SE"] = "Sweden", ["SG"] = "Singapore", ["SY"] = "Syria", ["TH"] = "Thailand", ["TR"] = "Turkey", ["TW"] = "Taiwan",
        ["UA"] = "Ukraine", ["US"] = "United States", ["VE"] = "Venezuela", ["VN"] = "Vietnam", ["ZA"] = "South Africa",
    };

    /// <summary>"China (CN)", or just "XX" for a code not listed.</summary>
    public static string Label(string code) => Names.TryGetValue(code, out var n) ? $"{n} ({code})" : code;

    /// <summary>A byte count in words: "4.2 MB".</summary>
    public static string Bytes(long n) => n < 1024 ? $"{n} B" : n < 1048576 ? $"{n / 1024.0:F0} kB" : n < 1073741824 ? $"{n / 1048576.0:F1} MB" : $"{n / 1073741824.0:F2} GB";
}
