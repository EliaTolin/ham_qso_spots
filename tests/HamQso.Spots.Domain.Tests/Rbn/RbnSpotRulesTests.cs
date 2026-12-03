using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Rbn;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Rbn;

/// <summary>F183: an aggregated RBN spot through the rules every spot goes through.</summary>
public class RbnSpotRulesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 3, 14, 32, 0, TimeSpan.Zero);

    private static Spot Rbn(string mode = "CW", double khz = 14025.1, int seconds = 0, params string[] skimmers) => new()
    {
        Program = SpotProgram.Rbn,
        SpotKey = "JA1XYZ_14025_20261203143200",
        Callsign = "JA1XYZ",
        FrequencyKhz = khz,
        SpotTime = At.AddSeconds(seconds),
        Feeds = [RbnAggregate.Feed],
        Spotters = (skimmers.Length == 0 ? ["DK8NE", "W3LPL"] : skimmers).Select(RbnSpotLine.SkimmerSpotter).ToArray(),
        Mode = mode,
        ModeSource = ModeSource.Reported,
    };

    [Fact]
    public void Enrichment_keeps_the_episode_key_and_files_CW_under_CW_and_RTTY_under_digital()
    {
        var cw = SpotEnrichment.Enrich(Rbn());
        var rtty = SpotEnrichment.Enrich(Rbn(mode: "RTTY", khz: 14083));

        Assert.Equal(("JA1XYZ_14025_20261203143200", "20m", ModeCategory.Cw), (cw.SpotKey, cw.Band, cw.ModeCategory));
        Assert.Equal(ModeCategory.Digital, rtty.ModeCategory);
        Assert.Equal("AS", cw.Continent);
    }

    [Theory]
    [InlineData("CW", 14025.1, "spots/rbn/20m/cw")]
    [InlineData("RTTY", 7045.0, "spots/rbn/40m/digital")]
    public void An_RBN_spot_goes_on_its_own_topic_by_band_and_mode(string mode, double khz, string topic) =>
        Assert.Equal(topic, SpotTopics.Of(SpotEnrichment.Enrich(Rbn(mode, khz))));

    [Fact]
    public void An_RBN_spot_is_remembered_twice_the_window_like_a_DX_spot()
    {
        Assert.Equal(2 * DuplicateRule.Window, DuplicateRule.MemoryOf(SpotProgram.Rbn));
    }

    [Fact]
    public void A_new_snapshot_of_the_episode_replaces_the_old_one_even_at_the_same_time()
    {
        var first = Rbn();
        var more = Rbn(skimmers: ["DK8NE", "W3LPL", "JA1KIX"]);

        Assert.True(DuplicateRule.IsDuplicate(first, more));
        Assert.Equal(more.Spotters, DuplicateRule.Merge(first, more).Spotters);
    }

    [Fact]
    public void An_older_snapshot_never_replaces_the_newer_one()
    {
        var newer = Rbn(seconds: 60, skimmers: ["DK8NE", "W3LPL", "JA1KIX"]);

        Assert.Equal(newer, DuplicateRule.Merge(newer, Rbn()));
    }
}
