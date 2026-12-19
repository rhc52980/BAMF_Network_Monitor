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
    /// What it raised in the last day, as "threat" events, newest first, for BAMF to turn into security alerts (the way a gateway's
    /// intrusion events are: a batch at a time, never the same one twice, and what was there when it was first switched on is
    /// history, not news). Null when the source has none to give or the person hasn't asked for them. Same rules as ReadHosts for
    /// the interval and for failing.
    /// </summary>
    Task<List<GearEvent>?> ReadAlarms(CancellationToken ct) => Task.FromResult<List<GearEvent>?>(null);
}
