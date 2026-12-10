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

    [Theory]
    [InlineData("14.074", "14074000")]
    [InlineData("7.0759505", "7075951")]
    [InlineData("0", null)]
    [InlineData("abc", null)]
    [InlineData("-14", null)]
    [InlineData("14,074", null)]
    public void Frequencies_in_MHz_become_whole_Hz(string mhz, string? hz)
    {
        Assert.Equal(hz, QsoMapper.Hz(mhz));
    }

    [Theory]
    [InlineData("USB", null, "SSB", "USB")]
    [InlineData("SSB", "LSB", "SSB", "LSB")]
    [InlineData("FT8", null, "FT8", null)]
    [InlineData("MFSK", "FT8", "FT8", null)]
    [InlineData("ft4", null, "MFSK", "FT4")]
    [InlineData("", "JS8", "MFSK", "JS8")]
    [InlineData("Q65", null, "MFSK", "Q65")]
    public void Modes_are_kept_as_the_app_keeps_them(string mode, string? submode, string expectedMode, string? expectedSubmode)
    {
        Assert.Equal((expectedMode, expectedSubmode), AdifMode.Of(mode, submode));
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
