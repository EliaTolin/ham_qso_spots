using System.Text.Json;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// ADIF mode and submode as the app keeps them (lib/common/adif/adif_modes.dart, <c>AdifMode.of</c>): a submode
/// written as the mode (<c>MODE=FT4</c>, <c>USB</c>) becomes MFSK/FT4, SSB/USB; a mode of its own written as the
/// submode (<c>MODE=MFSK SUBMODE=FT8</c>) is that mode. The duplicate check of log_ingest_qso compares the mode.
/// F285 1.15 (L27): the tables are read from adif_modes.json (embedded), the copy of
/// ham_qso_supabase/supabase/functions/_shared/adif_modes.json that the app's test checks too: keep it identical.
/// </summary>
internal static class AdifMode
{
    public const string ResourceName = "HamQso.UdpIngest.adif_modes.json";

    private static readonly (HashSet<string> ModesOnly, Dictionary<string, string> ParentOf) Tables = Load();

    private static (HashSet<string>, Dictionary<string, string>) Load()
    {
        using var file = typeof(AdifMode).Assembly.GetManifestResourceStream(ResourceName)
                         ?? throw new InvalidOperationException($"{ResourceName} is not embedded");
        using var doc = JsonDocument.Parse(file);
        var root = doc.RootElement;
        var modesOnly = root.GetProperty("modes_only").EnumerateArray().Select(m => m.GetString()!).ToHashSet(StringComparer.Ordinal);
        var parentOf = root.GetProperty("parent_of").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        return (modesOnly, parentOf);
    }

    public static (string Mode, string? Submode) Of(string? mode, string? submode)
    {
        var (modesOnly, parentOf) = Tables;
        var m = (mode ?? "").Trim().ToUpperInvariant();
        var sub = submode?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(sub))
        {
            if (!parentOf.ContainsKey(sub) && modesOnly.Contains(sub)) return (sub, null);
            return (m.Length == 0 ? parentOf.GetValueOrDefault(sub, sub) : m, sub);
        }
        return parentOf.TryGetValue(m, out var parent) ? (parent, m) : (m, null);
    }
}
