namespace LanWatch.Services;

/// <summary>Cells for a CSV a spreadsheet will open. One that a spreadsheet would read as a formula gets a quote in front, so a device name can't run anything.</summary>
internal static class CsvText
{
    public static string Cell(string? s)
    {
        s ??= "";
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
