using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Domain.Tests.StationSources;

/// <summary>F257: the rules of the open station data (callsign, locator, rewrites, freshness, schedule, health).</summary>
public sealed class StationSourceRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(" iu4vrb ", "IU4VRB")]
    [InlineData("ea8/iu4vrb/p", "EA8/IU4VRB/P")]
    [InlineData("1B/DF8AN", "1B/DF8AN")]
    [InlineData("VP2E/W1ABC/MM", "VP2E/W1ABC/MM")]
    [InlineData("I U4VRB", "IU4VRB")]
    public void A_callsign_is_uppercase_without_spaces(string raw, string expected) =>
        Assert.Equal(expected, StationCallsign.Normalize(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AB")]
    [InlineData("NOTACALL")]
    [InlineData("IU4VRB-1")]
    [InlineData("IU4VRB//P")]
    [InlineData("ABCDEFGHIJ/K1ABC/MMMMM")]
    public void A_callsign_too_long_or_with_strange_characters_is_dropped_never_truncated(string? raw) =>
        Assert.Null(StationCallsign.Normalize(raw));

    [Theory]
    [InlineData("fm27cn", "FM27CN")]
    [InlineData("PG99sh", "PG99SH")]
    [InlineData("JN54", "JN54")]
    [InlineData("EM12im17", "EM12IM")]
    [InlineData(" io81jk ", "IO81JK")]
    public void A_locator_is_kept_with_4_or_6_characters(string raw, string expected) =>
        Assert.Equal(expected, StationLocator.Normalize(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AA00")]
    [InlineData("AA00AA")]
    [InlineData("ZZ99")]
    [InlineData("JN5")]
    [InlineData("JN54Z")]
    [InlineData("JN54ZZ")]
    [InlineData("JN54AA9")]
    [InlineData("EM12im1x")]
    public void A_locator_not_valid_or_AA00_is_dropped(string? raw) => Assert.Null(StationLocator.Normalize(raw));

    [Fact]
    public void A_PSKReporter_locator_is_rewritten_when_never_written_changed_or_older_than_24_hours()
    {
        var seen = new PskLocator("IU4VRB", "JN54QI", Now);
        Assert.True(PskWrites.ShouldWrite(seen, null));
        Assert.True(PskWrites.ShouldWrite(seen, new PskLocator("IU4VRB", "JN54QJ", Now.AddMinutes(-5))));
        Assert.True(PskWrites.ShouldWrite(seen, new PskLocator("IU4VRB", "JN54QI", Now.AddHours(-24))));
        Assert.False(PskWrites.ShouldWrite(seen, new PskLocator("IU4VRB", "JN54QI", Now.AddHours(-23))));
    }

    [Fact]
    public void A_POTA_profile_is_fresh_7_days_and_a_not_found_one_30_days()
    {
        PotaProfile Checked(bool found, int daysAgo) => new("K4SWL", found, Now.AddDays(-daysAgo));
        Assert.True(PotaFreshness.IsStale(null, Now));
        Assert.False(PotaFreshness.IsStale(Checked(true, 6), Now));
        Assert.True(PotaFreshness.IsStale(Checked(true, 7), Now));
        Assert.False(PotaFreshness.IsStale(Checked(false, 29), Now));
        Assert.True(PotaFreshness.IsStale(Checked(false, 30), Now));
    }

    [Fact]
    public void PSKReporter_waits_5_minutes_then_15_after_3_errors_in_a_row_then_30_at_most()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), PskPollDelay.After(0));
        Assert.Equal(TimeSpan.FromMinutes(5), PskPollDelay.After(2));
        Assert.Equal(TimeSpan.FromMinutes(15), PskPollDelay.After(3));
        Assert.Equal(TimeSpan.FromMinutes(30), PskPollDelay.After(4));
        Assert.Equal(TimeSpan.FromMinutes(30), PskPollDelay.After(40));
    }

    private static readonly TimeSpan Slot = new(3, 15, 0);

    private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void A_list_never_imported_is_due_at_once()
    {
        Assert.True(DailySchedule.IsDue(Slot, At(8, 1, 0), null, []));
    }

    [Fact]
    public void A_list_imported_after_the_last_slot_is_not_due_until_the_next_one()
    {
        Assert.False(DailySchedule.IsDue(Slot, At(8, 20, 0), At(8, 3, 16), []));
        Assert.False(DailySchedule.IsDue(Slot, At(9, 3, 14), At(8, 3, 16), []));
        Assert.True(DailySchedule.IsDue(Slot, At(9, 3, 15), At(8, 3, 16), []));
        Assert.False(DailySchedule.IsDue(Slot, At(9, 1, 0), At(8, 4, 0), []));
        Assert.True(DailySchedule.IsDue(Slot, At(8, 4, 0), At(8, 1, 0), []));
    }

    [Fact]
    public void After_a_failure_the_list_is_tried_again_after_1_hour_at_most_3_times_a_day()
    {
        var lastSuccess = At(7, 3, 16);
        Assert.False(DailySchedule.IsDue(Slot, At(8, 4, 0), lastSuccess, [At(8, 3, 15)]));
        Assert.True(DailySchedule.IsDue(Slot, At(8, 4, 15), lastSuccess, [At(8, 3, 15)]));
        Assert.True(DailySchedule.IsDue(Slot, At(8, 6, 0), lastSuccess, [At(8, 3, 15), At(8, 4, 15)]));
        Assert.False(DailySchedule.IsDue(Slot, At(8, 9, 0), lastSuccess, [At(8, 3, 15), At(8, 4, 15), At(8, 5, 15)]));
        // The failures of yesterday do not count today.
        Assert.True(DailySchedule.IsDue(Slot, At(9, 3, 15), lastSuccess, [At(8, 3, 15), At(8, 4, 15), At(8, 5, 15)]));
    }

    [Fact]
    public void Stations_are_ok_with_LoTW_within_9_days_eQSL_within_3_and_PSKReporter_within_30_minutes()
    {
        Assert.True(StationHealth.IsOk(Now.AddDays(-9), Now.AddDays(-3), Now.AddMinutes(-30), Now));
        Assert.False(StationHealth.IsOk(Now.AddDays(-9).AddMinutes(-1), Now, Now, Now));
        Assert.False(StationHealth.IsOk(Now, Now.AddDays(-3).AddMinutes(-1), Now, Now));
        Assert.False(StationHealth.IsOk(Now, Now, Now.AddMinutes(-31), Now));
        Assert.False(StationHealth.IsOk(null, Now, Now, Now));
        Assert.False(StationHealth.IsOk(Now, null, Now, Now));
        Assert.False(StationHealth.IsOk(Now, Now, null, Now));
    }
}
