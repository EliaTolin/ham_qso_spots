using System.Text.Json.Nodes;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure;

namespace HamQso.Spots.Host.Tests;

/// <summary>
/// F172: <c>hamqso</c> as the apps read it: <c>true</c> for a station that uses HamQSO, absent otherwise.
/// <c>Fixtures/spot_hamqso_v1.json</c> has an identical copy in ham_qso_flutter (<c>test/fixtures/spot_hamqso_v1.json</c>).
/// </summary>
public sealed class SpotHamqsoContractTests
{
    private static Spot Cw(long seq, string call, double khz, string band, IReadOnlyList<string> spotters, bool? hamqso) => new()
    {
        Program = SpotProgram.Dx, Seq = seq, SpotKey = FormattableString.Invariant($"{call}_{khz:0.0}_202612022000"), Callsign = call,
        FrequencyKhz = khz, SpotTime = new DateTimeOffset(2026, 12, 2, 20, 0, 0, TimeSpan.Zero), Feeds = ["DXFun"], Spotters = spotters,
        Band = band, Mode = "CW", ModeSource = ModeSource.BandPlan, ModeCategory = ModeCategory.Cw, Dxcc = 248, Continent = "EU",
        Hamqso = hamqso,
    };

    [Fact]
    public void A_page_with_a_hamqso_user_is_written_exactly_as_the_shared_fixture()
    {
        var page = new SpotPage(9001, false, [Cw(9001, "IU4FAB/P", 14025, "20m", ["IK5PWJ"], true), Cw(9000, "IK2ABC", 7010, "40m", [], null)]);

        var written = JsonNode.Parse(SpotJson.Serialize(page));
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spot_hamqso_v1.json")));

        Assert.True(JsonNode.DeepEquals(fixture, written), written!.ToJsonString());
        var read = SpotJson.Deserialize(fixture!.ToJsonString()).Spots;
        Assert.Equal([true, null], read.Select(s => s.Hamqso));
    }
}
