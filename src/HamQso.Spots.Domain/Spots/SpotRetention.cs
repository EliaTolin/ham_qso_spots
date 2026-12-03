namespace HamQso.Spots.Domain.Spots;

/// <summary>How long the archive keeps a spot: 7 days; RBN skimmer spots (F183) only 24 hours, they matter live.</summary>
public static class SpotRetention
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);

    public static TimeSpan Of(SpotProgram program) => program == SpotProgram.Rbn ? TimeSpan.FromHours(24) : Window;
}
