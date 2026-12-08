using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Host.Tests;

/// <summary>F257: the three station workers ask their sources on time and never stop on an error.</summary>
public sealed class StationWorkersTests
{
    private static readonly DateTimeOffset Night = new(2026, 12, 8, 3, 50, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_lists_are_asked_at_start_a_failure_is_kept_and_the_cleanup_runs_once_a_day_after_4_UTC()
    {
        var time = new FakeTimeProvider(Night);
        var store = new FakeStationStore();
        var feeds = new FakeFeeds { Lotw = () => throw new HttpRequestException("LoTW down") };
        var refresh = new RefreshStationLists(store, feeds, time) { LotwMinimum = 1, EqslAgMinimum = 1 };
        using var worker = new StationSourcesWorker(refresh, store, time, NullLogger<StationSourcesWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => feeds.LotwCalls == 1 && feeds.EqslAgCalls == 1);
        Assert.Empty(store.Deletes);

        await Settle();
        time.Advance(StationSourcesWorker.CheckEvery);
        await WaitFor(() => store.Deletes.Count == 1);
        Assert.Equal(time.GetUtcNow() - StationSourcesWorker.KeepFor, store.Deletes[0]);

        await Settle();
        time.Advance(StationSourcesWorker.CheckEvery);
        await WaitFor(() => feeds.EqslAgCalls == 3);
        Assert.Single(store.Deletes);
        Assert.Equal(1, feeds.LotwCalls);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_broken_store_is_logged_and_tried_again_at_the_next_check()
    {
        var time = new FakeTimeProvider(Night);
        var store = new FakeStationStore { Broken = true };
        var feeds = new FakeFeeds();
        var refresh = new RefreshStationLists(store, feeds, time);
        using var worker = new StationSourcesWorker(refresh, store, time, NullLogger<StationSourcesWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await Settle();
        store.Broken = false;
        time.Advance(StationSourcesWorker.CheckEvery);
        await WaitFor(() => feeds.LotwCalls == 1);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PSKReporter_is_asked_after_the_start_delay_then_every_5_minutes_also_after_an_error()
    {
        var time = new FakeTimeProvider(Night);
        var store = new FakeStationStore();
        var feeds = new FakeFeeds();
        var poll = new PollPskReporter(store, feeds, time);
        using var worker = new PskReporterLocatorWorker(poll, time, NullLogger<PskReporterLocatorWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await Settle();
        time.Advance(TimeSpan.FromSeconds(30));
        await WaitFor(() => feeds.PskCalls == 1);
        Assert.Equal(1, store.PskUpserts);

        feeds.Psk = () => throw new HttpRequestException("PSKReporter down");
        await Settle();
        time.Advance(PskPollDelay.Every);
        await WaitFor(() => feeds.PskCalls == 2);
        await Settle();
        time.Advance(PskPollDelay.Every);
        await WaitFor(() => feeds.PskCalls == 3);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task POTA_asks_the_queue_2_seconds_apart_and_waits_when_it_is_empty()
    {
        var time = new FakeTimeProvider(Night);
        var store = new FakeStationStore();
        var feeds = new FakeFeeds();
        var queue = new PotaQueue();
        queue.TryEnqueue("K4SWL");
        queue.TryEnqueue("IU4VRB");
        var refresh = new RefreshPotaProfiles(queue, store, feeds, time);
        using var worker = new PotaProfileWorker(refresh, time, NullLogger<PotaProfileWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => store.Pota.Count == 1);
        await Settle();
        time.Advance(RefreshPotaProfiles.Spacing);
        await WaitFor(() => store.Pota.Count == 2);
        Assert.Equal(["K4SWL", "IU4VRB"], store.Pota.Select(p => p.Callsign));

        queue.TryEnqueue("EA8ABC");
        await Settle();
        time.Advance(PotaProfileWorker.Idle);
        await WaitFor(() => store.Pota.Count == 3);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task With_the_database_down_PSKReporter_and_POTA_log_and_try_again()
    {
        var time = new FakeTimeProvider(Night);
        var store = new FakeStationStore { Broken = true };
        var feeds = new FakeFeeds();
        var queue = new PotaQueue();
        queue.TryEnqueue("K4SWL");
        using var psk = new PskReporterLocatorWorker(new PollPskReporter(store, feeds, time), time, NullLogger<PskReporterLocatorWorker>.Instance);
        using var pota = new PotaProfileWorker(new RefreshPotaProfiles(queue, store, feeds, time), time, NullLogger<PotaProfileWorker>.Instance);

        await psk.StartAsync(TestContext.Current.CancellationToken);
        await pota.StartAsync(TestContext.Current.CancellationToken);
        await AdvanceUntil(time, TimeSpan.FromMinutes(1), () => feeds.PskCalls >= 2 && feeds.PotaCalls >= 2);
        Assert.Equal(0, store.PskUpserts);
        Assert.Empty(store.Pota);

        store.Broken = false;
        await AdvanceUntil(time, TimeSpan.FromMinutes(1), () => store.PskUpserts >= 1 && store.Pota.Count == 1);
        await psk.StopAsync(TestContext.Current.CancellationToken);
        await pota.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Moves the clock a step at a time, letting the workers reach their wait, until the condition holds.</summary>
    private static async Task AdvanceUntil(FakeTimeProvider time, TimeSpan step, Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Settle();
            time.Advance(step);
        }
        Assert.True(condition());
    }

    /// <summary>Lets the worker reach its next wait before the clock moves.</summary>
    private static Task Settle() => Task.Delay(50, TestContext.Current.CancellationToken);

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    private sealed class FakeFeeds : IStationSourceFeeds
    {
        public Func<IReadOnlyList<LotwUser>> Lotw { get; set; } = () => [new LotwUser("IU4VRB", Night)];

        public Func<IReadOnlyList<PskLocator>> Psk { get; set; } = () => [new PskLocator("IU4VRB", "JN54QI", Night)];

        public int LotwCalls { get; private set; }

        public int EqslAgCalls { get; private set; }

        public int PskCalls { get; private set; }

        public Task<ListDownload<LotwUser>?> LotwAsync(string? etag, CancellationToken cancellationToken)
        {
            LotwCalls++;
            return Task.FromResult<ListDownload<LotwUser>?>(new ListDownload<LotwUser>(Lotw(), null));
        }

        public Task<ListDownload<string>?> EqslAgAsync(string? etag, CancellationToken cancellationToken)
        {
            EqslAgCalls++;
            return Task.FromResult<ListDownload<string>?>(new ListDownload<string>(["IU4VRB"], null));
        }

        public Task<IReadOnlyList<PskLocator>> PskLocatorsAsync(CancellationToken cancellationToken)
        {
            PskCalls++;
            return Task.FromResult(Psk());
        }

        public int PotaCalls { get; private set; }

        public Task<PotaProfile> PotaAsync(string callsign, DateTimeOffset now, CancellationToken cancellationToken)
        {
            PotaCalls++;
            return Task.FromResult(new PotaProfile(callsign, true, now));
        }
    }
}
