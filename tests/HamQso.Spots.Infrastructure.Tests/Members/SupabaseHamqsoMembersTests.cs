using System.Net;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Members;
using HamQso.Spots.Infrastructure.Supabase;
using Microsoft.Extensions.Options;

namespace HamQso.Spots.Infrastructure.Tests.Members;

/// <summary>F172: the HamQSO members are the backend's <c>hamqso_member_bases</c>, read with the secret key in pages.</summary>
public sealed class SupabaseHamqsoMembersTests
{
    private static readonly SupabaseOptions Supabase = new() { Url = new Uri("https://example.supabase.co"), SecretKey = "sb_secret_test" };

    [Fact]
    public async Task The_members_are_the_backend_rpc_with_the_secret_key_in_pages_of_1000()
    {
        var seen = new List<(string Url, string? Key, string Body)>();
        var calls = 0;
        var source = new SupabaseHamqsoMembers(Options.Create(Supabase), new HttpClient(new StubHandler(_ =>
        {
            var rows = calls++ == 0
                ? Enumerable.Range(0, SupabaseRpcPages.PageSize).Select(i => $"{{\"base\":\"IU{i}FAB\"}}")
                : ["{\"base\":\"IK3ASK\"}", "{\"base\":null}"];
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"[{string.Join(',', rows)}]") };
        }, seen)));

        var all = await source.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SupabaseRpcPages.PageSize + 1, all.Count);
        Assert.Equal("IK3ASK", all[^1]);
        Assert.Equal(2, seen.Count);
        Assert.Equal("https://example.supabase.co/rest/v1/rpc/hamqso_member_bases?order=base&limit=1000&offset=0", seen[0].Url);
        Assert.Contains("offset=1000", seen[1].Url, StringComparison.Ordinal);
        Assert.All(seen, s => Assert.Equal(("sb_secret_test", "{}"), (s.Key, s.Body)));
    }

    [Fact]
    public async Task An_error_of_the_backend_is_an_error_not_an_empty_list()
    {
        var source = new SupabaseHamqsoMembers(Options.Create(Supabase), new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError), null)));

        await Assert.ThrowsAsync<HttpRequestException>(() => source.LoadAsync(TestContext.Current.CancellationToken));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer, List<(string, string?, string)>? seen) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            seen?.Add((request.RequestUri!.ToString(), request.Headers.TryGetValues("apikey", out var k) ? k.Single() : null, body));
            return answer(request);
        }
    }
}
