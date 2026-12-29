using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.Ingestion;

/// <summary>
/// B533: an alerts call or a save that fails loses nothing. The alerts are tried again in groups while the spots keep
/// coming out; a spot not saved is saved later, even if its identical copies are dropped by the dedup.
/// </summary>
public sealed class LostSpotsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(Now);
    private readonly FlakyStore store = new();
    private readonly IngestSpotsTests.FakePublisher publisher = new();
    private readonly FlakyAlerts alerts;
    private readonly AlertQueue queue;
    private readonly IngestSpots ingest;

    public LostSpotsTests()
    {
        alerts = new FlakyAlerts(time);
        queue = new AlertQueue(alerts, time, NullLogger<AlertQueue>.Instance);
        ingest = new IngestSpots(new InMemorySpotDeduplicator(time), store, publisher, queue, time, NullLogger<IngestSpots>.Instance);
    }

    public void Dispose() => ingest.Dispose();

    private Spot Dx(string call, string feed = "DXFun", string spotter = "IK5PWJ") => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = $"{call}_{feed}",
        Callsign = call,
        FrequencyKhz = 14025,
        SpotTime = time.GetUtcNow(),
        Feeds = [feed],
        Spotters = [spotter],
        Comment = "CW 599",
    };

    private Spot[] Many(int count) => [.. Enumerable.Range(0, count).Select(i => Dx($"K{i}ABC"))];

    private Task Receive(params Spot[] spots) => ingest.HandleAsync(new SpotBatch("DXFun", spots), TestContext.Current.CancellationToken);

    private Task SendAlerts() => queue.SendDueAsync(TestContext.Current.CancellationToken);

    /// <summary>Lets the time pass a second at a time, as the worker does.</summary>
    private async Task Pass(TimeSpan span)
    {
        for (var s = 0; s < span.TotalSeconds; s++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await SendAlerts();
        }
    }

    [Fact]
    public async Task A_group_that_fails_is_sent_again_and_the_other_groups_go_on()
    {
        alerts.FailCalls(1);

        await Receive(Many(1201));
        await SendAlerts();

        Assert.Equal([500, 500, 201], alerts.Calls.Select(c => c.Count));
        Assert.Equal(701, alerts.Delivered.Count);

        await Pass(TimeSpan.FromMinutes(1));

        Assert.Equal(1201, alerts.Delivered.Select(a => a.Spot.SpotKey).Distinct().Count());
        Assert.Equal(1201, alerts.Delivered.Count);
    }

    [Fact]
    public async Task F183_a_batch_past_500_spots_goes_in_calls_of_500_none_is_dropped()
    {
        await Receive(Many(1201));
        await SendAlerts();

        Assert.Equal([500, 500, 201], alerts.Calls.Select(c => c.Count));
        Assert.Equal(1201, alerts.Delivered.Count);
    }

    [Fact]
    public async Task While_an_alerts_call_hangs_the_spots_keep_coming_out()
    {
        alerts.Hang();
        await Receive(Dx("JA1ABC")).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var sending = SendAlerts();

        await Receive(Dx("VK2XYZ")).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(["JA1ABC", "VK2XYZ"], publisher.All("spots/dx/20m/cw").SelectMany(m => m).Select(s => s.Callsign));
        alerts.Release();
        await sending;
        Assert.Equal(["JA1ABC", "VK2XYZ"], alerts.Delivered.Select(a => a.Spot.Callsign));
    }

    [Fact]
    public async Task With_new_spots_arriving_during_every_call_a_failed_group_still_gets_its_turn()
    {
        alerts.FailCalls(1);
        await Receive(Dx("JA1ABC"));
        await SendAlerts();
        time.Advance(TimeSpan.FromMinutes(1));
        await Receive(Dx("VK2XYZ"));

        await SendAlerts();

        Assert.Equal(["JA1ABC", "VK2XYZ"], alerts.Delivered.Select(a => a.Spot.Callsign));
    }

    [Fact]
    public async Task A_call_that_times_out_is_tried_again_and_does_not_stop_the_source()
    {
        alerts.FailCalls(1, new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));

        await Receive(Dx("JA1ABC"));
        await SendAlerts();
        await Pass(TimeSpan.FromMinutes(1));

        Assert.Equal("JA1ABC", Assert.Single(alerts.Delivered).Spot.Callsign);
    }

    [Fact]
    public async Task The_waits_grow_from_1_minute_and_after_5_attempts_the_group_is_given_up()
    {
        alerts.FailCalls(int.MaxValue);
        await Receive(Dx("JA1ABC"));
        await SendAlerts();

        await Pass(TimeSpan.FromMinutes(14));

        Assert.Equal([0, 60, 180, 420, 720], alerts.Times.Select(t => (t - Now).TotalSeconds));
    }

    [Fact]
    public async Task An_alert_older_than_15_minutes_is_not_sent_any_more()
    {
        alerts.FailCalls(1);
        await Receive(Dx("JA1ABC") with { SpotTime = Now.AddMinutes(-14).AddSeconds(-55) });
        await SendAlerts();

        await Pass(TimeSpan.FromMinutes(1));

        Assert.Single(alerts.Calls);
        Assert.Empty(alerts.Delivered);
    }

    [Fact]
    public async Task The_queue_holds_5000_alerts_and_the_newest_stay()
    {
        await Receive(Many(5001));
        await SendAlerts();

        Assert.Equal(5000, alerts.Delivered.Count);
        Assert.DoesNotContain(alerts.Delivered, a => a.Spot.Callsign == "K0ABC");
    }

    [Fact]
    public async Task A_new_attempt_sends_the_same_rows_so_Supabase_recognises_those_already_alerted()
    {
        alerts.FailCalls(1);
        await Receive(Dx("JA1ABC"), Dx("JA1ABC", spotter: "DL1XX"));
        await SendAlerts();
        await Pass(TimeSpan.FromMinutes(1));

        Assert.Equal(2, alerts.Calls.Count);
        Assert.Equal(alerts.Calls[0], alerts.Calls[1]);
    }

    [Fact]
    public async Task At_a_stop_the_call_in_progress_ends_without_a_new_attempt()
    {
        using var stop = new CancellationTokenSource();
        alerts.FailCalls(1, new OperationCanceledException());
        await Receive(Dx("JA1ABC"));
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queue.SendDueAsync(stop.Token));
    }

    [Fact]
    public async Task A_spot_whose_save_failed_comes_out_when_it_returns_identical_and_is_alerted_once()
    {
        var spot = Dx("JA1ABC");
        store.FailSaves(1);
        await Receive(spot);
        Assert.Empty(store.Saved);

        await Pass(TimeSpan.FromSeconds(10));
        await Receive(spot);
        await SendAlerts();

        Assert.Equal("JA1ABC", Assert.Single(store.Saved).Callsign);
        Assert.Equal("JA1ABC", Assert.Single(Assert.Single(publisher.All("spots/dx/20m/cw"))).Callsign);
        Assert.Single(alerts.Delivered);
    }

    [Fact]
    public async Task A_save_that_times_out_is_tried_again_and_does_not_stop_the_source()
    {
        store.FailSaves(1, new TaskCanceledException("timeout"));
        await Receive(Dx("JA1ABC"));

        await Pass(TimeSpan.FromSeconds(10));
        await Receive(Dx("VK2XYZ"));

        Assert.Equal(["JA1ABC", "VK2XYZ"], store.Saved.Select(s => s.Callsign).Order());
    }

    [Fact]
    public async Task A_batch_Postgres_always_refuses_does_not_hold_the_other_failed_ones()
    {
        store.Refused = "JA1ABC";
        await Receive(Dx("JA1ABC"));
        store.FailSaves(1);
        await Receive(Dx("VK2XYZ"));

        for (var i = 0; i < 3; i++)
        {
            await Pass(TimeSpan.FromSeconds(30));
            await Receive(Dx($"W{i}AW"));
        }

        Assert.Contains(store.Saved, s => s.Callsign == "VK2XYZ");
        Assert.Equal(4, store.Saved.Count);
    }

    [Fact]
    public async Task A_spot_Postgres_refuses_does_not_hold_the_others_of_its_batch()
    {
        store.Refused = "K3ABC";
        await Receive(Many(8));

        for (var i = 0; i < 10; i++)
        {
            await Pass(TimeSpan.FromMinutes(1));
            await Receive(Dx($"W{i}AW"));
        }

        Assert.Equal(7, store.Saved.Count(s => s.Callsign.StartsWith('K')));
    }

    [Fact]
    public async Task A_newer_version_takes_the_place_of_the_one_waiting_to_be_saved()
    {
        store.FailSaves(1);
        await Receive(Dx("JA1ABC"));
        await Pass(TimeSpan.FromSeconds(10));
        await Receive(Dx("JA1ABC", "HamQTH", "DL1XX"));
        await Pass(TimeSpan.FromMinutes(1));
        await Receive(Dx("VK2XYZ"));

        Assert.Equal(["DXFun", "HamQTH"], Assert.Single(store.Saved, s => s.Callsign == "JA1ABC").Feeds);
    }

    [Fact]
    public async Task A_DX_spot_not_saved_in_20_minutes_is_forgotten_as_by_the_dedup()
    {
        store.FailSaves(1);
        await Receive(Dx("JA1ABC"));
        time.Advance(TimeSpan.FromMinutes(21));
        await Receive(Dx("VK2XYZ"));

        Assert.Equal("VK2XYZ", Assert.Single(store.Saved).Callsign);
    }

    /// <summary>The next calls can fail, as Supabase or the network do, or hang until released.</summary>
    private sealed class FlakyAlerts(TimeProvider clock) : IAlertNotifier
    {
        private TaskCompletionSource? hanging;
        private Exception error = new HttpRequestException("500");
        private int failing;

        public List<IReadOnlyList<AlertSpot>> Calls { get; } = [];

        public List<AlertSpot> Delivered { get; } = [];

        /// <summary>When each call was made.</summary>
        public List<DateTimeOffset> Times { get; } = [];

        public void FailCalls(int count, Exception? with = null) => (failing, error) = (count, with ?? error);

        public void Hang() => hanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => hanging!.TrySetResult();

        public async Task NotifyAsync(IReadOnlyList<AlertSpot> spots, CancellationToken cancellationToken)
        {
            Calls.Add(spots);
            Times.Add(clock.GetUtcNow());
            if (hanging is not null) await hanging.Task;
            if (failing > 0)
            {
                failing--;
                throw error;
            }
            Delivered.AddRange(spots);
        }
    }

    /// <summary>The next saves can fail (Postgres down), or always when the batch has the refused callsign.</summary>
    private sealed class FlakyStore : ISpotStore
    {
        private long seq;
        private Exception error = new InvalidOperationException("Postgres down");
        private int failing;

        public List<Spot> Saved { get; } = [];

        public string? Refused { get; set; }

        public void FailSaves(int count, Exception? with = null) => (failing, error) = (count, with ?? error);

        public Task<IReadOnlyList<Spot>> SaveAsync(IReadOnlyCollection<Spot> spots, CancellationToken cancellationToken)
        {
            if (failing > 0)
            {
                failing--;
                return Task.FromException<IReadOnlyList<Spot>>(error);
            }
            if (spots.Any(s => s.Callsign == Refused)) return Task.FromException<IReadOnlyList<Spot>>(new InvalidOperationException("refused"));
            var saved = spots.Select(s => s with { Seq = ++seq }).ToArray();
            Saved.AddRange(saved);
            return Task.FromResult<IReadOnlyList<Spot>>(saved);
        }

        public Task<IReadOnlyList<Spot>> LoadSinceAsync(DateTimeOffset since, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Spot>>([]);

        public Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(0);
    }
}
