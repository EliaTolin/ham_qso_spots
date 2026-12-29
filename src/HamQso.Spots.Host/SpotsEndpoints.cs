using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Reading;
using HamQso.Spots.Infrastructure;

namespace HamQso.Spots.Host;

/// <summary>
/// GET /v1/spots: the starting list of an app, or what changed since its last
/// seq ({"seq", "full", "spots"}, the same shape as the MQTT news).
/// GET /v1/spots/bands: how many spots of that list each band has (B648), {"bands"}.
/// GET /v1/spots/on-frequency: the station a frequency suggests (F88), {"spot"}.
/// GET /v1/spots/search: what the palette finds by callsign, frequency or reference (F247), {"spots"}.
/// Only HamQSO users: the Supabase access token as Bearer, as for the broker.
/// </summary>
public static class SpotsEndpoints
{
    public static void MapSpotsApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/spots", async (HttpContext http, ITokenValidator tokens, GetSpots getSpots, CancellationToken ct) =>
        {
            if (await BearerAuth.UserAsync(http, tokens, ct) is null) return Results.Unauthorized();
            var query = SpotQueryParser.Parse(name => http.Request.Query[name], out var error);
            if (query is null) return Results.BadRequest(new { error });
            var page = await getSpots.ExecuteAsync(query.Filter, query.Limit, query.SinceSeq, ct);
            return Results.Text(SpotJson.Serialize(page), "application/json");
        });

        app.MapGet("/v1/spots/bands", async (HttpContext http, ITokenValidator tokens, GetSpots getSpots, CancellationToken ct) =>
        {
            if (await BearerAuth.UserAsync(http, tokens, ct) is null) return Results.Unauthorized();
            var query = SpotQueryParser.Parse(name => http.Request.Query[name], out var error);
            if (query is null) return Results.BadRequest(new { error });
            return Results.Text(SpotJson.SerializeBands(await getSpots.BandCountsAsync(query.Filter, ct)), "application/json");
        });

        app.MapGet("/v1/spots/on-frequency", async (HttpContext http, ITokenValidator tokens, GetSpotOnFrequency getSpot, CancellationToken ct) =>
        {
            if (await BearerAuth.UserAsync(http, tokens, ct) is null) return Results.Unauthorized();
            var khz = SpotQueryParser.ParseFrequency(name => http.Request.Query[name], out var error);
            if (khz is null) return Results.BadRequest(new { error });
            var spot = await getSpot.ExecuteAsync(khz.Value, ct);
            return Results.Text(SpotJson.SerializeOnFrequency(spot), "application/json");
        });

        app.MapGet("/v1/spots/search", async (HttpContext http, ITokenValidator tokens, SearchSpots search, SpotSearchLimiter limiter, CancellationToken ct) =>
        {
            var user = await BearerAuth.UserAsync(http, tokens, ct);
            if (user is null) return Results.Unauthorized();
            if (limiter.TryAcquire(user.UserId) is { } wait) return ApiResults.RateLimited(http, wait);
            var query = SpotQueryParser.ParseSearch(name => http.Request.Query[name], out var error);
            if (query is null) return Results.BadRequest(new { error });
            var spots = query switch
            {
                SpotSearchQuery.ByCall c => await search.ByCallAsync(c.Call, ct),
                SpotSearchQuery.OnFrequency f => await search.OnFrequencyAsync(f.Khz, ct),
                SpotSearchQuery.OfReference r => await search.OfReferenceAsync(r.Reference, ct),
                _ => throw new InvalidOperationException("unknown search"),
            };
            return Results.Text(SpotJson.SerializeSearch(spots), "application/json");
        });
    }
}
