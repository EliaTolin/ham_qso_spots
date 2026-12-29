namespace HamQso.Spots.Domain.Radio;

/// <summary>
/// The amateur bands (Hz, both edges included). F285 L01: the edges are the shared ones of
/// ham_qso_supabase/supabase/functions/_shared/band_plan_cases.json ("bands"), the same of the app, the log
/// (band_of_freq), match_alerts and the site; 60 m from 5060 kHz and 4 m 70-71 MHz everywhere. The spots list only the
/// bands with app true (<see cref="Labels"/>, <see cref="Of"/>); the log of an ADIF record uses every ADIF band
/// (<see cref="AdifOf"/>, F285 1.15). BandsTests checks them on the copy in Fixtures/.
/// </summary>
public static class Bands
{
    private static readonly (string Label, long LowHz, long HighHz, bool App)[] All =
    [
        ("2190m", 135_700L, 137_800L, false),
        ("630m", 472_000L, 479_000L, false),
        ("560m", 501_000L, 504_000L, false),
        ("160m", 1_800_000L, 2_000_000L, true),
        ("80m", 3_500_000L, 4_000_000L, true),
        ("60m", 5_060_000L, 5_450_000L, true),
        ("40m", 7_000_000L, 7_300_000L, true),
        ("30m", 10_100_000L, 10_150_000L, true),
        ("20m", 14_000_000L, 14_350_000L, true),
        ("17m", 18_068_000L, 18_168_000L, true),
        ("15m", 21_000_000L, 21_450_000L, true),
        ("12m", 24_890_000L, 24_990_000L, true),
        ("10m", 28_000_000L, 29_700_000L, true),
        ("8m", 40_000_000L, 45_000_000L, false),
        ("6m", 50_000_000L, 54_000_000L, true),
        ("5m", 54_000_001L, 69_900_000L, false),
        ("4m", 70_000_000L, 71_000_000L, true),
        ("2m", 144_000_000L, 148_000_000L, true),
        ("1.25m", 222_000_000L, 225_000_000L, false),
        ("70cm", 420_000_000L, 450_000_000L, true),
        ("33cm", 902_000_000L, 928_000_000L, false),
        ("23cm", 1_240_000_000L, 1_300_000_000L, true),
        ("13cm", 2_300_000_000L, 2_450_000_000L, false),
        ("9cm", 3_300_000_000L, 3_500_000_000L, false),
        ("6cm", 5_650_000_000L, 5_925_000_000L, false),
        ("3cm", 10_000_000_000L, 10_500_000_000L, false),
        ("1.25cm", 24_000_000_000L, 24_250_000_000L, false),
        ("6mm", 47_000_000_000L, 47_200_000_000L, false),
        ("4mm", 75_500_000_000L, 81_000_000_000L, false),
        ("2.5mm", 119_980_000_000L, 123_000_000_000L, false),
        ("2mm", 134_000_000_000L, 149_000_000_000L, false),
        ("1mm", 241_000_000_000L, 250_000_000_000L, false),
        ("submm", 300_000_000_000L, 7_500_000_000_000L, false),
    ];

    private static readonly (string Label, long LowHz, long HighHz, bool App)[] App = [.. All.Where(b => b.App)];

    /// <summary>Every band label of the app, lowest first ("160m" ... "23cm").</summary>
    public static IReadOnlyList<string> Labels { get; } = [.. App.Select(b => b.Label)];

    /// <summary>The band of the app a frequency is in, or null outside them.</summary>
    public static string? Of(double khz) => In(App, khz * 1000);

    /// <summary>The ADIF band of a frequency in Hz, in capitals as ADIF writes it ("20M", "2190M"), or null outside every band.</summary>
    public static string? AdifOf(long hz) => In(All, hz)?.ToUpperInvariant();

    private static string? In((string Label, long LowHz, long HighHz, bool App)[] bands, double hz)
    {
        foreach (var b in bands)
        {
            if (hz >= b.LowHz && hz <= b.HighHz) return b.Label;
        }
        return null;
    }
}
