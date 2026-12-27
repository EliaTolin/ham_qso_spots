using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Domain.Spots;

/// <summary>
/// The areas a spot is filtered by (B633), in the codes of <see cref="CtyArea.Codes"/>.
/// As the app works them out (DxSpotMapper): the continent the spot or the skimmer
/// already carries wins over the one of the callsign.
/// </summary>
public static class SpotAreas
{
    /// <summary>Where the station spotted is: «Stazione DX in» and «Paese».</summary>
    public static string[] OfStation(Spot spot)
    {
        ArgumentNullException.ThrowIfNull(spot);
        return Codes(spot.Callsign, spot.Continent).Distinct().ToArray();
    }

    /// <summary>Where it was spotted or heard from, every spotter and skimmer: «Spottati da».</summary>
    public static string[] HeardFrom(Spot spot)
    {
        ArgumentNullException.ThrowIfNull(spot);
        // The spotters of an RBN spot are its skimmers, which carry their continent.
        var heard = spot.Skimmers is { } skimmers
            ? skimmers.SelectMany(s => Codes(s.Call, s.Continent))
            : spot.Spotters.SelectMany(s => Codes(s, null));
        return heard.Distinct().ToArray();
    }

    private static IEnumerable<string> Codes(string call, string? continent)
    {
        var area = CtyArea.Of(call);
        if (continent is null) return area?.Codes ?? [];
        return area is null ? [continent] : (area with { Continent = continent }).Codes;
    }
}
