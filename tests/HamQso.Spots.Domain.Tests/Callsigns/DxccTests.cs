using System.Text.Json;
using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Domain.Tests.Callsigns;

public class DxccTests
{
    /// <summary>Copy of ham_qso_supabase/supabase/functions/_shared/dxcc_prefix_cases.json (app, website, backend): keep identical.</summary>
    public static TheoryData<string, int?, string?> SharedCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dxcc_prefix_cases.json")));
        var data = new TheoryData<string, int?, string?>();
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var dxcc = c.GetProperty("dxcc");
            data.Add(
                c.GetProperty("call").GetString()!,
                dxcc.ValueKind == JsonValueKind.Null ? null : dxcc.GetInt32(),
                c.GetProperty("continent").GetString());
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void The_entity_is_the_same_as_in_the_app_and_the_backend(string call, int? dxcc, string? continent)
    {
        Assert.Equal(dxcc, Dxcc.OfCallsign(call));
        Assert.Equal(continent, Dxcc.ContinentOf(Dxcc.OfCallsign(call)));
    }

    [Theory]
    [InlineData(248, "EU")]
    [InlineData(291, "NA")]
    [InlineData(null, null)]
    public void Knows_the_continent_of_an_entity(int? dxcc, string? expected) => Assert.Equal(expected, Dxcc.ContinentOf(dxcc));
}

public class DxccCentreTests
{
    [Theory]
    [InlineData(503, 50.0, 16.0)]
    [InlineData(522, 42.67, 21.17)]
    [InlineData(291, 37.6, -91.87)]
    public void The_centre_of_an_entity_as_in_the_app_east_positive(int dxcc, double lat, double lon) =>
        Assert.Equal((lat, lon), HamQso.Spots.Domain.Callsigns.Dxcc.CentreOf(dxcc));

    [Fact]
    public void An_unknown_entity_has_no_centre()
    {
        Assert.Null(HamQso.Spots.Domain.Callsigns.Dxcc.CentreOf(0));
        Assert.Null(HamQso.Spots.Domain.Callsigns.Dxcc.CentreOf(null));
    }
}
