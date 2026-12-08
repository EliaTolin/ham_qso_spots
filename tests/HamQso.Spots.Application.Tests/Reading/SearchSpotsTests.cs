using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Reading;
using HamQso.Spots.Domain.Spots;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Application.Tests.Reading;

/// <summary>F247: GET /v1/spots/search asks the archive for the window and lets the rule choose.</summary>
public class SearchSpotsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Spot Spot(string call, double khz = 14285, int minutesAgo = 1, SpotProgram program = SpotProgram.Dx, string? reference = null, string band = "20m") => new()
    {
        Program = program,
        SpotKey = $"{call}_{khz}_{minutesAgo}",
        Callsign = call,
        FrequencyKhz = khz,
        Mode = "USB",
        SpotTime = Now.AddMinutes(-minutesAgo),
        Feeds = ["DXFun"],
        Reference = reference,
        Band = band,
    };

    private static SearchSpots Search(FakeReader reader) => new(reader, new FakeTimeProvider(Now));

    [Fact]
    public async Task A_callsign_asks_the_archive_for_its_base_over_the_last_24_hours()
    {
        var reader = new FakeReader([Spot("IU4VRB", minutesAgo: 30), Spot("IU4VRB/P", minutesAgo: 10, program: SpotProgram.Sota)]);

        var spots = await Search(reader).ByCallAsync("ea8/iu4vrb/p", Ct);

        Assert.Equal("IU4VRB", reader.Prefix);
        Assert.Equal(Now.AddHours(-24), reader.Since);
        Assert.Equal(Now.AddMinutes(5), reader.Until);
        Assert.Equal(["IU4VRB/P", "IU4VRB"], spots.Select(s => s.Callsign));
    }

    [Fact]
    public async Task A_frequency_asks_the_archive_for_30_minutes_around_it()
    {
        var reader = new FakeReader([Spot("ON", khz: 14285.5, minutesAgo: 20), Spot("OFF", khz: 14288)]);

        var spots = await Search(reader).OnFrequencyAsync(14285, Ct);

        Assert.Equal(Now.AddMinutes(-30), reader.Since);
        Assert.Equal(Now.AddMinutes(5), reader.Until);
        Assert.Equal(14285 - SpotOnFrequency.CandidateRadiusKhz, reader.FromKhz);
        Assert.Equal(14285 + SpotOnFrequency.CandidateRadiusKhz, reader.ToKhz);
        Assert.Equal(["ON"], spots.Select(s => s.Callsign));
    }

    [Fact]
    public async Task A_reference_asks_the_archive_for_the_last_24_hours_in_capitals()
    {
        var reader = new FakeReader([Spot("K8RLE", program: SpotProgram.Pota, reference: "US-6701")]);

        var spots = await Search(reader).OfReferenceAsync("us-6701", Ct);

        Assert.Equal("US-6701", reader.Reference);
        Assert.Equal(Now.AddHours(-24), reader.Since);
        Assert.Equal(Now.AddMinutes(5), reader.Until);
        Assert.Single(spots);
    }

    [Fact]
    public void The_limit_is_60_searches_a_minute_per_user()
    {
        var clock = new FakeTimeProvider(Now);
        var limiter = new SpotSearchLimiter(clock);

        for (var i = 0; i < 60; i++) Assert.Null(limiter.TryAcquire("user-a"));
        var wait = limiter.TryAcquire("user-a");

        Assert.NotNull(wait);
        Assert.Null(limiter.TryAcquire("user-b"));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(limiter.TryAcquire("user-a"));
    }

    private sealed class FakeReader(IReadOnlyList<Spot> spots) : ISpotReader
    {
        public string? Prefix { get; private set; }

        public string? Reference { get; private set; }

        public double FromKhz { get; private set; }

        public double ToKhz { get; private set; }

        public DateTimeOffset Since { get; private set; }

        public DateTimeOffset Until { get; private set; }

        public Task<IReadOnlyList<Spot>> RecentNearAsync(double fromKhz, double toKhz, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
        {
            (FromKhz, ToKhz, Since, Until) = (fromKhz, toKhz, since, until);
            return Task.FromResult<IReadOnlyList<Spot>>([.. spots.Where(s => s.FrequencyKhz >= fromKhz && s.FrequencyKhz <= toKhz)]);
        }

        public Task<IReadOnlyList<Spot>> RecentByBaseCallsignAsync(string prefix, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
        {
            (Prefix, Since, Until) = (prefix, since, until);
            return Task.FromResult(spots);
        }

        public Task<IReadOnlyList<Spot>> RecentOfReferenceAsync(string reference, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
        {
            (Reference, Since, Until) = (reference, since, until);
            return Task.FromResult(spots);
        }

        public Task<SpotPage> LatestAsync(SpotFilter filter, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SpotPage> ChangedSinceAsync(SpotFilter filter, long sinceSeq, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
