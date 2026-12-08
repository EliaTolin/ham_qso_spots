using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Application.Ports;

/// <summary>F257: the last run of a source (station_source_runs).</summary>
public sealed record StationSourceRun(
    string Source,
    string? ETag,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastErrorAt,
    string? LastError,
    int? Rows);

/// <summary>F257: a downloaded list with the ETag to send next time.</summary>
public sealed record ListDownload<T>(IReadOnlyList<T> Rows, string? ETag);

/// <summary>F257: the station tables of the open sources.</summary>
public interface IStationSourceStore
{
    Task<IReadOnlyDictionary<string, StationSourceRun>> RunsAsync(CancellationToken cancellationToken);

    /// <summary>Replaces the LoTW users at once and records the success with the ETag; the rows saved.</summary>
    Task<int> ReplaceLotwAsync(IReadOnlyList<LotwUser> users, string? etag, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Replaces the eQSL AG callsigns at once and records the success with the ETag; the rows saved.</summary>
    Task<int> ReplaceEqslAgAsync(IReadOnlyList<string> callsigns, string? etag, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>A run that worked; the ETag stays, the rows stay when <paramref name="rows"/> is null.</summary>
    Task RecordSuccessAsync(string source, DateTimeOffset at, int? rows, CancellationToken cancellationToken);

    Task RecordFailureAsync(string source, string message, DateTimeOffset at, CancellationToken cancellationToken);

    Task UpsertPskAsync(IReadOnlyList<PskLocator> locators, CancellationToken cancellationToken);

    Task SavePotaAsync(PotaProfile profile, CancellationToken cancellationToken);

    /// <summary>The rows of all the sources for these callsigns.</summary>
    Task<StationRows> FindAsync(IReadOnlyCollection<string> callsigns, CancellationToken cancellationToken);

    /// <summary>Deletes PSKReporter locators and POTA profiles older than <paramref name="before"/>; the rows deleted.</summary>
    Task<int> DeleteOlderThanAsync(DateTimeOffset before, CancellationToken cancellationToken);
}

/// <summary>F257: the four open sources, called anonymously.</summary>
public interface IStationSourceFeeds
{
    /// <summary>The LoTW users, or null when the list did not change (304 on <paramref name="etag"/>).</summary>
    Task<ListDownload<LotwUser>?> LotwAsync(string? etag, CancellationToken cancellationToken);

    /// <summary>The eQSL AG callsigns, or null when the list did not change.</summary>
    Task<ListDownload<string>?> EqslAgAsync(string? etag, CancellationToken cancellationToken);

    Task<IReadOnlyList<PskLocator>> PskLocatorsAsync(CancellationToken cancellationToken);

    /// <summary>The POTA profile; <see cref="PotaProfile.Found"/> false when POTA does not know the callsign.</summary>
    Task<PotaProfile> PotaAsync(string callsign, DateTimeOffset now, CancellationToken cancellationToken);
}
