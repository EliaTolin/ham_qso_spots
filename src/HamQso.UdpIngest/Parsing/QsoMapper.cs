using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using HamQso.Spots.Domain.Callsigns;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// An ADIF record (field names in upper case) as the <c>p_qso</c> of <c>log_ingest_qso</c>: the columns of the QSO
/// (call, time_on, freq_hz, mode, ...) and, in <c>adif_extra</c>, the other fields. Values are sent as text: the
/// backend checks and bounds each of them again. N1MM contacts arrive here as ADIF fields too (<see cref="N1mmContact"/>).
/// </summary>
internal static class QsoMapper
{
    /// <summary>Text columns: ADIF field, key of p_qso.</summary>
    private static readonly (string Field, string Key)[] TextColumns =
    [
        ("CALL", "call"), ("OPERATOR", "operator_callsign"), ("BAND", "band"), ("BAND_RX", "band_rx"),
        ("RST_SENT", "rst_sent"), ("RST_RCVD", "rst_rcvd"), ("NAME", "name"), ("QTH", "qth"),
        ("COUNTRY", "country"), ("DXCC", "dxcc"), ("CQZ", "cq_zone"), ("ITUZ", "itu_zone"), ("STATE", "state"),
        ("CNTY", "county"), ("MY_STATE", "my_state"), ("MY_DXCC", "my_dxcc"),
        ("MY_CQ_ZONE", "my_cq_zone"), ("MY_ITU_ZONE", "my_itu_zone"), ("TX_PWR", "power_w"), ("STX", "serial_sent"),
        ("SRX", "serial_rcvd"), ("STX_STRING", "exchange_sent"), ("SRX_STRING", "exchange_rcvd"), ("COMMENT", "comment"),
        ("NOTES", "notes"), ("QSLMSG", "qsl_message"),
    ];

    /// <summary>Fields read into columns (or only used to build them): not repeated in adif_extra.</summary>
    private static readonly HashSet<string> Used = new(
        TextColumns.Select(c => c.Field).Concat(["STATION_CALLSIGN", "QSO_DATE", "TIME_ON", "QSO_DATE_OFF", "TIME_OFF", "GRIDSQUARE", "MY_GRIDSQUARE",
            "FREQ", "FREQ_RX", "MODE", "SUBMODE", "PROGRAMID", "PROGRAMVERSION", "ADIF_VER", "CREATED_TIMESTAMP"]),
        StringComparer.Ordinal);

    /// <summary>The p_qso of the record; null when it has no CALL (nothing to log).</summary>
    public static JsonObject? ToQso(IReadOnlyDictionary<string, string> adif)
    {
        ArgumentNullException.ThrowIfNull(adif);
        if (Text(adif, "CALL") is null) return null;
        var qso = new JsonObject();
        foreach (var (field, key) in TextColumns) Put(qso, key, Text(adif, field));
        // B644: the entity the program sends wins (0 too: none, on the sea). Many send none: then it comes from the
        // callsign, with its CQ zone. The name of the country is the app's, from the number.
        if (!qso.ContainsKey("dxcc") && CtyArea.Of(Text(adif, "CALL")) is { } area)
        {
            Put(qso, "dxcc", Number(area.Dxcc));
            if (!qso.ContainsKey("cq_zone")) Put(qso, "cq_zone", Number(area.CqZone));
        }
        // No STATION_CALLSIGN (some programs only write the operator): the operator is the station.
        Put(qso, "station_callsign", Text(adif, "STATION_CALLSIGN") ?? Text(adif, "OPERATOR"));
        var on = Time(Text(adif, "QSO_DATE"), Text(adif, "TIME_ON"));
        Put(qso, "time_on", Iso(on));
        Put(qso, "time_off", Iso(TimeOff(on, Text(adif, "QSO_DATE_OFF"), Text(adif, "TIME_OFF"))));
        // F285 1.15 (L22): as the import of the app (AdifQsoRules). The band of a record without BAND, and refusing a
        // QSO without a mode, are the server's.
        var band = Text(adif, "BAND");
        var freq = AdifQsoRules.Frequency(Text(adif, "FREQ"), band);
        Put(qso, "freq_hz", Number(freq));
        Put(qso, "freq_rx_hz", Number(AdifQsoRules.Frequency(Text(adif, "FREQ_RX"), Text(adif, "BAND_RX") ?? band)));
        var modeField = Text(adif, "MODE");
        var submodeField = Text(adif, "SUBMODE");
        if (modeField is null && submodeField is null && AdifQsoRules.ModeOfFrequency(freq, Text(adif, "MY_DXCC")) is { } guess)
        {
            modeField = guess;
            qso["estimated_fields"] = new JsonArray("mode");
        }
        var (mode, submode) = AdifMode.Of(modeField, submodeField);
        Put(qso, "mode", mode.Length == 0 ? null : mode);
        Put(qso, "submode", submode);
        Put(qso, "locator", Text(adif, "GRIDSQUARE") ?? AdifQsoRules.LocatorOf(Text(adif, "LAT"), Text(adif, "LON")));
        Put(qso, "my_locator", Text(adif, "MY_GRIDSQUARE") ?? AdifQsoRules.LocatorOf(Text(adif, "MY_LAT"), Text(adif, "MY_LON")));
        var extra = new JsonObject();
        foreach (var (field, value) in adif.Where(f => !Used.Contains(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var clean = Clean(value);
            if (clean is not null) extra[field] = clean;
        }
        if (extra.Count > 0) qso["adif_extra"] = extra;
        return qso;
    }

    /// <summary>The value without control characters (newlines included), trimmed; null when empty.</summary>
    public static string? Clean(string? value)
    {
        if (value is null) return null;
        var b = new StringBuilder(value.Length);
        foreach (var c in value) b.Append(char.IsControl(c) ? ' ' : c);
        var s = b.ToString().Trim();
        return s.Length == 0 ? null : s;
    }

    private static string? Text(IReadOnlyDictionary<string, string> adif, string field) =>
        adif.TryGetValue(field, out var v) ? Clean(v) : null;

    private static void Put(JsonObject qso, string key, string? value)
    {
        if (value is not null) qso[key] = value;
    }

    /// <summary>QSO_DATE (YYYYMMDD) and TIME_ON (HHMM or HHMMSS), UTC.</summary>
    public static DateTime? Time(string? date, string? time)
    {
        if (date is null || time is null) return null;
        var t = time.Length == 4 ? time + "00" : time;
        return DateTime.TryParseExact(date + t, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : null;
    }

    /// <summary>The end: its own date, else the start's date (the next day when it would come before the start).</summary>
    private static DateTime? TimeOff(DateTime? on, string? dateOff, string? timeOff)
    {
        if (timeOff is null) return null;
        if (dateOff is not null) return Time(dateOff, timeOff);
        if (on is null) return null;
        var off = Time(on.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture), timeOff);
        if (off is null || off >= on) return off;
        return off.Value.Date < DateTime.MaxValue.Date ? off.Value.AddDays(1) : null;
    }

    private static string? Iso(DateTime? at) => at?.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string? Number(long? value) => value?.ToString(CultureInfo.InvariantCulture);
}
