using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Application.StationSources;

public enum StationListOutcome
{
    NotDue,
    Imported,
    NotModified,
    TooFew,
    Failed,
}

public sealed record StationListRefresh(string Source, StationListOutcome Outcome, int? Rows = null);

/// <summary>
/// F257: the LoTW (03:15 UTC) and eQSL AG (03:30 UTC) lists, once a day with the ETag. A list shorter than its
/// minimum is a broken download and never replaces the table (as in F154). One list failing does not stop the other.
/// </summary>
public sealed class RefreshStationLists(IStationSourceStore store, IStationSourceFeeds feeds, TimeProvider time)
{
    public static readonly TimeSpan LotwSlot = new(3, 15, 0);
    public static readonly TimeSpan EqslAgSlot = new(3, 30, 0);

    private readonly Dictionary<string, List<DateTimeOffset>> failures = new(StringComparer.Ordinal);

    public int LotwMinimum { get; init; } = 100_000;

    public int EqslAgMinimum { get; init; } = 50_000;

    public async Task<IReadOnlyList<StationListRefresh>> RunAsync(CancellationToken cancellationToken)
    {
        var runs = await store.RunsAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            await RefreshAsync(StationSourceIds.Lotw, LotwSlot, runs, LotwMinimum, feeds.LotwAsync, store.ReplaceLotwAsync, cancellationToken).ConfigureAwait(false),
            await RefreshAsync(StationSourceIds.EqslAg, EqslAgSlot, runs, EqslAgMinimum, feeds.EqslAgAsync, store.ReplaceEqslAgAsync, cancellationToken).ConfigureAwait(false),
        ];
    }

    private async Task<StationListRefresh> RefreshAsync<T>(
        string source,
        TimeSpan slot,
        IReadOnlyDictionary<string, StationSourceRun> runs,
        int minimum,
        Func<string?, CancellationToken, Task<ListDownload<T>?>> download,
        Func<IReadOnlyList<T>, string?, DateTimeOffset, CancellationToken, Task<int>> replace,
        CancellationToken cancellationToken)
    {
        var run = runs.GetValueOrDefault(source);
        var now = time.GetUtcNow();
        var failed = FailuresOf(source, now);
        if (!DailySchedule.IsDue(slot, now, run?.LastSuccessAt, failed)) return new(source, StationListOutcome.NotDue);
        try
        {
            var list = await download(run?.ETag, cancellationToken).ConfigureAwait(false);
            if (list is null)
            {
                await store.RecordSuccessAsync(source, now, null, cancellationToken).ConfigureAwait(false);
                return new(source, StationListOutcome.NotModified);
            }
            if (list.Rows.Count < minimum)
            {
                await FailAsync(source, $"{list.Rows.Count} rows, fewer than {minimum}", now, cancellationToken).ConfigureAwait(false);
                return new(source, StationListOutcome.TooFew, list.Rows.Count);
            }
            var rows = await replace(list.Rows, list.ETag, now, cancellationToken).ConfigureAwait(false);
            failed.Clear();
            return new(source, StationListOutcome.Imported, rows);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await FailAsync(source, SourceError.Describe(e), now, cancellationToken).ConfigureAwait(false);
            return new(source, StationListOutcome.Failed);
        }
    }

    private async Task FailAsync(string source, string error, DateTimeOffset now, CancellationToken cancellationToken)
    {
        failures[source].Add(now);
        await store.RecordFailureAsync(source, error, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The failures of the last two days (older ones can never count again).</summary>
    private List<DateTimeOffset> FailuresOf(string source, DateTimeOffset now)
    {
        if (!failures.TryGetValue(source, out var list)) failures[source] = list = [];
        list.RemoveAll(f => f < now.AddDays(-2));
        return list;
    }
}
