using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Spots;

/// <summary>F172: a spotted station uses HamQSO when its base callsign is the base callsign of an account.</summary>
public sealed class HamqsoMembersTests
{
    private static Spot Dx(string call) => new()
    {
        Program = SpotProgram.Dx, SpotKey = call, Callsign = call, FrequencyKhz = 14025,
        SpotTime = new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero), Feeds = ["DXFun"],
    };

    [Theory]
    [InlineData("IU4FAB")]
    [InlineData("iu4fab/p")]
    [InlineData("EA/IU4FAB")]
    public void A_member_is_found_by_the_base_callsign_also_portable_or_abroad(string spotted)
    {
        var members = new HamqsoMembers(["IU4FAB"]);

        Assert.True(members.Uses(spotted));
        Assert.True(members.Mark(Dx(spotted)).Hamqso);
    }

    [Fact]
    public void A_station_that_is_not_a_member_is_marked_false()
    {
        var members = new HamqsoMembers(["IU4FAB"]);

        Assert.False(members.Uses("IK2ABC"));
        Assert.False(members.Mark(Dx("IK2ABC") with { Hamqso = true }).Hamqso);
        Assert.False(new HamqsoMembers([]).Uses("IU4FAB"));
    }

    [Fact]
    public void Junk_from_the_list_is_ignored()
    {
        var members = new HamqsoMembers(["", "??", "IU4FAB"]);

        Assert.Equal(1, members.Count);
        Assert.False(members.Uses(""));
        Assert.False(members.Uses(null));
    }
}
