using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Application.Reading;

/// <summary>
/// GET /v1/spots: the starting list of an app, or what changed since its last
/// seq. Never more than <see cref="MaxLimit"/> spots: with more changes than
/// that the app gets the current list (full) instead. A station spotted again on
/// the same kHz takes one place (<see cref="DuplicateRule.ListKey"/>, B648).
/// </summary>
public sealed class GetSpots(ISpotReader reader)
{
    public const int MaxLimit = 200;

    /// <summary>The most spots read to fill the places of the repeated ones: past it, the answer is shorter.</summary>
    public const int MaxRead = 8 * MaxLimit;

    public async Task<SpotPage> ExecuteAsync(SpotFilter filter, int? limit, long? sinceSeq, CancellationToken cancellationToken)
    {
        var max = Math.Clamp(limit ?? MaxLimit, 1, MaxLimit);
        if (sinceSeq is { } since)
        {
            // One more than allowed tells whether the changes fit.
            var changed = await reader.ChangedSinceAsync(filter, since, max + 1, cancellationToken).ConfigureAwait(false);
            if (changed.Spots.Count <= max) return changed with { Full = false };
        }
        return await LatestAsync(filter, max, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// B648: how many spots of each band (<see cref="SpotTopics.Other"/> without one) are in the current list of
    /// <paramref name="filter"/> with every band: the bars of an app that shows only some bands.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, int>> BandCountsAsync(SpotFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var page = await LatestAsync(filter with { Bands = [] }, MaxLimit, cancellationToken).ConfigureAwait(false);
        return page.Spots.CountBy(s => s.Band ?? SpotTopics.Other).ToDictionary();
    }

    private async Task<SpotPage> LatestAsync(SpotFilter filter, int max, CancellationToken cancellationToken)
    {
        // Twice the places are nearly always enough (28/12/2026: 65 to 90% of the newest 200 were distinct).
        var read = DuplicateRule.CanRepeat(filter.Program) ? 2 * max : max;
        while (true)
        {
            var latest = await reader.LatestAsync(filter, read, cancellationToken).ConfigureAwait(false);
            var spots = latest.Spots.DistinctBy(DuplicateRule.ListKey).Take(max).ToArray();
            // Full, nothing older left, or enough read.
            if (spots.Length == max || latest.Spots.Count < read || read >= MaxRead)
            {
                return latest with { Full = true, Spots = spots };
            }
            read = Math.Min(4 * read, MaxRead);
        }
    }
}
