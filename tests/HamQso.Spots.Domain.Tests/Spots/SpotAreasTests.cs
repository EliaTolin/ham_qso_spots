using System.Text.Json;
using HamQso.Spots.Domain.Rbn;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Spots;

/// <summary>B633: the areas the filters of the DX list compare, the same as in the app and in the alerts.</summary>
public class SpotAreasTests
{
    private static readonly Spot Dx = new()
    {
        Program = SpotProgram.Dx,
        SpotKey = "k",
        Callsign = "JA1ABC",
        FrequencyKhz = 21074,
        SpotTime = DateTimeOffset.UnixEpoch,
        Feeds = ["DXFun"],
    };

    [Fact]
    public void A_spot_is_heard_from_the_areas_of_the_shared_cases()
    {
        using var cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spotter_area_cases.json")));
        var wrong = cases.RootElement.EnumerateArray()
            .Where(c => SpotAreas.HeardFrom(Dx with { Spotters = [c.GetProperty("call").GetString()!] })
                .Contains(c.GetProperty("area").GetString()) != c.GetProperty("heard").GetBoolean())
            .Select(c => c.GetRawText());

        Assert.Empty(wrong);
        Assert.True(cases.RootElement.GetArrayLength() > 30);
    }

    [Fact]
    public void Every_spotter_counts_once() =>
        Assert.Equal(["EU", "Z15", "D248", "Z14", "D230"], SpotAreas.HeardFrom(Dx with { Spotters = ["IK2ABC", "I1ABC", "DL1ABC"] }));

    [Fact]
    public void The_continent_a_skimmer_carries_wins_over_the_one_of_its_call() =>
        Assert.Equal(["AF", "Z15", "D248"], SpotAreas.HeardFrom(Dx with { Spotters = ["IK2ABC-#"], Skimmers = [new SkimmerHeard("IK2ABC", 20, "AF")] }));

    [Fact]
    public void The_station_is_in_its_continent_zone_and_entity()
    {
        Assert.Equal(["AS", "Z25", "D339"], SpotAreas.OfStation(Dx with { Continent = "AS" }));
        Assert.Equal(["AS", "Z25", "D339"], SpotAreas.OfStation(Dx));
        Assert.Equal(["EU"], SpotAreas.OfStation(Dx with { Callsign = "Q1ABC", Continent = "EU" }));
        Assert.Empty(SpotAreas.OfStation(Dx with { Callsign = "IK2ABC/MM" }));
    }
}
