using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HamQso.Spots.Domain.Callsigns;

/// <summary>
/// Callsign to DXCC entity / continent by longest prefix, with the prefixes of the
/// app's cty.csv. Port of ham_qso_supabase/supabase/functions/_shared/dxcc-prefix.ts
/// (same data file, Data/dxcc_prefixes.json). Prefix-only: exact-call exceptions
/// of cty.csv are not applied.
/// </summary>
public static partial class Dxcc
{
    private const int Guantanamo = 105;
    private const int Usa = 291;

    /// <summary>
    /// Operating designators: after the first part they never tell the entity ("/P", "/QRP", "/BCN");
    /// in first position they are prefixes ("M/IK2ABC"). Same list in every copy of the rule (F285 L02).
    /// </summary>
    private static readonly HashSet<string> Designators = ["P", "M", "QRP", "QRPP", "A", "B", "R", "J", "T", "X", "LH", "BCN", "RPT"];

    /// <summary>Maritime / aeronautical mobile after the first part: no entity.</summary>
    private static readonly HashSet<string> NoEntity = ["MM", "AM"];

    private static readonly Lazy<PrefixData> Data = new(Load);

    private static readonly Lazy<FrozenDictionary<int, (double Lat, double Lon)>> Centres = new(LoadCentres);

    /// <summary>
    /// The part of a callsign that tells the entity: "EA8/IK2ABC" is "EA8",
    /// "IK2ABC/P" is "IK2ABC", "DL1ABC-#" (skimmer) is "DL1ABC", "K1ABC/MM" is null.
    /// </summary>
    public static string? EntityCallsign(string? call)
    {
        // Each part counts up to its first character that is not a letter or digit (SSID, spot-feed decoration).
        var parts = (call ?? "").ToUpperInvariant().Trim().Split('/').Select(p => LeadingCallsign().Match(p).Value).ToArray();
        if (parts.Skip(1).Any(NoEntity.Contains)) return null;
        var kept = parts
            .Where((p, i) => p.Length > 0 && (i == 0 || !(Designators.Contains(p) || Digits().IsMatch(p))))
            .ToArray();
        if (kept.Length == 0) return null;
        // "EA8/IK2ABC" or "IK2ABC/EA8": the shorter part is the prefix (the first on a tie).
        return kept.Aggregate((s, p) => p.Length < s.Length ? p : s);
    }

    /// <summary>ADIF DXCC number of a callsign, or null.</summary>
    public static int? OfCallsign(string? call)
    {
        var c = EntityCallsign(call);
        if (c is null) return null;
        var data = Data.Value;
        // KG4 is Guantanamo Bay only with a 2-letter suffix (KG4AB) or as a bare
        // prefix (KG4/K1ABC); KG4ABC and KG4A are US calls of the 4th district.
        if (c.StartsWith("KG4", StringComparison.Ordinal) && data.Prefixes.GetValueOrDefault("KG4") == Guantanamo)
        {
            return IsGuantanamo(c) ? Guantanamo : Usa;
        }
        for (var len = Math.Min(c.Length, data.MaxPrefix); len > 0; len--)
        {
            if (data.Prefixes.TryGetValue(c[..len], out var dxcc)) return dxcc;
        }
        return null;
    }

    /// <summary>KG4 is Guantanamo Bay only as KG4 or KG4 and two letters; <paramref name="entityCall"/> from <see cref="EntityCallsign"/>.</summary>
    internal static bool IsGuantanamo(string entityCall) => Guantanamo2Letters().IsMatch(entityCall);

    /// <summary>The centre of a DXCC entity (cty.csv, east positive), or null (F71: a skimmer outside the RBN node list).</summary>
    public static (double Lat, double Lon)? CentreOf(int? dxcc) =>
        dxcc is { } d && Centres.Value.TryGetValue(d, out var c) ? c : null;

    /// <summary>Continent (AF, AN, AS, EU, NA, OC, SA) of a DXCC entity, or null.</summary>
    public static string? ContinentOf(int? dxcc) =>
        dxcc is { } d ? Data.Value.Continents.GetValueOrDefault(d) : null;

    private static PrefixData Load()
    {
        using var stream = typeof(Dxcc).Assembly.GetManifestResourceStream("dxcc_prefixes.json")
            ?? throw new InvalidOperationException("dxcc_prefixes.json is not embedded");
        using var doc = JsonDocument.Parse(stream);
        var prefixes = doc.RootElement.GetProperty("prefixes").EnumerateObject()
            .ToFrozenDictionary(p => p.Name, p => p.Value.GetInt32());
        var continents = doc.RootElement.GetProperty("continents").EnumerateObject()
            .ToFrozenDictionary(p => int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture), p => p.Value.GetString()!);
        return new PrefixData(prefixes, continents, prefixes.Keys.Max(k => k.Length));
    }

    private static FrozenDictionary<int, (double Lat, double Lon)> LoadCentres()
    {
        using var stream = typeof(Dxcc).Assembly.GetManifestResourceStream("dxcc_centers.json")
            ?? throw new InvalidOperationException("dxcc_centers.json is not embedded");
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.GetProperty("centers").EnumerateObject().ToFrozenDictionary(
            p => int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture),
            p => (p.Value[0].GetDouble(), p.Value[1].GetDouble()));
    }

    private sealed record PrefixData(
        FrozenDictionary<string, int> Prefixes,
        FrozenDictionary<int, string> Continents,
        int MaxPrefix);

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex Digits();

    [GeneratedRegex("^[A-Z0-9]*")]
    private static partial Regex LeadingCallsign();

    [GeneratedRegex("^KG4([A-Z]{2})?$")]
    private static partial Regex Guantanamo2Letters();
}
