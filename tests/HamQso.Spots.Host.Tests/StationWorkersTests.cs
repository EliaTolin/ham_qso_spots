using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.Logging.Abstractions;

namespace HamQso.Spots.Host.Tests;

/// <summary>F257: the three station workers ask their sources on time and never stop on an error.</summary>
public sealed class StationWorkersTests
{
    private static readonly DateTimeOffset Night = new(2026, 12, 8, 3, 50, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_lists_are_asked_at_start_a_failure_is_kept_and_the_cleanup_runs_once_a_day_after_4_UTC()
    {
        var clock = new Clock();
        var store = new FakeStationStore();
        var feeds = new FakeFeeds { Lotw = () => throw new HttpRequestException("LoTW down") };
        var refresh = new RefreshStationLists(store, feeds, clock.Time) { LotwMinimum = 1, EqslAgMinimum = 1 };
        using var worker = new StationSourcesWorker(refresh, store, clock.Time, NullLogger<StationSourcesWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => feeds.LotwCalls == 1 && feeds.EqslAgCalls == 1);
        Assert.Empty(store.Deletes);

        await clock.AdvanceUntil(StationSourcesWorker.CheckEvery, () => store.Deletes.Count == 1);
        Assert.Equal(clock.Time.GetUtcNow() - StationSourcesWorker.KeepFor, store.Deletes[0]);

        await clock.AdvanceUntil(StationSourcesWorker.CheckEvery, () => feeds.EqslAgCalls == 3);
        Assert.Single(store.Deletes);
        Assert.Equal(1, feeds.LotwCalls);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_broken_store_is_logged_and_tried_again_at_the_next_check()
    {
        var clock = new Clock();
        var store = new FakeStationStore { Broken = true };
        var feeds = new FakeFeeds();
        var refresh = new RefreshStationLists(store, feeds, clock.Time);
        using var worker = new StationSourcesWorker(refresh, store, clock.Time, NullLogger<StationSourcesWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => clock.Time.Timers == 1);
        store.Broken = false;
        await clock.AdvanceUntil(StationSourcesWorker.CheckEvery, () => feeds.LotwCalls == 1);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PSKReporter_is_asked_after_the_start_delay_then_every_5_minutes_also_after_an_error()
    {
        var clock = new Clock();
        var store = new FakeStationStore();
        var feeds = new FakeFeeds();
        var poll = new PollPskReporter(store, feeds, clock.Time);
        using var worker = new PskReporterLocatorWorker(poll, clock.Time, NullLogger<PskReporterLocatorWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await clock.AdvanceUntil(TimeSpan.FromSeconds(30), () => feeds.PskCalls == 1);
        Assert.Equal(1, store.PskUpserts);

        feeds.Psk = () => throw new HttpRequestException("PSKReporter down");
        await clock.AdvanceUntil(PskPollDelay.Every, () => feeds.PskCalls == 2);
        await clock.AdvanceUntil(PskPollDelay.Every, () => feeds.PskCalls == 3);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task POTA_asks_the_queue_2_seconds_apart_and_waits_when_it_is_empty()
    {
        var clock = new Clock();
        var store = new FakeStationStore();
        var feeds = new FakeFeeds();
        var queue = new PotaQueue();
        queue.TryEnqueue("K4SWL");
        queue.TryEnqueue("IU4VRB");
        var refresh = new RefreshPotaProfiles(queue, store, feeds, clock.Time);
        using var worker = new PotaProfileWorker(refresh, clock.Time, NullLogger<PotaProfileWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => store.Pota.Count == 1);
        await clock.AdvanceUntil(RefreshPotaProfiles.Spacing, () => store.Pota.Count == 2);
        Assert.Equal(["K4SWL", "IU4VRB"], store.Pota.Select(p => p.Callsign));

        queue.TryEnqueue("EA8ABC");
        await clock.AdvanceUntil(PotaProfileWorker.Idle, () => store.Pota.Count == 3);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task With_the_database_down_PSKReporter_and_POTA_log_and_try_again()
    {
        var pskClock = new Clock();
        var potaClock = new Clock();
        var store = new FakeStationStore { Broken = true };
        var feeds = new FakeFeeds();
        var queue = new PotaQueue();
        queue.TryEnqueue("K4SWL");
        using var psk = new PskReporterLocatorWorker(new PollPskReporter(store, feeds, pskClock.Time), pskClock.Time, NullLogger<PskReporterLocatorWorker>.Instance);
        using var pota = new PotaProfileWorker(new RefreshPotaProfiles(queue, store, feeds, potaClock.Time), potaClock.Time, NullLogger<PotaProfileWorker>.Instance);

        await psk.StartAsync(TestContext.Current.CancellationToken);
        await pota.StartAsync(TestContext.Current.CancellationToken);
        await pskClock.AdvanceUntil(TimeSpan.FromHours(1), () => feeds.PskCalls == 2);
        await potaClock.AdvanceUntil(RefreshPotaProfiles.Spacing, () => feeds.PotaCalls == 2);
        Assert.Equal(0, store.PskUpserts);
        Assert.Empty(store.Pota);

        store.Broken = false;
        await pskClock.AdvanceUntil(TimeSpan.FromHours(1), () => store.PskUpserts == 1);
        await potaClock.AdvanceUntil(RefreshPotaProfiles.Spacing, () => store.Pota.Count == 1);
        await psk.StopAsync(TestContext.Current.CancellationToken);
        await pota.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// A fake clock moved only while the worker waits (B357): each step waits for a timer made after the last step,
    /// so a move is never lost before the worker reaches its wait.
    /// </summary>
    private sealed class Clock
    {
        private int timersAtLastStep;

        public WaitingTime Time { get; } = new(Night);

        public async Task AdvanceUntil(TimeSpan step, Func<bool> condition)
        {
            for (var i = 0; i < 100 && !condition(); i++)
            {
                await WaitFor(() => condition() || Time.Timers > timersAtLastStep);
                if (condition()) break;
                timersAtLastStep = Time.Timers;
                Time.Advance(step);
            }
            Assert.True(condition());
        }
    }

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
