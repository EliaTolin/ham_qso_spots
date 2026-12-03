using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Spots;

public class SpotRetentionTests
{
    [Theory]
    [InlineData(SpotProgram.Dx, 7 * 24)]
    [InlineData(SpotProgram.Pota, 7 * 24)]
    [InlineData(SpotProgram.Sota, 7 * 24)]
    [InlineData(SpotProgram.Wwff, 7 * 24)]
    [InlineData(SpotProgram.Rbn, 24)]
    public void The_archive_keeps_7_days_and_the_RBN_skimmer_spots_24_hours_F183(SpotProgram program, int hours) =>
        Assert.Equal(TimeSpan.FromHours(hours), SpotRetention.Of(program));
}
