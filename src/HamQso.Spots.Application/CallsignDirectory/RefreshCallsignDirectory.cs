using System.Runtime.CompilerServices;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Application.CallsignDirectory;

/// <summary>What happened to one register in a run.</summary>
public enum RegistryRefreshOutcome
{
    /// <summary>Imported less than <see cref="RefreshCallsignDirectory.Every"/> ago: not read.</summary>
    NotDue,

    Imported,

    /// <summary>Fewer callsigns than the provider's minimum: the previous import stays.</summary>
    TooFew,

    Failed,
}

public sealed record RegistryRefresh(string Registry, RegistryRefreshOutcome Outcome, int Callsigns = 0, int Deleted = 0, string? Error = null);

/// <summary>
/// F154: imports every national register into <c>callsign_directory</c> once a week. Each provider goes on its own:
/// one that fails (site down, changed format) is recorded and the others still run; a register imported less than
/// <see cref="Every"/> ago is not read again, so a restart does not download everything twice.
/// </summary>
public sealed class RefreshCallsignDirectory(
    IEnumerable<ICallsignRegistryProvider> providers,
    ICallsignDirectoryStore store,
    TimeProvider time)
{
    public static readonly TimeSpan Every = TimeSpan.FromDays(7);

    /// <summary>
    /// A register still running after this is stopped and recorded as failed: a server that stops sending without
    /// closing the connection must not hold the other registers (nor a Postgres transaction) for ever.
    /// </summary>
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromHours(1);

    public async Task<IReadOnlyList<RegistryRefresh>> RunAsync(CancellationToken cancellationToken)
    {
        var last = await store.LastImportsAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<RegistryRefresh>();
        foreach (var provider in providers)
        {
            var now = time.GetUtcNow();
            if (last.TryGetValue(provider.Id, out var at) && now - at < Every)
            {
                results.Add(new RegistryRefresh(provider.Id, RegistryRefreshOutcome.NotDue));
                continue;
            }
            results.Add(await RefreshAsync(provider, now, cancellationToken).ConfigureAwait(false));
        }
        return results;
    }

    private async Task<RegistryRefresh> RefreshAsync(ICallsignRegistryProvider provider, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(MaxDuration);
        try
        {
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var import = await store.ReplaceRegistryAsync(
                provider.Id,
                Normalized(provider.ReadAsync(limit.Token), today, limit.Token),
                provider.MinimumEntries,
                now,
                limit.Token).ConfigureAwait(false);
            return new RegistryRefresh(
                provider.Id,
                import.Applied ? RegistryRefreshOutcome.Imported : RegistryRefreshOutcome.TooFew,
                import.Callsigns,
                import.Deleted);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var error = limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested
                ? $"stopped after {MaxDuration}"
                : $"{e.GetType().Name}: {e.Message}";
            try
            {
                await store.RecordFailureAsync(provider.Id, error, now, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The database is often the failure itself: the run goes on with the next register, the outcome
                // carries the original error.
            }
            return new RegistryRefresh(provider.Id, RegistryRefreshOutcome.Failed, Error: error);
        }
    }

    private static async IAsyncEnumerable<RegistryEntry> Normalized(
        IAsyncEnumerable<RegistryEntry> entries,
        DateOnly today,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var entry in entries.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (RegistryEntries.Normalize(entry, today) is { } row) yield return row;
        }
    }
}
