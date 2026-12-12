using System.Buffers.Binary;
using System.Text;

namespace HamQso.UdpIngest.Tests;

/// <summary>
/// Packets as the programs send them. The WSJT-X ones are real captures of WSJT-X 2.2.2 (the tests of wsjtx-go,
/// Apache 2.0, as in ham_qso_flutter f261-wsjtx-udp), with a fake station callsign of the same length.
/// </summary>
internal static class Packets
{
    public const string RealHeartbeat =
        "adbccbda00000002000000000000000657534a542d580000000300000005322e322e32" +
        "00000006306439623936";

    public const string RealStatus =
        "adbccbda00000002000000010000000657534a542d5800000000006bf0d00000000346" +
        "5438ffffffff000000032d313500000003465438000000000003730000079e00000005" +
        "4e30434c4c00000006444d37394c56ffffffff00ffffffff0000ffffffffffffffff00" +
        "00000744656661756c7400000000";

    /// <summary>Type 5, "QSO Logged": the same QSO as type 12 in fields; ignored (type 12 carries it).</summary>
    public const string RealQsoLogged =
        "adbccbda00000002000000050000000657534a542d5800000000002586110277ac4801" +
        "0000000454335354000000044a4b373300000000006bf86e0000000346543800000002" +
        "2d33000000022d37000000013500000007436f6d6d656e74000000034a6f6500000000" +
        "002586110276c1e801000000055433535452000000054e30434c4c00000006444d3739" +
        "4c5600000002314200000002314400000003494f4e";

    /// <summary>Type 12, "Logged ADIF": T3ST on 40m FT8, 2020-10-30 12:08:16, station N0CLL.</summary>
    public const string RealLoggedAdif =
        "adbccbda000000020000000c0000000657534a542d580000015c0a3c616469665f7665" +
        "723a353e332e312e300a3c70726f6772616d69643a363e57534a542d580a3c454f483e" +
        "0a3c63616c6c3a343e54335354203c677269647371756172653a343e4a4b3733203c6d" +
        "6f64653a333e465438203c7273745f73656e743a323e2d38203c7273745f726376643a" +
        "323e2d39203c71736f5f646174653a383e3230323031303330203c74696d655f6f6e3a" +
        "363e313230383136203c71736f5f646174655f6f66663a383e3230323031303330203c" +
        "74696d655f6f66663a363e313230393136203c62616e643a333e34306d203c66726571" +
        "3a383e372e303735393530203c73746174696f6e5f63616c6c7369676e3a353e4e3043" +
        "4c4c203c6d795f677269647371756172653a363e444d37394c56203c74785f7077723a" +
        "313e35203c636f6d6d656e743a373e436f6d6d656e74203c6e616d653a343e4a657373" +
        "203c6f70657261746f723a353e5433535452203c454f523e";

    public static byte[] Hex(string hex) => Convert.FromHexString(hex);

    /// <summary>A WSJT-X message (schema 3, as WSJT-X 2.x/3.x, JTDX and MSHV write it): header and utf8 fields.</summary>
    public static byte[] Wsjtx(uint type, string id, params string?[] fields)
    {
        var b = new List<byte>();
        void U32(uint v)
        {
            var x = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(x, v);
            b.AddRange(x);
        }
        void Utf8(string? s)
        {
            if (s is null)
            {
                U32(uint.MaxValue);
                return;
            }
            var bytes = Encoding.UTF8.GetBytes(s);
            U32((uint)bytes.Length);
            b.AddRange(bytes);
        }
        U32(0xADBCCBDA);
        U32(3);
        U32(type);
        Utf8(id);
        foreach (var f in fields) Utf8(f);
        return [.. b];
    }

    /// <summary>The ADIF of a QSO as WSJT-X 2.x/3.x writes it in Logged ADIF (lengths in UTF-8 bytes).</summary>
    public static string WsjtxAdif(string call = "K1ABC", string station = "IU0AAA", string mode = "FT8", string? submode = null,
        string date = "20261209", string timeOn = "101530", string freq = "14.075123", string band = "20m", string program = "WSJT-X")
    {
        static string F(string name, string v) => $"<{name}:{Encoding.UTF8.GetByteCount(v)}>{v} ";
        return $"\n<adif_ver:5>3.1.0\n<programid:{program.Length}>{program}\n<EOH>\n" +
               F("call", call) + F("gridsquare", "FN42") + F("mode", mode) + (submode is null ? "" : F("submode", submode)) +
               F("rst_sent", "-08") + F("rst_rcvd", "-12") + F("qso_date", date) + F("time_on", timeOn) +
               F("qso_date_off", date) + F("time_off", "101615") + F("band", band) + F("freq", freq) +
               F("station_callsign", station) + F("my_gridsquare", "JN55") + F("tx_pwr", "50") + "<EOR>";
    }

    /// <summary>N1MM Logger+ contactinfo (the layout of its UDP broadcast documentation), example callsigns.</summary>
    public static string N1mmContact(string call = "K1ABC", string mycall = "IU0AAA", string isOriginal = "True", string txfreq = "1402512", string rxfreq = "1402512") =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <contactinfo>
        	<app>N1MM</app>
        	<contestname>CQWWCW</contestname>
        	<contestnr>73</contestnr>
        	<timestamp>2026-11-28 16:43:38</timestamp>
        	<mycall>{mycall}</mycall>
        	<band>14</band>
        	<rxfreq>{rxfreq}</rxfreq>
        	<txfreq>{txfreq}</txfreq>
        	<operator>IU0AAA</operator>
        	<mode>CW</mode>
        	<call>{call}</call>
        	<countryprefix>K</countryprefix>
        	<wpxprefix>K1</wpxprefix>
        	<stationprefix>IU0AAA</stationprefix>
        	<continent>NA</continent>
        	<snt>599</snt>
        	<sntnr>5</sntnr>
        	<rcv>599</rcv>
        	<rcvnr>0</rcvnr>
        	<gridsquare></gridsquare>
        	<exchange1>5</exchange1>
        	<section></section>
        	<comment></comment>
        	<qth></qth>
        	<name></name>
        	<power>100</power>
        	<misctext></misctext>
        	<zone>5</zone>
        	<prec></prec>
        	<ck>0</ck>
        	<ismultiplier1>1</ismultiplier1>
        	<ismultiplier2>0</ismultiplier2>
        	<ismultiplier3>0</ismultiplier3>
        	<points>3</points>
        	<radionr>1</radionr>
        	<run1run2>1</run1run2>
        	<RoverLocation></RoverLocation>
        	<RadioInterfaced>1</RadioInterfaced>
        	<NetworkedCompNr>0</NetworkedCompNr>
        	<IsOriginal>{isOriginal}</IsOriginal>
        	<NetBiosName></NetBiosName>
        	<IsRunQSO>1</IsRunQSO>
        	<StationName>CONTEST-PC</StationName>
        	<ID>f9ffac4fcd3e479ca86e137df1338531</ID>
        	<IsClaimedQso>1</IsClaimedQso>
        </contactinfo>
        """;

    public const string N1mmRadioInfo = """
        <?xml version="1.0" encoding="utf-8"?>
        <RadioInfo>
        	<app>N1MM</app>
        	<StationName>CONTEST-PC</StationName>
        	<RadioNr>1</RadioNr>
        	<Freq>1402100</Freq>
        	<TXFreq>1402100</TXFreq>
        	<Mode>CW</Mode>
        	<OpCall>IU0AAA</OpCall>
        	<IsRunning>False</IsRunning>
        	<FocusEntry>00000</FocusEntry>
        	<Antenna>1</Antenna>
        	<Rotors>tribander</Rotors>
        	<FocusRadioNr>1</FocusRadioNr>
        	<IsStereo>False</IsStereo>
        	<ActiveRadioNr>1</ActiveRadioNr>
        </RadioInfo>
        """;

    /// <summary>GridTracker / JTAlert "send logged QSO as ADIF" (plain ADIF text, no header).</summary>
    public const string PlainAdif =
        "<call:5>K1ABC <gridsquare:4>FN42 <mode:3>FT4 <rst_sent:3>-10 <rst_rcvd:3>-05 <qso_date:8>20261209 " +
        "<time_on:6>203015 <qso_date_off:8>20261209 <time_off:6>203100 <band:3>20m <freq:9>14.080500 " +
        "<station_callsign:6>IU0AAA <my_gridsquare:6>JN55AA <tx_pwr:2>40 <programid:11>GridTracker <eor>";

    /// <summary>F295: Fldigi 4.2.06+ "Broadcast UDP ADIF record" (Logging/Cloud-UDP): plain ADIF without PROGRAMID,
    /// TIME_ON of 4 digits and TIME_OFF equal to it, as logger.cxx writes it.</summary>
    public const string FldigiQso =
        "<QSO_DATE:8>20261212<TIME_ON:4>1830<QSO_DATE_OFF:8>20261212<TIME_OFF:4>1830<CALL:5>K1ABC<FREQ:8>14.07050" +
        "<MODE:3>PSK<SUBMODE:5>PSK31<RST_SENT:3>599<RST_RCVD:3>599<BAND:3>20m<STATION_CALLSIGN:6>IU0AAA<EOR>";

    /// <summary>F295: the packet of Fldigi's TEST button: a header with the station callsign, no QSO.</summary>
    public const string FldigiTest = "<FLDIGI_TEST:4>TEST<STATION_CALLSIGN:6>IU0AAA<EOR>";

    /// <summary>JS8Call UDP API: LOG.QSO with the ADIF of the QSO in value.</summary>
    public const string Js8LogQso =
        """{"params":{"_ID":-1},"type":"LOG.QSO","value":"<call:5>K1ABC <gridsquare:4>FN42 <mode:4>MFSK <submode:3>JS8 <rst_sent:3>-10 <rst_rcvd:3>-11 <qso_date:8>20261209 <time_on:6>211500 <qso_date_off:8>20261209 <time_off:6>211700 <band:3>40m <freq:8>7.079000 <station_callsign:6>IU0AAA <my_gridsquare:4>JN55 <eor>"}""";

    public const string Js8Activity =
        """{"params":{"DIAL":7078000,"FREQ":7079500,"OFFSET":1500,"SNR":-12,"SPEED":0,"TDRIFT":0.5,"UTC":1765314900000},"type":"RX.ACTIVITY","value":"K1ABC: IU0AAA SNR -12"}""";
}
