using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HamQso.Spots.Infrastructure.Tests.Auth;

/// <summary>Access tokens signed in the test and the public keys (JWKS) to check them. Also used by the Host tests (linked file).</summary>
internal static class SignedTokens
{
    public const string Issuer = "https://example.supabase.co/auth/v1";

    /// <summary>The tokens are valid from a minute before to an hour after.</summary>
    public static readonly DateTimeOffset Now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

    public static string Token(ECDsa key, string kid, DateTimeOffset? expires = null, string issuer = Issuer, string audience = "authenticated", bool anonymous = false) =>
        new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = Now.AddMinutes(-1).UtcDateTime,
            NotBefore = Now.AddMinutes(-1).UtcDateTime,
            Expires = (expires ?? Now.AddHours(1)).UtcDateTime,
            Claims = new Dictionary<string, object> { ["sub"] = "8f2c-user-id", ["role"] = "authenticated", ["is_anonymous"] = anonymous },
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(key) { KeyId = kid }, SecurityAlgorithms.EcdsaSha256),
        });

    public static string Jwks(ECDsa key, string kid)
    {
        var p = key.ExportParameters(false);
        return JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new { kty = "EC", crv = "P-256", alg = "ES256", use = "sig", kid, x = Base64UrlEncoder.Encode(p.Q.X), y = Base64UrlEncoder.Encode(p.Q.Y) },
            },
        });
    }
}
