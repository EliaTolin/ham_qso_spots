using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Domain.PskReporter;

namespace HamQso.Spots.Domain.Tests.PskReporter;

public class PskHearingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 17, 40, 2, 120, TimeSpan.Zero);

    private static PskReport Report(string? mode = "FT8", string receiver = "EA8DEMO/P", string? locator = "il18", DateTimeOffset? heardAt = null) =>
        new("IU2DEMO/P", receiver, locator, "20m", 14075.12, mode, -14, heardAt);

    [Fact]
    public void A_hearing_has_the_station_as_it_writes_itself_where_it_is_and_when_it_heard()
    {
        var heard = Now.AddSeconds(-92);

        var h = PskHearing.Of(Report(heardAt: heard), Now);

        Assert.Equal(new PskHearing("EA8DEMO/P", "IL18", 28.5, -17, 29, "AF", "20m", 14075.12, "FT8", -14, heard, Now), h);
    }

    [Theory]
    [InlineData("CW")]
    [InlineData("SSB")]
    [InlineData("usb")]
    [InlineData("FM")]
    [InlineData(null)]
    public void CW_phone_and_no_mode_are_discarded(string? mode) => Assert.Null(PskHearing.Of(Report(mode), Now));

    [Theory]
    [InlineData("FT8")]
    [InlineData("FT4")]
    [InlineData("JS8")]
    [InlineData("WSPR")]
    [InlineData("RTTY")]
    [InlineData("A NEW DIGITAL MODE")]
    public void Every_other_mode_stays(string mode) => Assert.Equal(mode, PskHearing.Of(Report(mode), Now)!.Mode);

    [Theory]
    [InlineData("IU2DEMO")]
    [InlineData("IU2DEMO/QRP")]
    [InlineData("IU2DEMO-1")]
    public void A_station_does_not_hear_itself(string receiver) => Assert.Null(PskHearing.Of(Report(receiver: receiver), Now));

    [Theory]
    [InlineData(null)]
    [InlineData("nowhere")]
    public void Without_a_valid_locator_there_is_no_position(string? locator)
    {
        var h = PskHearing.Of(Report(locator: locator), Now)!;

        Assert.Equal((null, null, null), (h.Locator, h.Lat, h.Lon));
    }

    [Fact]
    public void The_time_is_the_arrival_when_the_receiver_gives_none_or_one_in_the_future()
    {
        Assert.Equal(Now, PskHearing.Of(Report(), Now)!.HeardAt);
        Assert.Equal(Now, PskHearing.Of(Report(heardAt: Now.AddMinutes(5)), Now)!.HeardAt);
    }
}
