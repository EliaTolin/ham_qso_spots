using System.Runtime.CompilerServices;
using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Health;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure.Postgres;
using Microsoft.Extensions.Logging.Abstractions;

namespace HamQso.Spots.Host.Tests;

public sealed class WorkerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly WaitingTime time = new(Now);
    private readonly FakeStore store = new();
    private readonly SourceHealthRegistry health;
    private readonly IngestSpots ingest;

    public WorkerTests()
    {
        health = new SourceHealthRegistry(time, NullLogger<SourceHealthRegistry>.Instance);
        ingest = new IngestSpots(new InMemorySpotDeduplicator(time), store, new NoPublisher(), new AlertQueue(new NoAlerts(), time, NullLogger<AlertQueue>.Instance), time, NullLogger<IngestSpots>.Instance);
    }

    public void Dispose() => ingest.Dispose();

    private static Spot Dx(string call) => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = call,
        Callsign = call,
        FrequencyKhz = 14025,
        SpotTime = Now,
        Feeds = ["DXFun"],
    };

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition(), "condition not reached in 5 s");
    }

    [Fact]
    public async Task Every_source_runs_and_a_broken_one_shows_in_health_while_the_others_go_on()
    {
        var schema = new FakeSchema();
        ISpotSource[] sources = [new OneBatchSource("DXFun", [Dx("JA1ABC")]), new BrokenSource("HamQTH")];
        using var worker = new IngestionWorker(sources, ingest, schema, health, new NoAlerts(), time, NullLogger<IngestionWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => store.Saved.Count == 1 && health.Snapshot().Any(s => s.Name == "HamQTH" && s.IsFailing));
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, schema.Calls);
        Assert.Equal("JA1ABC", store.Saved[0].Callsign);
        Assert.Contains(health.Snapshot(), s => s.Name == "broker");
        Assert.Contains(health.Snapshot(), s => s.Name == "alerts");
        Assert.Contains(health.Snapshot(), s => s.Name == "archive");
    }

    [Fact]
    public async Task With_the_alerts_off_health_has_no_alerts_entry()
    {
        using var worker = new IngestionWorker([new OneBatchSource("DXFun", [Dx("JA1ABC")])], ingest, new FakeSchema(), health, new NullAlertNotifier(), time, NullLogger<IngestionWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => store.Saved.Count == 1);
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(health.Snapshot(), s => s.Name == "alerts");
        Assert.Contains(health.Snapshot(), s => s.Name == "broker");
    }

    [Fact]
    public async Task A_schema_that_cannot_be_created_does_not_stop_the_sources()
    {
        using var worker = new IngestionWorker([new OneBatchSource("DXFun", [Dx("JA1ABC")])], ingest, new FakeSchema { Fail = true }, health, new NoAlerts(), time, NullLogger<IngestionWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => store.Saved.Count == 1);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_source_that_ends_is_started_again_after_10_s()
    {
        var source = new OneBatchSource("DXFun", [Dx("JA1ABC")]);
        using var worker = new IngestionWorker([source], ingest, new FakeSchema(), health, new NoAlerts(), time, NullLogger<IngestionWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => source.Reads == 1 && time.Timers == 1);
        time.Advance(TimeSpan.FromSeconds(10));
        await WaitFor(() => source.Reads == 2);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Retention_deletes_the_expired_spots_at_start_and_every_hour_also_after_an_error()
    {
        var rbn = new RbnActivityDeletes();
        using var worker = new RetentionWorker(store, rbn, time, NullLogger<RetentionWorker>.Instance);
        store.FailDeletes = 1;

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => store.DeleteCalls.Count == 1 && time.Timers == 1);
        time.Advance(TimeSpan.FromHours(1));
        await WaitFor(() => store.DeleteCalls.Count == 2 && rbn.Calls.Count == 1);
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Now, store.DeleteCalls[0]);
        Assert.Equal(TimeSpan.FromHours(1), store.DeleteCalls[1] - store.DeleteCalls[0]);
        // F71: the RBN activity is kept 48 hours (the first round failed before it).
        Assert.Equal(store.DeleteCalls[1] - TimeSpan.FromHours(48), rbn.Calls[0]);
    }

    [Fact]
    public async Task B533_the_alerts_go_out_by_themselves_and_a_failed_call_is_tried_again_after_1_minute()
    {
        var alerts = new FailsOnce();
        var queue = new AlertQueue(alerts, time, NullLogger<AlertQueue>.Instance);
        queue.Offer([new AlertSpot(Dx("JA1ABC"), Respot: false)]);
        using var worker = new AlertWorker(queue, time, NullLogger<AlertWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitFor(() => time.Timers == 1);
        Assert.Equal(1, alerts.Calls);
        time.Advance(TimeSpan.FromMinutes(1));
        await WaitFor(() => alerts.Calls == 2);
        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>B633: batch after batch, again after an error, once more from the top for the rows skipped, then it ends.</summary>
    [Fact]
    public async Task The_areas_of_older_spots_are_filled_in_batches_until_none_is_left()
    {
        // A batch, an error, the rest; the second round finds one row a save was holding; the third nothing.
        var archive = new OldSpots([(500, 401L), null, (400, 1L), (0, null), (1, 700L), (0, null), (0, null)]);
        using var worker = new SpotAreasBackfillWorker(archive, time, NullLogger<SpotAreasBackfillWorker>.Instance);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        for (var wait = 1; wait <= 6; wait++)
        {
            await WaitFor(() => time.Timers == wait);
            time.Advance(wait == 2 ? TimeSpan.FromMinutes(1) : TimeSpan.FromMilliseconds(100));
        }
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal([long.MaxValue, 401, 401, 1, long.MaxValue, 700, long.MaxValue], archive.Asked);
    }

    /// <summary>What each batch answers; null is an error.</summary>
    private sealed class OldSpots((int, long?)?[] answers) : ISpotAreasBackfill
    {
        public List<long> Asked { get; } = [];

        public Task<(int Filled, long? LowestSeq)> FillAreasAsync(long beforeSeq, int limit, CancellationToken cancellationToken)
        {
            Asked.Add(beforeSeq);
            return Task.FromResult(answers[Asked.Count - 1] ?? throw new InvalidOperationException("Postgres down"));
        }
    }

    private sealed class FailsOnce : IAlertNotifier
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public Task NotifyAsync(IReadOnlyList<AlertSpot> spots, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref calls) == 1 ? Task.FromException(new HttpRequestException("500")) : Task.CompletedTask;
    }

    private sealed class RbnActivityDeletes : IRbnActivityStore
    {
        public List<DateTimeOffset> Calls { get; } = [];

        public Task AddAsync(IReadOnlyCollection<Domain.Rbn.ActivityMinute> minutes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<Domain.Rbn.ActivityMinute>> ReadAsync(string band, DateTimeOffset fromMinute, DateTimeOffset until, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Domain.Rbn.ActivityMinute>>([]);

        public Task<int> DeleteOlderThanAsync(DateTimeOffset before, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add(before);
            return Task.FromResult(0);
        }
    }

    private sealed class OneBatchSource(string name, Spot[] spots) : ISpotSource
    {
        private int reads;

        public int Reads => Volatile.Read(ref reads);

        public string Name => name;

        public async IAsyncEnumerable<SpotBatch> ReadAsync(ISourceHealth health, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref reads);
            health.Succeeded(name);
            yield return new SpotBatch(name, spots);
            await Task.CompletedTask;
        }
    }

    private sealed class BrokenSource(string name) : ISpotSource
    {
        public string Name => name;

/// <summary>Breaks as soon as it starts, like a node that closes the connection.</summary>
        public async IAsyncEnumerable<SpotBatch> ReadAsync(ISourceHealth health, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (!cancellationToken.IsCancellationRequested) throw new InvalidOperationException("node closed the connection");
            yield break;
        }
    }

    private sealed class FakeSchema : ISpotArchiveSchema
    {
        public int Calls { get; private set; }

        public bool Fail { get; init; }

        public Task EnsureSchemaAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Fail ? throw new InvalidOperationException("Postgres down") : Task.CompletedTask;
        }
    }

    private sealed class FakeStore : ISpotStore
    {
        private long seq;

        public List<Spot> Saved { get; } = [];

        public List<DateTimeOffset> DeleteCalls { get; } = [];

        public int FailDeletes { get; set; }

        public Task<IReadOnlyList<Spot>> SaveAsync(IReadOnlyCollection<Spot> spots, CancellationToken cancellationToken)
        {
            var saved = spots.Select(s => s with { Seq = ++seq }).ToArray();
            lock (Saved) Saved.AddRange(saved);
            return Task.FromResult<IReadOnlyList<Spot>>(saved);
        }

        public Task<IReadOnlyList<Spot>> LoadSinceAsync(DateTimeOffset since, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Spot>>([]);

        public Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            lock (DeleteCalls) DeleteCalls.Add(now);
            if (FailDeletes-- > 0) throw new InvalidOperationException("Postgres down");
            return Task.FromResult(0);
        }
    }

    private sealed class NoPublisher : ISpotPublisher
    {
        public Task PublishAsync(string topic, IReadOnlyList<Spot> spots, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoAlerts : IAlertNotifier
    {
        public Task NotifyAsync(IReadOnlyList<AlertSpot> spots, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
