using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Spots;

public class SpotEnrichmentTests
{
    /// <summary>
    /// B648: with the entity read from the prefix alone (before B644) "0CO" and "1MA" had none, so no band plan and no
    /// mode: a voice spot of theirs was missing with «Fonia» on.
    /// </summary>
    [Theory]
    [InlineData("W1AW/0CO", 14312)]
    [InlineData("W1AW/1MA", 14275)]
    [InlineData("W1AW/9WI", 7212)]
    public void A_station_known_only_by_its_whole_callsign_gets_the_mode_of_its_band_plan(string call, double khz)
    {
        var spot = SpotEnrichment.Enrich(new Spot
        {
            Program = SpotProgram.Dx,
            SpotKey = call,
            Callsign = call,
            FrequencyKhz = khz,
            SpotTime = DateTimeOffset.UnixEpoch,
            Feeds = ["DXFun"],
            Spotters = ["IK2ABC"],
        });

        Assert.Equal(291, spot.Dxcc);
        Assert.Equal(ModeCategory.Phone, spot.ModeCategory);
        Assert.Equal(ModeSource.BandPlan, spot.ModeSource);
    }
}
