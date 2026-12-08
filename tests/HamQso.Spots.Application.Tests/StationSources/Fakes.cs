using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Application.Tests.StationSources;

/// <summary>The station store in memory, with what each call saved.</summary>
internal sealed class FakeStationStore : IStationSourceStore
{
    public Dictionary<string, StationSourceRun> Runs { get; } = new(StringComparer.Ordinal);

    public List<LotwUser> Lotw { get; } = [];

    public List<string> EqslAg { get; } = [];

    public List<IReadOnlyList<PskLocator>> PskWrites { get; } = [];

    public List<PotaProfile> Pota { get; } = [];

    public List<IReadOnlyCollection<string>> Lookups { get; } = [];

    public StationRows Found { get; set; } = StationRows.Empty;

    public Task<IReadOnlyDictionary<string, StationSourceRun>> RunsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, StationSourceRun>>(new Dictionary<string, StationSourceRun>(Runs));

    public Task<int> ReplaceLotwAsync(IReadOnlyList<LotwUser> users, string? etag, DateTimeOffset at, CancellationToken cancellationToken)
    {
        Lotw.Clear();
        Lotw.AddRange(users);
        Runs[StationSourceIds.Lotw] = Success(StationSourceIds.Lotw, etag, at, users.Count);
        return Task.FromResult(users.Count);
    }

    public Task<int> ReplaceEqslAgAsync(IReadOnlyList<string> callsigns, string? etag, DateTimeOffset at, CancellationToken cancellationToken)
    {
        EqslAg.Clear();
        EqslAg.AddRange(callsigns);
        Runs[StationSourceIds.EqslAg] = Success(StationSourceIds.EqslAg, etag, at, callsigns.Count);
        return Task.FromResult(callsigns.Count);
    }

    public Task RecordSuccessAsync(string source, DateTimeOffset at, int? rows, CancellationToken cancellationToken)
    {
        var run = Runs.GetValueOrDefault(source);
        Runs[source] = Success(source, run?.ETag, at, rows ?? run?.Rows);
        return Task.CompletedTask;
    }

    public Task RecordFailureAsync(string source, string message, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var run = Runs.GetValueOrDefault(source) ?? new StationSourceRun(source, null, null, null, null, null);
        Runs[source] = run with { LastError = message, LastErrorAt = at };
        return Task.CompletedTask;
    }

    public Task UpsertPskAsync(IReadOnlyList<PskLocator> locators, CancellationToken cancellationToken)
    {
        PskWrites.Add(locators);
        return Task.CompletedTask;
    }

    public Task SavePotaAsync(PotaProfile profile, CancellationToken cancellationToken)
    {
        Pota.Add(profile);
        return Task.CompletedTask;
    }

    public Task<StationRows> FindAsync(IReadOnlyCollection<string> callsigns, CancellationToken cancellationToken)
    {
        Lookups.Add(callsigns);
        return Task.FromResult(Found);
    }

    public Task<int> DeleteOlderThanAsync(DateTimeOffset before, CancellationToken cancellationToken) => Task.FromResult(0);

    private static StationSourceRun Success(string source, string? etag, DateTimeOffset at, int? rows) =>
        new(source, etag, at, null, null, rows);
}

/// <summary>The four sources, answering what the test sets, counting the calls.</summary>
internal sealed class FakeFeeds : IStationSourceFeeds
{
    public Func<string?, ListDownload<LotwUser>?> Lotw { get; set; } = _ => null;

    public Func<string?, ListDownload<string>?> EqslAg { get; set; } = _ => null;

    public Func<IReadOnlyList<PskLocator>> Psk { get; set; } = () => [];

    public Func<string, PotaProfile> Pota { get; set; } = c => throw new InvalidOperationException("no POTA");

    public List<string?> LotwEtags { get; } = [];

    public int PskCalls { get; private set; }

    public List<string> PotaCalls { get; } = [];

    public Task<ListDownload<LotwUser>?> LotwAsync(string? etag, CancellationToken cancellationToken)
    {
        LotwEtags.Add(etag);
        return Task.FromResult(Lotw(etag));
    }

    public Task<ListDownload<string>?> EqslAgAsync(string? etag, CancellationToken cancellationToken) => Task.FromResult(EqslAg(etag));

    public Task<IReadOnlyList<PskLocator>> PskLocatorsAsync(CancellationToken cancellationToken)
    {
        PskCalls++;
        return Task.FromResult(Psk());
    }

    public Task<PotaProfile> PotaAsync(string callsign, DateTimeOffset now, CancellationToken cancellationToken)
    {
        PotaCalls.Add(callsign);
        return Task.FromResult(Pota(callsign));
    }
}
