using System.Text.Json;

namespace LanWatch.Services;

/// <summary>
/// What is done with a firewall's alarms before they are told as one batched alert, each part with its own switch and off until switched on:
/// <b>quiet repeats</b> (the first alarm of a kind about a device and a destination in a day is told, the same again that day is only counted)
/// and <b>history</b> (every alarm read is kept for a month, told or not). With both off the alarms go as they always did.
/// </summary>
public sealed partial class NetworkGear
{
    private static string QuietKey(string source) => source + "AlarmQuiet";
    private static string HistoryKey(string source) => source + "AlarmHistory";
    private static string SeenKey(string source) => source + "AlarmQuietSeen";
    private static string HeldKey(string source) => source + "AlarmHeld";

    /// <summary>The most kinds-of-alarm-for-a-device-and-place remembered in a day; past it nothing more is held back, so it can only ever tell more.</summary>
    internal const int MostSeenPerDay = 2000;

    public bool AlarmQuietOn(string source) => _store.GetSetting(QuietKey(source)) == "true";
    public bool AlarmHistoryOn(string source) => _store.GetSetting(HistoryKey(source)) == "true";

    private sealed record QuietDay(string Day, List<string> Seen);

    private QuietDay LoadQuietDay(string source)
    {
        try
        {
            var d = JsonSerializer.Deserialize<QuietDay>(_store.GetSetting(SeenKey(source)) ?? "");
            if (d is { Seen: not null } && d.Day == Today()) return d;
        }
        catch (JsonException) { }
        return new QuietDay(Today(), new List<string>());
    }

    /// <summary>The same alarm kind for the same device and place: its type, the device, and where it was going (the type and device alone when it says nowhere).</summary>
    internal static string AlarmKey(GearEvent e) => $"{e.Title}|{e.Mac.ToUpperInvariant()}|{e.Remote.ToLowerInvariant()}";

    /// <summary>
    /// Takes the new alarms of one source and keeps them in the history (when that is on) and, with quiet repeats on, sets aside the ones that
    /// repeat a kind already told today for the same device and destination. Returns the alarms to tell. An alarm that doesn't say which device
    /// it was about is always told: only one that is surely a repeat is held back. The held ones are counted for the next alert to mention.
    /// </summary>
    internal List<GearEvent> ApplyAlarmPolicy(string source, List<GearEvent> fresh)
    {
        var quiet = AlarmQuietOn(source);
        var told = new List<GearEvent>();
        var log = new List<(GearEvent, string)>();
        QuietDay? day = quiet ? LoadQuietDay(source) : null;
        var seen = day is null ? null : new HashSet<string>(day.Seen, StringComparer.Ordinal);
        var held = 0;
        foreach (var e in fresh.OrderBy(e => e.At, StringComparer.Ordinal))      // oldest first, so the first of a kind is the one that is told
        {
            var repeat = false;
            if (quiet && e.Mac != "")
            {
                var key = AlarmKey(e);
                if (seen!.Contains(key)) repeat = true;
                else if (seen.Count < MostSeenPerDay) seen.Add(key);
            }
            if (repeat) { held++; log.Add((e, "held")); }
            else { told.Add(e); log.Add((e, "told")); }
        }
        if (day is not null)
        {
            _store.SetSetting(SeenKey(source), JsonSerializer.Serialize(new QuietDay(day.Day, seen!.ToList())));
            if (held > 0) _store.SetSetting(HeldKey(source), (HeldCount(source) + held).ToString());
        }
        if (AlarmHistoryOn(source) && log.Count > 0) { _store.SaveAlarmLog(source, log); _store.PruneAlarmLog(source, DateTime.UtcNow); }
        // The newest first, as the batch has always had them.
        told.Reverse();
        return told;
    }

    /// <summary>The alarms already there when BAMF started reading, kept in the history as "earlier" (no device is known for them).</summary>
    private void LogEarlierAlarms(string source, List<GearEvent> mine)
    {
        if (!AlarmHistoryOn(source) || mine.Count == 0) return;
        _store.SaveAlarmLog(source, mine.Select(e => (e, "earlier")));
        _store.PruneAlarmLog(source, DateTime.UtcNow);
    }

    private int HeldCount(string source) => int.TryParse(_store.GetSetting(HeldKey(source)), out var n) && n > 0 ? n : 0;

    /// <summary>How many repeats were held back since the last alert that said so; reading it starts the count again.</summary>
    private int TakeHeld(IEnumerable<string> sources)
    {
        var total = 0;
        foreach (var s in sources.Distinct())
        {
            var n = HeldCount(s);
            if (n == 0) continue;
            total += n;
            _store.SetSetting(HeldKey(s), "");
        }
        return total;
    }

    /// <summary>Forgets what the alarm policy kept: the history, the day's list and the count. Switching history off, or removing the firewall, does this.</summary>
    public void TakeBackAlarmHistory(string source) => _store.ClearAlarmLog(source);

    /// <summary>Forgets the day's list and the held count (quiet repeats switched off, or the firewall removed).</summary>
    public void TakeBackAlarmQuiet(string source)
    {
        _store.SetSetting(SeenKey(source), "");
        _store.SetSetting(HeldKey(source), "");
    }
}
