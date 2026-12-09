using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.StationSources;

/// <summary>F257: the POTA queue filled by the lookups and read at 1 call every 2 s, 500 a day.</summary>
public sealed class PotaAndLookupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider time = new(Now);
    private readonly FakeStationStore store = new();
    private readonly FakeFeeds feeds = new();
    private readonly PotaQueue queue = new();

    [Fact]
    public void The_queue_holds_at_most_1000_callsigns_without_duplicates()
    {
        Assert.True(queue.TryEnqueue("K4SWL"));
        Assert.False(queue.TryEnqueue("K4SWL"));
        for (var i = 1; i < PotaQueue.Capacity; i++) Assert.True(queue.TryEnqueue($"K{i}ABC"));
        Assert.False(queue.TryEnqueue("IU4VRB"));
        Assert.Equal(PotaQueue.Capacity, queue.Count);
    }

    [Fact]
    public async Task A_lookup_answers_what_there_is_and_queues_POTA_once_when_missing()
    {
        var lookup = new GetStationData(store, queue, time);
        store.Found = new StationRows(
            new Dictionary<string, LotwUser> { ["IU4VRB"] = new("IU4VRB", Now.AddDays(-2)) },
            new HashSet<string>(),
            new Dictionary<string, PskLocator>(),
            new Dictionary<string, PotaProfile>());

        var data = await lookup.FindAsync("EA8/IU4VRB/P", "u1", TestContext.Current.CancellationToken);
        await lookup.FindAsync("EA8/IU4VRB/P", "u1", TestContext.Current.CancellationToken);

        Assert.Equal(Now.AddDays(-2), data.Data.Lotw?.LastUploadAt);
        Assert.True(data.PotaPending);
        Assert.Equal(["EA8/IU4VRB/P", "IU4VRB"], store.Lookups[0]);
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public async Task A_fresh_POTA_profile_is_not_queued()
    {
        var lookup = new GetStationData(store, queue, time);
        store.Found = StationRows.Empty with
        {
            Pota = new Dictionary<string, PotaProfile> { ["K4SWL"] = new("K4SWL", true, Now.AddDays(-1)) { Name = "Thomas" } },
        };

        var data = await lookup.FindAsync("K4SWL", "u1", TestContext.Current.CancellationToken);

        Assert.False(data.PotaPending);
        Assert.Equal("Thomas", data.Data.Pota?.Name);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void A_user_puts_at_most_50_new_callsigns_a_day_in_the_POTA_queue()
    {
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        for (var i = 0; i < PotaQueue.PerUserDaily; i++) Assert.True(queue.Offer($"K{i}ABC", "u1", today));

        Assert.False(queue.Offer("IU4VRB", "u1", today));
        Assert.True(queue.Offer("K0ABC", "u1", today));
        Assert.True(queue.Offer("IU4VRB", "u2", today));
        Assert.True(queue.Offer("EA8ABC", "u1", today.AddDays(1)));
        Assert.Equal(PotaQueue.PerUserDaily + 2, queue.Count);
    }

    [Fact]
    public void A_full_queue_accepts_only_the_callsigns_already_in_it()
    {
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        for (var i = 0; i < PotaQueue.Capacity; i++) queue.TryEnqueue($"K{i}ABC");

        Assert.False(queue.Offer("IU4VRB", "u1", today));
        Assert.True(queue.Offer("K7ABC", "u1", today));
    }

    [Fact]
    public async Task POTA_is_pending_only_when_the_queue_takes_the_callsign()
    {
        var lookup = new GetStationData(store, queue, time);
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        for (var i = 0; i < PotaQueue.PerUserDaily; i++) queue.Offer($"K{i}ABC", "u1", today);

        var spent = await lookup.FindAsync("IU4VRB", "u1", TestContext.Current.CancellationToken);
        var other = await lookup.FindAsync("IU4VRB", "u2", TestContext.Current.CancellationToken);
        var again = await lookup.FindAsync("IU4VRB", "u1", TestContext.Current.CancellationToken);

        Assert.False(spent.PotaPending);
        Assert.True(other.PotaPending);
        Assert.True(again.PotaPending);
    }

    [Fact]
    public async Task POTA_is_called_at_most_once_every_2_seconds_and_saves_the_profile()
    {
        feeds.Pota = c => new PotaProfile(c, true, time.GetUtcNow()) { Name = "Thomas" };
        queue.TryEnqueue("K4SWL");
        queue.TryEnqueue("IU4VRB");
        var refresh = new RefreshPotaProfiles(queue, store, feeds, time);

        Assert.Equal(PotaStep.Saved, await refresh.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PotaStep.TooSoon, await refresh.StepAsync(TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PotaStep.Saved, await refresh.StepAsync(TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PotaStep.Empty, await refresh.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["K4SWL", "IU4VRB"], feeds.PotaCalls);
        Assert.Equal(["K4SWL", "IU4VRB"], store.Pota.Select(p => p.Callsign));
    }

    [Fact]
    public async Task POTA_gets_at_most_500_calls_a_day()
    {
        feeds.Pota = c => new PotaProfile(c, false, time.GetUtcNow());
        var refresh = new RefreshPotaProfiles(queue, store, feeds, time);
        for (var i = 0; i < 501; i++) queue.TryEnqueue($"K{i}ABC");

        for (var i = 0; i < RefreshPotaProfiles.DailyBudget; i++)
        {
            Assert.Equal(PotaStep.Saved, await refresh.StepAsync(TestContext.Current.CancellationToken));
            time.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Equal(PotaStep.BudgetSpent, await refresh.StepAsync(TestContext.Current.CancellationToken));

        time.SetUtcNow(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(PotaStep.Saved, await refresh.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(501, feeds.PotaCalls.Count);
    }

    [Fact]
    public async Task A_failing_callsign_stays_in_the_queue_and_is_dropped_after_3_errors()
    {
        feeds.Pota = _ => throw new HttpRequestException("502");
        queue.TryEnqueue("K4SWL");
        var refresh = new RefreshPotaProfiles(queue, store, feeds, time);

        Assert.Equal(PotaStep.Failed, await refresh.StepAsync(TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PotaStep.Failed, await refresh.StepAsync(TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(PotaStep.Dropped, await refresh.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, queue.Count);
        Assert.Empty(store.Pota);
        Assert.Equal("HttpRequestException: 502", store.Runs[StationSourceIds.Pota].LastError);
    }

    [Fact]
    public void A_user_gets_120_lookups_a_minute()
    {
        var limiter = new StationLookupLimiter(time);
        for (var i = 0; i < 120; i++) Assert.Null(limiter.TryAcquire("u1"));
        Assert.NotNull(limiter.TryAcquire("u1"));
        Assert.Null(limiter.TryAcquire("u2"));
    }
}
