namespace HamQso.Spots.Domain.Geo;

/// <summary>
/// Maidenhead locators: the 6-character ones of the RBN node list (F71), and the ones of the PSK Reporter
/// receivers (F346), from 4 to 10 characters.
/// </summary>
public static class Maidenhead
{
    private const int Shown = 6;

    /// <summary>The pairs of a locator: first character allowed and how many, so how finely each pair divides.</summary>
    private static readonly (char First, int Count)[] Pairs = [('A', 18), ('0', 10), ('A', 24), ('0', 10), ('A', 24)];

    /// <summary>"kp20le45" as "KP20LE": a valid locator (4, 6, 8 or 10 characters) in capitals, 6 characters at most; otherwise null.</summary>
    public static string? Normalize(string? locator) =>
        Valid(locator) is not { } l ? null : l.Length > Shown ? l[..Shown] : l;

    /// <summary>The centre of the cell of a valid locator, with all its characters (degrees, east and north positive), or null.</summary>
    public static (double Lat, double Lon)? Centre(string? locator)
    {
        if (Valid(locator) is not { } l) return null;
        var (lon, lat) = (-180.0, -90.0);
        var (width, height) = (360.0, 180.0);
        for (var i = 0; i < l.Length; i += 2)
        {
            var (first, count) = Pairs[i / 2];
            width /= count;
            height /= count;
            lon += (l[i] - first) * width;
            lat += (l[i + 1] - first) * height;
        }
        return (lat + height / 2, lon + width / 2);
    }

    /// <summary>"io86ha" as "IO86HA" when it is a valid 6-character locator, otherwise null.</summary>
    public static string? Normalize6(string? locator) => locator is { Length: 6 } ? Valid(locator) : null;

    /// <summary>The centre of a valid 6-character locator (degrees, east and north positive), or null.</summary>
    public static (double Lat, double Lon)? Centre6(string? locator) => locator is { Length: 6 } ? Centre(locator) : null;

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

    /// <summary>The locator in capitals when every pair is in its range, otherwise null.</summary>
    private static string? Valid(string? locator)
    {
        if (locator is not { Length: 4 or 6 or 8 or 10 }) return null;
        var l = locator.ToUpperInvariant();
        for (var i = 0; i < l.Length; i++)
        {
            var (first, count) = Pairs[i / 2];
            if (l[i] < first || l[i] >= first + count) return null;
        }
        return l;
    }
}
