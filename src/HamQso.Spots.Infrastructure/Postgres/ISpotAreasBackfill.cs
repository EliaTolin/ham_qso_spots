namespace HamQso.Spots.Infrastructure.Postgres;

/// <summary>B633: gives the spots saved before the areas existed the ones a save writes today.</summary>
public interface ISpotAreasBackfill
{
    /// <summary>
    /// Fills the newest <paramref name="limit"/> rows without areas whose seq is under <paramref name="beforeSeq"/>;
    /// returns how many and the lowest seq done, where the next batch goes on (null when there were none).
    /// </summary>
    Task<(int Filled, long? LowestSeq)> FillAreasAsync(long beforeSeq, int limit, CancellationToken cancellationToken);
}
