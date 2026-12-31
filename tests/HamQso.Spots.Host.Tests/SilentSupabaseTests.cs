using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure.Auth;
using HamQso.Spots.Infrastructure.Tests.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Host.Tests;

/// <summary>
/// B532: "if Supabase takes the call and does not answer, the spots stop for up to 100 seconds". The clients are the
/// ones the real Host registers, with their real time limits (10 s the alerts, 5 s the keys); only Supabase is fake.
/// B538: the same for the REST calls, which share the keys with the broker check.
/// </summary>
public sealed class SilentSupabaseTests : IDisposable
{
    private readonly TestHost host = new();
    private readonly FakeSupabase supabase = new();
    private readonly FakeTimeProvider time = new(SignedTokens.Now);
    private readonly SpotLog spots = new();
    private readonly WebApplicationFactory<Program> server;

    public SilentSupabaseTests()
    {
        host.Settings["Supabase:Url"] = "https://example.supabase.co";
        server = host.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.ConfigureHttpClientDefaults(c => c.ConfigurePrimaryHttpMessageHandler(() => supabase));
            s.AddSingleton<TimeProvider>(time);
            // The real token check: only the fake one of TestHost goes.
            s.Remove(s.Last(d => d.ServiceType == typeof(ITokenValidator)));
            s.RemoveAll<ICallsignDirectoryReader>();
            s.AddSingleton<ISpotStore>(spots);
            s.AddSingleton<ISpotPublisher>(spots);
        }));
    }

    public void Dispose()
    {
        server.Dispose();
        host.Dispose();
        supabase.Dispose();
    }

    [Fact]
    public async Task With_the_alerts_silent_the_spots_come_out_and_the_alert_is_sent_again_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var ingest = server.Services.GetRequiredService<IngestSpots>();
        var alerts = server.Services.GetRequiredService<AlertQueue>();
        supabase.SilentCalls = 1;
        await ingest.HandleAsync(new SpotBatch("DXFun", [Dx("JA1ABC")]), ct);
        var sending = alerts.SendDueAsync(ct);

        await ingest.HandleAsync(new SpotBatch("DXFun", [Dx("VK2XYZ")]), ct).WaitAsync(TimeSpan.FromSeconds(2), ct);

        Assert.Equal(["JA1ABC", "VK2XYZ"], spots.Published.Where(p => p.Topic == "spots/dx/20m/cw").Select(p => p.Callsign));
        Assert.False(sending.IsCompleted);
        await sending.WaitAsync(TimeSpan.FromSeconds(15), ct);
        for (var minute = 0; minute < 14; minute++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await alerts.SendDueAsync(ct);
        }
        Assert.Equal(["JA1ABC", "VK2XYZ", "JA1ABC"], supabase.Calls.Select(CallsignIn));
        Assert.Single(host.Logs.Lines, l => l.Contains("Supabase alerts: no answer in 10 s (timeout number 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_the_keys_expired_and_Supabase_silent_ten_accesses_answer_in_about_5_seconds()
    {
        using var key = PublishedKey("key-1");
        var tokens = server.Services.GetRequiredService<ITokenValidator>();
        var token = SignedTokens.Token(key, "key-1");
        Assert.NotNull(await tokens.ValidateAsync(token, TestContext.Current.CancellationToken));
        time.Advance(SupabaseJwtValidator.KeysLifetime);
        supabase.SilentCalls = int.MaxValue;
        var watch = Stopwatch.StartNew();

        var users = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => tokens.ValidateAsync(token, TestContext.Current.CancellationToken)))
            .WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        Assert.All(users, Assert.NotNull);
        Assert.InRange(watch.Elapsed.TotalSeconds, 4, 8);
        Assert.Equal(2, supabase.Calls.Count);
        Assert.Single(host.Logs.Lines, l => l.Contains("Supabase keys: no answer in 5 s (timeout number 1", StringComparison.Ordinal));
    }

    /// <summary>B538: "with Supabase silent the REST calls answer 401 after about 10 s even to a user in order".</summary>
    [Fact]
    public async Task B538_with_the_keys_in_memory_and_Supabase_silent_REST_answers_at_once_also_with_the_keys_of_the_broker()
    {
        using var key = PublishedKey("key-1");
        var token = SignedTokens.Token(key, "key-1");
        Assert.Equal(HttpStatusCode.OK, await BrokerAccessAsync(token));
        supabase.SilentCalls = int.MaxValue;
        var watch = Stopwatch.StartNew();

        Assert.Equal(HttpStatusCode.OK, await RestAsync(token));
        Assert.Equal(HttpStatusCode.OK, await RestAsync(token));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
        Assert.Single(supabase.Calls);
    }

    [Fact]
    public async Task B538_without_keys_and_Supabase_silent_REST_refuses_and_asks_again_only_after_a_minute()
    {
        using var key = PublishedKey("key-1");
        var token = SignedTokens.Token(key, "key-1");
        supabase.SilentCalls = 2;
        Assert.Equal(HttpStatusCode.Unauthorized, await RestAsync(token));
        var watch = Stopwatch.StartNew();

        Assert.Equal(HttpStatusCode.Unauthorized, await RestAsync(token));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
        Assert.Equal(2, supabase.Calls.Count);
        time.Advance(SupabaseJwtValidator.MinRefresh);
        Assert.Equal(HttpStatusCode.OK, await RestAsync(token));
    }

    [Fact]
    public async Task B538_after_a_key_rotation_REST_takes_the_new_key_and_refuses_the_old_one()
    {
        using var oldKey = PublishedKey("key-1");
        Assert.Equal(HttpStatusCode.OK, await RestAsync(SignedTokens.Token(oldKey, "key-1")));
        using var newKey = PublishedKey("key-2");

        Assert.Equal(HttpStatusCode.OK, await RestAsync(SignedTokens.Token(newKey, "key-2")));
        Assert.Equal(HttpStatusCode.Unauthorized, await RestAsync(SignedTokens.Token(oldKey, "key-1")));

        Assert.Equal(2, supabase.Calls.Count);
    }

    [Fact]
    public async Task B538_with_the_keys_in_memory_REST_still_refuses_every_token_that_is_not_valid()
    {
        using var key = PublishedKey("key-1");
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(HttpStatusCode.OK, await RestAsync(SignedTokens.Token(key, "key-1")));

        string[] refused =
        [
            SignedTokens.Token(key, "key-1", expires: SignedTokens.Now.AddMinutes(-5)),
            SignedTokens.Token(otherKey, "key-1"),
            SignedTokens.Token(key, "key-1", issuer: "https://other.supabase.co/auth/v1"),
            SignedTokens.Token(key, "key-1", audience: "anon"),
            "not-a-jwt",
        ];
        foreach (var token in refused) Assert.Equal(HttpStatusCode.Unauthorized, await RestAsync(token));

        Assert.Single(supabase.Calls);
    }

    /// <summary>F412: the projects accepted are the ones of the real appsettings.json, HamQSO only.</summary>
    [Fact]
    public async Task F412_a_token_of_HamQRG_is_refused_and_HamQSO_still_reads()
    {
        using var key = PublishedKey("key-1");
        var hamqrg = SignedTokens.Token(key, "key-1", issuer: "https://dhmzkhipxvxtbbchvquc.supabase.co/auth/v1");

        Assert.Equal(HttpStatusCode.Unauthorized, await RestAsync(hamqrg));
        Assert.Equal(HttpStatusCode.Forbidden, await BrokerAccessAsync(hamqrg));
        Assert.Empty(supabase.Calls);

        var hamqso = SignedTokens.Token(key, "key-1");
        Assert.Equal(HttpStatusCode.OK, await RestAsync(hamqso));
        Assert.Equal(HttpStatusCode.OK, await BrokerAccessAsync(hamqso));
    }

    [Fact]
    public async Task B538_ten_REST_calls_together_fetch_the_keys_once()
    {
        using var key = PublishedKey("key-1");
        var token = SignedTokens.Token(key, "key-1");

        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => RestAsync(token)));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a));
        Assert.Single(supabase.Calls);
    }

    /// <summary>A new signing key, the only one Supabase publishes from now on.</summary>
    private ECDsa PublishedKey(string kid)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        supabase.Answer = SignedTokens.Jwks(key, kid);
        return key;
    }

    private async Task<HttpStatusCode> RestAsync(string token)
    {
        using var http = server.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var answer = await http.GetAsync(new Uri("/v1/spots?program=dx", UriKind.Relative), TestContext.Current.CancellationToken);
        return answer.StatusCode;
    }

    /// <summary>What Mosquitto asks when a client connects.</summary>
    private async Task<HttpStatusCode> BrokerAccessAsync(string token)
    {
        using var http = server.CreateClient();
        http.DefaultRequestHeaders.Add(TestHost.PortHeader, "8081");
        using var answer = await http.PostAsJsonAsync(new Uri("/mqtt/user", UriKind.Relative), new { username = "app", password = token, clientid = "c" }, TestContext.Current.CancellationToken);
        return answer.StatusCode;
    }

    private Spot Dx(string call) => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = call,
        Callsign = call,
        FrequencyKhz = 14025,
        SpotTime = time.GetUtcNow(),
        Feeds = ["DXFun"],
        Comment = "CW 599",
    };

    private static string CallsignIn(string body) => body.Contains("JA1ABC", StringComparison.Ordinal) ? "JA1ABC" : "VK2XYZ";

    /// <summary>Takes every call; does not answer the next <see cref="SilentCalls"/>.</summary>
    private sealed class FakeSupabase : HttpMessageHandler
    {
        public int SilentCalls { get; set; }

        public string Answer { get; set; } = "{}";

        /// <summary>The bodies received (empty for a GET).</summary>
        public ConcurrentQueue<string> Calls { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Enqueue(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            if (SilentCalls > 0)
            {
                SilentCalls--;
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            // Not at once, so calls made together do overlap.
            await Task.Delay(100, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer) };
        }
    }

    /// <summary>The archive and the broker in memory.</summary>
    private sealed class SpotLog : ISpotStore, ISpotPublisher
    {
        private long seq;

        public ConcurrentQueue<(string Topic, string Callsign)> Published { get; } = new();

        public Task<IReadOnlyList<Spot>> SaveAsync(IReadOnlyCollection<Spot> spots, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Spot>>([.. spots.Select(s => s with { Seq = Interlocked.Increment(ref seq) })]);

        public Task<IReadOnlyList<Spot>> LoadSinceAsync(DateTimeOffset since, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Spot>>([]);

        public Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(0);

        public Task PublishAsync(string topic, IReadOnlyList<Spot> spots, CancellationToken cancellationToken)
        {
            foreach (var spot in spots) Published.Enqueue((topic, spot.Callsign));
            return Task.CompletedTask;
        }
    }
}
