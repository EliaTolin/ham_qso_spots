using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Supabase;
using Microsoft.Extensions.Options;

namespace HamQso.Spots.Infrastructure.Protection;

/// <summary>
/// The callsigns to watch: the backend's <c>callsign_protection_watchlist</c> (PostgREST RPC, secret key as
/// <see cref="Profiles.SupabaseProfileReader"/>), which returns only the eligible owners
/// (<c>[{"callsign":"IN3FOB/P","base":"IN3FOB"}, …]</c>), not every profile with a callsign.
/// </summary>
public sealed class SupabaseProtectedCallsigns(IOptions<SupabaseOptions> options, HttpClient http) : IProtectedCallsignSource
{
    public const string Rpc = "rest/v1/rpc/callsign_protection_watchlist";

    /// <summary>PostgREST answers at most <c>max_rows</c> (1000) rows: the list is read in pages of this size.</summary>
    public const int PageSize = SupabaseRpcPages.PageSize;

    public Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken) =>
        SupabaseRpcPages.ReadColumnAsync(http, options.Value, Rpc, "callsign", cancellationToken);
}
