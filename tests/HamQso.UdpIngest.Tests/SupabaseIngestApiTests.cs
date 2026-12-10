using System.Net;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.UdpIngest.Ingest;
using Microsoft.Extensions.Options;

namespace HamQso.UdpIngest.Tests;

/// <summary>The F261 RPCs: the ports read in pages, an answer that is not PostgREST kept as a backend problem.</summary>
public sealed class SupabaseIngestApiTests
{
    private static readonly IOptions<SupabaseOptions> Supabase =
        Options.Create(new SupabaseOptions { Url = new Uri("https://example.supabase.co"), SecretKey = "sb_secret_test" });

    private static SupabaseIngestApi Api(Func<HttpRequestMessage, HttpResponseMessage> answer) => new(new HttpClient(new Answer(answer)), Supabase);

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task The_active_ports_are_read_in_pages_of_1000_ordered_by_port_with_the_secret_key()
    {
        var urls = new List<string>();
        var api = Api(request =>
        {
            urls.Add(request.RequestUri!.ToString());
            Assert.Equal("sb_secret_test", request.Headers.GetValues("apikey").Single());
            return urls.Count == 1
                ? Ok($"[{string.Join(',', Enumerable.Range(20000, 1000).Select(p => $"{{\"port\":{p}}}"))}]")
                : Ok("[{\"port\":29999},{\"port\":null}]");
        });

        var ports = await api.ActivePortsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1001, ports.Count);
        Assert.Contains(29999, ports);
        Assert.Equal(
            ["https://example.supabase.co/rest/v1/rpc/log_ports_active?order=port&limit=1000&offset=0",
             "https://example.supabase.co/rest/v1/rpc/log_ports_active?order=port&limit=1000&offset=1000"], urls);
    }

    [Fact]
    public async Task The_ports_unreadable_are_a_backend_problem_and_the_list_in_use_is_kept()
    {
        await Assert.ThrowsAsync<BackendUnavailableException>(() =>
            Api(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)).ActivePortsAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<BackendUnavailableException>(() =>
            Api(_ => Ok("<html>bad gateway</html>")).ActivePortsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_answer_200_that_is_not_json_keeps_the_QSO_to_send_it_again()
    {
        var api = Api(_ => Ok("<html>maintenance</html>"));
        var qso = new PendingQso(20001, "WSJT-X", Parsing.PacketFormat.Wsjtx, new System.Text.Json.Nodes.JsonObject { ["call"] = "K1ABC" },
            DateTimeOffset.UnixEpoch);

        var e = await Assert.ThrowsAsync<BackendUnavailableException>(() => api.IngestQsoAsync(qso, TestContext.Current.CancellationToken));
        Assert.Contains("not JSON", e.Message, StringComparison.Ordinal);
    }

    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}
