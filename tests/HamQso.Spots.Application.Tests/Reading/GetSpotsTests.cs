using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Reading;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Application.Tests.Reading;

public class GetSpotsTests
{
    private static readonly SpotFilter Dx = new(SpotProgram.Dx, [], []);

    private static Spot Spot(long seq) => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = $"K{seq}",
        Callsign = $"K{seq}AA",
        FrequencyKhz = 14025,
        SpotTime = DateTimeOffset.UnixEpoch.AddMinutes(seq),
        Feeds = ["DXFun"],
        Seq = seq,
    };

    private static Task<SpotPage> Get(FakeReader reader, int? limit = null, long? since = null) =>
        new GetSpots(reader).ExecuteAsync(Dx, limit, since, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Without_since_seq_the_app_gets_the_latest_200_as_a_full_list()
    {
        var reader = new FakeReader(Enumerable.Range(1, 500).Select(i => Spot(i)));

        var page = await Get(reader);

        Assert.True(page.Full);
        Assert.Equal(200, page.Spots.Count);
        Assert.Equal(500, page.Seq);
    }

    [Fact]
    public async Task With_since_seq_the_app_gets_only_what_changed()
    {
        var reader = new FakeReader(Enumerable.Range(1, 500).Select(i => Spot(i)));

        var page = await Get(reader, since: 490);

        Assert.False(page.Full);
        Assert.Equal(Enumerable.Range(491, 10).Select(i => (long)i), page.Spots.Select(s => s.Seq!.Value));
    }

    [Fact]
    public async Task With_more_than_200_changes_the_app_gets_the_current_list_instead()
    {
        var reader = new FakeReader(Enumerable.Range(1, 1000).Select(i => Spot(i)));

        var page = await Get(reader, since: 10);

        Assert.True(page.Full);
        Assert.Equal(200, page.Spots.Count);
        Assert.Equal(1000, page.Spots.Max(s => s.Seq));
    }

    [Theory]
    [InlineData(null, 200)]
    [InlineData(50, 50)]
    [InlineData(1000, 200)]
    [InlineData(0, 1)]
    public async Task The_limit_is_at_most_200(int? asked, int used)
    {
        var reader = new FakeReader(Enumerable.Range(1, 500).Select(i => Spot(i)));

        var page = await Get(reader, limit: asked);

        Assert.Equal(used, page.Spots.Count);
    }

    /// <summary>
    /// B648 (28/12/2026): "Tutte mostra 185 spot, con telegrafia, fonia e digitali 176": the 200 places also held
    /// stations spotted again on the same kHz, which the app shows once, more or fewer with every filter.
    /// </summary>
    [Theory]
    [InlineData(SpotProgram.Dx)]
    [InlineData(SpotProgram.Rbn)]
    public async Task A_station_spotted_again_on_its_kHz_takes_one_place(SpotProgram program)
    {
        // Every station three times in a row, on kHz that round to the same one.
        var reader = new FakeReader(Enumerable.Range(1, 900).Select(i =>
            Spot(i) with { Program = program, Callsign = $"K{(i - 1) / 3}AA", FrequencyKhz = 14025 + (i % 3 / 10.0) }));

        var page = await Get(reader);

        Assert.Equal(200, page.Spots.Count);
        Assert.Equal(200, page.Spots.Select(s => s.Callsign).Distinct().Count());
        // The newest of each, newest first.
        Assert.Equal(Enumerable.Range(0, 200).Select(i => 900L - (3 * i)), page.Spots.Select(s => s.Seq!.Value));
    }

    [Fact]
    public async Task Many_repeats_are_read_through_up_to_a_limit()
    {
        // One station spotted 700 times, then 300 others behind it.
        var reader = new FakeReader(Enumerable.Range(1, 1000).Select(i => i > 300 ? Spot(i) with { Callsign = "K1AW" } : Spot(i)));
        Assert.Equal(200, (await Get(reader)).Spots.Count);

        var stuck = new FakeReader(Enumerable.Range(1, 9000).Select(i => Spot(i) with { Callsign = "K1AW" }));
        Assert.Single((await Get(stuck)).Spots);
        Assert.Equal(GetSpots.MaxRead, stuck.LastLimit);
    }

    [Fact]
    public async Task The_same_station_on_another_kHz_is_another_spot()
    {
        var reader = new FakeReader([Spot(1), Spot(2) with { Callsign = "K1AA", FrequencyKhz = 14026 }]);

        Assert.Equal(2, (await Get(reader)).Spots.Count);
    }

    [Fact]
    public async Task An_xOTA_list_is_read_once_as_it_is()
    {
        var reader = new FakeReader(Enumerable.Range(1, 500).Select(i => Spot(i) with { Program = SpotProgram.Pota, Callsign = "K1AA" }));

        var page = await new GetSpots(reader).ExecuteAsync(new SpotFilter(SpotProgram.Pota, [], []), null, null, TestContext.Current.CancellationToken);

        Assert.Equal(200, page.Spots.Count);
        Assert.Equal(GetSpots.MaxLimit, reader.LastLimit);
    }

    /// <summary>
    /// B648, Elia: "Scelta una banda, le altre tengono il loro numero vero": the counts are those of the list with every
    /// band, whatever band is chosen, a repeated station once.
    /// </summary>
    [Fact]
    public async Task The_counts_of_the_bands_are_those_of_the_list_with_every_band()
    {
        string?[] bands = ["20m", "40m", null];
        var reader = new FakeReader(Enumerable.Range(1, 900).Select(i => Spot(i) with { Callsign = $"K{(i - 1) / 2}AA", Band = bands[(i - 1) / 2 % 3] }));
        var list = (await Get(reader)).Spots;

        var counts = await new GetSpots(reader).BandCountsAsync(Dx with { Bands = ["20m"], Modes = ["cw"] }, TestContext.Current.CancellationToken);

        Assert.Equal(200, counts.Values.Sum());
        Assert.Equal(list.Count(s => s.Band == "20m"), counts["20m"]);
        Assert.Equal(list.Count(s => s.Band == "40m"), counts["40m"]);
        Assert.Equal(list.Count(s => s.Band is null), counts["other"]);
        Assert.Empty(reader.LastFilter!.Bands);
        Assert.Equal(["cw"], reader.LastFilter.Modes);
    }

    private sealed class FakeReader(IEnumerable<Spot> spots) : ISpotReader
    {
        private readonly Spot[] all = [.. spots];

        public int LastLimit { get; private set; }

        public SpotFilter? LastFilter { get; private set; }

        private long Seq => all.Length == 0 ? 0 : all.Max(s => s.Seq!.Value);

        public Task<IReadOnlyList<Spot>> RecentByBaseCallsignAsync(string prefix, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Spot>> RecentOfReferenceAsync(string reference, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SpotPage> LatestAsync(SpotFilter filter, int limit, CancellationToken cancellationToken)
        {
            LastLimit = limit;
            LastFilter = filter;
            return Task.FromResult(new SpotPage(Seq, true, [.. all.OrderByDescending(s => s.SpotTime).Take(limit)]));
        }

        public Task<SpotPage> ChangedSinceAsync(SpotFilter filter, long sinceSeq, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(new SpotPage(Seq, false, [.. all.Where(s => s.Seq > sinceSeq).OrderBy(s => s.Seq).Take(limit)]));

        public Task<IReadOnlyList<Spot>> RecentNearAsync(double fromKhz, double toKhz, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
