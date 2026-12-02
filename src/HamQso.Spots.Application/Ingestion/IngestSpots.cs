using HamQso.Spots.Application.Members;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Logging;

namespace HamQso.Spots.Application.Ingestion;

/// <summary>
/// Receive spots, drop duplicates, enrich, save, publish what changed, alert
/// (new spots and respots, <see cref="AlertableSpots"/>).
/// One batch at a time, whatever source it comes from. The archive gives every
/// saved spot its seq, so only saved spots are published (as news: the apps
/// get the starting list from GET /v1/spots). The alerts run side by side and
/// never wait for the archive or the broker (B21).
/// </summary>
public sealed partial class IngestSpots(
    ISpotDeduplicator deduplicator,
    ISpotStore store,
    ISpotPublisher publisher,
    IAlertNotifier alerts,
    TimeProvider time,
    ILogger<IngestSpots> logger,
    IProtectionTap? protection = null,
    ICallsignDirectoryReader? directory = null,
    HamqsoMemberRegistry? members = null) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Reloads the dedup from the archive, so a restart neither republishes nor re-alerts.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var since = time.GetUtcNow() - DuplicateRule.LongestMemory;
        IReadOnlyList<Spot> archived;
        try
        {
            archived = await store.LoadSinceAsync(since, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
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

            var publishing = changed.Length > 0 ? SaveAndPublishAsync(changed, cancellationToken) : Task.CompletedTask;
            var alertable = AlertableSpots.Of(accepted, time.GetUtcNow());
            if (alertable.Length > 0) Protect(alertable);
            var alerting = alertable.Length > 0 ? RunAsync("alerts", () => alerts.NotifyAsync(alertable, cancellationToken)) : Task.CompletedTask;

            await Task.WhenAll(publishing, alerting).ConfigureAwait(false);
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
        catch (Exception e) when (e is not OperationCanceledException)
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

    private async Task SaveAndPublishAsync(Spot[] changed, CancellationToken cancellationToken)
    {
        changed = await WithOperatorsAsync(changed, cancellationToken).ConfigureAwait(false);
        changed = WithMembers(changed);
        IReadOnlyList<Spot> saved;
        try
        {
            saved = await store.SaveAsync(changed, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Without a seq the news cannot be ordered: not published.
            LogStepFailed(logger, e, "save");
            return;
        }
        foreach (var topic in saved.Select(ForWire).GroupBy(SpotTopics.Of))
        {
            await RunAsync("publish", () => publisher.PublishAsync(topic.Key, [.. topic], cancellationToken)).ConfigureAwait(false);
        }
    }

    private async Task RunAsync(string step, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogStepFailed(logger, e, step);
        }
    }

    public void Dispose() => gate.Dispose();

    [LoggerMessage(Level = LogLevel.Error, Message = "Ingestion step {Step} failed")]
    private static partial void LogStepFailed(ILogger logger, Exception exception, string step);
}
