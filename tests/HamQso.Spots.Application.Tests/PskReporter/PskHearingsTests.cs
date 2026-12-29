using HamQso.Spots.Application.PskReporter;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Domain.PskReporter;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.PskReporter;

public class PskHearingsTests
{
    private const string Mine = "IU2DEMO";

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 22, 17, 0, 0, TimeSpan.Zero));
    private readonly PskHearings hearings;

    public PskHearingsTests() => hearings = new PskHearings(time);

    private void Hear(string receiver, string sender = Mine, TimeSpan? ago = null, string mode = "FT8", int snr = -10) =>
        hearings.Offer(new PskReport(sender, receiver, "JO40", "20m", 14074.5, mode, snr, time.GetUtcNow() - (ago ?? TimeSpan.Zero)), time.GetUtcNow());

    private List<string> Snapshot(string callsign = Mine)
    {
        using var watch = hearings.Open(callsign);
        return [.. watch.Snapshot.Select(h => h.Call)];
    }

    private static List<PskHearing> Read(PskWatch watch)
    {
        var all = new List<PskHearing>();
        while (watch.Heard.TryRead(out var h)) all.Add(h);
        return all;
    }

    [Fact]
    public void A_callsign_is_wanted_from_its_first_stream_until_60_minutes_after_the_last_one()
    {
        Assert.Empty(hearings.Callsigns());
        var first = hearings.Open("IU2DEMO/P");
        var second = hearings.Open(Mine);
        first.Dispose();
        time.Advance(TimeSpan.FromHours(3));
        Assert.Equal([Mine], hearings.Callsigns());

        second.Dispose();
        second.Dispose();
        time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal([Mine], hearings.Callsigns());
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(hearings.Callsigns());
    }

    [Fact]
    public void Coming_back_within_the_hour_finds_what_was_heard_meanwhile_and_starts_the_grace_again()
    {
        hearings.Open(Mine).Dispose();
        time.Advance(TimeSpan.FromMinutes(40));
        Hear("DL1ABC");

        Assert.Equal(["DL1ABC"], Snapshot());
        time.Advance(TimeSpan.FromMinutes(40));
        Assert.Equal([Mine], hearings.Callsigns());
    }

    [Fact]
    public void After_the_grace_nothing_is_kept()
    {
        hearings.Open(Mine).Dispose();
        time.Advance(TimeSpan.FromMinutes(59));
        Hear("DL1ABC");
        time.Advance(TimeSpan.FromMinutes(1));

        Assert.Empty(Snapshot());
    }

    [Fact]
    public void Only_the_callsigns_open_in_the_app_are_kept()
    {
        Hear("DL1ABC");
        using var watch = hearings.Open(Mine);
        Hear("DL2ABC", sender: "K1ABC");

        Assert.Empty(watch.Snapshot);
        Assert.Empty(Read(watch));
        Assert.Empty(Snapshot("K1ABC"));
    }

    [Theory]
    [InlineData("IU2DEMO")]
    [InlineData("IU2DEMO/P")]
    [InlineData("IU2DEMO/QRP")]
    [InlineData("IU2DEMO/MM")]
    public void The_portable_callsign_is_the_same_station(string sender)
    {
        using var watch = hearings.Open("IU2DEMO/M");

        Hear("DL1ABC", sender);

        Assert.Equal("DL1ABC", Assert.Single(Read(watch)).Call);
    }

    [Fact]
    public void CW_and_phone_never_reach_a_stream()
    {
        using var watch = hearings.Open(Mine);

        Hear("DL1ABC", mode: "CW");
        Hear("DL2ABC", mode: "SSB");

        Assert.Empty(Read(watch));
        Assert.Empty(Snapshot());
    }

    [Fact]
    public void A_station_is_one_row_with_its_last_hearing_in_order_of_arrival()
    {
        using var watch = hearings.Open(Mine);
        Hear("DL1ABC", snr: -20);
        Hear("DL2ABC");
        time.Advance(TimeSpan.FromMinutes(1));
        Hear("DL1ABC", snr: -5);

        using var later = hearings.Open(Mine);

        Assert.Equal([("DL2ABC", -10), ("DL1ABC", -5)], later.Snapshot.Select(h => (h.Call, h.SnrDb!.Value)));
        Assert.Equal(3, Read(watch).Count);
        Assert.Equal(time.GetUtcNow(), later.At);
    }

    [Fact]
    public void An_older_hearing_that_comes_late_or_twice_changes_nothing()
    {
        using var watch = hearings.Open(Mine);
        Hear("DL1ABC", ago: TimeSpan.FromMinutes(1), snr: -5);
        Hear("DL1ABC", ago: TimeSpan.FromMinutes(4), snr: -20);
        Hear("DL1ABC", ago: TimeSpan.FromMinutes(1), snr: -5);

        Assert.Equal(-5, Assert.Single(Read(watch)).SnrDb);
        using var later = hearings.Open(Mine);
        Assert.Equal(-5, Assert.Single(later.Snapshot).SnrDb);
    }

    [Fact]
    public void A_hearing_leaves_60_minutes_after_it_was_heard_not_after_it_arrived()
    {
        using var watch = hearings.Open(Mine);
        Hear("DL1ABC", ago: TimeSpan.FromMinutes(5));
        Hear("DL2ABC", ago: TimeSpan.FromMinutes(61));

        Assert.Equal(["DL1ABC"], Snapshot());
        time.Advance(TimeSpan.FromMinutes(55));
        Assert.Equal(["DL1ABC"], Snapshot());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(Snapshot());
        Assert.Single(Read(watch));
    }

    [Fact]
    public void At_most_200_stations_the_first_arrived_leave()
    {
        using var watch = hearings.Open(Mine);
        for (var i = 0; i < 203; i++) Hear($"DL{i}ABC");

        var calls = Snapshot();

        Assert.Equal(PskHearings.MaxStations, calls.Count);
        Assert.Equal(("DL3ABC", "DL202ABC"), (calls[0], calls[^1]));
    }

    [Fact]
    public void Nothing_is_lost_or_told_twice_between_the_snapshot_and_the_stream()
    {
        using var first = hearings.Open(Mine);
        Hear("DL1ABC");
        using var second = hearings.Open(Mine);
        Hear("DL2ABC");

        Assert.Equal(["DL1ABC"], second.Snapshot.Select(h => h.Call));
        Assert.Equal(["DL2ABC"], Read(second).Select(h => h.Call));
        Assert.Equal(["DL1ABC", "DL2ABC"], Read(first).Select(h => h.Call));
    }

    [Fact]
    public void The_open_callsigns_come_before_the_closed_ones_the_last_closed_first()
    {
        hearings.Open("K1AAA").Dispose();
        time.Advance(TimeSpan.FromMinutes(1));
        hearings.Open("K1BBB").Dispose();
        time.Advance(TimeSpan.FromMinutes(1));
        using var open = hearings.Open("K1CCC");

        Assert.Equal(["K1CCC", "K1BBB", "K1AAA"], hearings.Callsigns());
    }

    [Fact]
    public void Opening_and_closing_many_callsigns_does_not_fill_the_memory()
    {
        using var open = hearings.Open(Mine);
        for (var i = 0; i < PskHearings.MaxClosed + 1; i++)
        {
            hearings.Open($"K{i}A").Dispose();
            time.Advance(TimeSpan.FromMilliseconds(1));
        }

        var all = hearings.Callsigns();

        Assert.Equal(PskHearings.MaxClosed + 1, all.Count);
        Assert.Equal(Mine, all[0]);
        Assert.DoesNotContain("K0A", all);
    }
}
