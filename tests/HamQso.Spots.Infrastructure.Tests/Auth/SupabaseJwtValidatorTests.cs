using System.Net;
using System.Security.Cryptography;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Auth;
using HamQso.Spots.Infrastructure.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static HamQso.Spots.Infrastructure.Tests.Auth.SignedTokens;

namespace HamQso.Spots.Infrastructure.Tests.Auth;

/// <summary>Tokens signed in the test with an ES256 key, published by a fake JWKS endpoint.</summary>
public sealed class SupabaseJwtValidatorTests : IDisposable
{
    /// <summary>A reader project (HamQRG): its users may read the spots too.</summary>
    private const string ReaderIssuer = "https://reader.supabase.co/auth/v1";

    private readonly ECDsa projectKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa readerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeTimeProvider time = new(Now);
    private readonly JwksHandler jwks;
    private readonly HttpClient http;
    private readonly SupabaseJwtValidator validator;

    public SupabaseJwtValidatorTests()
    {
        jwks = new JwksHandler(Jwks(projectKey, "key-1"), Jwks(readerKey, "reader-1"));
        http = new HttpClient(jwks) { Timeout = TimeSpan.FromSeconds(1) };
        validator = new SupabaseJwtValidator(
            Options.Create(new SupabaseOptions
            {
                Url = new Uri("https://example.supabase.co"),
                ReaderUrls = [new Uri("https://reader.supabase.co")],
            }),
            http,
            time,
            new SupabaseTimeouts(NullLogger<SupabaseTimeouts>.Instance));
    }

    public void Dispose()
    {
        validator.Dispose();
        http.Dispose();
        projectKey.Dispose();
        otherKey.Dispose();
        readerKey.Dispose();
    }

    private async Task<bool> Check(string token) => await validator.ValidateAsync(token, TestContext.Current.CancellationToken) is not null;

    [Fact]
    public async Task A_token_of_a_logged_in_HamQSO_user_is_accepted() =>
        Assert.True(await Check(Token(projectKey, "key-1")));

    [Fact]
    public async Task An_expired_token_is_refused() =>
        Assert.False(await Check(Token(projectKey, "key-1", expires: Now.AddMinutes(-5))));

    [Fact]
    public async Task A_token_signed_by_someone_else_is_refused() =>
        Assert.False(await Check(Token(otherKey, "key-1")));

    [Fact]
    public async Task A_token_of_another_project_is_refused() =>
        Assert.False(await Check(Token(projectKey, "key-1", issuer: "https://other.supabase.co/auth/v1")));

    [Fact]
    public async Task A_token_of_a_reader_project_is_accepted_with_its_own_keys() =>
        Assert.True(await Check(Token(readerKey, "reader-1", issuer: ReaderIssuer)));

    [Fact]
    public async Task A_reader_token_signed_with_the_HamQSO_key_is_refused() =>
        Assert.False(await Check(Token(projectKey, "key-1", issuer: ReaderIssuer)));

    [Fact]
    public async Task A_HamQSO_token_signed_with_the_reader_key_is_refused() =>
        Assert.False(await Check(Token(readerKey, "reader-1")));

    [Fact]
    public async Task A_token_of_an_unknown_project_fetches_no_keys()
    {
        Assert.False(await Check(Token(otherKey, "key-1", issuer: "https://attacker.example/auth/v1")));

        Assert.Equal(0, jwks.Requests);
    }

    [Fact]
    public async Task Forged_tokens_on_one_project_do_not_hold_back_the_rotation_of_the_other()
    {
        Assert.True(await Check(Token(projectKey, "key-1")));
        for (var i = 0; i < 10; i++) Assert.False(await Check(Token(otherKey, $"forged-{i}")));
        jwks.ReaderBody = Jwks(otherKey, "reader-2");

        Assert.True(await Check(Token(otherKey, "reader-2", issuer: ReaderIssuer)));
    }

    [Fact]
    public async Task An_anonymous_key_token_is_refused() =>
        Assert.False(await Check(Token(projectKey, "key-1", audience: "anon")));

    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwt")]
    [InlineData("sb_publishable_abc")]
    public async Task Garbage_is_refused(string token) => Assert.False(await Check(token));

    [Fact]
    public async Task The_public_keys_are_fetched_once_for_many_connections()
    {
        for (var i = 0; i < 20; i++) Assert.True(await Check(Token(projectKey, "key-1")));

        Assert.Equal(1, jwks.Requests);
    }

    [Fact]
    public async Task After_a_key_rotation_the_new_key_is_fetched_at_once()
    {
        Assert.True(await Check(Token(projectKey, "key-1")));
        jwks.Body = Jwks(otherKey, "key-2");

        Assert.True(await Check(Token(otherKey, "key-2")));
        Assert.Equal(2, jwks.Requests);
    }

    [Fact]
    public async Task Forged_tokens_with_unknown_keys_fetch_the_keys_at_most_once_a_minute()
    {
        Assert.True(await Check(Token(projectKey, "key-1")));

        for (var i = 0; i < 50; i++) Assert.False(await Check(Token(otherKey, $"forged-{i}")));

        Assert.Equal(2, jwks.Requests);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(await Check(Token(otherKey, "forged-late")));
        Assert.Equal(3, jwks.Requests);
    }

    [Fact]
    public async Task A_valid_token_tells_the_user_id_and_whether_it_comes_from_a_reader_project()
    {
        var ct = TestContext.Current.CancellationToken;

        var hamqso = await validator.ValidateAsync(Token(projectKey, "key-1"), ct);
        var reader = await validator.ValidateAsync(Token(readerKey, "reader-1", issuer: ReaderIssuer), ct);

        Assert.Equal(new TokenUser("8f2c-user-id", false, false), hamqso);
        Assert.Equal(new TokenUser("8f2c-user-id", true, false), reader);
    }

    [Fact]
    public async Task An_anonymous_user_is_told_by_the_is_anonymous_claim()
    {
        var user = await validator.ValidateAsync(Token(projectKey, "key-1", anonymous: true), TestContext.Current.CancellationToken);

        Assert.True(user!.IsAnonymous);
    }

    [Fact]
    public async Task When_Supabase_does_not_answer_the_token_is_refused_without_an_error()
    {
        jwks.Fail = true;

        Assert.False(await Check(Token(projectKey, "key-1")));
    }

    [Fact]
    public async Task B532_with_expired_keys_and_Supabase_silent_ten_accesses_together_wait_for_one_call_only()
    {
        Assert.True(await Check(Token(projectKey, "key-1")));
        time.Advance(SupabaseJwtValidator.KeysLifetime);
        GoSilent();

        var accesses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Check(Token(projectKey, "key-1"))));

        Assert.All(accesses, Assert.True);
        Assert.Equal(2, jwks.Requests);
    }

    [Fact]
    public async Task B532_with_Supabase_silent_unknown_keys_are_refused_and_ask_again_only_a_minute_after_the_call()
    {
        Assert.True(await Check(Token(projectKey, "key-1")));
        GoSilent();

        for (var i = 0; i < 10; i++) Assert.False(await Check(Token(otherKey, $"forged-{i}")));

        Assert.Equal(2, jwks.Requests);
        jwks.Silent = false;
        time.Advance(SupabaseJwtValidator.MinRefresh);
        Assert.False(await Check(Token(otherKey, "forged-late")));
        Assert.True(jwks.Requests > 2);
    }

    /// <summary>Who asked may give up (a closed app, a broker with a shorter limit): the call must still end and count.</summary>
    [Fact]
    public async Task B532_an_access_that_gives_up_leaves_the_call_to_the_others()
    {
        Assert.True(await Check(Token(projectKey, "key-1")));
        time.Advance(SupabaseJwtValidator.KeysLifetime);
        GoSilent();
        using var broker = new CancellationTokenSource();

        var first = validator.ValidateAsync(Token(projectKey, "key-1"), broker.Token);
        var second = Check(Token(projectKey, "key-1"));
        await broker.CancelAsync();

        Assert.True(await second);
        Assert.Equal(2, jwks.Requests);
        Assert.NotNull(await first);
    }

    [Fact]
    public async Task B532_a_new_key_is_taken_as_soon_as_Supabase_answers_again()
    {
        Assert.True(await Check(Token(projectKey, "key-1")));
        time.Advance(SupabaseJwtValidator.KeysLifetime);
        GoSilent();
        Assert.True(await Check(Token(projectKey, "key-1")));
        jwks.Silent = false;
        jwks.Body = Jwks(otherKey, "key-2");

        Assert.True(await Check(Token(otherKey, "key-2")));
        Assert.False(await Check(Token(readerKey, "key-3")));
    }

    /// <summary>Supabase takes the calls and never answers; each wait moves the clock by 100 s, as long as it lasted before B532.</summary>
    private void GoSilent()
    {
        jwks.Silent = true;
        jwks.GaveUp = () => time.Advance(TimeSpan.FromSeconds(100));
    }

    private sealed class JwksHandler(string body, string readerBody) : HttpMessageHandler
    {
        public string Body { get; set; } = body;

        public string ReaderBody { get; set; } = readerBody;

        public int Requests { get; private set; }

        public bool Fail { get; set; }

        /// <summary>Takes the call and never answers.</summary>
        public bool Silent { get; set; }

        /// <summary>Called when the caller stops waiting for a silent answer.</summary>
        public Action GaveUp { get; set; } = () => { };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Assert.Contains(url, new[] { $"{Issuer}/.well-known/jwks.json", $"{ReaderIssuer}/.well-known/jwks.json" });
            Requests++;
            if (Silent)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                finally
                {
                    GaveUp();
                }
            }
            return Fail
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(url.StartsWith(Issuer, StringComparison.Ordinal) ? Body : ReaderBody) };
        }
    }
}
