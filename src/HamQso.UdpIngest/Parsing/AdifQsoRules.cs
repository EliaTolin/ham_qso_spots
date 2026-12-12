using System.Globalization;
using System.Text.RegularExpressions;
using HamQso.Spots.Domain.Geo;
using HamQso.Spots.Domain.Radio;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// F285 1.15 (L22): what an ADIF record says beyond its fields, the same rule as the import of the app
/// (QsoAdifMapper.fromFields): the unit of FREQ, the mode of a record without one, the locator of LAT/LON. Both test it
/// on adif_import_cases.json (copy in Fixtures/ of the tests, from ham_qso_supabase/supabase/functions/_shared).
/// </summary>
internal static partial class AdifQsoRules
{
    /// <summary>
    /// The frequency of an ADIF FREQ in Hz. MHz by the standard, but some loggers write kHz (World Radio League:
    /// 14272.000) or Hz: the unit that puts it in <paramref name="band"/> wins (without a band, the first unit that puts
    /// it in an ADIF band); in none, MHz as written. Null when it is not a frequency (or 0).
    /// </summary>
    public static long? Frequency(string? text, string? band)
    {
        if (Hz(text) is not { } asMhz || asMhz <= 0) return null;
        foreach (var hz in new[] { asMhz, asMhz / 1000, asMhz / 1_000_000 })
        {
            if (hz > 0 && Bands.AdifOf(hz) is { } of && (band is null || string.Equals(of, band, StringComparison.OrdinalIgnoreCase))) return hz;
        }
        return asMhz;
    }

    /// <summary>MHz text in Hz, exact (no rounding): digits after the sixth decimal are cut. Null when it is not a number.</summary>
    public static long? Hz(string? text)
    {
        if (text is null) return null;
        var parts = text.Trim().Split('.');
        if (parts.Length > 2) return null;
        long whole = 0;
        if (parts[0].Length > 0 && !TryDigits(parts[0], out whole)) return null;
        var frac = parts.Length == 2 ? parts[1] : "";
        if (frac.Length > 0 && !TryDigits(frac, out _)) return null;
        frac = frac.Length > 6 ? frac[..6] : frac.PadRight(6, '0');
        if (whole > (long.MaxValue - 999_999) / 1_000_000) return null;
        return whole * 1_000_000 + long.Parse(frac, CultureInfo.InvariantCulture);
    }

    private static bool TryDigits(string s, out long value) =>
        long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// The mode the band plan gives <paramref name="hz"/>: the FCC one for a US station (MY_DXCC), otherwise the one
    /// every IARU region agrees on (the station's region is not known here). Null without a frequency, in a shared
    /// segment or where the regions differ.
    /// </summary>
    public static string? ModeOfFrequency(long? hz, string? myDxcc)
    {
        if (hz is not { } f) return null;
        var khz = f / 1000.0;
        IaruRegion[] regions = BandPlan.UnderFcc(int.TryParse(myDxcc, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? d : null)
            ? [IaruRegion.Fcc]
            : [IaruRegion.R1, IaruRegion.R2, IaruRegion.R3];
        var modes = regions.Select(r => BandPlan.BandPlanMode(khz, r)).Distinct().ToList();
        return modes is [{ Length: > 0 } mode] ? mode : null;
    }

    /// <summary>The 6-character locator of an ADIF position (LAT N…/S…, LON E…/W…), null when one is missing or unreadable.</summary>
    public static string? LocatorOf(string? lat, string? lon)
    {
        if (lat is null || lon is null) return null;
        if (lat.TrimStart() is ['E' or 'W' or 'e' or 'w', ..] || lon.TrimStart() is ['N' or 'S' or 'n' or 's', ..]) return null;
        if (Coordinate(lat) is not { } la || Coordinate(lon) is not { } lo || Math.Abs(la) > 90 || Math.Abs(lo) > 180) return null;
        return Maidenhead.Locator6(la, lo);
    }

    /// <summary>
    /// Degrees of an ADIF LAT/LON ("N045 30.000": hemisphere, three digit degrees, minutes), also the plain signed
    /// degrees some loggers write ("45.5", "-9.25"). Null when it is neither.
    /// </summary>
    public static double? Coordinate(string raw)
    {
        var text = raw.Trim().ToUpperInvariant();
        if (AdifCoordinate().Match(text) is { Success: true } m)
        {
            var minutes = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (minutes >= 60) return null;
            var value = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) + minutes / 60;
            var hemisphere = m.Groups[1].Value;
            if (value > (hemisphere is "N" or "S" ? 90 : 180)) return null;
            return hemisphere is "S" or "W" ? -value : value;
        }
        return SignedDegrees().IsMatch(text) ? double.Parse(text, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"^([NSEW])\s*([0-9]{1,3})\s+([0-9]{1,2}(?:\.[0-9]+)?)$")]
    private static partial Regex AdifCoordinate();

    [GeneratedRegex(@"^[+-]?[0-9]{1,3}(\.[0-9]+)?$")]
    private static partial Regex SignedDegrees();
}
