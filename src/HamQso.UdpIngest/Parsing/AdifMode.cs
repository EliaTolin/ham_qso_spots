namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// ADIF mode and submode as the app keeps them (lib/common/adif/adif_modes.dart, <c>AdifMode.of</c>): a submode
/// written as the mode (<c>MODE=FT4</c>, <c>USB</c>) becomes MFSK/FT4, SSB/USB; a mode of its own written as the
/// submode (<c>MODE=MFSK SUBMODE=FT8</c>) is that mode. The duplicate check of log_ingest_qso compares the mode.
/// </summary>
internal static class AdifMode
{
    private static readonly HashSet<string> ModesOnly = ["FT8", "CW", "SSB", "AM", "FM", "RTTY", "JT65", "JT9"];

    private static readonly Dictionary<string, string> ParentOf = new(StringComparer.Ordinal)
    {
        ["USB"] = "SSB", ["LSB"] = "SSB",
        ["FT4"] = "MFSK", ["FST4"] = "MFSK", ["FST4W"] = "MFSK", ["JS8"] = "MFSK", ["Q65"] = "MFSK", ["JTMS"] = "MFSK",
        ["FSQCALL"] = "MFSK", ["MFSK4"] = "MFSK", ["MFSK8"] = "MFSK", ["MFSK11"] = "MFSK", ["MFSK16"] = "MFSK",
        ["MFSK22"] = "MFSK", ["MFSK31"] = "MFSK", ["MFSK32"] = "MFSK", ["MFSK64"] = "MFSK", ["MFSK128"] = "MFSK",
        ["PSK31"] = "PSK", ["PSK63"] = "PSK", ["PSK125"] = "PSK", ["PSK250"] = "PSK", ["BPSK31"] = "PSK",
        ["BPSK63"] = "PSK", ["BPSK125"] = "PSK", ["QPSK31"] = "PSK", ["QPSK63"] = "PSK", ["QPSK125"] = "PSK",
        ["ASCI"] = "RTTY", ["PCW"] = "CW",
        ["JT65A"] = "JT65", ["JT65B"] = "JT65", ["JT65C"] = "JT65", ["JT9-1"] = "JT9",
        ["C4FM"] = "DIGITALVOICE", ["DMR"] = "DIGITALVOICE", ["FREEDV"] = "DIGITALVOICE", ["M17"] = "DIGITALVOICE",
        ["OLIVIA 4/125"] = "OLIVIA", ["OLIVIA 8/250"] = "OLIVIA", ["OLIVIA 8/500"] = "OLIVIA",
        ["OLIVIA 16/500"] = "OLIVIA", ["OLIVIA 32/1000"] = "OLIVIA",
        ["DOMINOEX"] = "DOMINO", ["THOR16"] = "THOR", ["FMHELL"] = "HELL", ["PSKHELL"] = "HELL",
        ["VARA HF"] = "DYNAMIC", ["VARA FM 1200"] = "DYNAMIC", ["VARA FM 9600"] = "DYNAMIC",
    };

    public static (string Mode, string? Submode) Of(string? mode, string? submode)
    {
        var m = (mode ?? "").Trim().ToUpperInvariant();
        var sub = submode?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(sub))
        {
            if (!ParentOf.ContainsKey(sub) && ModesOnly.Contains(sub)) return (sub, null);
            return (m.Length == 0 ? ParentOf.GetValueOrDefault(sub, sub) : m, sub);
        }
        return ParentOf.TryGetValue(m, out var parent) ? (parent, m) : (m, null);
    }
}
