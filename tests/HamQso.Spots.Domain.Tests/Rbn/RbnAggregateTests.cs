using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Rbn;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Rbn;

public class RbnAggregateTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 3, 14, 32, 0, TimeSpan.Zero);

    private static RbnSpot Heard(string skimmer, string call = "JA1XYZ", double khz = 14025.0, int snr = 17, string mode = "CW", int speed = 26, string unit = "WPM", string kind = "CQ") =>
        new(skimmer, call, khz, mode, snr, speed, unit, kind, "1432Z");

    [Fact]
    public void A_station_heard_by_one_skimmer_is_not_a_spot()
    {
        var rbn = new RbnAggregate();

        rbn.Add(Heard("DK8NE"), At);

        Assert.Empty(rbn.Drain(At.AddMinutes(1)));
    }

    [Fact]
    public void Two_skimmers_make_one_RBN_spot_with_the_skimmers_as_spotters_the_best_SNR_first()
    {
        var rbn = new RbnAggregate();

        rbn.Add(Heard("DK8NE", snr: 12), At);
        rbn.Add(Heard("W3LPL", snr: 24, khz: 14025.1), At.AddSeconds(20));

        var spot = Assert.Single(rbn.Drain(At.AddMinutes(1)));
        Assert.Equal(SpotProgram.Rbn, spot.Program);
        Assert.Equal(("JA1XYZ", 14025.1, "CW", ModeSource.Reported), (spot.Callsign, spot.FrequencyKhz, spot.Mode, spot.ModeSource));
        Assert.Equal(["RBN"], spot.Feeds);
        Assert.Equal(["W3LPL-#", "DK8NE-#"], spot.Spotters);
        Assert.Equal([new SkimmerHeard("W3LPL", 24, "NA"), new SkimmerHeard("DK8NE", 12, "EU")], spot.Skimmers);
        Assert.Equal((26, "WPM"), (spot.Speed, spot.SpeedUnit));
        Assert.Equal(At.AddSeconds(20), spot.SpotTime);
    }

    [Fact]
    public void A_skimmer_heard_again_keeps_its_best_SNR_and_is_counted_once()
    {
        var rbn = new RbnAggregate();
        rbn.Add(Heard("DK8NE", snr: 30), At);
        rbn.Add(Heard("W3LPL", snr: 10), At);
        rbn.Add(Heard("DK8NE", snr: 5), At.AddSeconds(30));

        var spot = Assert.Single(rbn.Drain(At.AddMinutes(1)));

        Assert.Equal([new SkimmerHeard("DK8NE", 30, "EU"), new SkimmerHeard("W3LPL", 10, "NA")], spot.Skimmers);
    }

    [Theory]
    [InlineData("BEACON", "CW")]
    [InlineData("NCDXF B", "CW")]
    [InlineData("CQ", "FT8")]
    [InlineData("CQ", "PSK31")]
    public void Only_CQ_in_CW_or_RTTY_counts(string kind, string mode)
    {
        var rbn = new RbnAggregate();

        rbn.Add(Heard("DK8NE", kind: kind, mode: mode), At);
        rbn.Add(Heard("W3LPL", kind: kind, mode: mode), At);

        Assert.Empty(rbn.Drain(At.AddMinutes(1)));
    }

    [Fact]
    public void RTTY_keeps_its_speed_in_bauds()
    {
        var rbn = new RbnAggregate();

        rbn.Add(Heard("DK8NE", call: "ZS6ABC", khz: 14083.0, mode: "RTTY", speed: 45, unit: "BPS"), At);
        rbn.Add(Heard("W3LPL", call: "ZS6ABC", khz: 14083.0, mode: "RTTY", speed: 45, unit: "BPS"), At);

        var spot = Assert.Single(rbn.Drain(At.AddMinutes(1)));
        Assert.Equal(("RTTY", 45, "BPS"), (spot.Mode, spot.Speed, spot.SpeedUnit));
    }

    [Fact]
    public void A_frequency_outside_the_amateur_bands_is_ignored()
    {
        var rbn = new RbnAggregate();

        rbn.Add(Heard("DK8NE", khz: 14500.0), At);
        rbn.Add(Heard("W3LPL", khz: 14500.0), At);

        Assert.Empty(rbn.Drain(At.AddMinutes(1)));
    }

    [Fact]
    public void A_spot_comes_out_again_only_when_it_changed_and_keeps_its_key()
    {
        var rbn = new RbnAggregate();
        rbn.Add(Heard("DK8NE"), At);
        rbn.Add(Heard("W3LPL"), At);
        var first = Assert.Single(rbn.Drain(At.AddMinutes(1)));

        Assert.Empty(rbn.Drain(At.AddMinutes(2)));

        rbn.Add(Heard("JA1KIX"), At.AddMinutes(2));
        var again = Assert.Single(rbn.Drain(At.AddMinutes(3)));
        Assert.Equal(first.SpotKey, again.SpotKey);
        Assert.Equal(3, again.Spotters.Count);
        Assert.Equal(At.AddMinutes(2), again.SpotTime);
    }

    [Fact]
    public void Silence_longer_than_the_window_ends_the_episode_and_the_next_CQ_is_a_new_spot()
    {
        var rbn = new RbnAggregate();
        rbn.Add(Heard("DK8NE"), At);
        rbn.Add(Heard("W3LPL"), At);
        var first = Assert.Single(rbn.Drain(At.AddMinutes(1)));

        var later = At + RbnAggregate.Window + TimeSpan.FromMinutes(1);
        rbn.Add(Heard("DK8NE"), later);
        Assert.Empty(rbn.Drain(later));

        rbn.Add(Heard("W3LPL"), later);
        var next = Assert.Single(rbn.Drain(later.AddMinutes(1)));
        Assert.NotEqual(first.SpotKey, next.SpotKey);
    }

    [Fact]
    public void Two_stations_or_two_frequencies_are_two_spots()
    {
        var rbn = new RbnAggregate();
        foreach (var skimmer in new[] { "DK8NE", "W3LPL" })
        {
            rbn.Add(Heard(skimmer, call: "JA1XYZ", khz: 14025.0), At);
            rbn.Add(Heard(skimmer, call: "JA1XYZ", khz: 7012.5), At);
            rbn.Add(Heard(skimmer, call: "OH2BH", khz: 14025.0), At);
        }

        Assert.Equal(3, rbn.Drain(At.AddMinutes(1)).Count);
    }

    [Fact]
    public void A_skimmer_heard_with_its_hash_is_a_skimmer_spotter()
    {
        Assert.True(RbnSpotLine.IsSkimmer("DK8NE-#"));
        Assert.True(RbnSpotLine.IsSkimmer("KM3T-2-#"));
        Assert.False(RbnSpotLine.IsSkimmer("IK2ABC"));
        Assert.Equal("DK8NE-#", RbnSpotLine.SkimmerSpotter("DK8NE"));
    }
}
