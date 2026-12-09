using System.Net;
using System.Text;
using HamQso.Spots.Infrastructure.StationSources;

namespace HamQso.Spots.Infrastructure.Tests.StationSources;

/// <summary>F257: the requests to the sources say nothing of HamQSO, ask only when the list changed and read 404 as "not a POTA user".</summary>
public sealed class StationSourceFeedsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "stations", name);

    private readonly FakeSources sources = new();

    public void Dispose() => sources.Dispose();

    private StationSourceFeeds Feeds()
    {
        var http = new HttpClient(sources, disposeHandler: false);
        StationSourceFeeds.Configure(http);
        return new StationSourceFeeds(http);
    }

    [Fact]
    public async Task No_request_carries_User_Agent_From_Referer_Origin_or_appcontact()
    {
        sources.Answer = r => r.RequestUri!.Host switch
        {
            "lotw.arrl.org" => Ok(File.ReadAllText(Fixture("lotw-user-activity.csv"))),
            "www.eqsl.cc" => Ok(File.ReadAllText(Fixture("AGMemberListDated.txt"))),
            "retrieve.pskreporter.info" => Ok(File.ReadAllText(Fixture("psk-query.xml"))),
            _ => Ok(File.ReadAllText(Fixture("pota-user.json"))),
        };
        var feeds = Feeds();

        await feeds.LotwAsync(null, TestContext.Current.CancellationToken);
        await feeds.EqslAgAsync(null, TestContext.Current.CancellationToken);
        await feeds.PskLocatorsAsync(TestContext.Current.CancellationToken);
        await feeds.PotaAsync("K4SWL", Now, TestContext.Current.CancellationToken);

        Assert.Equal(4, sources.Requests.Count);
        foreach (var request in sources.Requests)
        {
            Assert.Empty(request.Headers.UserAgent);
            Assert.False(request.Headers.Contains("From"));
            Assert.Null(request.Headers.Referrer);
            Assert.False(request.Headers.Contains("Origin"));
            Assert.DoesNotContain("appcontact", request.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("hamqso", request.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal("https://retrieve.pskreporter.info/query?flowStartSeconds=-360&rronly=0", sources.Requests[2].RequestUri!.ToString());
        Assert.Equal("https://api.pota.app/stats/user/K4SWL", sources.Requests[3].RequestUri!.ToString());
    }

    [Fact]
    public void The_handler_sends_no_trace_headers_and_no_cookies()
    {
        using var handler = HamQso.Spots.Infrastructure.Http.OutboundHttp.CreateHandler();
        Assert.Null(handler.ActivityHeadersPropagator);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public async Task A_list_is_asked_with_its_ETag_and_304_means_unchanged()
    {
        sources.Answer = r => r.Headers.IfNoneMatch.Any(e => e.Tag == "\"lotw-1\"")
            ? new HttpResponseMessage(HttpStatusCode.NotModified)
            : Ok("K1ABC,2026-12-07,15:21:03\n", "\"lotw-2\"");
        var feeds = Feeds();

        Assert.Null(await feeds.LotwAsync("\"lotw-1\"", TestContext.Current.CancellationToken));
        var download = await feeds.LotwAsync("\"lotw-0\"", TestContext.Current.CancellationToken);

        Assert.Equal("\"lotw-2\"", download?.ETag);
        Assert.Equal("K1ABC", Assert.Single(download!.Rows).Callsign);
    }

    [Fact]
    public async Task EQSL_AG_list_with_its_ETag()
    {
        sources.Answer = _ => Ok(File.ReadAllText(Fixture("AGMemberListDated.txt")), "\"eqsl-1\"");

        var download = await Feeds().EqslAgAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(3, download?.Rows.Count);
        Assert.Equal("\"eqsl-1\"", download?.ETag);
    }

    [Fact]
    public async Task POTA_404_is_a_callsign_that_is_not_a_POTA_user()
    {
        sources.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("\"Callsign not found\"") };

        var profile = await Feeds().PotaAsync("K1ABC", Now, TestContext.Current.CancellationToken);

        Assert.False(profile.Found);
        Assert.Equal(Now, profile.CheckedAt);
    }

    [Fact]
    public async Task Any_other_error_is_an_error()
    {
        sources.Answer = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);

        await Assert.ThrowsAsync<HttpRequestException>(() => Feeds().PotaAsync("K1ABC", Now, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(() => Feeds().PskLocatorsAsync(TestContext.Current.CancellationToken));
    }

    private static HttpResponseMessage Ok(string body, string? etag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
        if (etag is not null) response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
        return response;
    }

    private sealed class FakeSources : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Answer(request));
        }
    }
}
