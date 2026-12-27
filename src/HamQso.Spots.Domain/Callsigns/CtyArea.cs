using System.Collections.Frozen;
using System.Text.Json;

namespace HamQso.Spots.Domain.Callsigns;

/// <summary>
/// Where a callsign is, as the app sees it (B633): DXCC entity, continent and CQ zone
/// of the app's cty.csv, <c>=CALL</c> exceptions included. The filters of the DX list
/// use it, so the server keeps the spots the app would keep. Port of resolveDxcc of
/// the app and of private.callsign_area of the backend: the shared cases
/// spotter_area_cases.json keep the three equal. <see cref="Dxcc"/> (prefixes only, no
/// zones) stays the entity written on the spots.
/// </summary>
public sealed record CtyArea(int Dxcc, string Continent, int CqZone)
{
    private static readonly Lazy<(FrozenDictionary<string, CtyArea> Exact, FrozenDictionary<string, CtyArea> Prefixes)> Data = new(Load);

    /// <summary>The area of a callsign; null for an unknown one and for /MM and /AM.</summary>
    public static CtyArea? Of(string? call)
    {
        if (Callsigns.Dxcc.EntityCallsign(call) is not { } entity) return null;
        var (exact, prefixes) = Data.Value;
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

    private static (FrozenDictionary<string, CtyArea>, FrozenDictionary<string, CtyArea>) Load()
    {
        using var stream = typeof(CtyArea).Assembly.GetManifestResourceStream("cty_areas.json")
            ?? throw new InvalidOperationException("cty_areas.json is not embedded");
        using var doc = JsonDocument.Parse(stream);
        // [pattern, exact, dxcc, continent, cq zone]; the areas are few: one object each.
        var areas = new Dictionary<CtyArea, CtyArea>();
        var rows = doc.RootElement.EnumerateArray().Select(r =>
        {
            var area = new CtyArea(r[2].GetInt32(), string.Intern(r[3].GetString()!), r[4].GetInt32());
            if (!areas.TryAdd(area, area)) area = areas[area];
            return (Pattern: r[0].GetString()!, Exact: r[1].GetBoolean(), Area: area);
        }).ToArray();
        return (
            rows.Where(r => r.Exact).ToFrozenDictionary(r => r.Pattern, r => r.Area, StringComparer.Ordinal),
            rows.Where(r => !r.Exact).ToFrozenDictionary(r => r.Pattern, r => r.Area, StringComparer.Ordinal));
    }
}
