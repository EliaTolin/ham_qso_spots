using System.Globalization;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Proxy;
using HamQso.Spots.Application.Protection;
using HamQso.Spots.Application.Rbn;
using HamQso.Spots.Infrastructure.Rbn;
using Microsoft.Extensions.Options;

namespace HamQso.Spots.Host;

/// <summary>
/// The Reverse Beacon Network for the coverage test. Contract in docs/protocol.md.
/// <list type="bullet">
/// <item>GET /v1/rbn/{callsign} (slashes included: /v1/rbn/EA8/IU4VRB/P): a Server-Sent
/// Events stream with one event per RBN spot of the station, from the shared RBN
/// connection (<see cref="RbnTelnetFeed"/>). v1 (F58, the web app already out):
/// the raw line, signed-in users only. v2 (<c>?v=2</c>, F71, phone and web): the
/// spot read by the server with the skimmer's true position, plus the feed's
/// state; anonymous users too (RBN spots are public, the call is in the path).</item>
/// <item>GET /v1/rbn/skimmers?band=20m[&amp;from=…&amp;to=…] (F71): the skimmers listening on a band.</item>
/// </list>
/// The token in "Authorization: Bearer", as for every endpoint (the apps read the stream with fetch, not EventSource).
/// </summary>
public static partial class RbnEndpoints
{
    public static void MapRbnApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/rbn/skimmers", async (HttpContext http, ITokenValidator tokens, GetListeningSkimmers skimmers, RbnSkimmersLimiter limiter, CancellationToken ct) =>
        {
            var user = await BearerAuth.UserAsync(http, tokens, ct);
            if (user is null || user.UserId.Length == 0) return Results.Unauthorized();
            if (user.IsReader) return ApiResults.Error(StatusCodes.Status403Forbidden, "not_allowed");
            switch (limiter.TryAcquire(user.UserId, user.IsAnonymous))
            {
                case (ProxyAdmission.RateLimited, var wait): return ApiResults.RateLimited(http, wait ?? TimeSpan.Zero);
                case (ProxyAdmission.Busy, _): return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, "busy");
            }
            var q = http.Request.Query;
            if (!TryTime(q["from"], out var from) || !TryTime(q["to"], out var to)) return ApiResults.Error(StatusCodes.Status400BadRequest, "invalid_window");
            var result = await skimmers.ExecuteAsync(q["band"].ToString() is { Length: > 0 } b ? b : null, from, to, ct);
            return result.Value is { } value
                ? Results.Text(RbnJson.Skimmers(value), "application/json")
                : ApiResults.Error(StatusCodes.Status400BadRequest, result.Error!);
        });

        app.MapGet("/v1/rbn/{**callsign}", async (HttpContext http, string? callsign, ITokenValidator tokens, WatchRbn watch, OpenCoverageTests coverageTests, IOptions<RbnOptions> options, TimeProvider time, ILoggerFactory loggers) =>
        {
            // Created now: a stream can outlive the logger factory when the server stops.
            var logger = loggers.CreateLogger(typeof(RbnEndpoints));
            var version = http.Request.Query["v"].ToString();
            if (version is not ("" or "1" or "2")) return ApiResults.Error(StatusCodes.Status400BadRequest, "invalid_version");
            var v2 = version == "2";
            var user = await BearerAuth.UserAsync(http, tokens, http.RequestAborted);
            if (user is null || user.UserId.Length == 0) return Results.Unauthorized();
            if (user.IsReader) return ApiResults.Error(StatusCodes.Status403Forbidden, "not_allowed");
            if (user.IsAnonymous && !v2) return ApiResults.Error(StatusCodes.Status403Forbidden, "account_required");
            if (!CallsignPath.TryRead(callsign, out var station)) return ApiResults.Error(StatusCodes.Status400BadRequest, "invalid_callsign");
            // The address of the client: behind Traefik, from X-Forwarded-For of a trusted proxy only (ClientAddress).
            var admission = watch.TryStart(user.UserId, user.IsAnonymous, AddressKey.Of(http.Connection.RemoteIpAddress));
            using var lease = admission.Lease;
            if (lease is null) return ApiResults.Refused(http, StatusCodes.Status429TooManyRequests, admission.Error!, admission.RetryAfter ?? WatchRbn.RetryAfter);

            // B372: while the test listens, the protection knows its user is the one transmitting this callsign.
            // Not for anonymous users: they own no protection and could only crowd the list of someone else's.
            using var test = user.IsAnonymous ? null : coverageTests.Open(user.UserId, station);
            var (lines, reason) = await SseWriter.WriteAsync(
                http,
                stop => watch.WatchAsync(station, stop),
                line => v2 ? SseWriter.Event("spot", RbnJson.Spot(watch.Describe(line))) : Event(line.Raw),
                v2 ? watch.Feed : null,
                new SseTimes(options.Value.Heartbeat, options.Value.MaxStreamDuration),
                time);
            LogStream(logger, user.UserId, station, v2 ? 2 : 1, lines, reason);
            return Results.Empty;
        });
    }

    /// <summary>One v1 SSE event: the line has no newline (the feed trims it), checked again here.</summary>
    public static string Event(string line) => SseWriter.Event(line);

    /// <summary>A time of the query: absent is null; ISO 8601, read as UTC without an offset.</summary>
    private static bool TryTime(string? text, out DateTimeOffset? value)
    {
        value = null;
        if (string.IsNullOrEmpty(text)) return true;
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)) return false;
        value = t;
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "RBN stream of user {UserId} for {Callsign} (v{Version}): {Lines} lines, {Reason}")]
    private static partial void LogStream(ILogger logger, string userId, string callsign, int version, int lines, string reason);
}
