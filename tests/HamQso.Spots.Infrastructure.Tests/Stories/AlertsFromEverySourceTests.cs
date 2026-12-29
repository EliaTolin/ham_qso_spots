using System.Text.Json;
using System.Text.Json.Nodes;
using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Rbn;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Sources.Http;
using HamQso.Spots.Infrastructure.Sources.Telnet;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Infrastructure.Tests.Stories;

/// <summary>
/// F183: an alert works for every source of the server. A spot of each source, read by its real parser, goes through
/// the real ingestion and comes out as the body of alert_spots. <c>Fixtures/alert_spots_every_source_v1.json</c> has an
/// identical copy in ham_qso_supabase (<c>supabase/functions/alert_spots/api/fixtures/</c>), where parse-spots must
/// accept every row: a source it refused never notified.
/// </summary>
public sealed class AlertsFromEverySourceTests : IDisposable
{
    /// <summary>A few minutes after the recorded answers: every first spot is still fresh for the alerts.</summary>
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 11, 50, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(Now);
    private readonly Alerts alerts = new();
    private readonly AlertQueue queue;
    private readonly IngestSpots server;

    public AlertsFromEverySourceTests()
    {
        queue = new AlertQueue(alerts, time, NullLogger<AlertQueue>.Instance);
        server = new IngestSpots(new InMemorySpotDeduplicator(time), new Store(), new NoBroker(), queue, time, NullLogger<IngestSpots>.Instance);
    }

    public void Dispose() => server.Dispose();

    /// <summary>The first spot of each source, as its parser reads the recorded answer (telnet: a line; RBN: two skimmers).</summary>
    private static Spot FirstSpotOf(string source) => source switch
    {
        "DXFun" => DxClusterLineParser.Parse("DXFun", "DX de EA4RCH-#:   14025.0  JA1ABC       CW 12 dB 25 WPM CQ             1149Z IN80", Now)!,
        "HamQTH" => Recorded(new HamQthFeed(), "hamqth_v2.json"),
        "DXSummit" => Recorded(new DxSummitFeed(), "dxsummit.json"),
        "POTA" => Recorded(new PotaFeed(), "pota.json"),
        "SOTA" => Recorded(new SotaFeed(), "sota.json"),
        "WWFF" => Recorded(new WwffFeed(), "wwff.json"),
        "RBN" => HeardByTwoSkimmers(),
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    private static Spot Recorded(IPolledFeed feed, string fixture) =>
        feed.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture)), Now)[0];

    private static Spot HeardByTwoSkimmers()
    {
        var rbn = new RbnAggregate();
        rbn.Add(new RbnSpot("DK8NE", "ZS6ABC", 14025.0, "CW", 12, 26, "WPM", "CQ", "1149Z"), Now.AddSeconds(-40));
        rbn.Add(new RbnSpot("W3LPL", "ZS6ABC", 14025.1, "CW", 24, 26, "WPM", "CQ", "1149Z"), Now.AddSeconds(-20));
        return rbn.Drain(Now)[0];
    }

    private static JsonObject SharedFixture() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "alert_spots_every_source_v1.json")))!.AsObject();

    public static TheoryData<string> Sources => ["DXFun", "HamQTH", "DXSummit", "POTA", "SOTA", "WWFF", "RBN"];

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task A_new_spot_of_every_source_is_alerted_once_with_the_body_Supabase_reads(string source)
    {
        await server.HandleAsync(new SpotBatch(source, [FirstSpotOf(source)]), TestContext.Current.CancellationToken);
        await queue.SendDueAsync(TestContext.Current.CancellationToken);

        var alert = Assert.Single(alerts.Sent);
        Assert.False(alert.Respot);
        var body = JsonSerializer.SerializeToNode(AlertSpotPayload.From(alert.Spot, alert.Respot))!;
        Assert.True(JsonNode.DeepEquals(SharedFixture()[source], body), $"{source}: {body.ToJsonString()}");
    }

    [Fact]
    public void The_shared_fixture_has_one_row_for_every_source_and_nothing_else() =>
        Assert.Equal(Sources.Select(s => (string)s.Data).Order(StringComparer.Ordinal), SharedFixture().Select(kv => kv.Key).Order(StringComparer.Ordinal));

    private sealed class Alerts : IAlertNotifier
    {
        public List<AlertSpot> Sent { get; } = [];

        public Task NotifyAsync(IReadOnlyList<AlertSpot> spots, CancellationToken cancellationToken)
        {
            Sent.AddRange(spots);
            return Task.CompletedTask;
        }
    }

    private sealed class NoBroker : ISpotPublisher
    {
        public Task PublishAsync(string topic, IReadOnlyList<Spot> spots, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Gives every saved spot the next seq, as Postgres does.</summary>
    private sealed class Store : ISpotStore
    {
        private long seq;

        public Task<IReadOnlyList<Spot>> SaveAsync(IReadOnlyCollection<Spot> spots, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Spot>>(spots.Select(s => s with { Seq = ++seq }).ToArray());

        public Task<IReadOnlyList<Spot>> LoadSinceAsync(DateTimeOffset since, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Spot>>([]);

        public Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(0);
    }
}
