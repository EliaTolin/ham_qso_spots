using System.Text;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Tests;

public class PacketDecoderTests
{
    private static DecodedPacket Decode(byte[] packet) => PacketDecoder.Decode(packet);

    private static DecodedPacket Decode(string text) => PacketDecoder.Decode(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void A_real_WSJTX_Logged_ADIF_is_one_QSO_with_its_fields()
    {
        var p = Decode(Packets.Hex(Packets.RealLoggedAdif));

        Assert.Equal(PacketFormat.Wsjtx, p.Format);
        Assert.Equal("WSJT-X", p.Program);
        var q = Assert.Single(p.Qsos);
        Assert.Equal("T3ST", (string?)q["call"]);
        Assert.Equal("N0CLL", (string?)q["station_callsign"]);
        Assert.Equal("T3STR", (string?)q["operator_callsign"]);
        Assert.Equal("2020-10-30T12:08:16Z", (string?)q["time_on"]);
        Assert.Equal("2020-10-30T12:09:16Z", (string?)q["time_off"]);
        Assert.Equal("7075950", (string?)q["freq_hz"]);
        Assert.Equal("40m", (string?)q["band"]);
        Assert.Equal("FT8", (string?)q["mode"]);
        Assert.Null(q["submode"]);
        Assert.Equal("-8", (string?)q["rst_sent"]);
        Assert.Equal("-9", (string?)q["rst_rcvd"]);
        Assert.Equal("JK73", (string?)q["locator"]);
        Assert.Equal("DM79LV", (string?)q["my_locator"]);
        Assert.Equal("5", (string?)q["power_w"]);
        Assert.Equal("Comment", (string?)q["comment"]);
        Assert.Equal("Jess", (string?)q["name"]);
        Assert.Null(q["adif_extra"]);
    }

    [Theory]
    [InlineData(Packets.RealHeartbeat)]
    [InlineData(Packets.RealStatus)]
    [InlineData(Packets.RealQsoLogged)]
    public void A_real_WSJTX_heartbeat_status_or_QSO_Logged_is_known_but_logs_nothing(string hex)
    {
        var p = Decode(Packets.Hex(hex));

        Assert.Equal(PacketFormat.Wsjtx, p.Format);
        Assert.Equal("WSJT-X", p.Program);
        Assert.Empty(p.Qsos);
    }

    [Theory]
    [InlineData(2u)] // Decode
    [InlineData(3u)] // Clear
    [InlineData(6u)] // Close
    [InlineData(10u)] // WSPR decode
    public void Decodes_and_the_other_WSJTX_messages_log_nothing(uint type)
    {
        var p = Decode(Packets.Wsjtx(type, "WSJT-X", "anything"));

        Assert.Equal(PacketFormat.Wsjtx, p.Format);
        Assert.Empty(p.Qsos);
    }

    [Theory]
    [InlineData("JTDX", "JTDX")]
    [InlineData("MSHV", "MSHV")]
    [InlineData("WSJT-X - IC7300", "WSJT-X")]
    [InlineData("wsjtx", "WSJT-X")]
    public void JTDX_MSHV_and_a_named_WSJTX_instance_are_read_with_their_program(string id, string program)
    {
        var p = Decode(Packets.Wsjtx(12, id, Packets.WsjtxAdif(program: id.Split(' ')[0])));

        Assert.Equal(program, p.Program);
        Assert.Equal("K1ABC", (string?)Assert.Single(p.Qsos)["call"]);
    }

    [Fact]
    public void FT4_from_WSJTX_is_kept_as_MFSK_FT4_like_the_app()
    {
        var q = Assert.Single(Decode(Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif(mode: "FT4"))).Qsos);

        Assert.Equal("MFSK", (string?)q["mode"]);
        Assert.Equal("FT4", (string?)q["submode"]);
    }

    [Fact]
    public void MFSK_with_submode_FT4_as_WSJTX_3_writes_it_stays_MFSK_FT4()
    {
        var q = Assert.Single(Decode(Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif(mode: "MFSK", submode: "FT4"))).Qsos);

        Assert.Equal("MFSK", (string?)q["mode"]);
        Assert.Equal("FT4", (string?)q["submode"]);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(11)]
    [InlineData(13)]
    [InlineData(20)]
    public void A_WSJTX_packet_cut_short_is_dropped(int keep)
    {
        var full = Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif());

        var p = Decode(full[..keep]);

        Assert.Null(p.Format);
        Assert.Empty(p.Qsos);
    }

    [Fact]
    public void A_WSJTX_string_longer_than_the_packet_is_dropped()
    {
        var packet = Packets.Wsjtx(12, "WSJT-X", "<call:5>K1ABC <eor>");
        packet[22] = 0x7f; // the length of the ADIF text (after magic, schema, type and the 6-byte Id): far past the end

        Assert.Null(Decode(packet).Format);
    }

    [Fact]
    public void A_Logged_ADIF_without_its_text_is_dropped()
    {
        Assert.Null(Decode(Packets.Wsjtx(12, "WSJT-X", [null])).Format);
    }

    [Fact]
    public void A_WSJTX_logged_ADIF_in_Latin1_keeps_its_accents()
    {
        var packet = Packets.Wsjtx(12, "JTDX", "<call:5>K1ABC <qso_date:8>20261015 <time_on:4>1200 <band:3>20m <mode:3>FT8 <name:6>M#ller <eor>");
        packet[Array.IndexOf(packet, (byte)'#')] = 0xFC;

        Assert.Equal("Müller", (string?)Assert.Single(Decode(packet).Qsos)["name"]);
    }

    [Fact]
    public void A_plain_ADIF_packet_in_Latin1_keeps_its_accents()
    {
        var p = Decode(Encoding.Latin1.GetBytes("<call:5>K1ABC <qso_date:8>20261015 <time_on:4>1200 <band:3>20m <mode:3>FT8 <name:6>Müller <eor>"));

        Assert.Equal("Müller", (string?)Assert.Single(p.Qsos)["name"]);
    }

    [Fact]
    public void F295_a_Fldigi_QSO_is_plain_ADIF_from_program_ADIF()
    {
        var p = Decode(Packets.FldigiQso);

        Assert.Equal(PacketFormat.Adif, p.Format);
        Assert.Equal("ADIF", p.Program);
        var qso = Assert.Single(p.Qsos);
        Assert.Equal("K1ABC", (string?)qso["call"]);
        Assert.Equal("PSK31", (string?)qso["submode"]);
    }

    [Fact]
    public void F295_the_Fldigi_TEST_packet_is_ADIF_with_no_QSO()
    {
        var p = Decode(Packets.FldigiTest);

        Assert.Equal(PacketFormat.Adif, p.Format);
        Assert.Empty(p.Qsos);
    }

    [Fact]
    public void A_real_N1MM_contactinfo_is_one_QSO_with_tens_of_Hz_as_Hz()
    {
        var p = Decode(Packets.N1mmContact());

        Assert.Equal(PacketFormat.N1mm, p.Format);
        Assert.Equal("N1MM", p.Program);
        var q = Assert.Single(p.Qsos);
        Assert.Equal("K1ABC", (string?)q["call"]);
        Assert.Equal("IU0AAA", (string?)q["station_callsign"]);
        Assert.Equal("IU0AAA", (string?)q["operator_callsign"]);
        Assert.Equal("2026-11-28T16:43:38Z", (string?)q["time_on"]);
        Assert.Equal("14025120", (string?)q["freq_hz"]);
        Assert.Null(q["freq_rx_hz"]);
        Assert.Equal("CW", (string?)q["mode"]);
        Assert.Equal("599", (string?)q["rst_sent"]);
        Assert.Equal("5", (string?)q["serial_sent"]);
        Assert.Null(q["serial_rcvd"]);
        Assert.Equal("5", (string?)q["exchange_rcvd"]);
        Assert.Equal("100", (string?)q["power_w"]);
        Assert.Equal("CQWWCW", (string?)q["adif_extra"]!["CONTEST_ID"]);
    }

    [Fact]
    public void A_split_N1MM_contact_keeps_the_receive_frequency()
    {
        var q = Assert.Single(Decode(Packets.N1mmContact(txfreq: "1402512", rxfreq: "1402800")).Qsos);

        Assert.Equal("14025120", (string?)q["freq_hz"]);
        Assert.Equal("14028000", (string?)q["freq_rx_hz"]);
    }

    [Fact]
    public void An_N1MM_contact_without_frequency_takes_its_band()
    {
        var q = Assert.Single(Decode(Packets.N1mmContact(txfreq: "0", rxfreq: "0")).Qsos);

        Assert.Null(q["freq_hz"]);
        Assert.Equal("20M", (string?)q["band"]);
    }

    [Fact]
    public void The_copy_of_another_networked_N1MM_computer_is_not_logged_twice()
    {
        var p = Decode(Packets.N1mmContact(isOriginal: "False"));

        Assert.Equal(PacketFormat.N1mm, p.Format);
        Assert.Empty(p.Qsos);
    }

    [Theory]
    [InlineData("contactreplace")]
    [InlineData("contactdelete")]
    [InlineData("spot")]
    [InlineData("AppInfo")]
    public void N1MM_replace_delete_spot_and_app_info_log_nothing(string root)
    {
        var p = Decode(Packets.N1mmContact().Replace("contactinfo>", root + ">", StringComparison.Ordinal));

        Assert.Equal(PacketFormat.N1mm, p.Format);
        Assert.Empty(p.Qsos);
    }

    [Fact]
    public void N1MM_RadioInfo_logs_nothing()
    {
        var p = Decode(Packets.N1mmRadioInfo);

        Assert.Equal(PacketFormat.N1mm, p.Format);
        Assert.Empty(p.Qsos);
    }

    [Fact]
    public void XML_with_a_DTD_is_dropped_unread_no_external_entity()
    {
        const string xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE contactinfo [<!ENTITY x SYSTEM "file:///etc/passwd">]>
            <contactinfo><call>&x;</call><mycall>IU0AAA</mycall></contactinfo>
            """;

        var p = Decode(xxe);

        Assert.Null(p.Format);
    }

    [Fact]
    public void Broken_XML_is_dropped()
    {
        Assert.Null(Decode("<?xml version=\"1.0\"?><contactinfo><call>K1ABC</call>").Format);
    }

    [Fact]
    public void Plain_ADIF_from_GridTracker_is_one_QSO_named_by_its_PROGRAMID()
    {
        var p = Decode(Packets.PlainAdif);

        Assert.Equal(PacketFormat.Adif, p.Format);
        Assert.Equal("GridTracker", p.Program);
        var q = Assert.Single(p.Qsos);
        Assert.Equal("K1ABC", (string?)q["call"]);
        Assert.Equal("MFSK", (string?)q["mode"]);
        Assert.Equal("FT4", (string?)q["submode"]);
        Assert.Equal("14080500", (string?)q["freq_hz"]);
        Assert.Equal("2026-12-09T20:30:15Z", (string?)q["time_on"]);
    }

    [Fact]
    public void Plain_ADIF_without_PROGRAMID_is_named_ADIF()
    {
        var p = Decode("<CALL:5>K1ABC<QSO_DATE:8>20261209<TIME_ON:4>2030<BAND:3>20M<MODE:2>CW<EOR>");

        Assert.Equal("ADIF", p.Program);
        Assert.Equal("2026-12-09T20:30:00Z", (string?)Assert.Single(p.Qsos)["time_on"]);
    }

    [Fact]
    public void ADIF_with_several_records_is_several_QSO()
    {
        var p = Decode("header text <eoh> <call:5>K1ABC <band:3>20m <eor> <call:5>K2DEF <band:3>40m <eor> <call:5>K3GHI <band:3>15m");

        Assert.Equal(["K1ABC", "K2DEF"], p.Qsos.Select(q => (string?)q["call"]));
    }

    [Fact]
    public void JS8Call_LOG_QSO_is_one_QSO_and_its_other_messages_log_nothing()
    {
        var log = Decode(Packets.Js8LogQso);
        var activity = Decode(Packets.Js8Activity);

        Assert.Equal("JS8Call", log.Program);
        var q = Assert.Single(log.Qsos);
        Assert.Equal("MFSK", (string?)q["mode"]);
        Assert.Equal("JS8", (string?)q["submode"]);
        Assert.Equal("7079000", (string?)q["freq_hz"]);
        Assert.Equal(PacketFormat.Adif, activity.Format);
        Assert.Empty(activity.Qsos);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("GET / HTTP/1.1\r\nHost: x\r\n\r\n")]
    [InlineData("{not json")]
    [InlineData("<html><body>")]
    public void Anything_else_is_dropped(string text)
    {
        var p = Decode(text);

        Assert.Null(p.Format);
        Assert.Empty(p.Qsos);
    }

    [Fact]
    public void Random_bytes_are_dropped()
    {
        var random = new Random(261);
        for (var i = 0; i < 2000; i++)
        {
            var bytes = new byte[random.Next(0, 600)];
            random.NextBytes(bytes);
            if (i % 2 == 0 && bytes.Length >= 4) Packets.Hex("adbccbda").CopyTo(bytes, 0); // half with the WSJT-X magic

            var p = Decode(bytes);

            Assert.Empty(p.Qsos);
        }
    }

    [Fact]
    public void A_packet_over_16_KB_is_dropped_unread()
    {
        var huge = Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif() + new string(' ', PacketDecoder.MaxPacketBytes));

        Assert.Equal("too_big", Decode(huge).Ignored);
    }

    [Fact]
    public void A_program_name_is_one_of_the_known_programs_or_Other()
    {
        Assert.Equal("WSJT-X", Decode(Packets.Wsjtx(12, "WSJT\u0001X\n" + new string('A', 100), Packets.WsjtxAdif())).Program);
        Assert.Equal("Other", Decode(Packets.Wsjtx(12, Guid.NewGuid().ToString(), Packets.WsjtxAdif())).Program);
        Assert.Equal("Other", Decode(Packets.Wsjtx(12, "\u0001\u0002x", Packets.WsjtxAdif())).Program);
        Assert.Equal("Log4OM", PacketDecoder.Program("Log4OM 2"));
    }
}
