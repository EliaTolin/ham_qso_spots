using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Host.Tests;

/// <summary>F257: the station tables of the test: the rows it sets, and the runs for /health.</summary>
public sealed class FakeStationStore : IStationSourceStore
{
    public List<LotwUser> Lotw { get; } = [];

    public HashSet<string> EqslAg { get; } = new(StringComparer.Ordinal);

    public List<PskLocator> Psk { get; } = [];

    public List<PotaProfile> Pota { get; } = [];

    public Dictionary<string, StationSourceRun> Runs { get; } = new(StringComparer.Ordinal);

    public bool Broken { get; set; }

    /// <summary>The cutoffs of the cleanups asked, in order.</summary>
    public List<DateTimeOffset> Deletes { get; } = [];

    public int PskUpserts { get; private set; }

    public Task<StationRows> FindAsync(IReadOnlyCollection<string> callsigns, CancellationToken cancellationToken) => Task.FromResult(new StationRows(
        Lotw.Where(l => callsigns.Contains(l.Callsign)).ToDictionary(l => l.Callsign),
        EqslAg.Where(callsigns.Contains).ToHashSet(StringComparer.Ordinal),
        Psk.Where(p => callsigns.Contains(p.Callsign)).ToDictionary(p => p.Callsign),
        Pota.Where(p => callsigns.Contains(p.Callsign)).ToDictionary(p => p.Callsign)));

    public Task<IReadOnlyDictionary<string, StationSourceRun>> RunsAsync(CancellationToken cancellationToken) => Broken
        ? throw new InvalidOperationException("database down")
        : Task.FromResult<IReadOnlyDictionary<string, StationSourceRun>>(Runs);

    public Task<int> ReplaceLotwAsync(IReadOnlyList<LotwUser> users, string? etag, DateTimeOffset at, CancellationToken cancellationToken) => Task.FromResult(0);

    public Task<int> ReplaceEqslAgAsync(IReadOnlyList<string> callsigns, string? etag, DateTimeOffset at, CancellationToken cancellationToken) => Task.FromResult(0);

    public Task RecordSuccessAsync(string source, DateTimeOffset at, int? rows, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RecordFailureAsync(string source, string message, DateTimeOffset at, CancellationToken cancellationToken) => Broken
        ? throw new InvalidOperationException("database down")
        : Task.CompletedTask;

    public Task UpsertPskAsync(IReadOnlyList<PskLocator> locators, CancellationToken cancellationToken)
    {
        if (Broken) throw new InvalidOperationException("database down");
        PskUpserts++;
        return Task.CompletedTask;
    }

    public Task SavePotaAsync(PotaProfile profile, CancellationToken cancellationToken)
    {
        if (Broken) throw new InvalidOperationException("database down");
        Pota.Add(profile);
        return Task.CompletedTask;
    }

    public Task<int> DeleteOlderThanAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        Deletes.Add(before);
        return Task.FromResult(0);
    }
}
