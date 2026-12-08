using System.Net;
using System.Text.Json;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure;

namespace HamQso.Spots.Host.Tests;

/// <summary>F247: GET /v1/spots/search on the real Host (see <see cref="TestHost"/>).</summary>
public sealed class SpotSearchApiTests : IDisposable
{
    private readonly TestHost host = new();

    public void Dispose() => host.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpResponseMessage> Get(string query, string? token = TestHost.ValidToken) =>
        host.Client(token: token).GetAsync(new Uri("/v1/spots/search" + query, UriKind.Relative), Ct);

    private static Spot Spot(string call, SpotProgram program = SpotProgram.Dx, double khz = 14285, string? reference = null) => new()
    {
        Program = program,
        Seq = 7,
        SpotKey = $"{call}_{program}",
        Callsign = call,
        FrequencyKhz = khz,
        SpotTime = DateTimeOffset.UtcNow.AddMinutes(-1),
        Feeds = ["DXFun"],
        Band = "20m",
        Mode = "USB",
        Reference = reference,
    };

    private static async Task<string> ErrorOf(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return body.RootElement.GetProperty("error").GetString()!;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("forged.token")]
    public async Task Without_a_valid_Supabase_token_it_is_refused(string? token)
    {
        using var response = await Get("?call=IU4V", token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_token_a_wrong_query_is_still_a_401()
    {
        using var response = await Get("", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?call=IU4V&khz=14074")]
    [InlineData("?call=IU4V&ref=US-1234")]
    [InlineData("?khz=14074&ref=US-1234")]
    [InlineData("?call=IU4V&call=IU4X")]
    [InlineData("?other=1")]
    public async Task Zero_or_more_than_one_parameter_is_a_400(string query)
    {
        using var response = await Get(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("give exactly one of call, khz or ref", await ErrorOf(response));
    }

    [Theory]
    [InlineData("?call=IU")]
    [InlineData("?call=")]
    [InlineData("?call=IU4%25")]
    [InlineData("?call=IU4VRBIU4VRBIU4VRBIU4")]
    public async Task A_callsign_too_short_too_long_or_not_a_callsign_is_a_400(string query)
    {
        using var response = await Get(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("call must be 3 to 20 letters, digits or /", await ErrorOf(response));
    }

    [Theory]
    [InlineData("?khz=abc")]
    [InlineData("?khz=0")]
    [InlineData("?khz=-14074")]
    [InlineData("?khz=")]
    public async Task A_wrong_frequency_is_a_400(string query)
    {
        using var response = await Get(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("khz must be a positive number", await ErrorOf(response));
    }

    [Theory]
    [InlineData("?ref=US1234")]
    [InlineData("?ref=IU4VRB")]
    [InlineData("?ref=")]
    public async Task A_reference_not_recognized_is_a_400(string query)
    {
        using var response = await Get(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("ref must be a POTA, SOTA or WWFF reference", await ErrorOf(response));
    }

    [Theory]
    [InlineData(TestHost.ValidToken)]
    [InlineData(TestHost.AnonymousToken)]
    [InlineData(TestHost.ReaderToken)]
    public async Task The_same_users_of_the_lists_may_search(string token)
    {
        using var response = await Get("?call=IU4V", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Nothing_found_is_an_empty_list()
    {
        using var response = await Get("?call=IU4V");

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("""{"spots":[]}""", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_callsign_found_has_the_same_shape_as_in_the_lists()
    {
        var spot = Spot("IU4VRB");
        host.Reader.Searched = [spot];

        using var response = await Get("?call=iu4v");

        Assert.Equal("IU4V", host.Reader.LastPrefix);
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        using var page = JsonDocument.Parse(SpotJson.Serialize(new SpotPage(7, false, [spot])));
        Assert.Equal(page.RootElement.GetProperty("spots").GetRawText(), answer.RootElement.GetProperty("spots").GetRawText());
    }

    [Fact]
    public async Task A_frequency_finds_the_spots_on_it_RBN_included()
    {
        host.Reader.Nearby = [Spot("K1ABC"), Spot("JA1RBN", SpotProgram.Rbn, 14285.5), Spot("FAR", khz: 14295)];

        using var response = await Get("?khz=14285");

        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["K1ABC", "JA1RBN"], answer.RootElement.GetProperty("spots").EnumerateArray().Select(s => s.GetProperty("callsign").GetString()));
    }

    [Fact]
    public async Task A_reference_finds_its_spots()
    {
        host.Reader.Searched = [Spot("K8RLE", SpotProgram.Pota, reference: "US-6701")];

        using var response = await Get("?ref=us-6701");

        Assert.Equal("US-6701", host.Reader.LastReference);
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("K8RLE", answer.RootElement.GetProperty("spots")[0].GetProperty("callsign").GetString());
    }

    [Fact]
    public async Task Over_60_searches_a_minute_the_user_gets_a_429_with_Retry_After()
    {
        var http = host.Client();
        for (var i = 0; i < 60; i++)
        {
            using var ok = await http.GetAsync(new Uri("/v1/spots/search?call=IU4V", UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var refused = await http.GetAsync(new Uri("/v1/spots/search?call=IU4V", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var other = await host.Client(token: TestHost.UserTokenPrefix + "other").GetAsync(new Uri("/v1/spots/search?call=IU4V", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task What_is_searched_never_reaches_the_log(string environment)
    {
        using var logged = new TestHost { Environment = environment };
        var http = logged.Client();

        using var call = await http.GetAsync(new Uri("/v1/spots/search?call=IU4VRB", UriKind.Relative), Ct);
        using var khz = await http.GetAsync(new Uri("/v1/spots/search?khz=14285.123", UriKind.Relative), Ct);
        using var reference = await http.GetAsync(new Uri("/v1/spots/search?ref=US-6701", UriKind.Relative), Ct);
        using var wrong = await http.GetAsync(new Uri("/v1/spots/search?call=IU", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, call.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var log = string.Join('\n', logged.Logs.Lines);
        Assert.DoesNotContain("IU4VRB", log, StringComparison.Ordinal);
        Assert.DoesNotContain("14285", log, StringComparison.Ordinal);
        Assert.DoesNotContain("US-6701", log, StringComparison.Ordinal);
        Assert.DoesNotContain("call=", log, StringComparison.Ordinal);
        Assert.DoesNotContain("spots/search", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_archive_down_the_error_is_logged_without_what_was_searched()
    {
        host.Reader.NearbyFailure = new InvalidOperationException("archive down");

        using var response = await Get("?khz=14285.123");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var log = string.Join('\n', host.Logs.Lines);
        Assert.Contains("archive down", log, StringComparison.Ordinal);
        Assert.DoesNotContain("14285", log, StringComparison.Ordinal);
        Assert.DoesNotContain("spots/search", log, StringComparison.Ordinal);
    }
}
