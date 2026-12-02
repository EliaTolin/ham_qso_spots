using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Domain.Spots;

/// <summary>
/// F172: the base callsigns of the HamQSO accounts (the backend's <c>hamqso_member_bases</c>). A spotted station is
/// a member by its base callsign, as for the accounts (IU4FAB/P and EA/IU4FAB are IU4FAB).
/// </summary>
public sealed class HamqsoMembers
{
    private readonly HashSet<string> bases;

    public HamqsoMembers(IEnumerable<string> callsigns)
    {
        ArgumentNullException.ThrowIfNull(callsigns);
        bases = [.. callsigns.Where(Callsign.IsPlausible).Select(Callsign.Base)];
    }

    public int Count => bases.Count;

    public IReadOnlyCollection<string> Bases => bases;

    public bool Uses(string? callsign) => !string.IsNullOrWhiteSpace(callsign) && bases.Contains(Callsign.Base(callsign.Trim()));

    /// <summary>
    /// <paramref name="spot"/> with <see cref="Spot.Hamqso"/> true for a member, false otherwise: an answer, which the
    /// archive saves (null is "not known yet" and keeps what the archive has). Only true goes on the wire.
    /// </summary>
    public Spot Mark(Spot spot)
    {
        ArgumentNullException.ThrowIfNull(spot);
        return spot with { Hamqso = Uses(spot.Callsign) };
    }
}
