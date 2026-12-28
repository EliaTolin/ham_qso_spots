using System.Globalization;
using System.Text.Json;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Tests;

public class QsoMapperTests
{
    private static Dictionary<string, string> Adif(params (string, string)[] fields) =>
        fields.ToDictionary(f => f.Item1, f => f.Item2, StringComparer.Ordinal);

    [Fact]
    public void A_record_without_CALL_is_nothing_to_log()
    {
        Assert.Null(QsoMapper.ToQso(Adif(("BAND", "20M"))));
        Assert.Null(QsoMapper.ToQso(Adif(("CALL", " \n "))));
    }

    [Fact]
    public void Without_STATION_CALLSIGN_the_operator_is_the_station()
    {
        var q = QsoMapper.ToQso(Adif(("CALL", "K1ABC"), ("OPERATOR", "IU0AAA")))!;

        Assert.Equal("IU0AAA", (string?)q["station_callsign"]);
    }

    [Theory]
    [InlineData("3Y0K", null, "24")] // Bouvet, not the Antarctica of 3Y (B644)
    [InlineData("3Y0K", "13", "13")] // what the program says wins
    [InlineData("3Y0K", "0", "0")] // ADIF: no entity
    [InlineData("3Y0K/MM", null, null)] // on the sea: no entity
    public void The_entity_is_the_one_of_the_program_or_of_the_callsign(string call, string? sent, string? expected)
    {
        var adif = Adif(("CALL", call));
        if (sent is not null) adif["DXCC"] = sent;

        Assert.Equal(expected, (string?)QsoMapper.ToQso(adif)!["dxcc"]);
    }

    [Theory]
    [InlineData(null, "4")]
    [InlineData("5", "5")]
    public void Without_an_entity_the_zone_is_the_one_of_the_callsign_unless_the_program_sends_it(string? sent, string expected)
    {
        var adif = Adif(("CALL", "VE3ABC"));
        if (sent is not null) adif["CQZ"] = sent;

        Assert.Equal(expected, (string?)QsoMapper.ToQso(adif)!["cq_zone"]);
    }

    [Fact]
    public void An_end_before_the_start_without_its_date_is_the_next_day()
    {
        var q = QsoMapper.ToQso(Adif(("CALL", "K1ABC"), ("QSO_DATE", "20261231"), ("TIME_ON", "235930"), ("TIME_OFF", "0001")))!;

        Assert.Equal("2026-12-31T23:59:30Z", (string?)q["time_on"]);
        Assert.Equal("2027-01-01T00:01:00Z", (string?)q["time_off"]);
    }

    [Fact]
    public void An_end_that_would_fall_after_the_last_day_of_the_calendar_is_left_out_and_never_throws()
    {
        var q = QsoMapper.ToQso(Adif(("CALL", "K1ABC"), ("QSO_DATE", "99991231"), ("TIME_ON", "2359"), ("TIME_OFF", "0001")))!;

        Assert.Equal("9999-12-31T23:59:00Z", (string?)q["time_on"]);
        Assert.Null(q["time_off"]);
    }

    private static readonly Lazy<JsonElement> ImportFile = new(() =>
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "adif_import_cases.json")));
        return doc.RootElement.Clone();
    });

    private static IEnumerable<JsonElement> ImportCases => ImportFile.Value.GetProperty("cases").EnumerateArray();

    public static TheoryData<string> ImportCaseNames() => new(ImportCases.Select(c => c.GetProperty("name").GetString()!));

    /// <summary>
    /// F285 1.15 (L22): one rule from an ADIF record to a QSO, shared with the import of the app: FREQ in kHz or Hz, the
    /// mode from the band plan (estimated), the locator of LAT/LON, no mode (the server refuses the QSO).
    /// </summary>
    [Theory]
    [MemberData(nameof(ImportCaseNames))]
    public void An_ADIF_record_becomes_the_QSO_the_app_imports(string name)
    {
        var c = ImportCases.Single(c => c.GetProperty("name").GetString() == name);
        var fields = ImportFile.Value.GetProperty("_base").EnumerateObject().Concat(c.GetProperty("fields").EnumerateObject())
            .ToDictionary(f => f.Name, f => f.Value.GetString()!, StringComparer.Ordinal);

        var q = QsoMapper.ToQso(fields)!;

        if (c.TryGetProperty("refused", out var refused))
        {
            Assert.Equal("MODE", refused.GetString());
            Assert.Null(q["mode"]);
            return;
        }
        foreach (var e in c.GetProperty("expect").EnumerateObject())
        {
            var actual = e.Name switch
            {
                "freq_hz" or "freq_rx_hz" or "mode" or "submode" => (string?)q[e.Name],
                "locator" or "my_locator" => ((string?)q[e.Name])?.ToUpperInvariant(),
                "estimated" => string.Join(",", q["estimated_fields"]?.AsArray().Select(v => (string?)v) ?? []),
                _ => throw new InvalidOperationException(e.Name),
            };
            var expected = e.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.Number => e.Value.GetInt64().ToString(CultureInfo.InvariantCulture),
                JsonValueKind.Array => string.Join(",", e.Value.EnumerateArray().Select(v => v.GetString())),
                _ => e.Value.GetString(),
            };
            Assert.True(expected == actual, $"{e.Name}: expected {expected ?? "null"}, got {actual ?? "null"}");
        }
    }

    [Fact]
    public void Other_fields_go_to_adif_extra_and_control_characters_never_pass()
    {
        var q = QsoMapper.ToQso(Adif(("CALL", "K1ABC"), ("SOTA_REF", "I/LO-001"), ("NAME", "Jo\u0000hn\r\nX"), ("PROGRAMID", "WSJT-X")))!;

        Assert.Equal("I/LO-001", (string?)q["adif_extra"]!["SOTA_REF"]);
        Assert.Null(q["adif_extra"]!["PROGRAMID"]);
        Assert.Equal("Jo hn  X", (string?)q["name"]);
    }
}
