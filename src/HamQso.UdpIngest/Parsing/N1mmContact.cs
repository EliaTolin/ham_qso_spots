using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// N1MM Logger+ UDP broadcast (XML). Only <c>&lt;contactinfo&gt;</c> carries a QSO to log: the copy of the computer
/// that logged it (<c>IsOriginal=True</c>; older versions without it are taken). <c>contactreplace</c>,
/// <c>contactdelete</c>, <c>RadioInfo</c>, <c>spot</c>, <c>AppInfo</c> and the rest are ignored. The contact becomes
/// ADIF fields, then <see cref="QsoMapper"/>. Frequencies are in tens of Hz.
/// </summary>
internal static class N1mmContact
{
    public const string ContactRoot = "contactinfo";

    private static readonly XmlReaderSettings Safe = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 32_000,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>N1MM bands (MHz, as it writes them): the ADIF band, when the contact has no frequency.</summary>
    private static readonly Dictionary<string, string> Bands = new(StringComparer.Ordinal)
    {
        ["1.8"] = "160M", ["3.5"] = "80M", ["5"] = "60M", ["7"] = "40M", ["10"] = "30M", ["14"] = "20M", ["18"] = "17M",
        ["21"] = "15M", ["24"] = "12M", ["28"] = "10M", ["50"] = "6M", ["70"] = "4M", ["144"] = "2M", ["222"] = "1.25M",
        ["420"] = "70CM", ["432"] = "70CM", ["902"] = "33CM", ["1240"] = "23CM", ["1296"] = "23CM",
    };

    /// <summary>The XML document, or null when it is not well formed (or has a DTD).</summary>
    public static XElement? Parse(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), Safe);
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The ADIF fields of a contactinfo to log; null when it is not one (another root, not the original).</summary>
    public static IReadOnlyDictionary<string, string>? ToAdif(XElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!root.Name.LocalName.Equals(ContactRoot, StringComparison.OrdinalIgnoreCase)) return null;
        string? V(string name) => QsoMapper.Clean(root.Elements().FirstOrDefault(
            e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value);
        var original = V("IsOriginal");
        if (original is not null && !original.Equals("True", StringComparison.OrdinalIgnoreCase)) return null;

        var adif = new Dictionary<string, string>(StringComparer.Ordinal);
        void Set(string field, string? value)
        {
            if (value is not null) adif[field] = value;
        }
        Set("CALL", V("call"));
        if (DateTime.TryParse(V("timestamp"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
        {
            Set("QSO_DATE", at.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Set("TIME_ON", at.ToString("HHmmss", CultureInfo.InvariantCulture));
        }
        var tx = Mhz(V("txfreq"));
        var rx = Mhz(V("rxfreq"));
        Set("FREQ", tx ?? rx);
        if (rx is not null && rx != (tx ?? rx)) Set("FREQ_RX", rx);
        if (tx is null && rx is null && V("band") is { } band) Set("BAND", Bands.GetValueOrDefault(band));
        Set("MODE", V("mode"));
        Set("RST_SENT", V("snt"));
        Set("RST_RCVD", V("rcv"));
        Set("STX", Positive(V("sntnr")));
        Set("SRX", Positive(V("rcvnr")));
        Set("SRX_STRING", V("exchange1"));
        Set("ARRL_SECT", V("section"));
        Set("GRIDSQUARE", V("gridsquare"));
        Set("NAME", V("name"));
        Set("QTH", V("qth"));
        Set("COMMENT", V("comment"));
        Set("TX_PWR", V("power"));
        Set("CONTEST_ID", V("contestname"));
        Set("STATION_CALLSIGN", V("mycall"));
        Set("OPERATOR", V("operator"));
        return adif;
    }

    /// <summary>The name of the program: N1MM writes it in &lt;app&gt;.</summary>
    public static string? App(XElement root) =>
        QsoMapper.Clean(root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("app", StringComparison.OrdinalIgnoreCase))?.Value);

    /// <summary>Tens of Hz as ADIF MHz; null when absent or zero.</summary>
    private static string? Mhz(string? tensOfHz)
    {
        if (!long.TryParse(tensOfHz, NumberStyles.None, CultureInfo.InvariantCulture, out var t) || t <= 0) return null;
        return (t / 100_000m).ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static string? Positive(string? n) =>
        long.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 ? n : null;
}
