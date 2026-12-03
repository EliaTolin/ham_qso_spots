using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.Dedup;

public class InMemorySpotDeduplicatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

    private static Spot Dx(string feed, int minutes = 0) => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = $"JA1ABC_{feed}_{minutes}",
        Callsign = "JA1ABC",
        FrequencyKhz = 14025,
        SpotTime = Now.AddMinutes(minutes),
        Feeds = [feed],
    };

    [Fact]
    public void A_spot_is_new_then_merged_then_unchanged()
    {
        var dedup = new InMemorySpotDeduplicator(new FakeTimeProvider(Now));

        Assert.Equal(DedupOutcome.New, dedup.Accept(Dx("DXFun")).Outcome);
        Assert.Equal(DedupOutcome.Merged, dedup.Accept(Dx("HamQTH", 2)).Outcome);
        Assert.Equal(DedupOutcome.Unchanged, dedup.Accept(Dx("HamQTH", 3)).Outcome);
    }

    [Fact]
    public void The_same_call_and_kHz_after_the_window_is_a_new_spot()
    {
        var dedup = new InMemorySpotDeduplicator(new FakeTimeProvider(Now));
        dedup.Accept(Dx("DXFun"));

        Assert.Equal(DedupOutcome.New, dedup.Accept(Dx("DXFun", 15)).Outcome);
    }

    [Fact]
    public void Spots_older_than_twice_the_window_are_forgotten()
    {
        var time = new FakeTimeProvider(Now);
        var dedup = new InMemorySpotDeduplicator(time);
        dedup.Seed([Dx("DXFun")]);

        time.Advance(TimeSpan.FromMinutes(25));

        // The same old spot again (a telnet backlog): no longer remembered.
        Assert.Equal(DedupOutcome.New, dedup.Accept(Dx("DXFun")).Outcome);
    }

    [Fact]
    public void F101_a_merged_duplicate_tells_the_spotters_it_brought()
    {
        var dedup = new InMemorySpotDeduplicator(new FakeTimeProvider(Now));
        dedup.Accept(Dx("DXFun") with { Spotters = ["IK2ABC"] });

        var result = dedup.Accept(Dx("HamQTH", 4) with { Spotters = ["DL1XX"] });

        Assert.Equal(DedupOutcome.Merged, result.Outcome);
        Assert.Equal(["DL1XX"], result.NewSpotters);
    }

    private static Spot Rbn(int seconds, int snr) => new()
    {
        Program = SpotProgram.Rbn,
        SpotKey = "JA1XYZ_14025_20261027120000",
        Callsign = "JA1XYZ",
        FrequencyKhz = 14025,
        SpotTime = Now.AddSeconds(seconds),
        Feeds = ["RBN"],
        Spotters = ["DK8NE-#", "W3LPL-#"],
        Skimmers = [new("DK8NE", snr, "EU"), new("W3LPL", 10, "NA")],
    };

    [Fact]
    public void F183_an_RBN_snapshot_with_the_same_skimmers_is_unchanged_and_a_better_SNR_is_news()
    {
        var dedup = new InMemorySpotDeduplicator(new FakeTimeProvider(Now));
        dedup.Accept(Rbn(0, snr: 12));

        Assert.Equal(DedupOutcome.Unchanged, dedup.Accept(Rbn(0, snr: 12)).Outcome);
        Assert.Equal(DedupOutcome.Merged, dedup.Accept(Rbn(0, snr: 24)).Outcome);
    }
}
