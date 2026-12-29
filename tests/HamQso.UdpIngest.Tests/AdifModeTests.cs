using System.Text.Json;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Tests;

/// <summary>F285 1.15 (L27): modes as the app keeps them, from the one table adif_modes.json (shared with the app).</summary>
public class AdifModeTests
{
    private static readonly Lazy<JsonElement[]> Cases = new(() =>
    {
        using var file = typeof(AdifMode).Assembly.GetManifestResourceStream(AdifMode.ResourceName)!;
        using var doc = JsonDocument.Parse(file);
        return [.. doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.Clone())];
    });

    public static TheoryData<int> CaseIndexes() => new(Enumerable.Range(0, Cases.Value.Length));

    [Theory]
    [MemberData(nameof(CaseIndexes))]
    public void Modes_are_kept_as_the_app_keeps_them(int index)
    {
        var c = Cases.Value[index];

        var (mode, submode) = AdifMode.Of(c.GetProperty("mode").GetString(), c.GetProperty("submode").GetString());

        Assert.Equal((c.GetProperty("expect_mode").GetString(), c.GetProperty("expect_submode").GetString()), (mode, submode));
    }
}
