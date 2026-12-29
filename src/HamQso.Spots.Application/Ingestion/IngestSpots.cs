using HamQso.Spots.Application.Members;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Retry;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Logging;

namespace HamQso.Spots.Application.Ingestion;

/// <summary>
/// Receive spots, drop duplicates, enrich, save, publish what changed, alert
/// (new spots and respots, <see cref="AlertableSpots"/>).
/// One batch at a time, whatever source it comes from. The archive gives every
/// saved spot its seq, so only saved spots are published (as news: the apps
/// get the starting list from GET /v1/spots). The alerts go to <see cref="AlertQueue"/>
/// and wait for neither the archive nor the broker (B21), nor these for them (B533).
/// A batch that could not be saved is saved again with the next ones: its spots are
/// already in the dedup, so nobody would bring them back (B533).
/// </summary>
public sealed partial class IngestSpots(
    ISpotDeduplicator deduplicator,
    ISpotStore store,
    ISpotPublisher publisher,
    AlertQueue alerts,
    TimeProvider time,
    ILogger<IngestSpots> logger,
    IProtectionTap? protection = null,
    ICallsignDirectoryReader? directory = null,
    HamqsoMemberRegistry? members = null) : IDisposable
{
    private static readonly RetryLimits UnsavedLimits = new(MaxItems: 5000, RetryFrom: TimeSpan.FromSeconds(10), RetryUpTo: TimeSpan.FromMinutes(1));

    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>The batches the archive did not take, until the dedup forgets their spots. Used inside the gate.</summary>
    private readonly RetryQueue<Spot> unsaved = new(
        UnsavedLimits,
        time,
        (spot, now) => now - spot.SpotTime <= DuplicateRule.MemoryOf(spot.Program),
        (count, reason) => LogNotSaved(logger, count, reason));

    /// <summary>Reloads the dedup from the archive, so a restart neither republishes nor re-alerts.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var since = time.GetUtcNow() - DuplicateRule.LongestMemory;
        IReadOnlyList<Spot> archived;
        try
        {
            archived = await store.LoadSinceAsync(since, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogStepFailed(logger, e, "load archive");
            return;
        }
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            deduplicator.Seed(archived);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task HandleAsync(SpotBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var accepted = batch.Spots.Select(SpotEnrichment.Enrich).Select(s => (Incoming: s, Result: deduplicator.Accept(s))).ToArray();
            var changed = accepted
                .Select(a => a.Result)
                .Where(r => r.Outcome != DedupOutcome.Unchanged)
                .GroupBy(r => (r.Spot.Program, r.Spot.SpotKey))
                .Select(g => g.Last().Spot)
                .ToArray();

            var alertable = AlertableSpots.Of(accepted, time.GetUtcNow());
            if (alertable.Length > 0)
            {
                Protect(alertable);
                alerts.Offer(alertable);
            }
            await SaveAndPublishAsync(changed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>F107: the spots that came in are offered to the callsign protection; it never stops the ingestion.</summary>
    private void Protect(AlertSpot[] spots)
    {
        try
        {
            protection?.OfferSpots(spots);
        }
        catch (Exception e)
        {
            LogStepFailed(logger, e, "protection");
        }
    }

    /// <summary>
    /// F155: the holder of each spotted station from <c>callsign_directory</c>. A directory that cannot be read only
    /// leaves the spots without it: they are saved and published all the same.
    /// </summary>
    private async Task<Spot[]> WithOperatorsAsync(Spot[] spots, CancellationToken cancellationToken)
    {
        if (directory is null) return spots;
        try
        {
            var stations = await directory.FindAsync([.. spots.Select(SpotOperators.KeyOf).Distinct()], cancellationToken).ConfigureAwait(false);
            return [.. spots.Select(s => SpotOperators.With(s, stations.GetValueOrDefault(SpotOperators.KeyOf(s))))];
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogStepFailed(logger, e, "callsign directory");
            return spots;
        }
    }

    /// <summary>
    /// F172: whether each spotted station uses HamQSO. Without the registry (local run) or before its first read the
    /// spots stay without an answer, and the archive keeps the one it has.
    /// </summary>
    private Spot[] WithMembers(Spot[] spots) => members?.Current is { } now ? [.. spots.Select(now.Mark)] : spots;

    /// <summary>F172: on the wire only true; false (not a member) is absent, as null.</summary>
    private static Spot ForWire(Spot spot) => spot.Hamqso == false ? spot with { Hamqso = null } : spot;

    /// <summary>The changed spots, then the batches not saved before, until one fails (B533).</summary>
    private async Task SaveAndPublishAsync(Spot[] changed, CancellationToken cancellationToken)
    {
        if (changed.Length > 0)
        {
            // The changed spot is the waiting one with the news merged in: the waiting one must not overwrite it later.
            var keys = changed.Select(s => (s.Program, s.SpotKey)).ToHashSet();
            unsaved.RemoveFailed(s => keys.Contains((s.Program, s.SpotKey)));
            if (!await TrySaveAndPublishAsync(new RetryGroup<Spot>(changed), cancellationToken).ConfigureAwait(false)) return;
        }
        while (unsaved.Take() is { } waiting)
        {
            if (!await TrySaveAndPublishAsync(waiting, cancellationToken).ConfigureAwait(false)) return;
        }
    }

    /// <summary>False: the archive did not take the group, which waits for another attempt.</summary>
    private async Task<bool> TrySaveAndPublishAsync(RetryGroup<Spot> group, CancellationToken cancellationToken)
    {
        var spots = WithMembers(await WithOperatorsAsync([.. group.Items], cancellationToken).ConfigureAwait(false));
        IReadOnlyList<Spot> saved;
        try
        {
            saved = await store.SaveAsync(spots, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            // Without a seq the news cannot be ordered: not published.
            LogStepFailed(logger, e, "save");
            // In halves, so that a spot Postgres refuses ends up alone and the others of its batch are saved.
            foreach (var half in group.Items.Chunk((group.Items.Count + 1) / 2)) unsaved.Failed(group with { Items = half });
            return false;
        }
        foreach (var topic in saved.Select(ForWire).GroupBy(SpotTopics.Of))
        {
            await PublishAsync(topic.Key, [.. topic], cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    private async Task PublishAsync(string topic, Spot[] spots, CancellationToken cancellationToken)
    {
        try
        {
            await publisher.PublishAsync(topic, spots, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogStepFailed(logger, e, "publish");
        }
    }

    public void Dispose() => gate.Dispose();

    [LoggerMessage(Level = LogLevel.Error, Message = "Ingestion step {Step} failed")]
    private static partial void LogStepFailed(ILogger logger, Exception exception, string step);

    [LoggerMessage(Level = LogLevel.Error, Message = "Archive: {Count} spots never saved: {Reason}")]
    private static partial void LogNotSaved(ILogger logger, int count, string reason);
}
