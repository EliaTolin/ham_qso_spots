using System.Text.Json;
using HamQso.Spots.Domain.Radio;

namespace HamQso.Spots.Domain.Tests.Radio;

public class BandPlanTests
{
    public static TheoryData<BandPlanCase> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "band_plan_cases.json")));
        var data = new TheoryData<BandPlanCase>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            data.Add(new BandPlanCase(
                c.GetProperty("khz").GetDouble(),
                c.GetProperty("region").GetString(),
                c.GetProperty("comment").GetString(),
                c.GetProperty("spotter").GetString(),
                c.GetProperty("mode").GetString()!,
                c.GetProperty("source").GetString(),
                c.TryGetProperty("note", out var note) ? note.GetString() : null));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Resolves_the_same_mode_as_the_app_and_match_alerts(BandPlanCase c)
    {
        var region = RegionNamed(c.Region);
        ModeSource? source = c.Source switch
        {
            "reported" => ModeSource.Reported,
            "band_plan" => ModeSource.BandPlan,
            _ => null,
        };

        var resolved = BandPlan.Resolve(c.Khz, c.Comment, c.Spotter, region);

        Assert.Equal(new ResolvedMode(c.Mode, source), resolved);
    }

    public static TheoryData<double, string?, string> PlanCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "band_plan_cases.json")));
        var data = new TheoryData<double, string?, string>();
        foreach (var c in doc.RootElement.GetProperty("plan_cases").EnumerateArray())
        {
            data.Add(c.GetProperty("khz").GetDouble(), c.GetProperty("region").GetString(), c.GetProperty("mode").GetString()!);
        }
        return data;
    }

    /// <summary>B648: the prevailing use of a shared segment is a guess for the spots, never for a QSO.</summary>
    [Theory]
    [MemberData(nameof(PlanCases))]
    public void The_plan_alone_never_gives_a_prevailing_use(double khz, string? region, string mode) =>
        Assert.Equal(mode, BandPlan.BandPlanMode(khz, RegionNamed(region)));

    private static IaruRegion? RegionNamed(string? region) => region switch
    {
        "R1" => IaruRegion.R1,
        "R2" => IaruRegion.R2,
        "R3" => IaruRegion.R3,
        "FCC" => IaruRegion.Fcc,
        _ => null,
    };

    /// <summary>F285 L06: the category cases of mode_cases.json (embedded), shared with the server, the app and the site.</summary>
    public static TheoryData<string, string> CategoryCases()
    {
        using var file = typeof(BandPlan).Assembly.GetManifestResourceStream(BandPlan.ModeCasesResource)!;
        using var doc = JsonDocument.Parse(file);
        var data = new TheoryData<string, string>();
        foreach (var c in doc.RootElement.GetProperty("category").EnumerateArray())
        {
            data.Add(c.GetProperty("mode").GetString()!, c.GetProperty("category").GetString()!);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CategoryCases))]
    public void Groups_modes_as_the_shared_fixture(string mode, string category)
    {
        ModeCategory? expected = category switch
        {
            "cw" => ModeCategory.Cw,
            "phone" => ModeCategory.Phone,
            "digital" => ModeCategory.Digital,
            _ => null,
        };

        Assert.Equal(expected, BandPlan.CategoryOf(mode));
    }

    [Theory]
    [InlineData(291, "NA", IaruRegion.Fcc)]
    [InlineData(248, "EU", IaruRegion.R1)]
    [InlineData(15, "AS", IaruRegion.R1)]
    [InlineData(339, "AS", IaruRegion.R3)]
    [InlineData(100, "SA", IaruRegion.R2)]
    [InlineData(null, null, null)]
    public void Picks_the_band_plan_region(int? dxcc, string? continent, IaruRegion? expected) =>
        Assert.Equal(expected, BandPlan.RegionOf(dxcc, continent));
}

public sealed record BandPlanCase(double Khz, string? Region, string? Comment, string? Spotter, string Mode, string? Source, string? Note)
{
    public override string ToString() => FormattableString.Invariant($"{Khz} {Region} '{Comment}' {Note}");
}
