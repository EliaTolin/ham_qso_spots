using HamQso.Spots.Domain.Geo;

namespace HamQso.Spots.Domain.Tests.Geo;

public class MaidenheadTests
{
    [Theory]
    [InlineData("JN79FX", 49.98, 14.46)]
    [InlineData("jn79fx", 49.98, 14.46)]
    [InlineData("IO91ON", 51.56, -0.79)]
    [InlineData("KO10AA", 50.02, 22.04)]
    [InlineData("AA00AA", -89.98, -179.96)]
    [InlineData("RR99XX", 89.98, 179.96)]
    public void The_centre_of_a_6_character_locator(string locator, double lat, double lon)
    {
        var centre = Maidenhead.Centre6(locator);

        Assert.NotNull(centre);
        Assert.Equal(lat, centre.Value.Lat, 2);
        Assert.Equal(lon, centre.Value.Lon, 2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("JN45")]
    [InlineData("JN45ON12")]
    [InlineData("SN45ON")]
    [InlineData("JS45ON")]
    [InlineData("JNA5ON")]
    [InlineData("JN45OY")]
    [InlineData("JN45 N")]
    [InlineData(" JN45O")]
    public void Anything_but_a_valid_6_character_locator_has_no_centre(string? locator) => Assert.Null(Maidenhead.Centre6(locator));

    [Theory]
    [InlineData("io86ha", "IO86HA")]
    [InlineData("JN79FX", "JN79FX")]
    public void A_valid_locator_is_written_in_capitals(string locator, string normal) => Assert.Equal(normal, Maidenhead.Normalize6(locator));

    [Theory]
    [InlineData(45.4642, 9.19, "JN45OL")]
    [InlineData(41.714775, -72.727260, "FN31PR")]
    [InlineData(51.9547, 20.1580, "KO01BW")]
    [InlineData(-33.8688, 151.2093, "QF56OD")]
    [InlineData(-90, -180, "AA00AA")]
    [InlineData(90, 180, "RR99XX")]
    public void The_6_character_locator_of_a_point(double lat, double lon, string locator) =>
        Assert.Equal(locator, Maidenhead.Locator6(lat, lon));

    [Fact]
    public void A_point_lies_in_the_square_of_its_locator()
    {
        var centre = Maidenhead.Centre6("JN79FX")!.Value;

        Assert.Equal("JN79FX", Maidenhead.Locator6(centre.Lat, centre.Lon));
    }

    [Theory]
    [InlineData(90.1, 0)]
    [InlineData(0, -180.1)]
    [InlineData(double.NaN, 0)]
    public void A_point_out_of_range_has_no_locator(double lat, double lon) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Maidenhead.Locator6(lat, lon));

    // F346: the receivers of PSK Reporter write 4, 6, 8 or 10 characters, also in small letters.
    [Theory]
    [InlineData("IL18", 28.5, -17.0, "IL18")]
    [InlineData("KP20LE", 60.19, 24.96, "KP20LE")]
    [InlineData("jn45ol", 45.48, 9.21, "JN45OL")]
    [InlineData("JN45ol37", 45.49, 9.20, "JN45OL")]
    [InlineData("JN45OL37ab", 45.49, 9.19, "JN45OL")]
    [InlineData("AA00", -89.5, -179.0, "AA00")]
    [InlineData("RR99", 89.5, 179.0, "RR99")]
    public void F346_the_centre_of_a_cell_of_any_size_and_the_locator_shown(string locator, double lat, double lon, string shown)
    {
        var centre = Maidenhead.Centre(locator);

        Assert.NotNull(centre);
        Assert.Equal((lat, lon), (Degrees.Round(centre.Value.Lat), Degrees.Round(centre.Value.Lon)));
        Assert.Equal(shown, Maidenhead.Normalize(locator));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("JN")]
    [InlineData("JN4")]
    [InlineData("JN45O")]
    [InlineData("SN45")]
    [InlineData("JN45OY")]
    [InlineData("JN45OLA7")]
    [InlineData("JN45OL37AY")]
    [InlineData("JN45OL37AB12")]
    [InlineData("ÀN45")]
    public void F346_a_wrong_locator_has_neither_centre_nor_name(string? locator)
    {
        Assert.Null(Maidenhead.Centre(locator));
        Assert.Null(Maidenhead.Normalize(locator));
    }
}
