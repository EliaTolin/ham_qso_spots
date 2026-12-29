using System.Text.Json;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Tests.Spots;

/// <summary>
/// F285 (L10): the one QRT rule of a spot, <see cref="Spot.IsQrt"/>, used by the alerts, the spot on a
/// frequency and the search. Same cases as the app's isQrt (on_frequency_cases.json, comment_says_qrt).
/// </summary>
public class SpotQrtTests
{
    private static Spot Spot(SpotProgram program = SpotProgram.Dx, string? comment = null, bool qrt = false) => new()
    {
        Program = program,
        SpotKey = "K1ABC",
        Callsign = "K1ABC",
        FrequencyKhz = 14285,
        SpotTime = DateTimeOffset.UnixEpoch,
        Feeds = ["DXFun"],
        Qrt = qrt,
        Comment = comment,
    };

    public static TheoryData<string?, bool> SharedQrtComments()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "on_frequency_cases.json")));
        var data = new TheoryData<string?, bool>();
        foreach (var c in doc.RootElement.GetProperty("comment_says_qrt").EnumerateArray()) data.Add(c.GetProperty("comment").GetString(), c.GetProperty("qrt").GetBoolean());
        return data;
    }

    [Theory]
    [MemberData(nameof(SharedQrtComments))]
    public void A_comment_says_QRT_as_in_the_app(string? comment, bool qrt) => Assert.Equal(qrt, Spot(comment: comment).IsQrt());

    [Theory]
    [InlineData(SpotProgram.Dx)]
    [InlineData(SpotProgram.Pota)]
    [InlineData(SpotProgram.Sota)]
    [InlineData(SpotProgram.Wwff)]
    public void QRT_from_the_source_or_from_the_comment_counts_in_every_program(SpotProgram program)
    {
        Assert.True(Spot(program, comment: "qrt off to next peak").IsQrt());
        Assert.True(Spot(program, qrt: true).IsQrt());
        Assert.False(Spot(program, comment: "CQ POTA").IsQrt());
    }
}
