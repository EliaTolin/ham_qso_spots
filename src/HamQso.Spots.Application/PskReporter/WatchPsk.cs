using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Protection;
using HamQso.Spots.Application.Streams;

namespace HamQso.Spots.Application.PskReporter;

/// <summary>GET /v1/psk/{callsign} (F346): who hears a station now, from PSK Reporter. Its places are its own, not the RBN's.</summary>
public sealed class WatchPsk(PskHearings hearings, IPskFeed feed)
{
    private readonly StreamPlaces places = new();

    /// <summary>A place for one more stream, or why not (<see cref="StreamPlaces.TryStart"/>).</summary>
    public StreamAdmission TryStart(string userId, bool isAnonymous, string address) => places.TryStart(userId, isAnonymous, address);

    /// <summary>Opens the stream of a callsign and has it listened to at once.</summary>
    public PskWatch Open(string callsign)
    {
        var watch = hearings.Open(callsign);
        feed.Resync();
        return watch;
    }

    /// <summary>
    /// Closes an open stream when its callsign becomes protected by someone else: the client opens it again and gets
    /// the refusal. Runs until then, or until <paramref name="ended"/>.
    /// </summary>
    public static async Task CloseWhenRefusedAsync(PskWatch watch, ProtectedCallsignAccess access, TokenUser user, string callsign, CancellationToken ended)
    {
        ArgumentNullException.ThrowIfNull(watch);
        ArgumentNullException.ThrowIfNull(access);
        try
        {
            await access.WaitUntilRefusedAsync(user, callsign, ended).ConfigureAwait(false);
            watch.Dispose();
        }
        catch (OperationCanceledException) when (ended.IsCancellationRequested)
        {
        }
    }

    /// <summary>The state of the feed for this callsign.</summary>
    public IFeedState FeedOf(string callsign) => feed.StateOf(callsign);
}
