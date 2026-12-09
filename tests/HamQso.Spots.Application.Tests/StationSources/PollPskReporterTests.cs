using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.StationSources;

/// <summary>F257: PSKReporter at most once every 5 minutes, also after errors; only changed or old locators written.</summary>
public sealed class PollPskReporterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider time = new(Now);
    private readonly FakeStationStore store = new();
    private readonly FakeFeeds feeds = new();

    private PollPskReporter Poll() => new(store, feeds, time);

    [Fact]
    public async Task Never_two_calls_less_than_5_minutes_apart()
    {
        var poll = Poll();

        Assert.Equal(PskPollOutcome.Written, await poll.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PskPollOutcome.TooSoon, await poll.RunAsync(TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        Assert.Equal(PskPollOutcome.TooSoon, await poll.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Now.AddMinutes(5), poll.NextCallAt);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PskPollOutcome.Written, await poll.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, feeds.PskCalls);
    }

    [Fact]
    public async Task After_errors_still_5_minutes_then_15_after_3_in_a_row_then_30()
    {
        feeds.Psk = () => throw new HttpRequestException("timeout");
        var poll = Poll();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(PskPollOutcome.Failed, await poll.RunAsync(TestContext.Current.CancellationToken));
            Assert.Equal(PskPollOutcome.TooSoon, await poll.RunAsync(TestContext.Current.CancellationToken));
            time.Advance(poll.NextCallAt - time.GetUtcNow());
        }
        Assert.Equal(Now.AddMinutes(10 + 15), poll.NextCallAt);
        await poll.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Now.AddMinutes(25 + 30), poll.NextCallAt);
        Assert.Equal(4, feeds.PskCalls);
        Assert.Equal("HttpRequestException: timeout", store.Runs[StationSourceIds.Psk].LastError);
    }

    [Fact]
    public async Task Only_new_changed_or_older_than_an_hour_locators_are_written()
    {
        var seen = new List<PskLocator> { new("IU4VRB", "JN54QI", Now), new("K1ABC", "FN42", Now) };
        feeds.Psk = () => seen.Select(s => s with { SeenAt = time.GetUtcNow() }).ToList();
        var poll = Poll();

        await poll.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["IU4VRB", "K1ABC"], store.PskWrites[^1].Select(p => p.Callsign));
        Assert.Equal(Now, store.Runs[StationSourceIds.Psk].LastSuccessAt);

        time.Advance(TimeSpan.FromMinutes(5));
        seen[1] = seen[1] with { Locator = "FN42AB" };
        await poll.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["K1ABC"], store.PskWrites[^1].Select(p => p.Callsign));

        var writes = store.PskWrites.Count;
        time.Advance(TimeSpan.FromMinutes(50));
        await poll.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(writes, store.PskWrites.Count);

        time.Advance(TimeSpan.FromMinutes(10));
        await poll.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["IU4VRB", "K1ABC"], store.PskWrites[^1].Select(p => p.Callsign));
    }
}
