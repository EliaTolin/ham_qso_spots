namespace HamQso.Spots.Application.Ports;

/// <summary>F172: the base callsigns of the HamQSO accounts (Supabase).</summary>
public interface IHamqsoMemberSource
{
    Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken);
}
