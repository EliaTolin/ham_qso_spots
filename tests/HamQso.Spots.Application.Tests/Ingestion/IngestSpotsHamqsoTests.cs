using HamQso.Spots.Application.Dedup;
using HamQso.Spots.Application.Health;
using HamQso.Spots.Application.Ingestion;
using HamQso.Spots.Application.Members;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.Ingestion;

/// <summary>F172: the spots saved and published say whether the station uses HamQSO; a list never read leaves them without it.</summary>
public sealed class IngestSpotsHamqsoTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider time = new(Now);
    private readonly IngestSpotsTests.FakeStore store = new();
    private readonly IngestSpotsTests.FakePublisher publisher = new();
    private readonly ListSource source = new();
    private readonly HamqsoMemberRegistry members;
    private readonly IngestSpots ingest;

    public IngestSpotsHamqsoTests()
    {
        members = new HamqsoMemberRegistry(source, NullSourceHealth.Instance);
        ingest = new IngestSpots(new InMemorySpotDeduplicator(time), store, publisher, new AlertQueue(new IngestSpotsTests.FakeAlerts(), time, NullLogger<AlertQueue>.Instance), time,
            NullLogger<IngestSpots>.Instance, members: members);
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
    public async Task A_member_is_saved_and_published_with_hamqso_and_the_others_without()
    {
        source.Calls = ["IU4FAB"];
        await members.RefreshAsync(CancellationToken.None);

        await Receive(Dx("IU4FAB/P", 14025), Dx("IK2ABC", 7010));

        Assert.True(store.Saved.Single(s => s.Callsign == "IU4FAB/P").Hamqso);
        Assert.False(store.Saved.Single(s => s.Callsign == "IK2ABC").Hamqso);
        Assert.True(Published().Single(s => s.Callsign == "IU4FAB/P").Hamqso);
        Assert.Null(Published().Single(s => s.Callsign == "IK2ABC").Hamqso);
    }

    [Fact]
    public async Task Before_the_list_is_ever_read_the_spots_carry_no_answer_so_the_archive_keeps_its_own()
    {
        source.Fail = true;
        await members.RefreshAsync(CancellationToken.None);

        await Receive(Dx("IU4FAB", 14025));

        Assert.Null(Assert.Single(store.Saved).Hamqso);
        Assert.Null(Assert.Single(Published()).Hamqso);
    }

    [Fact]
    public async Task A_list_that_could_not_be_read_keeps_the_last_one_and_never_stops_the_spots()
    {
        source.Calls = ["IU4FAB"];
        await members.RefreshAsync(CancellationToken.None);
        source.Fail = true;
        await members.RefreshAsync(CancellationToken.None);

        await Receive(Dx("IU4FAB", 14025));

        Assert.True(Assert.Single(store.Saved).Hamqso);
    }

    private sealed class ListSource : IHamqsoMemberSource
    {
        public string[] Calls { get; set; } = [];

        public bool Fail { get; set; }

        public Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken) =>
            Fail ? throw new HttpRequestException("down") : Task.FromResult<IReadOnlyList<string>>(Calls);
    }
}
