using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Rbn;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Application.Tests.Rbn;

/// <summary>F183: the RBN as one more source of the cluster, aggregated per station and frequency.</summary>
public class RbnClusterSourceTests
{
    private static readonly DateTimeOffset At = RbnLines.At;

    private static async Task<List<SpotBatch>> Read(RecordingHealth health, params RbnLine[] lines)
    {
        var feed = new FakeRbnFeed { Preloaded = lines };
        var source = new RbnClusterSource(feed);
        var batches = new List<SpotBatch>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reading = Task.Run(async () =>
        {
            await foreach (var b in source.ReadAsync(health, cts.Token)) batches.Add(b);
        });
        while (feed.Readers == 0) await Task.Delay(5);
        feed.Complete();
        await reading;
        return batches;
    }

    [Fact]
    public async Task Two_skimmers_on_JA1XYZ_come_out_as_one_RBN_spot_at_the_next_drain()
    {
        var health = new RecordingHealth();

        var batches = await Read(health,
            RbnLines.Line("JA1XYZ", "DK8NE-#", 14025.0, At),
            RbnLines.Line("JA1XYZ", "W3LPL-#", 14025.1, At.AddSeconds(10)),
            RbnLines.Line("OH2BH", "DK8NE-#", 7012.0, At + RbnClusterSource.DrainEvery));

        var batch = Assert.Single(batches);
        Assert.Equal("RBN", batch.Feed);
        var spot = Assert.Single(batch.Spots);
        Assert.Equal((SpotProgram.Rbn, "JA1XYZ"), (spot.Program, spot.Callsign));
        Assert.Equal(["DK8NE-#", "W3LPL-#"], spot.Spotters);
        Assert.Contains(("RBN", true, (string?)null), health.Calls);
    }

    [Fact]
    public async Task Nothing_comes_out_before_the_drain_time_and_what_is_pending_comes_out_when_the_feed_ends()
    {
        var batches = await Read(new RecordingHealth(),
            RbnLines.Line("JA1XYZ", "DK8NE-#", 14025.0, At),
            RbnLines.Line("JA1XYZ", "W3LPL-#", 14025.0, At.AddSeconds(5)));

        var spot = Assert.Single(Assert.Single(batches).Spots);
        Assert.Equal("JA1XYZ", spot.Callsign);
    }

    [Fact]
    public async Task A_station_heard_by_one_skimmer_never_becomes_a_spot()
    {
        var batches = await Read(new RecordingHealth(),
            RbnLines.Line("JA1XYZ", "DK8NE-#", 14025.0, At),
            RbnLines.Line("JA1XYZ", "DK8NE-#", 14025.0, At + RbnClusterSource.DrainEvery));

        Assert.Empty(batches);
    }

    [Fact]
    public void Its_name_is_RBN() => Assert.Equal("RBN", new RbnClusterSource(new FakeRbnFeed()).Name);
}
