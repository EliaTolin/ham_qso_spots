using Dapper;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure.Postgres;
using Npgsql;
using Testcontainers.PostgreSql;

namespace HamQso.Spots.Infrastructure.Tests.Postgres;

/// <summary>F247: the candidates of GET /v1/spots/search, against a real Postgres in Docker.</summary>
public sealed class PostgresSpotSearchTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private NpgsqlDataSource dataSource = null!;
    private PostgresSpotStore store = null!;

    public async ValueTask InitializeAsync()
    {
        await postgres.StartAsync(TestContext.Current.CancellationToken);
        dataSource = NpgsqlDataSource.Create(postgres.GetConnectionString());
        store = new PostgresSpotStore(dataSource, new RecordingHealth());
        await store.EnsureSchemaAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await dataSource.DisposeAsync();
        await postgres.DisposeAsync();
    }

    private static Spot Near(string call, double khz, string mode, DateTimeOffset time, SpotProgram program = SpotProgram.Dx) => new()
    {
        Program = program,
        SpotKey = call,
        Callsign = call,
        FrequencyKhz = khz,
        Mode = mode,
        SpotTime = time,
        Feeds = ["DXFun"],
    };

    [Fact]
    public async Task F247_the_base_callsign_is_written_at_every_save_and_a_partial_callsign_finds_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync(
            [
                Near("EA8/IU4VRB/P", 14285, "USB", Now.AddMinutes(-1)),
                Near("IU4VXX", 7032, "CW", Now.AddMinutes(-2), program: SpotProgram.Sota),
                Near("IU4ABC", 14285, "USB", Now.AddMinutes(-1)),
                Near("K1IU4V", 14285, "USB", Now.AddMinutes(-1)),
                Near("IU4VOLD", 14285, "USB", Now.AddHours(-25)),
            ],
            ct);
        await using var connection = await dataSource.OpenConnectionAsync(ct);

        var bases = await connection.QueryAsync<string>(new CommandDefinition("select base_callsign from dx_spots order by base_callsign", cancellationToken: ct));
        var spots = await store.RecentByBaseCallsignAsync("IU4V", Now.AddHours(-24), Now.AddMinutes(5), ct);

        Assert.Equal(["IU4ABC", "IU4VOLD", "IU4VRB", "IU4VXX", "K1IU4V"], bases);
        Assert.Equal(["EA8/IU4VRB/P", "IU4VXX"], spots.Select(s => s.Callsign).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task F247_the_archive_gives_one_row_per_callsign_and_program_the_most_recent()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync(
            [
                Near("IU4VRB", 14285, "USB", Now.AddMinutes(-30)) with { SpotKey = "a" },
                Near("IU4VRB", 7150, "LSB", Now.AddMinutes(-3)) with { SpotKey = "b" },
                Near("IU4VRB", 7032, "CW", Now.AddMinutes(-9), program: SpotProgram.Sota),
            ],
            ct);

        var spots = await store.RecentByBaseCallsignAsync("IU4VRB", Now.AddHours(-24), Now.AddMinutes(5), ct);

        Assert.Equal([(SpotProgram.Dx, 7150.0), (SpotProgram.Sota, 7032.0)], spots.Select(s => (s.Program, s.FrequencyKhz)).OrderBy(p => p.Program));
    }

    [Fact]
    public async Task F247_a_reference_gives_its_xOTA_spots_of_the_window_only()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync(
            [
                Near("K8RLE", 14285, "USB", Now.AddMinutes(-5), program: SpotProgram.Pota) with { Reference = "US-6701" },
                Near("K8RLE", 7074, "FT8", Now.AddHours(-25), program: SpotProgram.Pota) with { SpotKey = "old", Reference = "US-6701" },
                Near("N0ONE", 14290, "USB", Now.AddMinutes(-5), program: SpotProgram.Pota) with { Reference = "US-0001" },
                Near("DXER", 14295, "USB", Now.AddMinutes(-5)) with { Reference = "US-6701" },
            ],
            ct);

        var spots = await store.RecentOfReferenceAsync("US-6701", Now.AddHours(-24), Now.AddMinutes(5), ct);

        Assert.Equal(14285, Assert.Single(spots).FrequencyKhz);
    }

    [Fact]
    public async Task F247_the_search_by_callsign_uses_the_new_index_with_7_days_in_the_archive()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into dx_spots (program, spot_key, callsign, base_callsign, frequency_khz, spot_time, feeds)
            select 'dx', 'K' || n, 'K' || n, 'K' || n, 1800 + (n % 27000), @Now - make_interval(secs => n * 3.0), '{DXFun}'
            from generate_series(1, 200000) n;
            analyze dx_spots;
            """,
            new { Now = Now.UtcDateTime },
            cancellationToken: ct));

        var plan = await connection.QueryAsync<string>(new CommandDefinition(
            "explain " + PostgresSpotStore.RecentByBaseCallsignSql,
            new { Pattern = "IU4V%", Exact = "IU4V", Since = Now.AddHours(-24).UtcDateTime, Until = Now.AddMinutes(5).UtcDateTime },
            cancellationToken: ct));

        var text = string.Join('\n', plan);
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        Assert.Contains("Index Scan", text, StringComparison.Ordinal);
        Assert.Contains("dx_spots_base_callsign", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task F247_a_short_prefix_gives_at_most_200_stations_the_exact_callsign_first()
    {
        var ct = TestContext.Current.CancellationToken;
        var many = Enumerable.Range(0, 250).Select(n => Near($"IU4V{n:D3}", 14285, "USB", Now.AddMinutes(-1)));
        await store.SaveAsync([.. many, Near("IU4V", 7032, "CW", Now.AddHours(-20))], ct);

        var spots = await store.RecentByBaseCallsignAsync("IU4V", Now.AddHours(-24), Now.AddMinutes(5), ct);

        Assert.Equal(200, spots.Count);
        Assert.Equal("IU4V", spots[0].Callsign);
    }

    [Theory]
    [InlineData("IU4%")]
    [InlineData("IU4_")]
    [InlineData("IU4\\")]
    public async Task F247_a_prefix_with_a_like_character_is_refused(string prefix) =>
        await Assert.ThrowsAsync<ArgumentException>(() => store.RecentByBaseCallsignAsync(prefix, Now.AddHours(-24), Now, TestContext.Current.CancellationToken));
}
