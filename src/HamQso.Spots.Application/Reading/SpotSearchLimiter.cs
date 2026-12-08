using HamQso.Spots.Application.Limits;

namespace HamQso.Spots.Application.Reading;

/// <summary>
/// GET /v1/spots/search (F247): at most 60 searches a minute per user. The palette
/// asks 300 ms after the last character, about 2-4 times per search.
/// </summary>
public sealed class SpotSearchLimiter(TimeProvider time)
{
    public static readonly IReadOnlyList<(int Count, TimeSpan Window)> UserLimits = [(60, TimeSpan.FromMinutes(1))];

    private readonly SlidingWindowLimiter users = new(time, UserLimits);

    /// <summary>Counts the search when allowed (null); otherwise how long to wait.</summary>
    public TimeSpan? TryAcquire(string userId) => users.TryAcquire(userId);
}
