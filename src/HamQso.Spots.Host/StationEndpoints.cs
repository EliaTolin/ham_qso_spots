using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Host;

/// <summary>
/// F257: GET /v1/stations?call=CALL, the open data of a station (LoTW, eQSL AG, PSKReporter, POTA) for HamQSO
/// users with an account. Contract in docs/protocol.md. The callsign looked up is never written in the log.
/// </summary>
public static partial class StationEndpoints
{
    public const string CacheControl = "private, max-age=3600";

    /// <summary>B701: with the POTA profile on its way the client asks again, and must reach the server.</summary>
    public const string PendingCacheControl = "no-store";

    public static void MapStationsApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/stations", async (HttpContext http, ITokenValidator tokens, GetStationData lookup, StationLookupLimiter limiter, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var started = Stopwatch.GetTimestamp();
            var user = await BearerAuth.UserAsync(http, tokens, ct);
            if (user is null || user.UserId.Length == 0) return Results.Unauthorized();
            var result = await AnswerAsync(http, user, lookup, limiter, ct);
            var status = ((IStatusCodeHttpResult)result).StatusCode ?? 200;
            var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var logger = loggers.CreateLogger(typeof(StationEndpoints));
            LogLookup(logger, user.UserId, status, ms);
            return result;
        });
    }

    private static async Task<IResult> AnswerAsync(HttpContext http, TokenUser user, GetStationData lookup, StationLookupLimiter limiter, CancellationToken ct)
    {
        if (user.IsReader) return ApiResults.Error(StatusCodes.Status403Forbidden, "not_allowed");
        if (user.IsAnonymous) return ApiResults.Error(StatusCodes.Status403Forbidden, "account_required");
        if (limiter.TryAcquire(user.UserId) is { } wait) return ApiResults.RateLimited(http, wait);
        if (StationCallsign.Normalize(http.Request.Query["call"].ToString()) is not { } callsign)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "invalid_callsign");
        }
        var found = await lookup.FindAsync(callsign, user.UserId, ct);
        http.Response.Headers.CacheControl = found.PotaPending ? PendingCacheControl : CacheControl;
        return Results.Text(Json(found), "application/json", statusCode: StatusCodes.Status200OK);
    }

    /// <summary>snake_case, times in UTC with "Z", every field present (null when the source has nothing).</summary>
    public static string Json(StationDataResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var d = result.Data;
        return JsonSerializer.Serialize(new
        {
            callsign = d.Callsign,
            lotw = d.Lotw is { } l ? new { last_upload_at = JsonTime.Seconds(l.LastUploadAt) } : null,
            eqsl_ag = d.EqslAg,
            psk = d.Psk is { } p ? new { locator = p.Locator, seen_at = JsonTime.Seconds(p.SeenAt) } : null,
            pota = d.Pota is { } pota
                ? new
                {
                    name = pota.Name,
                    qth = pota.Qth,
                    last_upload_at = pota.LastUploadAt is { } at ? JsonTime.Seconds(at) : null,
                    activations = pota.Activations,
                    parks = pota.Parks,
                    hunter_parks = pota.HunterParks,
                }
                : null,
            pota_pending = result.PotaPending,
        });
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Stations {UserId} {Status} in {Ms} ms")]
    private static partial void LogLookup(ILogger logger, string userId, int status, double ms);
}
