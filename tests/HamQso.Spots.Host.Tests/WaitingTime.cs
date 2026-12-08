using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Host.Tests;

/// <summary>
/// Counts the waits started (Task.Delay on this clock makes a timer), so that a test moves the clock only once the
/// worker is waiting: a move made before is lost and the worker waits the whole interval again (B357).
/// </summary>
internal sealed class WaitingTime(DateTimeOffset start) : FakeTimeProvider(start)
{
    private int timers;

    public int Timers => Volatile.Read(ref timers);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        // Counted once the base has registered the timer on the clock: counted before, a test could move the clock
        // between the count and the registration, and the move would be lost.
        var timer = base.CreateTimer(callback, state, dueTime, period);
        Interlocked.Increment(ref timers);
        return timer;
    }
}
