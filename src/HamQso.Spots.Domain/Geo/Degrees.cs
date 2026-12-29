namespace HamQso.Spots.Domain.Geo;

/// <summary>The coordinates given to the clients.</summary>
public static class Degrees
{
    /// <summary>Two decimals, as the contracts (about 1 km).</summary>
    public static double Round(double degrees) => Math.Round(degrees, 2, MidpointRounding.AwayFromZero);
}
