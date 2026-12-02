using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Supabase;
using Microsoft.Extensions.Options;

namespace HamQso.Spots.Infrastructure.Members;

/// <summary>
/// F172: the HamQSO members, the backend's <c>hamqso_member_bases</c> (service_role only): the base callsign of
/// every signed-in account with a callsign (<c>[{"base":"IU4FAB"}, …]</c>), no other data.
/// </summary>
public sealed class SupabaseHamqsoMembers(IOptions<SupabaseOptions> options, HttpClient http) : IHamqsoMemberSource
{
    public const string Rpc = "rest/v1/rpc/hamqso_member_bases";

    public Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken) =>
        SupabaseRpcPages.ReadColumnAsync(http, options.Value, Rpc, "base", cancellationToken);
}
