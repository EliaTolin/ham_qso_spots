using System.Diagnostics.CodeAnalysis;

namespace HamQso.Spots.Application.Retry;

/// <summary>How much a <see cref="RetryQueue{T}"/> holds and how often it tries.</summary>
public sealed record RetryLimits(int MaxItems, TimeSpan RetryFrom, TimeSpan RetryUpTo)
{
    public int GroupSize { get; init; } = int.MaxValue;

    public int MaxAttempts { get; init; } = int.MaxValue;
}

/// <summary>Items that go together in one call; <paramref name="Attempts"/> already made.</summary>
public sealed record RetryGroup<T>(IReadOnlyList<T> Items, int Attempts = 0);

/// <summary>
/// B533: work that must survive a failed call, in memory. New items go in groups of at most
/// <see cref="RetryLimits.GroupSize"/>; a group that failed comes back after a growing wait, before the new ones (or a
/// steady flow of these would leave it to grow old). What no longer
/// serves (<paramref name="isAlive"/>), has used its attempts or does not fit is dropped and told to
/// <paramref name="dropped"/>. Not thread safe.
/// </summary>
[SuppressMessage("Naming", "CA1711", Justification = "It is a queue.")]
public sealed class RetryQueue<T>(RetryLimits limits, TimeProvider time, Func<T, DateTimeOffset, bool> isAlive, Action<int, string> dropped)
{
    private readonly Queue<T> fresh = new();
    private readonly List<(RetryGroup<T> Group, DateTimeOffset At)> failed = [];

    public void Add(IEnumerable<T> items)
    {
        foreach (var item in items) fresh.Enqueue(item);
        Trim();
    }

    /// <summary>The next group to try now, or null.</summary>
    public RetryGroup<T>? Take()
    {
        var now = time.GetUtcNow();
        while (NextOf(now) is { } next)
        {
            var alive = next.Items.Where(i => isAlive(i, now)).ToArray();
            Report(next.Items.Count - alive.Length, "too old");
            if (alive.Length > 0) return next with { Items = alive };
        }
        return null;
    }

    /// <summary>The group could not be delivered: it comes back later, unless this was its last attempt.</summary>
    public void Failed(RetryGroup<T> group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var attempts = group.Attempts + 1;
        if (attempts >= limits.MaxAttempts)
        {
            Report(group.Items.Count, "no attempts left");
            return;
        }
        failed.Add((group with { Attempts = attempts }, time.GetUtcNow() + Backoff.After(attempts, limits.RetryFrom, limits.RetryUpTo)));
        Trim();
    }

    /// <summary>Takes the matching items out of the groups waiting for another attempt.</summary>
    public void RemoveFailed(Predicate<T> match)
    {
        for (var i = failed.Count - 1; i >= 0; i--)
        {
            var kept = failed[i].Group.Items.Where(item => !match(item)).ToArray();
            if (kept.Length == 0) failed.RemoveAt(i);
            else failed[i] = failed[i] with { Group = failed[i].Group with { Items = kept } };
        }
    }

    private RetryGroup<T>? NextOf(DateTimeOffset now)
    {
        var due = failed.FindIndex(f => f.At <= now);
        if (due >= 0)
        {
            var group = failed[due].Group;
            failed.RemoveAt(due);
            return group;
        }
        if (fresh.Count == 0) return null;
        var items = new List<T>();
        while (items.Count < limits.GroupSize && fresh.TryDequeue(out var item)) items.Add(item);
        return new RetryGroup<T>(items);
    }

    /// <summary>Over the limit the oldest failed groups go first, then the oldest new items.</summary>
    private void Trim()
    {
        var excess = fresh.Count + failed.Sum(f => f.Group.Items.Count) - limits.MaxItems;
        var gone = 0;
        while (gone < excess && failed.Count > 0)
        {
            gone += failed[0].Group.Items.Count;
            failed.RemoveAt(0);
        }
        for (; gone < excess; gone++) fresh.Dequeue();
        Report(gone, "queue full");
    }

    private void Report(int count, string reason)
    {
        if (count > 0) dropped(count, reason);
    }
}
