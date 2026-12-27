using HamQso.Spots.Domain.Spots;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace HamQso.Spots.Host.Tests;

public class SpotQueryParserTests
{
    private static SpotQuery? Parse(string query, out string? error)
    {
        var values = QueryHelpersParse(query);
        return SpotQueryParser.Parse(name => values.TryGetValue(name, out var v) ? v : StringValues.Empty, out error);
    }

    private static Dictionary<string, StringValues> QueryHelpersParse(string query) =>
        new QueryString(query).HasValue ? new Dictionary<string, StringValues>(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query)) : [];

    [Fact]
    public void Program_band_mode_limit_and_since_seq_are_read()
    {
        var q = Parse("?program=dx&band=20m&band=40m,other&mode=cw&limit=50&since_seq=1041", out var error)!;

        Assert.Null(error);
        Assert.Equal(SpotProgram.Dx, q.Filter.Program);
        Assert.Equal(["20m", "40m", "other"], q.Filter.Bands);
        Assert.Equal(["cw"], q.Filter.Modes);
        Assert.Equal((50, 1041L), (q.Limit, q.SinceSeq));
    }

    [Fact]
    public void Only_the_program_is_required()
    {
        var q = Parse("?program=pota", out _)!;

        Assert.Equal((SpotProgram.Pota, 0, 0, (int?)null, (long?)null), (q.Filter.Program, q.Filter.Bands.Count, q.Filter.Modes.Count, q.Limit, q.SinceSeq));
    }

    [Fact]
    public void B633_the_filters_of_the_DX_list_are_read()
    {
        var q = Parse("?program=dx&dx_continent=AS&dxcc=339,318&dxcc_not=291&heard_from=Z15&wpm=15-25", out var error)!;

        Assert.Null(error);
        Assert.Equal(("AS", "Z15"), (q.Filter.DxContinent, q.Filter.HeardFrom));
        Assert.Equal([339, 318], q.Filter.Dxcc);
        Assert.Equal([291], q.Filter.DxccExcluded);
        Assert.Equal(new Application.Ports.SpeedRange(15, 25), q.Filter.Wpm);
        Assert.Equal(new Application.Ports.SpeedRange(40, null), Parse("?program=rbn&wpm=40-", out _)!.Filter.Wpm);
    }

    [Fact]
    public void B633_an_app_that_sends_no_filter_gets_every_spot()
    {
        var filter = Parse("?program=dx&band=20m", out _)!.Filter;

        Assert.Equal((null, 0, 0, null, null), (filter.DxContinent, filter.Dxcc.Count, filter.DxccExcluded.Count, filter.HeardFrom, filter.Wpm));
    }

    [Theory]
    [InlineData("dx_continent=XX")]
    [InlineData("dxcc=italy")]
    [InlineData("dxcc_not=0")]
    [InlineData("heard_from=Z41")]
    [InlineData("heard_from=AN")]
    [InlineData("wpm=25-15")]
    [InlineData("wpm=fast")]
    public void B633_a_wrong_filter_is_refused(string parameter)
    {
        Assert.Null(Parse($"?program=dx&{parameter}", out var error));
        Assert.Contains(parameter.Split('=')[0], error, StringComparison.Ordinal);
    }

    [Fact]
    public void F183_the_RBN_skimmers_are_one_more_program()
    {
        var q = Parse("?program=rbn&band=20m&mode=cw", out var error)!;

        Assert.Null(error);
        Assert.Equal(SpotProgram.Rbn, q.Filter.Program);
    }

    [Theory]
    [InlineData("", "program")]
    [InlineData("?program=RBN", "program")]
    [InlineData("?program=dx&band=11m", "band")]
    [InlineData("?program=dx&mode=ssb", "mode")]
    [InlineData("?program=dx&limit=-1", "limit")]
    [InlineData("?program=dx&since_seq=abc", "since_seq")]
    public void A_wrong_query_says_what_is_wrong(string query, string about)
    {
        Assert.Null(Parse(query, out var error));
        Assert.Contains(about, error, StringComparison.Ordinal);
    }
}
