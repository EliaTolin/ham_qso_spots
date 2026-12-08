using System.Text.Json;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Spots;

/// <summary>F247: what the palette finds by callsign, frequency or reference.</summary>
public class SpotSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static Spot Spot(
        string call = "K1ABC",
        double khz = 14285,
        string mode = "USB",
        double minutesAgo = 1,
        SpotProgram program = SpotProgram.Dx,
        long seq = 1,
        bool qrt = false,
        string? comment = null,
        string? reference = null,
        string? band = "20m",
        string? key = null) => new()
        {
            Program = program,
            SpotKey = key ?? $"{call}_{program}_{khz}_{minutesAgo}",
            Callsign = call,
            FrequencyKhz = khz,
            Mode = mode,
            SpotTime = Now.AddMinutes(-minutesAgo),
            Feeds = ["DXFun"],
            Seq = seq,
            Qrt = qrt,
            Comment = comment,
            Reference = reference,
            Band = band,
        };

    private static string[] Calls(IEnumerable<Spot> spots) => [.. spots.Select(s => s.Callsign)];

    // ---- the callsign written ----

    [Theory]
    [InlineData("IU4V", "IU4V")]
    [InlineData("iu4v", "IU4V")]
    [InlineData(" IU4VRB ", "IU4VRB")]
    [InlineData("EA8/IU4VRB/P", "IU4VRB")]
    [InlineData("EA8/", "EA8")]
    public void The_callsign_written_is_searched_by_its_base(string written, string prefix) =>
        Assert.Equal(prefix, SpotSearch.CallPrefix(written));

    [Theory]
    [InlineData("")]
    [InlineData("IU")]
    [InlineData("I/")]
    [InlineData("I/P")]
    [InlineData("K/QRP")]
    [InlineData("IU/P")]
    [InlineData("IU4%")]
    [InlineData("IU4_")]
    [InlineData("IU 4V")]
    [InlineData("///")]
    [InlineData("IU4VRBIU4VRBIU4VRBIU4")]
    public void A_callsign_too_short_too_long_or_with_other_characters_is_not_searched(string written) =>
        Assert.Null(SpotSearch.CallPrefix(written));

    [Fact]
    public void A_partial_callsign_finds_every_station_whose_base_starts_with_it()
    {
        var found = SpotSearch.ByCall("IU4V", [Spot("IU4VRB"), Spot("EA8/IU4VXX/P", minutesAgo: 2), Spot("IU4ABC"), Spot("K1IU4V")], Now);

        Assert.Equal(["IU4VRB", "EA8/IU4VXX/P"], Calls(found));
    }

    [Fact]
    public void The_same_base_callsign_comes_first_then_the_newest()
    {
        var found = SpotSearch.ByCall("IU4VRB", [Spot("IU4VRBX", minutesAgo: 1), Spot("IU4VRB/P", minutesAgo: 30), Spot("IU4VRB", minutesAgo: 60)], Now);

        Assert.Equal(["IU4VRB/P", "IU4VRB", "IU4VRBX"], Calls(found));
    }

    [Fact]
    public void One_row_per_callsign_and_program_the_most_recent()
    {
        var found = SpotSearch.ByCall("IU4VRB",
        [
            Spot("IU4VRB", khz: 7032, minutesAgo: 50, seq: 1),
            Spot("IU4VRB", khz: 14205, minutesAgo: 5, seq: 2),
            Spot("IU4VRB", khz: 7032, minutesAgo: 10, program: SpotProgram.Sota, reference: "I/ER-123"),
            Spot("IU4VRB", khz: 14025, mode: "CW", minutesAgo: 3, program: SpotProgram.Rbn),
        ], Now);

        Assert.Equal([(SpotProgram.Rbn, 14025.0), (SpotProgram.Dx, 14205.0), (SpotProgram.Sota, 7032.0)], found.Select(s => (s.Program, s.FrequencyKhz)));
    }

    [Fact]
    public void A_callsign_search_keeps_the_QRT_spots_the_detail_shows_them_as_QRT()
    {
        var found = SpotSearch.ByCall("IU4VRB", [Spot("IU4VRB", program: SpotProgram.Sota, qrt: true)], Now);

        Assert.Single(found);
    }

    [Fact]
    public void A_callsign_search_looks_back_24_hours_and_5_minutes_ahead()
    {
        var found = SpotSearch.ByCall("IU4VRB",
        [
            Spot("IU4VRB", minutesAgo: 24 * 60, program: SpotProgram.Dx),
            Spot("IU4VRB", minutesAgo: 24 * 60 + 1, program: SpotProgram.Pota),
            Spot("IU4VRB", minutesAgo: -5, program: SpotProgram.Sota),
            Spot("IU4VRB", minutesAgo: -6, program: SpotProgram.Wwff),
        ], Now);

        Assert.Equal([SpotProgram.Sota, SpotProgram.Dx], found.Select(s => s.Program));
    }

    [Fact]
    public void A_callsign_search_gives_at_most_20_rows()
    {
        var spots = Enumerable.Range(0, 30).Select(i => Spot($"IU4V{(char)('A' + (i % 26))}{i}", minutesAgo: i));

        var found = SpotSearch.ByCall("IU4V", spots, Now);

        Assert.Equal(20, found.Count);
        Assert.Equal("IU4VA0", found[0].Callsign);
    }

    [Fact]
    public void A_callsign_not_valid_finds_nothing()
    {
        Assert.Empty(SpotSearch.ByCall("IU", [Spot("IU4VRB")], Now));
    }

    // ---- the frequency written ----

    private static JsonElement[] Cases(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "on_frequency_cases.json")));
        return [.. doc.RootElement.GetProperty(name).EnumerateArray().Select(c => c.Clone())];
    }

    public static TheoryData<double, double, string, bool> SharedOnFrequency()
    {
        var data = new TheoryData<double, double, string, bool>();
        foreach (var c in Cases("on_frequency"))
        {
            data.Add(c.GetProperty("khz").GetDouble(), c.GetProperty("spot_khz").GetDouble(), c.GetProperty("mode").GetString()!, c.GetProperty("on_frequency").GetBoolean());
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SharedOnFrequency))]
    public void A_spot_is_on_frequency_with_the_same_tolerances_and_calling_dials_as_F88(double khz, double spotKhz, string mode, bool onFrequency) =>
        Assert.Equal(onFrequency, SpotSearch.OnFrequency(khz, [Spot(khz: spotKhz, mode: mode)], Now).Count == 1);

    [Fact]
    public void The_spots_on_a_frequency_look_back_30_minutes_and_5_ahead()
    {
        var found = SpotSearch.OnFrequency(14285,
        [
            Spot("OLD", minutesAgo: 30),
            Spot("TOO_OLD", minutesAgo: 30.02),
            Spot("AHEAD", minutesAgo: -5),
            Spot("TOO_FAR_AHEAD", minutesAgo: -5.02),
        ], Now);

        Assert.Equal(["AHEAD", "OLD"], Calls(found));
    }

    [Fact]
    public void QRT_is_left_out_on_a_frequency_from_the_source_or_from_the_comment()
    {
        var found = SpotSearch.OnFrequency(14285, [Spot("SOURCE", qrt: true), Spot("COMMENT", comment: "QRT 73"), Spot("ON_AIR", minutesAgo: 9)], Now);

        Assert.Equal(["ON_AIR"], Calls(found));
    }

    [Fact]
    public void RBN_spots_are_found_on_a_frequency_after_the_cluster_ones_of_the_same_minute()
    {
        var found = SpotSearch.OnFrequency(14025,
        [
            Spot("JA1RBN", khz: 14025, mode: "CW", program: SpotProgram.Rbn, minutesAgo: 2),
            Spot("OH2BH", khz: 14025.4, mode: "CW", minutesAgo: 2),
            Spot("K1OLD", khz: 14025, mode: "CW", minutesAgo: 8),
        ], Now);

        Assert.Equal(["OH2BH", "JA1RBN", "K1OLD"], Calls(found));
    }

    [Fact]
    public void On_a_frequency_the_newest_first_then_the_nearest_in_the_same_minute()
    {
        var found = SpotSearch.OnFrequency(14285,
        [
            Spot("FAR", khz: 14286, minutesAgo: 3),
            Spot("NEAR", khz: 14285, minutesAgo: 3),
            Spot("NEWEST", khz: 14286.4, minutesAgo: 1),
        ], Now);

        Assert.Equal(["NEWEST", "NEAR", "FAR"], Calls(found));
    }

    [Fact]
    public void On_a_frequency_one_row_per_station_the_most_recent()
    {
        var found = SpotSearch.OnFrequency(14074,
        [
            Spot("JA1ABC", khz: 14075.2, mode: "FT8", minutesAgo: 12),
            Spot("JA1ABC", khz: 14075.9, mode: "FT8", minutesAgo: 4, program: SpotProgram.Rbn),
            Spot("K8RLE", khz: 14074.8, mode: "FT8", minutesAgo: 6, program: SpotProgram.Pota),
        ], Now);

        Assert.Equal([("JA1ABC", SpotProgram.Rbn), ("K8RLE", SpotProgram.Pota)], found.Select(s => (s.Callsign, s.Program)));
    }

    [Fact]
    public void A_station_whose_latest_spot_on_the_frequency_is_QRT_is_left_out()
    {
        var found = SpotSearch.OnFrequency(14285, [Spot("K1ABC", minutesAgo: 1, comment: "QRT"), Spot("K1ABC", minutesAgo: 9)], Now);

        Assert.Empty(found);
    }

    [Fact]
    public void On_a_frequency_at_most_10_rows()
    {
        var found = SpotSearch.OnFrequency(14285, Enumerable.Range(0, 15).Select(i => Spot($"K{i}ABC", minutesAgo: i)), Now);

        Assert.Equal(10, found.Count);
    }

    [Fact]
    public void A_spot_off_the_frequency_is_not_found()
    {
        Assert.Empty(SpotSearch.OnFrequency(14285, [Spot(khz: 14290)], Now));
    }

    // ---- the reference written ----

    [Theory]
    [InlineData("US-1234", true)]
    [InlineData("it-0123", true)]
    [InlineData("I/LO-001", true)]
    [InlineData("W4C/CM-001", true)]
    [InlineData("IFF-0123", true)]
    [InlineData("US1234", false)]
    [InlineData("IU4VRB", false)]
    [InlineData("", false)]
    [InlineData("US-12%", false)]
    public void A_reference_is_one_of_POTA_SOTA_or_WWFF_as_the_app_says(string written, bool valid) =>
        Assert.Equal(valid, SpotSearch.IsReference(written));

    [Fact]
    public void The_spots_of_a_reference_one_per_band_the_most_recent_and_a_band_gone_QRT_is_left_out()
    {
        var found = SpotSearch.OfReference("US-1234",
        [
            Spot("K8RLE", khz: 14285, minutesAgo: 30, program: SpotProgram.Pota, reference: "US-1234", band: "20m"),
            Spot("K8RLE", khz: 14290, minutesAgo: 10, program: SpotProgram.Pota, reference: "US-1234", band: "20m"),
            Spot("K8RLE", khz: 7150, minutesAgo: 5, program: SpotProgram.Pota, reference: "US-1234", band: "40m", qrt: true),
            Spot("K8RLE", khz: 7155, minutesAgo: 60, program: SpotProgram.Pota, reference: "US-1234", band: "40m", comment: "on 40"),
            Spot("N0ONE", khz: 10110, minutesAgo: 1, program: SpotProgram.Pota, reference: "US-9999", band: "30m"),
            Spot("DXER", khz: 18100, minutesAgo: 1, program: SpotProgram.Dx, reference: "US-1234", band: "17m"),
        ], Now);

        Assert.Equal([14290.0], found.Select(s => s.FrequencyKhz));
    }

    [Fact]
    public void A_reference_is_found_in_any_case_and_over_24_hours()
    {
        var found = SpotSearch.OfReference("i/lo-001",
        [
            Spot("IU4VRB", program: SpotProgram.Sota, reference: "I/LO-001", minutesAgo: 24 * 60, band: "40m"),
            Spot("IU4VRB", program: SpotProgram.Sota, reference: "I/LO-001", minutesAgo: 24 * 60 + 1, band: "20m"),
        ], Now);

        Assert.Equal(["40m"], found.Select(s => s.Band));
    }

    [Fact]
    public void The_spots_of_a_reference_at_most_10()
    {
        var bands = Enumerable.Range(0, 12).Select(i => Spot("K8RLE", program: SpotProgram.Wwff, reference: "KFF-1234", band: $"b{i}", minutesAgo: i));

        Assert.Equal(10, SpotSearch.OfReference("KFF-1234", bands, Now).Count);
    }
}
