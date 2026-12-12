using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HamQso.UdpIngest.Parsing;

/// <summary>The formats: the names log_ingest_qso and its counters use.</summary>
internal static class PacketFormat
{
    public const string Wsjtx = "wsjtx";
    public const string N1mm = "n1mm";
    public const string Adif = "adif";
}

/// <summary>
/// What a packet is: a known format (<see cref="Format"/> not null) with the QSO to log (none for a heartbeat,
/// a status, a decode, a radio info...), or nothing to read (<see cref="Ignored"/> says why, for the logs).
/// </summary>
internal sealed record DecodedPacket(string? Format, string Program, IReadOnlyList<JsonObject> Qsos, string? Ignored)
{
    public static DecodedPacket Skip(string why) => new(null, "", [], why);
}

/// <summary>
/// F261: recognizes the format of a UDP packet by its content, whatever the port: WSJT-X messages (also JTDX, MSHV;
/// their Logged ADIF), N1MM Logger+ XML (contactinfo), plain ADIF text (GridTracker, JTAlert, JS8Call, Log4OM...).
/// Everything else is ignored. Nothing here answers the sender.
/// </summary>
internal static class PacketDecoder
{
    /// <summary>Larger packets are dropped unread: a logged QSO is a few hundred bytes.</summary>
    public const int MaxPacketBytes = 16 * 1024;


    public static DecodedPacket Decode(ReadOnlySpan<byte> packet)
    {
        if (packet.Length == 0) return DecodedPacket.Skip("empty");
        if (packet.Length > MaxPacketBytes) return DecodedPacket.Skip("too_big");
        if (WsjtxMessage.HasMagic(packet)) return Wsjtx(packet);

        var text = Encoding.UTF8.GetString(packet).TrimStart('﻿', ' ', '\t', '\r', '\n', '\0');
        if (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)) return N1mm(text);
        if (text.StartsWith('{')) return Js8Call(text);
        if (AdifReader.HasRecordEnd(text)) return Adif(AdifReader.Read(packet), null, PacketFormat.Adif);
        if (text.Length > 1 && text[0] == '<' && char.IsLetter(text[1])) return N1mm(text);
        return DecodedPacket.Skip("unknown");
    }

    private static DecodedPacket Wsjtx(ReadOnlySpan<byte> packet)
    {
        var message = WsjtxMessage.Read(packet);
        if (message is null) return DecodedPacket.Skip("wsjtx_malformed");
        var program = Program(message.Id) ?? "WSJT-X";
        if (message.LoggedAdif is null) return new DecodedPacket(PacketFormat.Wsjtx, program, [], null);
        return Adif(AdifReader.Read(message.LoggedAdif), program, PacketFormat.Wsjtx);
    }

    /// <summary>
    /// ADIF read from the packet's bytes (a Latin-1 file is read right, F285 1.15): given the program, else the
    /// PROGRAMID of the header (or of the record), else "ADIF".
    /// </summary>
    private static DecodedPacket Adif(AdifReader.Result adif, string? program, string format)
    {
        program ??= Program(adif.Header.GetValueOrDefault("PROGRAMID"))
                    ?? Program(adif.Records.Select(r => r.GetValueOrDefault("PROGRAMID")).FirstOrDefault(p => p is not null))
                    ?? "ADIF";
        var qsos = adif.Records.Select(QsoMapper.ToQso).OfType<JsonObject>().ToArray();
        return new DecodedPacket(format, program, qsos, null);
    }

    /// <summary>
    /// JS8Call's UDP API (JSON messages): only <c>LOG.QSO</c> carries a QSO, its ADIF in <c>value</c>; the rest
    /// (RX.ACTIVITY, STATION.STATUS, ...) is known and ignored.
    /// </summary>
    private static DecodedPacket Js8Call(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            {
                return DecodedPacket.Skip("json_unknown");
            }
            if (type.GetString() != "LOG.QSO") return new DecodedPacket(PacketFormat.Adif, Js8CallName, [], null);
            var adif = root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return Adif(AdifReader.Read(adif ?? ""), Js8CallName, PacketFormat.Adif);
        }
        catch (JsonException)
        {
            return DecodedPacket.Skip("json_malformed");
        }
    }

    private const string Js8CallName = "JS8Call";

    private static DecodedPacket N1mm(string text)
    {
        var root = N1mmContact.Parse(text);
        if (root is null) return DecodedPacket.Skip("xml_malformed");
        var program = Program(N1mmContact.App(root)) ?? "N1MM";
        var adif = N1mmContact.ToAdif(root);
        var qso = adif is null ? null : QsoMapper.ToQso(adif);
        return new DecodedPacket(PacketFormat.N1mm, program, qso is null ? [] : [qso], null);
    }

    /// <summary>
    /// The programs known by name: what the packet calls itself is matched on the start, letters and digits only
    /// ("WSJT-X - IC7300" is WSJT-X). Any other name is <see cref="OtherProgram"/>: the name comes from the packet, and
    /// the daily counters per program (log_ingest_daily) must not grow with whatever an attacker writes.
    /// </summary>
    public static readonly string[] KnownPrograms =
    [
        "WSJT-X", "JTDX", "MSHV", "N1MM", "GridTracker", "JTAlert", "JS8Call", "Log4OM", "DXKeeper", "Logger32",
        "Swisslog", "HRD", "MacLoggerDX", "RUMlogNG", "UcxLog", "QLog", "CQRLOG", "Win-Test", "DXLog", "WriteLog",
        "fldigi", "Wavelog", "Cloudlog",
    ];

    public const string OtherProgram = "Other";

    private static readonly (string Key, string Name)[] ProgramKeys =
        [.. KnownPrograms.Select(n => (Key(n), n)).OrderByDescending(p => p.Item1.Length)];

    /// <summary>A program name as the backend stores it: one of <see cref="KnownPrograms"/>, else "Other"; null when none.</summary>
    public static string? Program(string? name)
    {
        var clean = QsoMapper.Clean(name);
        if (clean is null) return null;
        var key = Key(clean);
        foreach (var (k, n) in ProgramKeys)
        {
            if (key.StartsWith(k, StringComparison.Ordinal)) return n;
        }
        return OtherProgram;
    }

    private static string Key(string name) =>
        string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
}
