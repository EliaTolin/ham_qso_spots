namespace HamQso.Spots.Domain.Spots;

/// <summary>What a spot is about: the DX cluster, one of the activity programs, or the RBN skimmers (F183).</summary>
public enum SpotProgram
{
    Dx,
    Pota,
    Sota,
    Wwff,

    /// <summary>F183: a station heard calling CQ by at least two skimmers of the Reverse Beacon Network (<see cref="Rbn.RbnAggregate"/>).</summary>
    Rbn,
}
