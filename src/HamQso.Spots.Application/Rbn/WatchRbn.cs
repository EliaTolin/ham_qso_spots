using System.Runtime.CompilerServices;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Streams;
using HamQso.Spots.Domain.Callsigns;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Rbn;

namespace HamQso.Spots.Application.Rbn;

/// <summary>A spot of the stream v2 (plan F71, 3.2): read by the server, with the skimmer's true position.</summary>
public sealed record RbnSpotEvent(
    string Skimmer,
    string Call,
    double Khz,
    int SnrDb,
    int? Wpm,
    string Kind,
    string? Band,
    string RbnTime,
    DateTimeOffset ReceivedAt,
    SkimmerPosition? Position,
    int? Dxcc,
    string? Continent);

/// <summary>
/// GET /v1/rbn/{callsign}: the coverage test (no telnet in a browser; F71: the
/// phone too). The RBN lines of the user's station, matched as the app does: the
/// base call of the spot equals the base call asked (any portable prefix or
/// suffix). At most <see cref="MaxStreamsPerUser"/> streams per user at once.
/// </summary>
public sealed class WatchRbn(IRbnFeed feed, LocateSkimmer locate)
{
    public const int MaxStreamsPerUser = StreamPlaces.MaxPerUser;
    public const int MaxAnonymousStreamsPerAddress = StreamPlaces.MaxAnonymousPerAddress;
    public const int MaxAnonymousStreams = StreamPlaces.MaxAnonymous;

    /// <summary>What a refused client is told to wait (Retry-After).</summary>
    public static readonly TimeSpan RetryAfter = StreamPlaces.RetryAfter;

    private readonly StreamPlaces places = new();

    /// <summary>A place for one more stream, or why not (<see cref="StreamPlaces.TryStart"/>).</summary>
    public StreamAdmission TryStart(string userId, bool isAnonymous, string address) => places.TryStart(userId, isAnonymous, address);

    /// <summary>The RBN lines of <paramref name="callsign"/>'s station from now on.</summary>
    public async IAsyncEnumerable<RbnLine> WatchAsync(string callsign, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var station = Callsign.Base(callsign);
        await foreach (var line in feed.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (Callsign.Base(line.Call) == station) yield return line;
        }
    }

    /// <summary>The state of the shared RBN connection.</summary>
    public IFeedState Feed => feed;

    /// <summary>The v2 event of a line: its fields, its band, where the skimmer is.</summary>
    public RbnSpotEvent Describe(RbnLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var s = line.Spot;
        var skimmer = locate.Locate(s.Skimmer);
        return new RbnSpotEvent(s.Skimmer, s.Call, s.Khz, s.SnrDb, s.Wpm, s.Kind, Bands.Of(s.Khz), s.RbnTime, line.ReceivedAt, skimmer.Position, skimmer.Dxcc, skimmer.Continent);
    }
}
