using System.Text.Json;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Protection;
using HamQso.Spots.Application.Tests.Rbn;
using HamQso.Spots.Domain.Protection;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.Protection;

/// <summary>
/// B372 (Elia, 09/12/2026): «Durante un test di copertura arriva l'avviso che il proprio nominativo è stato
/// spottato o usato. Il software sa che in quel momento stava trasmettendo l'utente stesso, quindi l'avviso
/// non dovrebbe partire.» The coverage test listens through GET /v1/rbn/{callsign}: while it is open, the uses
/// of that callsign say who is testing it (tested_by), and the backend drops the owner's own.
/// </summary>
public class CoverageTestProtectionTests
{
    private const string Me = "00000000-0000-0000-0000-0000000372a1";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 20, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(Now);
    private readonly UseAggregator agg = new();

    private async Task<(ProtectionCollector Collector, OpenCoverageTests Tests)> SetupAsync()
    {
        var tests = new OpenCoverageTests(time);
        return (await Protected.CollectorAsync(agg, time, tests, "IN3FOB"), tests);
    }

    [Fact]
    public async Task B372_durante_un_test_di_copertura_gli_skimmer_che_sentono_il_proprio_nominativo_non_fanno_partire_l_avviso()
    {
        var (collector, tests) = await SetupAsync();
        using var test = tests.Open(Me, "IN3FOB");

        collector.OfferRbn(RbnLines.Line("IN3FOB", "DF7GB-#", 14025.0, Now));

        var use = Assert.Single(agg.Drain(Now.AddMinutes(1)));
        Assert.Equal([Me], use.TestedBy);
    }

    [Fact]
    public async Task B372_spot_from_a_cluster_and_PSKReporter_of_the_tested_callsign_carry_the_tester_too()
    {
        var (collector, tests) = await SetupAsync();
        using var test = tests.Open(Me, "IN3FOB/P");

        collector.OfferSpots([Cluster("IN3FOB/P", "IK2ABC")]);
        collector.OfferPsk(Protected.Psk("IN3FOB"), Now);

        Assert.All(agg.Drain(Now.AddMinutes(1)), u => Assert.Equal([Me], u.TestedBy));
    }

    [Fact]
    public async Task B372_without_a_coverage_test_or_on_another_callsign_the_use_is_tested_by_nobody()
    {
        var (collector, tests) = await SetupAsync();
        using var other = tests.Open(Me, "DL1XYZ");

        collector.OfferRbn(RbnLines.Line("IN3FOB", "DF7GB-#", 14025.0, Now));

        Assert.Empty(Assert.Single(agg.Drain(Now.AddMinutes(1))).TestedBy!);
    }

    [Fact]
    public async Task B372_the_late_skimmers_of_a_test_just_ended_still_count_then_no_more()
    {
        var (collector, tests) = await SetupAsync();
        tests.Open(Me, "IN3FOB").Dispose();

        time.Advance(OpenCoverageTests.Grace - TimeSpan.FromSeconds(1));
        collector.OfferRbn(RbnLines.Line("IN3FOB", "DF7GB-#", 14025.0, time.GetUtcNow()));
        Assert.Equal([Me], Assert.Single(agg.Drain(time.GetUtcNow().AddMinutes(1))).TestedBy);

        time.Advance(TimeSpan.FromSeconds(2));
        collector.OfferRbn(RbnLines.Line("IN3FOB", "DF7GB-#", 14025.0, time.GetUtcNow()));
        Assert.Empty(Assert.Single(agg.Drain(time.GetUtcNow().AddMinutes(1))).TestedBy!);
    }

    [Fact]
    public async Task B372_a_stream_opened_again_by_the_app_every_15_minutes_is_one_tester()
    {
        var (collector, tests) = await SetupAsync();
        tests.Open(Me, "IN3FOB").Dispose();
        using var again = tests.Open(Me, "IN3FOB");

        collector.OfferRbn(RbnLines.Line("IN3FOB", "DF7GB-#", 14025.0, Now));

        Assert.Equal([Me], Assert.Single(agg.Drain(Now.AddMinutes(1))).TestedBy);
    }

    [Fact]
    public void B372_tested_by_goes_to_the_backend_always_as_an_array()
    {
        var use = new ProtectedUse("IN3FOB", ProtectionSignal.Skimmer, Now, "20m", 14025, "CW", "DF7GB-#", null, new Dictionary<string, object?>(), "k", [Me]);
        using var json = JsonDocument.Parse(ProtectionPayload.Serialize(new ProtectionBatch([use, use with { TestedBy = [] }], [], [])));
        var uses = json.RootElement.GetProperty("uses");
        Assert.Equal([Me], uses[0].GetProperty("tested_by").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, uses[1].GetProperty("tested_by").GetArrayLength());
    }

    private static AlertSpot Cluster(string call, string spotter) => new(SpotEnrichment.Enrich(new Spot
    {
        Program = SpotProgram.Dx,
        SpotKey = $"{call}_14025_{spotter}",
        Callsign = call,
        FrequencyKhz = 14025,
        SpotTime = Now,
        Feeds = ["DXFun"],
        Spotters = [spotter],
        Comment = "CW 12 dB",
    }), Respot: false);
}
