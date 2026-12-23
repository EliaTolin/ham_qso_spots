using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.Ingestion;

public sealed class IngestSpotsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(Now);
    private readonly FakeStore store = new();
    private readonly FakePublisher publisher = new();
    private readonly FakeAlerts alerts = new();
    private readonly AlertQueue queue;
    private readonly IngestSpots ingest;

    public IngestSpotsTests()
    {
        queue = new AlertQueue(alerts, time, NullLogger<AlertQueue>.Instance);
        ingest = new IngestSpots(new InMemorySpotDeduplicator(time), store, publisher, queue, time, NullLogger<IngestSpots>.Instance);
    }

    public void Dispose() => ingest.Dispose();

    private static Spot Dx(string call, double khz, string feed, string comment = "CW 599", int minutesAgo = 0, string spotter = "IK5PWJ") => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = FormattableString.Invariant($"{call}_{khz}_{minutesAgo}_{feed}"),
        Callsign = call,
        FrequencyKhz = khz,
        SpotTime = Now.AddMinutes(-minutesAgo),
        Feeds = [feed],
        Spotters = [spotter],
        Comment = comment,
    };

    private static Spot Pota(string id, string call = "K8RLE", double khz = 7074, string? spotter = null, int minutesAgo = 0, string? comment = null, bool qrt = false) => new()
    {
        Program = SpotProgram.Pota,
        SpotKey = id,
        Callsign = call,
        FrequencyKhz = khz,
        SpotTime = Now.AddMinutes(-minutesAgo),
        Feeds = ["POTA"],
        Spotters = spotter is null ? [] : [spotter],
        Mode = "FT8",
        Reference = "US-6701",
        Comment = comment,
        Qrt = qrt,
    };

    private static Spot Rbn(int seconds, params string[] skimmers) => new()
    {
        Program = SpotProgram.Rbn,
        SpotKey = "JA1XYZ_14025_20261027115900",
        Callsign = "JA1XYZ",
        FrequencyKhz = 14025,
        SpotTime = Now.AddSeconds(seconds),
        Feeds = ["RBN"],
        Spotters = skimmers.Select(Domain.Rbn.RbnSpotLine.SkimmerSpotter).ToArray(),
        Skimmers = skimmers.Select(k => new Domain.Rbn.SkimmerHeard(k, 20, null)).ToArray(),
        Mode = "CW",
        ModeSource = Domain.Radio.ModeSource.Reported,
    };

    /// <summary>A batch comes in and the worker empties the alerts queue.</summary>
    private async Task Receive(params Spot[] spots)
    {
        await ingest.HandleAsync(new SpotBatch(spots[0].Feeds[0], spots), CancellationToken.None);
        await SendAlerts();
    }

    private Task SendAlerts() => queue.SendDueAsync(CancellationToken.None);

    [Fact]
    public async Task F107_accepted_spots_are_offered_to_the_protection_tap_once_and_a_failing_tap_does_not_stop_the_alerts()
    {
        var tap = new RecordingTap();
        using var withTap = new IngestSpots(new InMemorySpotDeduplicator(time), store, publisher, queue, time, NullLogger<IngestSpots>.Instance, tap);

        await withTap.HandleAsync(new SpotBatch("DXFun", [Dx("JA1ABC", 14025.0, "DXFun")]), CancellationToken.None);
        tap.Fails = true;
        await withTap.HandleAsync(new SpotBatch("DXFun", [Dx("JA2ABC", 14030.0, "DXFun")]), CancellationToken.None);
        await SendAlerts();

        Assert.Equal(["JA1ABC", "JA2ABC"], tap.Offered);
        Assert.Equal(2, alerts.Notified.Count);
    }

    private sealed class RecordingTap : IProtectionTap
    {
        public List<string> Offered { get; } = [];

        public bool Fails { get; set; }

        public void OfferSpots(IEnumerable<AlertSpot> spots)
        {
            Offered.AddRange(spots.Select(s => s.Spot.Callsign));
            if (Fails) throw new InvalidOperationException("tap broke");
        }
    }

    [Fact]
    public async Task The_same_spot_from_DXFun_and_HamQTH_is_saved_and_alerted_once_with_both_feeds()
    {
        await Receive(Dx("JA1ABC", 14025.0, "DXFun"));
        await Receive(Dx("JA1ABC", 14025.1, "HamQTH", spotter: "DL1HBT"));

        var saved = store.Saved.Last(s => s.Callsign == "JA1ABC");
        Assert.Equal(["DXFun", "HamQTH"], saved.Feeds);
        Assert.Single(alerts.Notified, a => a.Spot.Callsign == "JA1ABC" && !a.Respot);
    }

    [Fact]
    public async Task Only_the_new_spot_goes_out_on_its_topic_with_the_seq_of_the_archive()
    {
        await Receive(Dx("JA1ABC", 14025.0, "DXFun"));
        await Receive(Dx("VK2XYZ", 14030.0, "DXFun"));

        var messages = publisher.All("spots/dx/20m/cw");
        Assert.Equal(2, messages.Length);
        var last = Assert.Single(messages[^1]);
        Assert.Equal(("VK2XYZ", 2L), (last.Callsign, last.Seq));
    }

    [Fact]
    public async Task A_merged_duplicate_goes_out_again_with_a_new_seq()
    {
        await Receive(Dx("JA1ABC", 14025.0, "DXFun"));
        await Receive(Dx("JA1ABC", 14025.1, "HamQTH", spotter: "DL1HBT"));

        var update = Assert.Single(publisher.All("spots/dx/20m/cw")[^1]);
        Assert.Equal(["DXFun", "HamQTH"], update.Feeds);
        Assert.Equal(2L, update.Seq);
    }

    [Fact]
    public async Task An_xOTA_feed_read_again_without_changes_publishes_nothing_new()
    {
        await Receive(Pota("1"), Pota("2", "DF5WC", 14058.5));
        await Receive(Pota("1"), Pota("2", "DF5WC", 14058.5));
        await Receive(Pota("1"), Pota("2", "DF5WC", 14058.5), Pota("3", "IU4ABC", 7100));

        var messages = publisher.All("spots/pota");
        Assert.Equal(2, messages.Length);
        Assert.Equal(["IU4ABC"], messages[^1].Select(s => s.Callsign));
    }

    [Fact]
    public async Task An_old_spot_from_a_telnet_backlog_does_not_trigger_an_alert()
    {
        await Receive(Dx("JA1ABC", 14025.0, "DXFun", minutesAgo: 30));

        Assert.Empty(alerts.Notified);
        Assert.Single(store.Saved);
    }

    [Fact]
    public async Task With_the_archive_down_nothing_is_published_but_the_alerts_go_out()
    {
        store.Fail = true;

        await Receive(Dx("JA1ABC", 14025.0, "DXFun"));

        Assert.Empty(publisher.Topics);
        Assert.Single(alerts.Notified);
    }

    [Fact]
    public async Task After_a_restart_spots_already_archived_are_neither_alerted_nor_published_again()
    {
        store.Archive.Add(SpotEnrichment.Enrich(Dx("JA1ABC", 14025.0, "DXFun", minutesAgo: 2)));

        await ingest.StartAsync(CancellationToken.None);
        await Receive(Dx("JA1ABC", 14025.0, "DXFun", minutesAgo: 2));

        Assert.Empty(alerts.Notified);
        Assert.Empty(publisher.Topics);
    }

    [Fact]
    public async Task With_the_broker_not_answering_a_new_spot_reaches_the_alerts_within_seconds()
    {
        var hanging = new HangingPublisher();
        using var withHangingBroker = new IngestSpots(new InMemorySpotDeduplicator(time), store, hanging, queue, time, NullLogger<IngestSpots>.Instance);

        var handling = withHangingBroker.HandleAsync(new SpotBatch("DXFun", [Dx("JA1ABC", 14025.0, "DXFun")]), CancellationToken.None);
        await SendAlerts();

        Assert.Single(alerts.Notified);
        hanging.Release();
        await handling;
    }

    // F101 "Quando ti spottano": one alert row per person who spots you, also when the spot is a duplicate.

    [Fact]
    public async Task F101_IK2ABC_spots_IU4VRB_on_14074_DL1XX_four_minutes_later_the_alerts_get_a_second_row_with_spotter_DL1XX_and_respot_true()
    {
        await Receive(Dx("IU4VRB", 14074, "DXFun", "FT8 -10", minutesAgo: 4, spotter: "IK2ABC"));
        await Receive(Dx("IU4VRB", 14074.2, "HamQTH", "FT8 -05 tnx", spotter: "DL1XX"));

        Assert.Equal([("IK2ABC", false), ("DL1XX", true)], alerts.Notified.Select(a => (a.Spot.Spotters.Single(), a.Respot)));
        var first = alerts.Notified[0].Spot;
        var respot = alerts.Notified[1].Spot;
        Assert.Equal((first.SpotKey, "IU4VRB", Now, "FT8 -05 tnx"), (respot.SpotKey, respot.Callsign, respot.SpotTime, respot.Comment));
    }

    [Fact]
    public async Task F101_an_RBN_skimmer_spots_first_IK2ABC_right_after_IK2ABC_is_sent_as_a_respot()
    {
        await Receive(Dx("IU4VRB", 14025, "DXFun", "CW 12 dB 25 WPM CQ", minutesAgo: 1, spotter: "EA4RCH-#"));
        await Receive(Dx("IU4VRB", 14025, "DXSummit", "", spotter: "IK2ABC"));

        Assert.Equal([("EA4RCH-#", false), ("IK2ABC", true)], alerts.Notified.Select(a => (a.Spot.Spotters.Single(), a.Respot)));
    }

    [Fact]
    public async Task F183_a_skimmer_joining_a_spot_is_never_a_respot_Supabase_would_drop_it_anyway()
    {
        await Receive(Dx("IU4VRB", 14025, "DXFun", minutesAgo: 1, spotter: "IK2ABC"));
        await Receive(Dx("IU4VRB", 14025, "DXSummit", "CW 12 dB 25 WPM CQ", spotter: "EA4RCH-#"));

        Assert.Equal([("IK2ABC", false)], alerts.Notified.Select(a => (a.Spot.Spotters.Single(), a.Respot)));
    }

    [Fact]
    public async Task F183_an_RBN_episode_alerts_once_when_it_starts_and_not_again_as_skimmers_join()
    {
        await Receive(Rbn(seconds: -60, "DK8NE", "W3LPL"));
        await Receive(Rbn(seconds: 0, "DK8NE", "W3LPL", "JA1KIX"));

        var alert = Assert.Single(alerts.Notified);
        Assert.Equal((SpotProgram.Rbn, "JA1XYZ", false), (alert.Spot.Program, alert.Spot.Callsign, alert.Respot));
        Assert.Equal(2, store.Saved.Count(s => s.Program == SpotProgram.Rbn));
    }

    [Fact]
    public async Task F101_a_POTA_hunter_respots_an_activation_already_seen_it_is_sent_as_a_respot()
    {
        await Receive(Pota("1001", spotter: "K8RLE", minutesAgo: 10, comment: "CQ POTA"));
        await Receive(Pota("1002", spotter: "IK5PWJ", comment: "TNX 599"));

        Assert.Equal([("K8RLE", false), ("IK5PWJ", true)], alerts.Notified.Select(a => (a.Spot.Spotters.Single(), a.Respot)));
        var respot = alerts.Notified[1].Spot;
        Assert.Equal(("K8RLE_US-6701_40m", Now, "TNX 599"), (respot.SpotKey, respot.SpotTime, respot.Comment));
    }

    [Fact]
    public async Task F101_the_same_spotter_again_sends_nothing_new()
    {
        await Receive(Dx("IU4VRB", 14074, "DXFun", minutesAgo: 2, spotter: "IK2ABC"));
        await Receive(Dx("IU4VRB", 14074, "HamQTH", spotter: "IK2ABC"));
        await Receive(Pota("1001", spotter: "IK5PWJ", minutesAgo: 10));
        await Receive(Pota("1002", spotter: "IK5PWJ"));

        Assert.Equal([("IK2ABC", false), ("IK5PWJ", false)], alerts.Notified.Select(a => (a.Spot.Spotters.Single(), a.Respot)));
    }

    [Fact]
    public async Task F101_a_QRT_respot_is_not_sent()
    {
        await Receive(Pota("1001", spotter: "K8RLE", minutesAgo: 10));
        await Receive(Pota("1002", spotter: "IK5PWJ", comment: "QRT", qrt: true));

        Assert.Equal([false], alerts.Notified.Select(a => a.Respot));
    }

    [Fact]
    public async Task F285_a_POTA_or_cluster_spot_whose_comment_says_QRT_triggers_no_alert_like_the_app_shows_it()
    {
        await Receive(Pota("1001", call: "K8RLE", comment: "qrt off to next peak"));
        await Receive(Dx("JA1ABC", 14025.0, "DXFun", comment: "QRT tnx"));

        Assert.Empty(alerts.Notified);
        Assert.Equal(2, store.Saved.Count);
    }

    [Fact]
    public async Task F101_a_respot_from_a_telnet_backlog_is_not_sent()
    {
        await Receive(Dx("IU4VRB", 14074, "DXFun", minutesAgo: 1, spotter: "IK2ABC"));
        await Receive(Dx("IU4VRB", 14074, "HamQTH", minutesAgo: 9, spotter: "DL1XX"));
        await Receive(Dx("IU4VRB", 14074, "DXSummit", minutesAgo: 20, spotter: "OH8X"));

        Assert.Equal([("IK2ABC", false), ("DL1XX", true)], alerts.Notified.Select(a => (a.Spot.Spotters.Single(), a.Respot)));
    }

    [Fact]
    public async Task F101_new_spots_and_respots_of_a_batch_go_in_one_alerts_call()
    {
        await Receive(
            Dx("IU4VRB", 14074, "DXFun", minutesAgo: 1, spotter: "IK2ABC"),
            Dx("IU4VRB", 14074, "DXFun", spotter: "DL1XX"),
            Dx("JA1ABC", 14025, "DXFun"));

        var call = Assert.Single(alerts.Calls);
        Assert.Equal([("IU4VRB", false), ("IU4VRB", true), ("JA1ABC", false)], call.Select(a => (a.Spot.Callsign, a.Respot)));
    }

    private sealed class HangingPublisher : ISpotPublisher
    {
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => released.TrySetResult();

        public Task PublishAsync(string topic, IReadOnlyList<Spot> spots, CancellationToken cancellationToken) => released.Task;
    }

    /// <summary>Gives every saved spot the next seq, as Postgres does.</summary>
    internal sealed class FakeStore : ISpotStore
    {
        private long seq;

        public List<Spot> Archive { get; } = [];

        public List<Spot> Saved { get; } = [];

        public bool Fail { get; set; }

        public Task<IReadOnlyList<Spot>> SaveAsync(IReadOnlyCollection<Spot> spots, CancellationToken cancellationToken)
        {
            if (Fail) throw new InvalidOperationException("Postgres down");
            var saved = spots.Select(s => s with { Seq = ++seq }).ToArray();
            Saved.AddRange(saved);
            return Task.FromResult<IReadOnlyList<Spot>>(saved);
        }

        public Task<IReadOnlyList<Spot>> LoadSinceAsync(DateTimeOffset since, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Spot>>(Archive.Where(s => s.SpotTime >= since).ToArray());

        public Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    internal sealed class FakePublisher : ISpotPublisher
    {
        private readonly List<(string Topic, IReadOnlyList<Spot> Spots)> messages = [];

        public IEnumerable<string> Topics => messages.Select(m => m.Topic).Distinct();

        public IReadOnlyList<Spot>[] All(string topic) => messages.Where(m => m.Topic == topic).Select(m => m.Spots).ToArray();

        public Task PublishAsync(string topic, IReadOnlyList<Spot> spots, CancellationToken cancellationToken)
        {
            messages.Add((topic, spots));
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeAlerts : IAlertNotifier
    {
        public List<AlertSpot> Notified { get; } = [];

        public List<IReadOnlyList<AlertSpot>> Calls { get; } = [];

        public Task NotifyAsync(IReadOnlyList<AlertSpot> spots, CancellationToken cancellationToken)
        {
            Calls.Add(spots);
            Notified.AddRange(spots);
            return Task.CompletedTask;
        }
    }
}
