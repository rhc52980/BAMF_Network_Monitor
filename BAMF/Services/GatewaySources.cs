namespace LanWatch.Services;

/// <summary>
/// A firewall or gateway that BAMF can ask what it knows, whatever its make. A source is something you set up under
/// Settings → Your network → Firewalls: an address and a login (kept, never shown again), and it is off until you
/// switch it on. It only ever reads.
///
/// What it can say is a short list of abilities, each in the same make-neutral shapes the rest of the network gear
/// code uses (<see cref="GearHost"/> and so on), so BAMF treats a Firewalla, and whatever comes after it, the same way.
/// A source gives what it can and leaves the rest out. The UniFi, OPNsense and SNMP readers pre-date this and keep
/// their own settings; they can move onto it later without anyone noticing.
/// </summary>
public interface IGatewaySource
{
    /// <summary>A short lowercase key for settings and status lines, like "firewalla".</summary>
    string Id { get; }

    /// <summary>What to call it on screen.</summary>
    string Name { get; }

    /// <summary>Switched on, with an address and a login to use.</summary>
    bool Enabled { get; }

    /// <summary>True when BAMF asks the maker's service over the internet rather than a box on your own network. It is said so on Activity and in the README.</summary>
    bool Cloud { get; }

    /// <summary>
    /// The devices it lists as online, on any network it manages. Read again only when the source's own interval has
    /// passed, so asking every minute is cheap; between reads the last answer stands. Throws with a message fit to
    /// show when it can't be read.
    /// </summary>
    Task<List<GearHost>> ReadHosts(CancellationToken ct);

    /// <summary>
    /// When the source was last really asked and answered, in UTC: not when BAMF last looked at the answer it was holding. Null before the first good read
    /// and after the address or login changes. The card shows it, so a source that has gone quiet is told from one that is fine.
    /// </summary>
    DateTime? LastRead => null;

    /// <summary>
    /// What it raised in the last day, as "threat" events, newest first, for BAMF to turn into security alerts (the way a gateway's
    /// intrusion events are: a batch at a time, never the same one twice, and what was there when it was first switched on is
    /// history, not news). Null when the source has none to give or the person hasn't asked for them. Same rules as ReadHosts for
    /// the interval and for failing.
    /// </summary>
    Task<List<GearEvent>?> ReadAlarms(CancellationToken ct) => Task.FromResult<List<GearEvent>?>(null);

    /// <summary>Whether the person asked for this source's names for devices. Separate from reading its devices: names are used for devices BAMF scans itself, on any network.</summary>
    bool WantsNames => false;

    /// <summary>
    /// The name it has for each device it lists, online or not, by MAC. BAMF shows one as the name of a device that has none of its own,
    /// after a name you set and the name the device calls itself, and never replaces either. Null when names aren't asked for. Same rules
    /// as ReadHosts for the interval and for failing.
    /// </summary>
    Task<List<GearName>?> ReadNames(CancellationToken ct) => Task.FromResult<List<GearName>?>(null);

    /// <summary>Whether the person asked for this source's bandwidth totals.</summary>
    bool WantsTotals => false;

    /// <summary>
    /// How much each device downloaded and uploaded over the last 24 hours, by MAC, as the source counted it. That is a rolling total, not
    /// a rate, so BAMF shows it as what it is ("last 24 hours") and doesn't mix it with the traffic it measures itself. Null when not asked for.
    /// </summary>
    Task<List<GearTotal>?> ReadTotals(CancellationToken ct) => Task.FromResult<List<GearTotal>?>(null);

    /// <summary>
    /// Whether the person asked for each day's last reading of those totals to be kept, so the card can show a week or a month. Only
    /// ever true while <see cref="WantsTotals"/> is.
    /// </summary>
    bool KeepsTotalsHistory => false;

    /// <summary>Whether the person asked to watch traffic to some countries, and named at least one.</summary>
    bool WantsCountries => false;

    /// <summary>
    /// How much each device sent to and received from the countries being watched, over today and (just after midnight) yesterday, and the
    /// pairs that existed over the past week for countries not watched before. Null when not asked for. Same rules as ReadHosts for the interval and for failing.
    /// </summary>
    Task<CountryRead?> ReadCountries(CancellationToken ct) => Task.FromResult<CountryRead?>(null);

    /// <summary>When the countries were last really read, in UTC, or null.</summary>
    DateTime? CountriesLastRead => null;
}
