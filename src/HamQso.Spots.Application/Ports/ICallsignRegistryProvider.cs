using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Application.Ports;

/// <summary>
/// F154: one national public register of amateur licences (FCC, MIC, Anatel…). Every register is an implementation;
/// <c>RefreshCallsignDirectory</c> runs the whole array of them once a week.
/// </summary>
public interface ICallsignRegistryProvider
{
    /// <summary>Short stable id, saved in <c>callsign_directory.registry</c> ("fcc", "mic").</summary>
    string Id { get; }

    /// <summary>A read with fewer rows is broken (a changed format, a half download): the previous import stays.</summary>
    int MinimumEntries { get; }

    /// <summary>Every licence of the register, as published; rows are normalized by the caller.</summary>
    IAsyncEnumerable<RegistryEntry> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>F154: <c>callsign_directory</c> and the log of the imports (<c>callsign_registry_runs</c>).</summary>
public interface ICallsignDirectoryStore
{
    /// <summary>When each register was last imported with success.</summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> LastImportsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the rows of <paramref name="registry"/> with <paramref name="entries"/> in one transaction: the same
    /// callsign more than once is one row (first value of each field), callsigns no longer in the register are
    /// deleted. With fewer than <paramref name="minimum"/> callsigns nothing changes. Records the run either way.
    /// </summary>
    Task<RegistryImport> ReplaceRegistryAsync(
        string registry,
        IAsyncEnumerable<RegistryEntry> entries,
        int minimum,
        DateTimeOffset at,
        CancellationToken cancellationToken);

    /// <summary>Records a failed run: the rows of the register stay as they are.</summary>
    Task RecordFailureAsync(string registry, string reason, DateTimeOffset at, CancellationToken cancellationToken);
}

/// <summary>Outcome of one import: <see cref="Applied"/> false when the read had fewer callsigns than the minimum.</summary>
public sealed record RegistryImport(bool Applied, int Callsigns, int Deleted);

/// <summary>F155: the stations of <c>callsign_directory</c>, read for the spots coming in.</summary>
public interface ICallsignDirectoryReader
{
    /// <summary>The stations known among <paramref name="callsigns"/> (base callsigns), by callsign; the others are missing.</summary>
    Task<IReadOnlyDictionary<string, DirectoryStation>> FindAsync(IReadOnlyCollection<string> callsigns, CancellationToken cancellationToken);
}
