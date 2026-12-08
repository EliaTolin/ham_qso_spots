using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Application.Reading;

/// <summary>
/// GET /v1/spots/search (F247): the archive gives the candidates of the window,
/// the rule (<see cref="SpotSearch"/>) chooses. What is searched is not kept and
/// not logged.
/// </summary>
public sealed class SearchSpots(ISpotReader reader, TimeProvider time)
{
    /// <summary>By callsign, also partial; nothing when <see cref="SpotSearch.CallPrefix"/> refuses it.</summary>
    public async Task<IReadOnlyList<Spot>> ByCallAsync(string call, CancellationToken cancellationToken)
    {
        if (SpotSearch.CallPrefix(call) is not { } prefix) return [];
        var now = time.GetUtcNow();
        var candidates = await reader.RecentByBaseCallsignAsync(prefix, now - SpotSearch.CallWindow, now + Spot.FutureTolerance, cancellationToken).ConfigureAwait(false);
        return SpotSearch.ByCall(call, candidates, now);
    }

    public async Task<IReadOnlyList<Spot>> OnFrequencyAsync(double khz, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var radius = SpotOnFrequency.CandidateRadiusKhz;
        var candidates = await reader.RecentNearAsync(khz - radius, khz + radius, now - SpotSearch.FrequencyWindow, now + Spot.FutureTolerance, cancellationToken).ConfigureAwait(false);
        return SpotSearch.OnFrequency(khz, candidates, now);
    }

    public async Task<IReadOnlyList<Spot>> OfReferenceAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var now = time.GetUtcNow();
        var r = reference.Trim().ToUpperInvariant();
        var candidates = await reader.RecentOfReferenceAsync(r, now - SpotSearch.ReferenceWindow, now + Spot.FutureTolerance, cancellationToken).ConfigureAwait(false);
        return SpotSearch.OfReference(r, candidates, now);
    }
}
