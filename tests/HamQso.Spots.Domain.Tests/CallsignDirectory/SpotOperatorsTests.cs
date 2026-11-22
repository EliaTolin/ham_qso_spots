using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.CallsignDirectory;

/// <summary>F155: which parts of the holder a spot carries.</summary>
public class SpotOperatorsTests
{
    private static Spot Spot(string call) => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = "k",
        Callsign = call,
        FrequencyKhz = 14025,
        SpotTime = DateTimeOffset.UnixEpoch,
        Feeds = ["DXFun"],
    };

    private static readonly DirectoryStation Station = new("ARRL HQ OPERATORS CLUB", null, null, "NEWINGTON", "CT", "FN31");

    [Fact]
    public void At_home_the_spot_carries_name_city_region_and_locator()
    {
        var s = SpotOperators.With(Spot("W1AW"), Station);

        Assert.Equal(("ARRL HQ OPERATORS CLUB", "NEWINGTON", "CT", "FN31"), (s.OperatorName, s.OperatorCity, s.OperatorRegion, s.OperatorLocator));
    }

    [Theory]
    [InlineData("W1AW/P")]
    [InlineData("KH6/W1AW")]
    [InlineData("W1AW/MM")]
    public void A_portable_or_foreign_call_carries_only_the_name(string call)
    {
        var s = SpotOperators.With(Spot(call), Station);

        Assert.Equal(("ARRL HQ OPERATORS CLUB", null, null, null), (s.OperatorName, s.OperatorCity, s.OperatorRegion, s.OperatorLocator));
        Assert.Equal("W1AW", SpotOperators.KeyOf(Spot(call)));
    }

    [Fact]
    public void Without_a_name_first_and_last_name_make_it_and_without_any_there_is_none()
    {
        Assert.Equal("JOHN SMITH", SpotOperators.With(Spot("K1ABC"), new DirectoryStation(" ", "JOHN", "SMITH", null, null, null)).OperatorName);
        Assert.Null(SpotOperators.With(Spot("K1ABC"), new DirectoryStation(null, null, null, "Boston", null, null)).OperatorName);
    }

    [Fact]
    public void A_station_not_in_the_directory_clears_the_fields()
    {
        var known = SpotOperators.With(Spot("W1AW"), Station);

        var s = SpotOperators.With(known, null);

        Assert.Equal((null, null, null, null), (s.OperatorName, s.OperatorCity, s.OperatorRegion, s.OperatorLocator));
    }
}
