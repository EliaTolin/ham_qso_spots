using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Http;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HamQso.Spots.Infrastructure.Auth;

/// <summary>
/// Verifies a Supabase access token with the public keys (JWKS, ES256) of the
/// project that issued it, kept for <see cref="KeysLifetime"/>. Accepted
/// projects: HamQSO (<see cref="SupabaseOptions.Url"/>) and the readers
/// (<see cref="SupabaseOptions.ReaderUrls"/>, HamQRG). Issuer, audience
/// "authenticated" and expiry are checked; no shared secret is needed.
/// </summary>
public sealed class SupabaseJwtValidator : ITokenValidator, IDisposable
{
    public static readonly TimeSpan KeysLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A forged token with an unknown key must not make every connection hit
    /// Supabase: at most one forced refresh, or one retry after a failure, per minute
    /// and per project. The minute starts when the call ends (B532): who waited for it does not call again.
    /// </summary>
    public static readonly TimeSpan MinRefresh = TimeSpan.FromMinutes(1);

    /// <summary>B532: with Supabase silent, who connects waits this long at most, then the keys we have are used.</summary>
    public static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    private readonly JsonWebTokenHandler handler = new();
    private readonly HttpClient http;
    private readonly TimeProvider time;
    private readonly SupabaseTimeouts timeouts;

    /// <summary>
    /// By issuer. A token of any other issuer is refused before any request:
    /// the keys are fetched only from the configured projects.
    /// </summary>
    private readonly Dictionary<string, ProjectKeys> projects;

    public SupabaseJwtValidator(IOptions<SupabaseOptions> options, HttpClient http, TimeProvider time, SupabaseTimeouts timeouts)
    {
        this.http = http;
        this.time = time;
        this.timeouts = timeouts;
        projects = new[] { new ProjectKeys(new Uri(options.Value.Url, "auth/v1"), false) }
            .Concat(options.Value.ReaderUrls.Select(url => new ProjectKeys(new Uri(url, "auth/v1"), true)))
            .DistinctBy(p => p.Issuer)
            .ToDictionary(p => p.Issuer);
    }

    public async Task<TokenUser?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || !handler.CanReadToken(token)) return null;
        if (!projects.TryGetValue(IssuerOf(token) ?? "", out var project)) return null;
        var result = await ValidateAsync(token, project, await KeysAsync(project, false, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        // A new signing key (rotation): fetch the set again once.
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            result = await ValidateAsync(token, project, await KeysAsync(project, true, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        }
        return result.IsValid ? UserOf((JsonWebToken)result.SecurityToken, project) : null;
    }

    /// <summary>"sub" and "is_anonymous" (Supabase anonymous sign-in) of a verified token.</summary>
    private static TokenUser UserOf(JsonWebToken token, ProjectKeys project) =>
        new(token.Subject ?? "", project.IsReader, token.TryGetPayloadValue<bool>("is_anonymous", out var anonymous) && anonymous);

    public void Dispose()
    {
        foreach (var project in projects.Values) project.Refreshing.Dispose();
    }

    /// <summary>The unverified "iss" claim, only to pick the project whose keys check it.</summary>
    private string? IssuerOf(string token)
    {
        try
        {
            return handler.ReadJsonWebToken(token).Issuer;
        }
        catch (Exception e) when (e is ArgumentException or SecurityTokenException)
        {
            return null;
        }
    }

    private bool NeedsFetch(ProjectKeys project, bool force) =>
        force ? time.GetUtcNow() - project.LastForced >= MinRefresh : time.GetUtcNow() >= project.KeysUntil;

    private Task<TokenValidationResult> ValidateAsync(string token, ProjectKeys project, IList<SecurityKey> signingKeys) =>
        handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            IssuerSigningKeys = signingKeys,
            ValidIssuer = project.Issuer,
            ValidAudience = "authenticated",
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
            LifetimeValidator = (notBefore, expires, _, _) => IsCurrent(notBefore, expires),
        });

    private bool IsCurrent(DateTime? notBefore, DateTime? expires)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return expires is { } e && now < e + ClockSkew && (notBefore is not { } nb || now >= nb - ClockSkew);
    }

    private async Task<IList<SecurityKey>> KeysAsync(ProjectKeys project, bool force, CancellationToken cancellationToken)
    {
        if (!NeedsFetch(project, force)) return project.Keys;
        await project.Refreshing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!NeedsFetch(project, force)) return project.Keys;
            try
            {
                // Not cancelled with the caller: one that gives up earlier would leave the call uncounted, and the next would repeat it.
                var json = await http.GetStringAsync(new Uri($"{project.Issuer}/.well-known/jwks.json"), CancellationToken.None).ConfigureAwait(false);
                project.Keys = new JsonWebKeySet(json).GetSigningKeys();
                project.KeysUntil = time.GetUtcNow() + KeysLifetime;
            }
            catch (Exception e) when (e is HttpRequestException or ArgumentException or TaskCanceledException)
            {
                // Supabase not answering: keep the keys we have and try again in a minute.
                if (e is TaskCanceledException) timeouts.Add("keys", http.Timeout);
                project.KeysUntil = time.GetUtcNow() + MinRefresh;
            }
            finally
            {
                if (force) project.LastForced = time.GetUtcNow();
            }
            return project.Keys;
        }
        finally
        {
            project.Refreshing.Release();
        }
    }

    /// <summary>The cached public keys of one project, refreshed on their own.</summary>
    private sealed class ProjectKeys(Uri authUrl, bool isReader)
    {
        public string Issuer { get; } = authUrl.ToString();

        /// <summary>A reader project (HamQRG): its users only read.</summary>
        public bool IsReader { get; } = isReader;

        public SemaphoreSlim Refreshing { get; } = new(1, 1);

        public IList<SecurityKey> Keys { get; set; } = [];

        public DateTimeOffset KeysUntil { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset LastForced { get; set; } = DateTimeOffset.MinValue;
    }
}
