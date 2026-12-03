using System.Text.Json.Nodes;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Rbn;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure;

namespace HamQso.Spots.Host.Tests;

/// <summary>
/// F183: an RBN spot as the apps read it: program <c>rbn</c>, the skimmers with their SNR and continent, the speed.
/// <c>Fixtures/spot_rbn_v1.json</c> has an identical copy in ham_qso_flutter (<c>test/fixtures/spot_rbn_v1.json</c>).
/// </summary>
public sealed class SpotRbnContractTests
{
    private static Spot Rbn(long seq, string key, string call, double khz, DateTimeOffset at, string mode, ModeCategory category, int dxcc, string continent, SkimmerHeard[] skimmers, int speed, string unit) => new()
    {
        Program = SpotProgram.Rbn, Seq = seq, SpotKey = key, Callsign = call, FrequencyKhz = khz, SpotTime = at, Feeds = ["RBN"],
        Spotters = [.. skimmers.Select(s => RbnSpotLine.SkimmerSpotter(s.Call))], Band = "20m", Mode = mode, ModeSource = ModeSource.Reported,
        ModeCategory = category, Dxcc = dxcc, Continent = continent, Skimmers = skimmers, Speed = speed, SpeedUnit = unit,
    };

    [Fact]
    public void A_page_of_RBN_spots_is_written_exactly_as_the_shared_fixture_and_read_back()
    {
        var page = new SpotPage(9101, false,
        [
            Rbn(9101, "JA1XYZ_14025_20261203143200", "JA1XYZ", 14025.1, new(2026, 12, 3, 14, 32, 20, TimeSpan.Zero), "CW", ModeCategory.Cw, 339, "AS",
                [new("W3LPL", 24, "NA"), new("DK8NE", 12, "EU")], 26, "WPM"),
            Rbn(9100, "ZS6ABC_14083_20261203143000", "ZS6ABC", 14083, new(2026, 12, 3, 14, 30, 0, TimeSpan.Zero), "RTTY", ModeCategory.Digital, 462, "AF",
                [new("DK8NE", 9, "EU"), new("JA1KIX", 6, "AS")], 45, "BPS"),
        ]);

        var written = JsonNode.Parse(SpotJson.Serialize(page));
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spot_rbn_v1.json")));

        Assert.True(JsonNode.DeepEquals(fixture, written), written!.ToJsonString());
        var read = SpotJson.Deserialize(fixture!.ToJsonString()).Spots;
        Assert.Equal([SpotProgram.Rbn, SpotProgram.Rbn], read.Select(s => s.Program));
        Assert.Equal(page.Spots[0].Skimmers, read[0].Skimmers);
        Assert.Equal((45, "BPS"), (read[1].Speed, read[1].SpeedUnit));
    }
}
