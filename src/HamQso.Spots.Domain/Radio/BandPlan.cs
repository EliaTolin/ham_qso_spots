using System.Text.Json;
using System.Text.RegularExpressions;

namespace HamQso.Spots.Domain.Radio;

/// <summary>
/// Mode of a DX cluster spot. The cluster has no mode field: the mode written in
/// the comment, or decoded by an RBN skimmer, then the frequency (official band
/// plan per IARU region, FT8/FT4/JS8 calling windows, no mode where a segment is
/// shared by several modes).
/// Port of ham_qso_supabase/supabase/functions/_shared/band-plan.ts and of the
/// app's band_plan.dart: keep them in sync. All test band_plan_cases.json.
/// </summary>
public static partial class BandPlan
{
    /// <summary>Embedded copy of mode_cases.json (F285 L06).</summary>
    public const string ModeCasesResource = "mode_cases.json";

    private static readonly (HashSet<string> Phone, HashSet<string> Digital) Categories = LoadCategories();

    /// <summary>
    /// The phone and digital modes of mode_cases.json (F285 L06), the one category of the server
    /// (private.award_mode_category), the app (ModeCategory) and the site: digital voice is phone.
    /// </summary>
    private static (HashSet<string>, HashSet<string>) LoadCategories()
    {
        using var file = typeof(BandPlan).Assembly.GetManifestResourceStream(ModeCasesResource)
                         ?? throw new InvalidOperationException($"{ModeCasesResource} is not embedded");
        using var doc = JsonDocument.Parse(file);
        HashSet<string> phone = new(StringComparer.Ordinal), digital = new(StringComparer.Ordinal);
        foreach (var c in doc.RootElement.GetProperty("category").EnumerateArray())
        {
            var mode = c.GetProperty("mode").GetString()!.Trim().ToUpperInvariant();
            switch (c.GetProperty("category").GetString())
            {
                case "phone": phone.Add(mode); break;
                case "digital": digital.Add(mode); break;
            }
        }
        return (phone, digital);
    }

    // The modes written in a spot comment, in Wavelog's order (declaredMode): not the category. FREEDV declared in a
    // comment is then phone (CategoryOf).
    private static readonly string[] DeclaredDigital =
    [
        "FT8", "FT4", "RTTY", "PSK31", "PSK63", "PSK", "SSTV", "MFSK", "OLIVIA", "CONTESTIA", "JT65", "JT9",
        "WSPR", "HELL", "THOR", "DOMINO", "MT63", "PACTOR", "MSK144", "Q65", "JS8", "FST4", "FREEDV", "VARA", "VARAC",
    ];

    private static readonly string[] DeclaredPhone = ["SSB", "USB", "LSB", "AM", "FM", "PHONE", "DMR"];

    /// <summary>DXCC entities under FCC rules (narrower phone sub-bands on 80/40/20/15m).</summary>
    private static readonly HashSet<int> FccDxcc = [291, 6, 110, 202, 285, 103, 166, 9, 105, 182, 197, 297, 515, 43, 20, 123, 138, 174];

    /// <summary>Asian DXCC entities in ITU Region 1 (Middle East, Caucasus, former USSR, Mongolia).</summary>
    private static readonly HashSet<int> Region1Asia =
    [
        14, 15, 18, 75, 130, 135, 215, 262, 280, 283, 292, 304, 333, 336, 342, 348, 354, 363, 370, 376, 378, 384, 390, 391, 492, 510,
    ];

    /// <summary>Same grouping as the app's ModeCategory (mode_cases.json). Unknown modes: null.</summary>
    public static ModeCategory? CategoryOf(string? mode)
    {
        var m = (mode ?? "").Trim().ToUpperInvariant();
        if (m == "CW") return ModeCategory.Cw;
        if (Categories.Phone.Contains(m)) return ModeCategory.Phone;
        if (Categories.Digital.Contains(m)) return ModeCategory.Digital;
        return null;
    }

    /// <summary>The dial of the FT8/FT4/JS8 calling window <paramref name="khz"/> falls in, when <paramref name="mode"/> is that mode; null otherwise.</summary>
    public static double? CallingDialFor(double khz, string? mode)
    {
        var m = (mode ?? "").Trim().ToUpperInvariant();
        foreach (var w in Windows)
        {
            if (w.Mode == m && khz >= w.From && khz < w.To) return w.Dial;
        }
        return null;
    }

    /// <summary>The farthest a spot of a calling window can be from its dial.</summary>
    public static double CallingWindowReachKhz => Windows.Max(w => Math.Max(w.To - w.Dial, w.Dial - w.From));

    /// <summary>The mode written in a comment, as a whole word, in Wavelog's order: CW, digital, phone.</summary>
    public static string? DeclaredMode(string? comment)
    {
        if (string.IsNullOrEmpty(comment)) return null;
        var normalized = Ft4Pattern().Replace(Ft8Pattern().Replace(comment.ToUpperInvariant(), "FT8"), "FT4");
        var words = new HashSet<string>(NonWordPattern().Split(normalized));
        if (words.Contains("CW")) return "CW";
        return DeclaredDigital.FirstOrDefault(words.Contains) ?? DeclaredPhone.FirstOrDefault(words.Contains);
    }

    /// <summary>The decoded mode of an RBN skimmer spot ("-#" spotter), null for any other spot.</summary>
    public static string? SkimmerMode(string? spotter, string? comment)
    {
        if (spotter is null || !spotter.EndsWith("-#", StringComparison.Ordinal) || string.IsNullOrEmpty(comment)) return null;
        var match = SkimmerCommentPattern().Match(comment.Trim());
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>Whether a station of DXCC entity <paramref name="dxcc"/> follows the FCC band plan.</summary>
    public static bool UnderFcc(int? dxcc) => dxcc is { } d && FccDxcc.Contains(d);

    /// <summary>The region whose band plan a station follows; null when unknown.</summary>
    public static IaruRegion? RegionOf(int? dxcc, string? continent)
    {
        if (UnderFcc(dxcc)) return IaruRegion.Fcc;
        return continent switch
        {
            "EU" or "AF" => IaruRegion.R1,
            "NA" or "SA" => IaruRegion.R2,
            "AS" => dxcc is { } a && Region1Asia.Contains(a) ? IaruRegion.R1 : IaruRegion.R3,
            "OC" => IaruRegion.R3,
            _ => null,
        };
    }

    /// <summary>The mode of a spot known only by its family (B648).</summary>
    public const string DigitalFamily = "DIGI";

    /// <summary>
    /// Mode from the frequency alone, or "" where the segment does not tell. The answer for a QSO; a spot also has the
    /// use that prevails there: <see cref="SpotMode"/>.
    /// </summary>
    public static string BandPlanMode(double khz, IaruRegion? region) => WindowMode(khz) ?? UseOf(khz, region) switch
    {
        Use.Cw => "CW",
        Use.Voice => VoiceMode(khz),
        _ => "",
    };

    /// <summary>
    /// The mode guessed for a spot that says none (B648): <see cref="BandPlanMode"/> or, in a shared segment, the use a
    /// plan names and that prevails on the air. Where that is "digital" only the family is known.
    /// </summary>
    public static string SpotMode(double khz, IaruRegion? region) => WindowMode(khz) ?? UseOf(khz, region) switch
    {
        Use.Cw or Use.MostlyCw => "CW",
        Use.Voice or Use.MostlyVoice => VoiceMode(khz),
        Use.MostlyDigital => DigitalFamily,
        _ => "",
    };

    private static string? WindowMode(double khz)
    {
        foreach (var w in Windows)
        {
            if (khz >= w.From && khz < w.To) return w.Mode;
        }
        return null;
    }

    private static Use UseOf(double khz, IaruRegion? region)
    {
        var table = region switch
        {
            IaruRegion.R1 => Region1,
            IaruRegion.R2 => Region2,
            IaruRegion.R3 => Region3,
            IaruRegion.Fcc => Fcc,
            _ => AnyRegionCw,
        };
        foreach (var (from, to, use) in table.Concat(Common))
        {
            if (khz >= from && khz < to) return use;
        }
        return Use.Mixed;
    }

    /// <summary>
    /// The mode of a spot without evidence from other spots: reported (comment or
    /// skimmer) or band plan.
    /// </summary>
    public static ResolvedMode Resolve(double khz, string? comment, string? spotter, IaruRegion? region)
    {
        var reported = SkimmerMode(spotter, comment) ?? DeclaredMode(comment);
        if (reported is not null) return new ResolvedMode(reported, ModeSource.Reported);
        var mode = SpotMode(khz, region);
        return new ResolvedMode(mode, mode.Length > 0 ? ModeSource.BandPlan : null);
    }

    private static string VoiceMode(double khz)
    {
        if ((khz >= 29520 && khz < 29700) || khz >= 145000) return "FM";
        return khz < 10000 && Bands.Of(khz) != "60m" ? "LSB" : "USB";
    }

    /// <summary>Mostly…: a shared segment with one prevailing use, a guess for the spots only (<see cref="SpotMode"/>).</summary>
    private enum Use
    {
        Cw,
        Voice,
        Mixed,
        MostlyCw,
        MostlyVoice,
        MostlyDigital,
    }

    private static (double, double, Use) Cw(double from, double to) => (from, to, Use.Cw);

    private static (double, double, Use) Voice(double from, double to) => (from, to, Use.Voice);

    private static (double, double, Use) Mixed(double from, double to) => (from, to, Use.Mixed);

    private static (double, double, Use) MostlyCw(double from, double to) => (from, to, Use.MostlyCw);

    private static (double, double, Use) MostlyVoice(double from, double to) => (from, to, Use.MostlyVoice);

    private static (double, double, Use) MostlyDigital(double from, double to) => (from, to, Use.MostlyDigital);

    private readonly record struct CallingWindow(double Dial, string Mode, double From, double To);

    /// <summary>Spots sit up to 0.6 kHz below the dial and 3.2 kHz above it.</summary>
    private static CallingWindow Window(double dial, string mode, double? from = null, double? to = null) =>
        new(dial, mode, from ?? dial - 0.6, to ?? dial + 3.2);

    /// <summary>FT8/FT4/JS8 calling windows [from, to) kHz, as in the app's band_plan.dart. FT8 wins where they overlap: it comes first.</summary>
    private static readonly CallingWindow[] Windows =
    [
        Window(1840, "FT8"), Window(3573, "FT8"), Window(3575.5, "FT4"), Window(5357, "FT8", from: 5356, to: 5359),
        Window(7047.5, "FT4"), Window(7074, "FT8"), Window(7078, "JS8"),
        Window(10136, "FT8"), Window(10140, "FT4"),
        Window(14074, "FT8"), Window(14078, "JS8", to: 14079.4), Window(14080, "FT4"),
        Window(18100, "FT8"), Window(18104, "FT4"), Window(21074, "FT8"), Window(21140, "FT4"),
        Window(24915, "FT8"), Window(24919, "FT4"), Window(28074, "FT8"), Window(28180, "FT4"),
        Window(50313, "FT8"), Window(50318, "FT4"), Window(50323, "FT8"), Window(70154, "FT8"),
        Window(144170, "FT4"), Window(144174, "FT8"), Window(432174, "FT8"), Window(1296174, "FT8"),
    ];

    // Sources: IARU Region 1 HF (2020) and VHF/UHF (2020; 2 m on the VHF Handbook 11.01, December 2026),
    // Region 2 (2020), Region 3 (2019), ARRL band plan with the
    // FCC limits; MSK144 and EME frequencies from WSJT-X. Checked in B648 on 22,600 real spots: a prevailing use is here
    // only when a plan names it and the spots that say their mode agree (97 in 100, all together).
    private static readonly (double, double, Use)[] Region1 =
    [
        Mixed(1800, 1810), Cw(1810, 1838), Mixed(1838, 1850), Voice(1850, 2000),
        Cw(3500, 3570), MostlyDigital(3570, 3600), Mixed(3600, 3620), Voice(3620, 3800), Mixed(3800, 4000),
        Cw(7000, 7040), MostlyDigital(7040, 7053), Mixed(7053, 7060), Voice(7060, 7200), Mixed(7200, 7300),
        MostlyDigital(14101, 14112),
        Cw(144025, 144100), MostlyVoice(144190, 144355), MostlyDigital(144355, 144365), Voice(145800, 145806),
    ];

    private static readonly (double, double, Use)[] Region2 =
    [
        Mixed(1800, 1810), Cw(1810, 1840), Mixed(1840, 1850), Voice(1850, 2000),
        Cw(3500, 3570), Mixed(3570, 3600), Voice(3600, 4000),
        Cw(7000, 7040), Mixed(7040, 7125), Voice(7125, 7300),
        MostlyVoice(50124, 50160), MostlyDigital(50258, 50263),
        Cw(144000, 144100), MostlyVoice(144200, 144275), MostlyDigital(144388, 144392),
    ];

    private static readonly (double, double, Use)[] Region3 =
    [
        Cw(1800, 1830), Mixed(1830, 1850), Voice(1850, 2000),
        Cw(3500, 3535), Mixed(3535, 3600), Voice(3600, 3900),
        Cw(7000, 7030), Mixed(7030, 7060), Voice(7060, 7200), Mixed(7200, 7300),
        MostlyDigital(21120, 21149),
        MostlyDigital(50258, 50263), MostlyDigital(144388, 144392),
    ];

    /// <summary>US stations: no phone below 3.600, 7.125, 14.150, 21.200, 28.300 MHz; what differs from Region 2 on the same band comes first.</summary>
    private static readonly (double, double, Use)[] Fcc =
    [
        Voice(1843, 2000), MostlyDigital(3570, 3600), MostlyDigital(7080, 7125),
        .. Region2,
        Cw(14000, 14070), MostlyDigital(14070, 14099), Mixed(14099, 14101), MostlyDigital(14101, 14112), Mixed(14112, 14150), Voice(14150, 14350),
        Cw(21000, 21070), MostlyDigital(21070, 21120), Mixed(21120, 21200), Voice(21200, 21450),
        MostlyCw(28190, 28300),
    ];

    /// <summary>Unknown region: only the segments every region agrees on.</summary>
    private static readonly (double, double, Use)[] AnyRegionCw =
    [
        Cw(1810, 1830), Mixed(1830, 2000), Cw(3500, 3535), Mixed(3535, 4000), Cw(7000, 7030), Mixed(7030, 7300),
        Mixed(14112, 14350), Mixed(18111, 18168), Mixed(21151, 21450), Mixed(24931, 24990), Mixed(28300, 29000),
        Mixed(5361, 5366.5), Mixed(145000, 148000), Mixed(433000, 435000), Mixed(438000, 440000), Mixed(1297000, 1300000),
    ];

    /// <summary>Same in every region (after the regional table, which wins).</summary>
    private static readonly (double, double, Use)[] Common =
    [
        Cw(10100, 10130), MostlyDigital(10130, 10150),
        Cw(14000, 14070), MostlyDigital(14070, 14099), Mixed(14099, 14112), Voice(14112, 14350),
        Mixed(5250, 5351.5), MostlyCw(5351.5, 5354), Mixed(5354, 5361), Voice(5361, 5366.5), Mixed(5366.5, 5450),
        Cw(18068, 18095), MostlyDigital(18095, 18109), Mixed(18109, 18111), Voice(18111, 18168),
        Cw(21000, 21070), MostlyDigital(21070, 21120), Mixed(21120, 21151), Voice(21151, 21450),
        Cw(24890, 24915), MostlyDigital(24915, 24929), Mixed(24929, 24931), Voice(24931, 24990),
        Cw(28000, 28070), MostlyDigital(28070, 28150), Mixed(28150, 28190), MostlyCw(28190, 28225), Mixed(28225, 28300),
        Voice(28300, 29000), Mixed(29000, 29520), Voice(29520, 29700),
        Cw(50000, 50100), Mixed(50100, 54000), Mixed(70000, 70500),
        Mixed(144000, 144110), MostlyDigital(144110, 144150), Mixed(144150, 145000), Voice(145000, 145800),
        Mixed(145800, 146000), Voice(146000, 148000),
        Mixed(432000, 433000), Voice(433000, 435000), Mixed(435000, 438000), Voice(438000, 440000),
        Mixed(1296000, 1297000), Voice(1297000, 1300000),
    ];

    [GeneratedRegex(@"\bFT[- ]8\b")]
    private static partial Regex Ft8Pattern();

    [GeneratedRegex(@"\bFT[- ]4\b")]
    private static partial Regex Ft4Pattern();

    [GeneratedRegex("[^A-Z0-9]+")]
    private static partial Regex NonWordPattern();

    [GeneratedRegex(@"^(CW|RTTY|FT8|FT4|PSK31|PSK63|MSK144)\s+[+-]?\d+\s*dB\b", RegexOptions.IgnoreCase)]
    private static partial Regex SkimmerCommentPattern();
}
