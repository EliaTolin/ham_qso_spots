namespace HamQso.Spots.Domain.CallsignDirectory;

/// <summary>
/// F154: one licence of a national public register (FCC, MIC, Anatel…), as a provider reads it. Every field but the
/// callsign may be missing: registers publish different data (Japan hides the names of private holders, Finland
/// gives only the callsign). <see cref="RegistryEntries.Normalize"/> makes it a row of <c>callsign_directory</c>.
/// </summary>
public sealed record RegistryEntry(string Callsign)
{
    /// <summary>The licence's id in the register, for tracing a row back to its source.</summary>
    public string? RegistryId { get; init; }

    /// <summary>ADIF DXCC entity, from the callsign prefix (set by the normalization, not by the provider).</summary>
    public int? Dxcc { get; init; }

    /// <summary>The holder's name as the register writes it (some give one string, some first and last apart).</summary>
    public string? Name { get; init; }

    public string? FirstName { get; init; }

    public string? LastName { get; init; }

    public string? City { get; init; }

    /// <summary>State, province, prefecture, Land… in the register's own form (NY, 茨城県, SP).</summary>
    public string? Region { get; init; }

    public string? Postcode { get; init; }

    /// <summary>A Maidenhead locator the register gives (4 or 6 characters); never an estimate.</summary>
    public string? Locator { get; init; }

    public bool IsClub { get; init; }

    public DateOnly? ExpiresOn { get; init; }

    /// <summary>Fields of one register only, kept without a schema change.</summary>
    public IReadOnlyDictionary<string, string>? Extra { get; init; }
}
