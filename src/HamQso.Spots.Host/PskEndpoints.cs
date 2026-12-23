using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Protection;
using HamQso.Spots.Application.Proxy;
using HamQso.Spots.Application.PskReporter;
using HamQso.Spots.Application.Streams;
using HamQso.Spots.Infrastructure.PskReporter;
using Microsoft.Extensions.Options;

namespace HamQso.Spots.Host;

/// <summary>
/// GET /v1/psk/{callsign} (F346, slashes included): who hears a station now, from PSK Reporter, as Server-Sent
/// Events. Contract in docs/protocol.md; the same rules as GET /v1/rbn?v=2 (token in the header, anonymous users
/// too), with a snapshot of the last hour first. A protected callsign (F107) only for the account that protects it.
/// </summary>
public static partial class PskEndpoints
{
    public static void MapPskApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/psk/{**callsign}", async (HttpContext http, string? callsign, ITokenValidator tokens, ProtectedCallsignAccess access, WatchPsk watchPsk, IOptions<PskReporterOptions> options, TimeProvider time, ILoggerFactory loggers) =>
        {
            // Created now: a stream can outlive the logger factory when the server stops.
            var logger = loggers.CreateLogger(typeof(PskEndpoints));
            var user = await BearerAuth.UserAsync(http, tokens, http.RequestAborted);
            if (user is null || user.UserId.Length == 0) return Results.Unauthorized();
            if (user.IsReader) return ApiResults.Error(StatusCodes.Status403Forbidden, "not_allowed");
            if (!CallsignPath.TryRead(callsign, out var station)) return ApiResults.Error(StatusCodes.Status400BadRequest, "invalid_callsign");
            var admission = watchPsk.TryStart(user.UserId, user.IsAnonymous, AddressKey.Of(http.Connection.RemoteIpAddress));
            using var lease = admission.Lease;
            if (lease is null) return Refused(http, admission.Error!, admission.RetryAfter);
            switch (await access.OfAsync(user, station, http.RequestAborted))
            {
                case CallsignAccess.Protected: return ApiResults.Error(StatusCodes.Status403Forbidden, "callsign_protected");
                // It cannot be told now (protected callsigns or profile not read): to be tried again, not a "no".
                case CallsignAccess.Unknown: return Refused(http, "busy", null);
            }

            using var watch = watchPsk.Open(station);
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            var guard = WatchPsk.CloseWhenRefusedAsync(watch, access, user, station, ended.Token);
            var (hearings, reason) = await SseWriter.WriteAsync(
                http,
                watch.Heard.ReadAllAsync,
                hearing => SseWriter.Event("heard", PskJson.Heard(hearing)),
                watchPsk.FeedOf(station),
                new SseTimes(options.Value.Heartbeat, options.Value.MaxStreamDuration),
                time,
                first: SseWriter.Event("snapshot", PskJson.Snapshot(watch)));
            await ended.CancelAsync();
            await guard;
            LogStream(logger, user.UserId, station, watch.Snapshot.Count, hearings, reason);
            return Results.Empty;
        });
    }

    private static IResult Refused(HttpContext http, string error, TimeSpan? retryAfter) =>
        ApiResults.Refused(http, StatusCodes.Status429TooManyRequests, error, retryAfter ?? StreamPlaces.RetryAfter);

    [LoggerMessage(Level = LogLevel.Information, Message = "PSK Reporter stream of user {UserId} for {Callsign}: {Snapshot} stations, {Hearings} hearings, {Reason}")]
    private static partial void LogStream(ILogger logger, string userId, string callsign, int snapshot, int hearings, string reason);
}
