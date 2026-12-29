using HamQso.Spots.Application.Ports;

namespace HamQso.Spots.Infrastructure.Feeds;

/// <summary>
/// The state of a feed connection: down until the first <see cref="RbnFeedState.Up"/>, reconnecting after a drop,
/// down again after <see cref="DownAfter"/> of reconnecting. Shared by the RBN and the PSK Reporter feed.
/// </summary>
public sealed class FeedStateTracker(TimeProvider time) : IFeedState
{
    /// <summary>Reconnecting for longer than this is down.</summary>
    public static readonly TimeSpan DownAfter = TimeSpan.FromMinutes(5);

    private readonly Lock gate = new();
    private RbnFeedStatus status = new(RbnFeedState.Down, null);
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RbnFeedStatus Status
    {
        get
        {
            RbnFeedStatus s;
            lock (gate) s = status;
            return s.State == RbnFeedState.Reconnecting && s.Since is { } since && time.GetUtcNow() - since > DownAfter
                ? new RbnFeedStatus(RbnFeedState.Down, since + DownAfter)
                : s;
        }
    }

    public Task WaitForChangeAsync(CancellationToken cancellationToken)
    {
        lock (gate) return changed.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Moves to <paramref name="state"/> (nothing if already there) and wakes who waits for a change.</summary>
    public void Set(RbnFeedState state)
    {
        lock (gate)
        {
            if (status.State == state) return;
            status = new RbnFeedStatus(state, time.GetUtcNow());
        }
        Wake();
    }

    /// <summary>The connection dropped: reconnecting if it was up, otherwise nothing.</summary>
    public void Dropped()
    {
        if (Status.State == RbnFeedState.Up) Set(RbnFeedState.Reconnecting);
    }

    /// <summary>Wakes who waits for a change, to look again at what depends on more than the connection.</summary>
    public void Wake()
    {
        TaskCompletionSource wake;
        lock (gate)
        {
            wake = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        wake.TrySetResult();
    }
}
