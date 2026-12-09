using HamQso.Spots.Application.Limits;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Proxy;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Application.StationSources;

/// <summary>
/// F257: the callsigns to ask POTA about, filled by the lookups; at most <see cref="Capacity"/>, no duplicates, and at
/// most <see cref="PerUserDaily"/> new ones a UTC day from one user, so one user cannot spend the daily budget alone.
/// The counts live in memory and start again at a restart.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "It is a queue.")]
public sealed class PotaQueue
{
    public const int Capacity = 1000;
    public const int PerUserDaily = 50;

    private readonly LinkedList<string> order = new();
    private readonly HashSet<string> queued = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> offeredToday = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private DateOnly offerDay;

    public int Count
    {
        get
        {
            lock (gate) return order.Count;
        }
    }

    public bool TryEnqueue(string callsign)
    {
        lock (gate) return Add(callsign);
    }

    /// <summary>
    /// A lookup by <paramref name="userId"/> asks for <paramref name="callsign"/>: true when it is in the queue
    /// (already there, or added now within the queue and the user's daily limit).
    /// </summary>
    public bool Offer(string callsign, string userId, DateOnly day)
    {
        lock (gate)
        {
            if (queued.Contains(callsign)) return true;
            if (day != offerDay)
            {
                offerDay = day;
                offeredToday.Clear();
            }
            var offered = offeredToday.GetValueOrDefault(userId);
            if (offered >= PerUserDaily || !Add(callsign)) return false;
            offeredToday[userId] = offered + 1;
            return true;
        }
    }

    public string? Peek()
    {
        lock (gate) return order.First?.Value;
    }

    public void Remove(string callsign)
    {
        lock (gate)
        {
            if (queued.Remove(callsign)) order.Remove(callsign);
        }
    }

    private bool Add(string callsign)
    {
        if (order.Count >= Capacity || !queued.Add(callsign)) return false;
        order.AddLast(callsign);
        return true;
    }
}

public enum PotaStep
{
    Empty,
    BudgetSpent,
    TooSoon,
    Saved,
    Failed,
    Dropped,
}

/// <summary>
/// F257: one POTA call at a time from the queue, at least 2 s apart and at most <see cref="DailyBudget"/> a UTC day
/// (errors included). A failing callsign stays in the queue and is dropped at its third error.
/// </summary>
public sealed class RefreshPotaProfiles(PotaQueue queue, IStationSourceStore store, IStationSourceFeeds feeds, TimeProvider time)
{
    public const int DailyBudget = 500;
    public const int MaxErrors = 3;
    public static readonly TimeSpan Spacing = TimeSpan.FromSeconds(2);

    private readonly Dictionary<string, int> errors = new(StringComparer.Ordinal);
    private DateTimeOffset lastCallAt = DateTimeOffset.MinValue;
    private DateOnly budgetDay;
    private int spent;

    public async Task<PotaStep> StepAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var callsign = queue.Peek();
        if (callsign is null) return PotaStep.Empty;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (today != budgetDay) (budgetDay, spent) = (today, 0);
        if (spent >= DailyBudget) return PotaStep.BudgetSpent;
        if (now - lastCallAt < Spacing) return PotaStep.TooSoon;
        lastCallAt = now;
        spent++;
        try
        {
            var profile = await feeds.PotaAsync(callsign, now, cancellationToken).ConfigureAwait(false);
            await store.SavePotaAsync(profile, cancellationToken).ConfigureAwait(false);
            Done(callsign);
            return PotaStep.Saved;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await store.RecordFailureAsync(StationSourceIds.Pota, SourceError.Describe(e), now, cancellationToken).ConfigureAwait(false);
            var count = errors[callsign] = errors.GetValueOrDefault(callsign) + 1;
            if (count < MaxErrors) return PotaStep.Failed;
            Done(callsign);
            return PotaStep.Dropped;
        }
    }

    private void Done(string callsign)
    {
        queue.Remove(callsign);
        errors.Remove(callsign);
    }
}

/// <summary>F257: what /v1/stations answers, and whether the POTA profile is on its way.</summary>
public sealed record StationDataResult(StationData Data, bool PotaPending);

/// <summary>
/// F257: the lookup of a callsign; a missing or stale POTA profile is offered to the queue, and pota_pending is true
/// only when the queue holds it.
/// </summary>
public sealed class GetStationData(IStationSourceStore store, PotaQueue queue, TimeProvider time)
{
    public async Task<StationDataResult> FindAsync(string callsign, string userId, CancellationToken cancellationToken)
    {
        var rows = await store.FindAsync(StationLookup.Keys(callsign), cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var toAsk = StationLookup.PotaToAsk(callsign, rows, now);
        var pending = toAsk is not null && queue.Offer(toAsk, userId, DateOnly.FromDateTime(now.UtcDateTime));
        return new StationDataResult(StationLookup.Pick(callsign, rows, now), pending);
    }
}

/// <summary>F257: at most 120 lookups a minute per user, as the proxy.</summary>
public sealed class StationLookupLimiter(TimeProvider time)
{
    private readonly SlidingWindowLimiter users = new(time, ProxyRateLimiter.UserLimits);

    public TimeSpan? TryAcquire(string userId) => users.TryAcquire(userId);
}
