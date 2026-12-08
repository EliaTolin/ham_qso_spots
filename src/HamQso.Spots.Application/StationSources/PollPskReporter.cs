using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Application.StationSources;

public enum PskPollOutcome
{
    Written,
    TooSoon,
    Failed,
}

/// <summary>
/// F257: PSKReporter's locators, never two calls less than 5 minutes apart (also after an error; 15 and 30 minutes
/// after 3 errors in a row). Only new, changed or 24-hour-old locators are written.
/// </summary>
public sealed class PollPskReporter(IStationSourceStore store, IStationSourceFeeds feeds, TimeProvider time)
{
    private readonly Dictionary<string, PskLocator> written = new(StringComparer.Ordinal);
    private int consecutiveErrors;

    /// <summary>When the next call may start.</summary>
    public DateTimeOffset NextCallAt { get; private set; } = DateTimeOffset.MinValue;

    public async Task<PskPollOutcome> RunAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (now < NextCallAt) return PskPollOutcome.TooSoon;
        NextCallAt = now + PskPollDelay.Every;
        try
        {
            var seen = await feeds.PskLocatorsAsync(cancellationToken).ConfigureAwait(false);
            Forget(now);
            var toWrite = seen.Where(s => PskWrites.ShouldWrite(s, written.GetValueOrDefault(s.Callsign))).ToList();
            if (toWrite.Count > 0) await store.UpsertPskAsync(toWrite, cancellationToken).ConfigureAwait(false);
            foreach (var s in toWrite) written[s.Callsign] = s;
            consecutiveErrors = 0;
            await store.RecordSuccessAsync(StationSourceIds.Psk, now, toWrite.Count, cancellationToken).ConfigureAwait(false);
            return PskPollOutcome.Written;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            consecutiveErrors++;
            NextCallAt = now + PskPollDelay.After(consecutiveErrors);
            await store.RecordFailureAsync(StationSourceIds.Psk, SourceError.Describe(e), now, cancellationToken).ConfigureAwait(false);
            return PskPollOutcome.Failed;
        }
    }

    /// <summary>Locators written more than 24 hours ago are written again anyway: no need to remember them.</summary>
    private void Forget(DateTimeOffset now)
    {
        foreach (var callsign in written.Where(w => now - w.Value.SeenAt > PskWrites.RewriteAfter).Select(w => w.Key).ToList())
        {
            written.Remove(callsign);
        }
    }
}
