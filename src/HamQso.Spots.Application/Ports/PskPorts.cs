using HamQso.Spots.Domain.Protection;

namespace HamQso.Spots.Application.Ports;

/// <summary>Someone who wants the PSK Reporter reports of some callsigns: the protection (F107), the live streams (F346).</summary>
public interface IPskListener
{
    /// <summary>The base callsigns wanted now, the most important first: over the cap of the feed the last ones are left out.</summary>
    IReadOnlyList<string> Callsigns();

    /// <summary>A report of the feed, about any listener's callsign: what is not wanted is dropped.</summary>
    void Offer(PskReport report, DateTimeOffset receivedAt);
}

/// <summary>The PSK Reporter live feed, as who reads it sees it.</summary>
public interface IPskFeed
{
    /// <summary>The state of the feed for one callsign: down when the callsign is left out by the cap.</summary>
    IFeedState StateOf(string callsign);

    /// <summary>The callsigns wanted by the listeners changed: subscribe now, not at the next round.</summary>
    void Resync();
}
