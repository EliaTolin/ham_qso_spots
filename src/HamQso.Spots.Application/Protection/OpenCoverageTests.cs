using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Application.Protection;

/// <summary>
/// B372: the coverage tests listening now. A test listens to the RBN through GET /v1/rbn/{callsign} with the
/// user's token, so here is who is transmitting which callsign. The uses of that callsign carry those users
/// (tested_by) and the backend drops the owner's own: «il software sa che in quel momento stava trasmettendo
/// l'utente stesso». Whether the owner was on the air stays the backend's decision; this only says who tested.
/// </summary>
public sealed class OpenCoverageTests(TimeProvider? time = null)
{
    /// <summary>A test just ended still counts this long: skimmers and clusters report a little late.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly Lock gate = new();
    private readonly Dictionary<string, List<Entry>> byBase = new(StringComparer.Ordinal);

    /// <summary>A test of <paramref name="userId"/> on <paramref name="callsign"/> is listening; dispose it when the stream ends.</summary>
    public IDisposable Open(string userId, string callsign)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentException.ThrowIfNullOrEmpty(callsign);
        var entry = new Entry(userId, Callsign.Base(callsign));
        lock (gate)
        {
            // Every stream opens here: the ended tests go away even when no protected callsign is heard.
            Forget(clock.GetUtcNow());
            if (!byBase.TryGetValue(entry.Base, out var list)) byBase[entry.Base] = list = [];
            list.Add(entry);
        }
        return new Lease(this, entry);
    }

    /// <summary>The users with a test of <paramref name="baseCallsign"/> open now or ended less than <see cref="Grace"/> ago.</summary>
    public IReadOnlyList<string> TestersOf(string baseCallsign)
    {
        var now = clock.GetUtcNow();
        lock (gate)
        {
            if (!byBase.TryGetValue(baseCallsign, out var list)) return [];
            list.RemoveAll(e => Ended(e, now));
            if (list.Count == 0) byBase.Remove(baseCallsign);
            return [.. list.Select(e => e.UserId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }
    }

    private void Close(Entry entry)
    {
        lock (gate) entry.EndedAt ??= clock.GetUtcNow();
    }

    private void Forget(DateTimeOffset now)
    {
        foreach (var (key, list) in byBase.ToList())
        {
            list.RemoveAll(e => Ended(e, now));
            if (list.Count == 0) byBase.Remove(key);
        }
    }

    private static bool Ended(Entry e, DateTimeOffset now) => e.EndedAt is { } end && now - end >= Grace;

    private sealed class Entry(string userId, string baseCallsign)
    {
        public string UserId { get; } = userId;

        public string Base { get; } = baseCallsign;

        public DateTimeOffset? EndedAt { get; set; }
    }

    private sealed class Lease(OpenCoverageTests owner, Entry entry) : IDisposable
    {
        public void Dispose() => owner.Close(entry);
    }
}
