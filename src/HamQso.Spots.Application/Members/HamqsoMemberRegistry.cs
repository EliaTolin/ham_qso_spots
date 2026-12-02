using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Application.Members;

/// <summary>
/// F172: the HamQSO members now, read from Supabase at intervals. When a read fails the last list stays (a spot
/// without the mark for a few minutes is better than every member losing it because Supabase blinked).
/// </summary>
public sealed class HamqsoMemberRegistry(IHamqsoMemberSource source, ISourceHealth health)
{
    public const string HealthName = "hamqso_members";

    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(10);

    private volatile HamqsoMembers? current;

    /// <summary>The members at the last successful read; null until the first one (the spots then carry no answer).</summary>
    public HamqsoMembers? Current => current;

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            current = new HamqsoMembers(await source.LoadAsync(cancellationToken).ConfigureAwait(false));
            health.Succeeded(HealthName);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            health.Failed(HealthName, e.Message);
        }
    }
}
