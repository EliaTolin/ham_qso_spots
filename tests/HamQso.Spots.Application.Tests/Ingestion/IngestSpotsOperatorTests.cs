using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.Ingestion;

/// <summary>F155: the spots saved and published carry the holder from callsign_directory; a directory down never stops them.</summary>
public sealed class IngestSpotsOperatorTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider time = new(Now);
    private readonly IngestSpotsTests.FakeStore store = new();
    private readonly IngestSpotsTests.FakePublisher publisher = new();
    private readonly FakeDirectory directory = new();
    private readonly IngestSpots ingest;

    public IngestSpotsOperatorTests()
    {
        ingest = new IngestSpots(new InMemorySpotDeduplicator(time), store, publisher, new AlertQueue(new IngestSpotsTests.FakeAlerts(), time, NullLogger<AlertQueue>.Instance), time,
            NullLogger<IngestSpots>.Instance, directory: directory);
    }

    public void Dispose() => ingest.Dispose();

    private static Spot Dx(string call, double khz) => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = FormattableString.Invariant($"{call}_{khz}"),
        Callsign = call,
        FrequencyKhz = khz,
        SpotTime = Now,
        Feeds = ["DXFun"],
        Spotters = ["IK5PWJ"],
    };

    private Spot[] Published() => [.. publisher.Topics.SelectMany(publisher.All).SelectMany(m => m)];

    private Task Receive(params Spot[] spots) => ingest.HandleAsync(new SpotBatch("DXFun", spots), CancellationToken.None);

    [Fact]
    public async Task A_station_in_the_directory_is_saved_and_published_with_its_holder()
    {
        directory.Stations["N3QE"] = new DirectoryStation("TIMOTHY SHOPPA", null, null, "Haverford", "PA", null);

        await Receive(Dx("N3QE", 28400), Dx("IK2ABC", 14025));

        var n3qe = store.Saved.Single(s => s.Callsign == "N3QE");
        Assert.Equal(("TIMOTHY SHOPPA", "Haverford", "PA"), (n3qe.OperatorName, n3qe.OperatorCity, n3qe.OperatorRegion));
        Assert.Null(store.Saved.Single(s => s.Callsign == "IK2ABC").OperatorName);
        Assert.Equal("TIMOTHY SHOPPA", Published().Single(x => x.Callsign == "N3QE").OperatorName);
        Assert.Equal(["IK2ABC", "N3QE"], directory.Asked.Order());
    }

    [Fact]
    public async Task A_portable_call_is_looked_up_by_its_base_and_gets_only_the_name()
    {
        directory.Stations["K1ABC"] = new DirectoryStation(null, "JOHN", "SMITH", "Boston", "MA", "FN42");

        await Receive(Dx("W6/K1ABC/P", 14025));

        var spot = Assert.Single(store.Saved);
        Assert.Equal(("JOHN SMITH", null, null, null), (spot.OperatorName, spot.OperatorCity, spot.OperatorRegion, spot.OperatorLocator));
    }

    [Fact]
    public async Task A_directory_that_cannot_be_read_leaves_the_spots_without_holder_but_saved_and_published()
    {
        directory.Fails = true;

        await Receive(Dx("N3QE", 28400));

        Assert.Null(Assert.Single(store.Saved).OperatorName);
        Assert.Single(Published());
    }

    private sealed class FakeDirectory : ICallsignDirectoryReader
    {
        public Dictionary<string, DirectoryStation> Stations { get; } = [];

        public List<string> Asked { get; } = [];

        public bool Fails { get; set; }

        public Task<IReadOnlyDictionary<string, DirectoryStation>> FindAsync(IReadOnlyCollection<string> callsigns, CancellationToken cancellationToken)
        {
            if (Fails) throw new InvalidOperationException("postgres down");
            Asked.AddRange(callsigns);
            return Task.FromResult<IReadOnlyDictionary<string, DirectoryStation>>(
                Stations.Where(s => callsigns.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value));
        }
    }
}
