namespace HamQso.Spots.Application.Retry;

/// <summary>The growing wait between two attempts: doubled every time, up to a ceiling.</summary>
public static class Backoff
{
    public static TimeSpan After(int attempts, TimeSpan from, TimeSpan upTo) =>
        TimeSpan.FromTicks(Math.Min(upTo.Ticks, from.Ticks << Math.Clamp(attempts - 1, 0, 10)));
}
