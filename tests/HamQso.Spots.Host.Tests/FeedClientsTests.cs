using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;
using HamQso.Spots.Infrastructure.Http;
using HamQso.Spots.Infrastructure.Proxy;
using HamQso.Spots.Infrastructure.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace HamQso.Spots.Host.Tests;

/// <summary>
/// The HTTP clients that call outside, as the real Host registers them. B26: SOTA asks for the app name and a
/// callsign. B361 (rule of Elia): every other source gets nothing that says HamQSO or us: no User-Agent, no
/// appcontact, no callsign, no hamqso.app, no cookies, no trace headers.
/// </summary>
public sealed class FeedClientsTests : IDisposable
{
    private readonly TestHost host = new();

    public FeedClientsTests()
    {
        host.Settings["CallsignDirectory:Enabled"] = "true";
        host.Settings["Stations:Enabled"] = "true";
    }

    public void Dispose() => host.Dispose();

    /// <summary>What says HamQSO or us: none of it may go to a source other than SOTA.</summary>
    private static readonly string[] Ours = ["hamqso", "IU4VRB", "appcontact"];

    private static readonly string[] NamedClients = ["HamQTH", "DXSummit", "POTA", "WWFF", "IRbnNodeSource", "IStationSourceFeeds"];

    private static readonly Type[] Registers =
    [
        typeof(FccRegistryProvider), typeof(MicRegistryProvider), typeof(AnatelRegistryProvider),
        typeof(BnetzaRegistryProvider), typeof(UkeRegistryProvider), typeof(SubtelRegistryProvider),
        typeof(TraficomRegistryProvider), typeof(NkomRegistryProvider), typeof(CtuRegistryProvider),
        typeof(AkosRegistryProvider), typeof(NmhhRegistryProvider),
    ];

    /// <summary>The client names of everything that calls outside (typed clients are named after their type).</summary>
    public static TheoryData<string> Anonymous() => new(NamedClients.Concat(Registers.Select(t => t.Name)));

    [Fact]
    public void Every_spot_feed_and_register_is_one_of_the_checked_clients()
    {
        var anonymous = Anonymous().Select(row => row.Data).ToHashSet(StringComparer.Ordinal);
        foreach (var (feed, _, _) in SpotSourceFactory.Feeds)
        {
            Assert.True(feed.Name == "SOTA" || anonymous.Contains(feed.Name), $"{feed.Name} is not checked");
        }
        foreach (var registry in host.Services.GetServices<ICallsignRegistryProvider>())
        {
            Assert.Contains(registry.GetType().Name, anonymous);
        }
    }

    [Fact]
    public void SOTA_still_asks_with_the_app_name_and_the_callsign()
    {
        var (http, handler) = Client("SOTA");
        using var _ = http;

        Assert.Equal("HamQSO/1.0 (IU4VRB; +https://hamqso.app)", http.DefaultRequestHeaders.UserAgent.ToString());
        Assert.False(handler.UseCookies);
        Assert.Null(handler.ActivityHeadersPropagator);
    }

    [Theory]
    [MemberData(nameof(Anonymous))]
    public void The_other_sources_are_asked_with_nothing_that_says_HamQSO_or_us(string name)
    {
        var (http, handler) = Client(name);
        using var _ = http;
        var headers = http.DefaultRequestHeaders;

        Assert.Empty(headers.UserAgent);
        Assert.Null(headers.From);
        Assert.Null(headers.Referrer);
        var all = headers.ToString();
        foreach (var ours in Ours)
        {
            Assert.DoesNotContain(ours, all, StringComparison.OrdinalIgnoreCase);
        }
        Assert.False(handler.UseCookies);
        Assert.Null(handler.ActivityHeadersPropagator);
    }

    [Fact]
    public void Japan_refuses_requests_without_a_browser_User_Agent_so_it_gets_a_generic_one()
    {
        Assert.Equal(OutboundHttp.GenericUserAgent, MicRegistryProvider.UserAgent);
        Assert.StartsWith("Mozilla/5.0 (", OutboundHttp.GenericUserAgent, StringComparison.Ordinal);
        foreach (var ours in Ours)
        {
            Assert.DoesNotContain(ours, OutboundHttp.GenericUserAgent, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void B369_the_proxy_client_has_no_cookies_no_trace_headers_and_no_automatic_redirects()
    {
        var (http, handler) = Client(UpstreamProxy.ClientName);
        using var _ = http;

        Assert.Empty(http.DefaultRequestHeaders);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.ActivityHeadersPropagator);
        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public async Task B369_on_the_wire_the_proxy_sends_no_trace_headers_even_inside_a_traced_request()
    {
        var (http, _) = Client(UpstreamProxy.ClientName);
        using var __ = http;

        var head = await HeadSentInsideATracedRequestAsync(http);

        Assert.StartsWith("GET /api ", head, StringComparison.Ordinal);
        foreach (var trace in new[] { "traceparent", "tracestate", "baggage", "Correlation-Context", "Request-Id" })
        {
            Assert.DoesNotContain(trace, head, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task B369_control_a_plain_client_does_send_the_trace_headers_so_the_wire_test_can_see_them()
    {
        using var http = new HttpClient(new SocketsHttpHandler());

        var head = await HeadSentInsideATracedRequestAsync(http);

        Assert.Contains("traceparent:", head, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("baggage:", head, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The request head <paramref name="http"/> sends to a loopback listener inside an Activity with baggage.</summary>
    private static async Task<string> HeadSentInsideATracedRequestAsync(HttpClient http)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var ct = TestContext.Current.CancellationToken;
        var received = ReadRequestHeadAsync(listener, ct);
        using var activity = new Activity("incoming").SetIdFormat(ActivityIdFormat.W3C).AddBaggage("k", "v").Start();

        using var response = await http.GetAsync(new Uri($"http://127.0.0.1:{port}/api"), ct);

        return await received;
    }

    /// <summary>The request line and headers of the first request, answered with an empty 200.</summary>
    private static async Task<string> ReadRequestHeadAsync(TcpListener listener, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        var stream = client.GetStream();
        var head = new StringBuilder();
        var buffer = new byte[4096];
        while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            head.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), ct);
        return head.ToString();
    }

    /// <summary>
    /// The named client (the caller disposes it) and its socket handler, which stays the factory's (pooled, not
    /// disposed here). A name the Host does not register gets the factory's default handler, which keeps cookies: the
    /// cookie check fails, so a wrong name cannot pass.
    /// </summary>
    private (HttpClient Http, SocketsHttpHandler Handler) Client(string name)
    {
        var http = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        HttpMessageHandler? handler = host.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
        while (handler is DelegatingHandler delegating) handler = delegating.InnerHandler;
        return (http, Assert.IsType<SocketsHttpHandler>(handler));
    }
}
