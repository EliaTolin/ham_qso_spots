using System.Text.Json.Nodes;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure;

namespace HamQso.Spots.Host.Tests;

/// <summary>
/// F155: the holder's fields of a spot as the apps read them. <c>Fixtures/spot_operator_v1.json</c> has an identical
/// copy in ham_qso_flutter (<c>test/fixtures/spot_operator_v1.json</c>): keep them the same.
/// </summary>
public sealed class SpotOperatorContractTests
{
    [Fact]
    public void A_page_with_holders_is_written_exactly_as_the_shared_fixture()
    {
        var page = new SpotPage(8123, false,
        [
            new Spot
            {
                Program = SpotProgram.Dx, Seq = 8123, SpotKey = "N3QE_28400.0_202611221915", Callsign = "N3QE", FrequencyKhz = 28400,
                SpotTime = new DateTimeOffset(2026, 11, 22, 19, 15, 0, TimeSpan.Zero), Feeds = ["DXFun"], Spotters = ["IK5PWJ"],
                Band = "10m", Mode = "USB", ModeSource = ModeSource.BandPlan, ModeCategory = ModeCategory.Phone, Dxcc = 291, Continent = "NA",
                OperatorName = "TIMOTHY SHOPPA", OperatorCity = "Haverford", OperatorRegion = "PA", OperatorLocator = "FN20",
            },
            new Spot
            {
                Program = SpotProgram.Pota, Seq = 8122, SpotKey = "W6/K1ABC_US-0001_20m", Callsign = "W6/K1ABC", FrequencyKhz = 14074,
                SpotTime = new DateTimeOffset(2026, 11, 22, 19, 14, 0, TimeSpan.Zero), Feeds = ["POTA"], Band = "20m", Mode = "FT8",
                ModeSource = ModeSource.Reported, ModeCategory = ModeCategory.Digital, Reference = "US-0001", Dxcc = 291, Continent = "NA",
                SpotCount = 2, OperatorName = "JOHN SMITH",
            },
        ]);

        var written = JsonNode.Parse(SpotJson.Serialize(page));
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spot_operator_v1.json")));

        Assert.True(JsonNode.DeepEquals(fixture, written), written!.ToJsonString());
        Assert.Equal("TIMOTHY SHOPPA", SpotJson.Deserialize(fixture!.ToJsonString()).Spots[0].OperatorName);
    }
}
