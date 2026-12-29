using HamQso.Spots.Domain.Callsigns;
using HamQso.Spots.Domain.Geo;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Domain.Radio;

namespace HamQso.Spots.Domain.PskReporter;

/// <summary>
/// A station that heard a callsign, as the clients get it (F346): <see cref="Call"/> as the station writes it,
/// where it is (centre of its locator's cell, two decimals; null without a valid locator), and when it heard.
/// </summary>
public sealed record PskHearing(
    string Call,
    string? Locator,
    double? Lat,
    double? Lon,
    int? Dxcc,
    string? Continent,
    string Band,
    double FrequencyKhz,
    string Mode,
    int? SnrDb,
    DateTimeOffset HeardAt,
    DateTimeOffset ReceivedAt)
{
    /// <summary>
    /// The hearing of a report received at <paramref name="receivedAt"/>, or null when it is not one to show: CW and
    /// phone (the skimmers of the RBN are the source for CW), no mode, or a station hearing itself. The time is the
    /// receiver's, never after the arrival: a clock running fast would keep a station on the map for too long.
    /// </summary>
    public static PskHearing? Of(PskReport report, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Mode is not { } mode || BandPlan.CategoryOf(mode) is ModeCategory.Cw or ModeCategory.Phone) return null;
        if (ProtectedCallsigns.StationOf(report.Receiver) == Callsign.Base(report.Sender)) return null;
        var centre = Maidenhead.Centre(report.ReceiverLocator);
        var dxcc = Callsigns.Dxcc.OfCallsign(report.Receiver);
        return new PskHearing(
            report.Receiver,
            Maidenhead.Normalize(report.ReceiverLocator),
            centre is { } c ? Degrees.Round(c.Lat) : null,
            centre is { } d ? Degrees.Round(d.Lon) : null,
            dxcc,
            Callsigns.Dxcc.ContinentOf(dxcc),
            report.Band,
            report.FrequencyKhz,
            mode,
            report.SnrDb,
            report.HeardAt is { } heard && heard < receivedAt ? heard : receivedAt,
            receivedAt);
    }
}
