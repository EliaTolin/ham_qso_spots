namespace HamQso.Spots.Domain.Geo;

/// <summary>Maidenhead locators (the 6-character ones of the RBN node list, F71).</summary>
public static class Maidenhead
{
    /// <summary>"io86ha" as "IO86HA" when it is a valid 6-character locator, otherwise null.</summary>
    public static string? Normalize6(string? locator)
    {
        if (locator is not { Length: 6 }) return null;
        var l = locator.ToUpperInvariant();
        return Between(l[0], 'A', 'R') && Between(l[1], 'A', 'R')
            && Between(l[2], '0', '9') && Between(l[3], '0', '9')
            && Between(l[4], 'A', 'X') && Between(l[5], 'A', 'X') ? l : null;
    }

    /// <summary>The centre of a valid 6-character locator (degrees, east and north positive), or null.</summary>
    public static (double Lat, double Lon)? Centre6(string? locator)
    {
        if (Normalize6(locator) is not { } l) return null;
        var lon = -180 + (l[0] - 'A') * 20 + (l[2] - '0') * 2 + (l[4] - 'A') * (5.0 / 60) + 2.5 / 60;
        var lat = -90 + (l[1] - 'A') * 10 + (l[3] - '0') + (l[5] - 'A') * (2.5 / 60) + 1.25 / 60;
        return (lat, lon);
    }

    /// <summary>
    /// The 6-character locator of a point (degrees, east and north positive), in capitals: 45.4642, 9.19 (Milan) →
    /// "JN45OL". The north pole and the 180th meridian fall in the last square ("RR99XX"); out of range throws.
    /// </summary>
    public static string Locator6(double lat, double lon)
    {
        if (double.IsNaN(lat) || lat < -90 || lat > 90) throw new ArgumentOutOfRangeException(nameof(lat), lat, "not a latitude");
        if (double.IsNaN(lon) || lon < -180 || lon > 180) throw new ArgumentOutOfRangeException(nameof(lon), lon, "not a longitude");
        var x = Math.Min(lon + 180, 360 - 1e-9);
        var y = Math.Min(lat + 90, 180 - 1e-9);
        var field = (X: (int)(x / 20), Y: (int)(y / 10));
        var square = (X: (int)(x % 20 / 2), Y: (int)(y % 10));
        var sub = (X: (int)(x % 2 * 12), Y: (int)(y % 1 * 24));
        return string.Create(6, (field, square, sub), static (span, p) =>
        {
            span[0] = (char)('A' + p.field.X);
            span[1] = (char)('A' + p.field.Y);
            span[2] = (char)('0' + p.square.X);
            span[3] = (char)('0' + p.square.Y);
            span[4] = (char)('A' + p.sub.X);
            span[5] = (char)('A' + p.sub.Y);
        });
    }

    private static bool Between(char c, char min, char max) => c >= min && c <= max;
}
