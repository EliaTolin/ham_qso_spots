using System.Collections.Frozen;
using System.Text.Json;

namespace HamQso.Spots.Domain.Callsigns;

/// <summary>
/// Where a callsign is, as the app sees it (B633): DXCC entity, continent and CQ zone
/// of the app's cty.csv, <c>=CALL</c> exceptions included. The filters of the DX list
/// use it, so the server keeps the spots the app would keep, and so does the entity
/// written on the spots (<see cref="Callsigns.Dxcc"/>). Port of resolveDxcc of the app and of
/// private.callsign_area of the backend: the shared cases dxcc_prefix_cases.json and
/// spotter_area_cases.json keep the three equal.
/// </summary>
public sealed record CtyArea(int Dxcc, string Continent, int CqZone)
{
    private static readonly Lazy<CtyData> Data = new(Load);

    /// <summary>The continent of each DXCC entity.</summary>
    internal static FrozenDictionary<int, string> Continents => Data.Value.Continents;

    /// <summary>The area of a callsign; null for an unknown one and for /MM and /AM.</summary>
    public static CtyArea? Of(string? call)
    {
        if (Callsigns.Dxcc.EntityCallsign(call) is not { } entity) return null;
        var (exact, prefixes, _) = Data.Value;
        if (exact.TryGetValue(call!.Trim().ToUpperInvariant(), out var area) || exact.TryGetValue(entity, out area)) return area;
        var guantanamo = Callsigns.Dxcc.IsGuantanamo(entity);
        for (var len = entity.Length; len > 0; len--)
        {
            var prefix = entity[..len];
            if (prefix == "KG4" && !guantanamo) continue;
            if (prefixes.TryGetValue(prefix, out area)) return area;
        }
        return null;
    }

    /// <summary>
    /// The areas as the app writes them (SpotterArea.encode): <c>EU</c>, <c>Z15</c>, <c>D248</c>.
    /// </summary>
    public IEnumerable<string> Codes => [Continent, ZoneCode(CqZone), DxccCode(Dxcc)];

    public static string ZoneCode(int zone) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Z{zone}");

    public static string DxccCode(int dxcc) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"D{dxcc}");

    private static CtyData Load()
    {
        using var stream = typeof(CtyArea).Assembly.GetManifestResourceStream("cty_areas.json")
            ?? throw new InvalidOperationException("cty_areas.json is not embedded");
        using var doc = JsonDocument.Parse(stream);
        // Each area: [dxcc, continent, cq zone, "prefixes", "whole callsigns"].
        var areas = doc.RootElement.GetProperty("areas").EnumerateArray()
            .Select(r => (
                Area: new CtyArea(r[0].GetInt32(), r[1].GetString()!, r[2].GetInt32()),
                Prefixes: r[3].GetString()!,
                Exact: r[4].GetString()!))
            .ToArray();
        return new CtyData(
            ByPattern(areas.Select(a => (a.Area, a.Exact))),
            ByPattern(areas.Select(a => (a.Area, a.Prefixes))),
            doc.RootElement.GetProperty("continents").EnumerateObject().ToFrozenDictionary(
                p => int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture), p => p.Value.GetString()!));
    }

    private static FrozenDictionary<string, CtyArea> ByPattern(IEnumerable<(CtyArea Area, string Patterns)> areas) =>
        areas.SelectMany(a => a.Patterns.Split(' ', StringSplitOptions.RemoveEmptyEntries), (a, pattern) => (pattern, a.Area))
            .ToFrozenDictionary(p => p.pattern, p => p.Area, StringComparer.Ordinal);

    private sealed record CtyData(
        FrozenDictionary<string, CtyArea> Exact,
        FrozenDictionary<string, CtyArea> Prefixes,
        FrozenDictionary<int, string> Continents);
}
