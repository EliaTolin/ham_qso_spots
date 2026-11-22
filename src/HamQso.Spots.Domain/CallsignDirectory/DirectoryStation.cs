using HamQso.Spots.Domain.Callsigns;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.CallsignDirectory;

/// <summary>F155: what <c>callsign_directory</c> knows of a station, as the spots carry it.</summary>
public sealed record DirectoryStation(string? Name, string? FirstName, string? LastName, string? City, string? Region, string? Locator);

/// <summary>F155: the holder of a spotted station, from the national licence registers, on the spot itself.</summary>
public static class SpotOperators
{
    /// <summary>
    /// <paramref name="spot"/> with the holder of its base callsign: the name always ("W6/K1ABC/P" is still K1ABC's);
    /// city, region and locator only when the spotted callsign has no "/", since a portable or foreign call is not
    /// at the holder's home (the same rule as Ham2K PoLo). No station: the spot as it is, its fields cleared.
    /// </summary>
    public static Spot With(Spot spot, DirectoryStation? station)
    {
        ArgumentNullException.ThrowIfNull(spot);
        var home = station is not null && !spot.Callsign.Contains('/', StringComparison.Ordinal);
        return spot with
        {
            OperatorName = station is null ? null : NameOf(station),
            OperatorCity = home ? station!.City : null,
            OperatorRegion = home ? station!.Region : null,
            OperatorLocator = home ? station!.Locator : null,
        };
    }

    /// <summary>The base callsign <c>callsign_directory</c> is keyed by.</summary>
    public static string KeyOf(Spot spot)
    {
        ArgumentNullException.ThrowIfNull(spot);
        return Callsign.Base(spot.Callsign);
    }

    private static string? NameOf(DirectoryStation s)
    {
        if (!string.IsNullOrWhiteSpace(s.Name)) return s.Name;
        var parts = new[] { s.FirstName, s.LastName }.Where(p => !string.IsNullOrWhiteSpace(p));
        var name = string.Join(' ', parts);
        return name.Length == 0 ? null : name;
    }
}
