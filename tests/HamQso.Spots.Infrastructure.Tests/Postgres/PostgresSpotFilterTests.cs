using Dapper;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Reading;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Rbn;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure.Postgres;
using Npgsql;
using Testcontainers.PostgreSql;

namespace HamQso.Spots.Infrastructure.Tests.Postgres;

/// <summary>B633: the filters of the DX list, applied by the archive before the 200 spots of an answer.</summary>
public sealed class PostgresSpotFilterTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private static readonly SpotFilter Any = new(SpotProgram.Dx, [], []);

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

    private static Spot Heard(string call, string spotter, int minutesAgo = 1, string mode = "FT8", ModeCategory category = ModeCategory.Digital) => new()
    {
        Program = SpotProgram.Dx,
        SpotKey = $"{call}_{minutesAgo}",
        Callsign = call,
        FrequencyKhz = 21074,
        Band = "15m",
        Mode = mode,
        ModeCategory = category,
        SpotTime = Now.AddMinutes(-minutesAgo),
        Feeds = ["DXFun"],
        Spotters = [spotter],
    };

    private async Task<string[]> Calls(SpotFilter filter) =>
        [.. (await new GetSpots(store).ExecuteAsync(filter, null, null, TestContext.Current.CancellationToken)).Spots.Select(s => s.Callsign)];

    /// <summary>
    /// IU4TRM, 27/12/2026: "ho selezionato la modalità digitale restituendo dieci occorrenze. Dopodiché ho aggiunto fonia
    /// e il risultato è stato di tre occorrenze": the 10 Asian stations heard in Europe stay when phone is added.
    /// </summary>
    [Fact]
    public async Task Adding_a_mode_never_takes_spots_away()
    {
        await store.SaveAsync(
            [
                .. Enumerable.Range(0, 10).Select(n => Heard($"JA1A{(char)('A' + n)}", "IK2ABC", minutesAgo: 600 + n)),
                .. Enumerable.Range(0, 250).Select(n => Heard($"K1{(char)('A' + (n / 26))}{(char)('A' + (n % 26))}", "IK2ABC", 1 + n, "USB", ModeCategory.Phone)),
            ],
            TestContext.Current.CancellationToken);
        var asia = Any with { Bands = ["17m", "15m", "12m"], DxContinent = "AS", HeardFrom = "EU" };

        var digital = await Calls(asia with { Modes = ["digital"] });
        var withPhone = await Calls(asia with { Modes = ["digital", "phone"] });

        Assert.Equal(10, digital.Length);
        Assert.Equal(digital, withPhone);
        Assert.Equal(digital, await Calls(asia));
    }

    [Fact]
    public async Task Each_filter_keeps_its_spots()
    {
        await store.SaveAsync(
            [Heard("JA1ABC", "IK2ABC", 1), Heard("DL1ABC", "K1ABC", 2), Heard("IK4XYZ", "DL1ABC", 3), Heard("Q1ABC", "Q1XYZ", 4)],
            TestContext.Current.CancellationToken);

        Assert.Equal(["JA1ABC"], await Calls(Any with { DxContinent = "AS" }));
        Assert.Equal(["DL1ABC", "IK4XYZ"], await Calls(Any with { Dxcc = [230, 248] }));
        // A station of no known entity is not one of the excluded.
        Assert.Equal(["JA1ABC", "Q1ABC"], await Calls(Any with { DxccExcluded = [230, 248] }));
        Assert.Equal(["JA1ABC", "IK4XYZ"], await Calls(Any with { HeardFrom = "EU" }));
        Assert.Equal(["JA1ABC"], await Calls(Any with { HeardFrom = "Z15" }));
        Assert.Equal(["DL1ABC"], await Calls(Any with { HeardFrom = "D291" }));
        Assert.Equal(4, (await Calls(Any)).Length);
    }

    [Fact]
    public async Task What_changed_since_a_seq_follows_the_filters_too()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await store.SaveAsync([Heard("JA1ABC", "IK2ABC")], ct);
        await store.SaveAsync([Heard("JA1XYZ", "IK2ABC"), Heard("DL1ABC", "IK2ABC")], ct);

        var page = await new GetSpots(store).ExecuteAsync(Any with { DxContinent = "AS" }, null, first[0].Seq, ct);

        Assert.False(page.Full);
        Assert.Equal(["JA1XYZ"], page.Spots.Select(s => s.Callsign));
    }

    [Fact]
    public async Task A_new_spotter_in_the_area_brings_the_spot_in()
    {
        var ct = TestContext.Current.CancellationToken;
        var spot = Heard("JA1ABC", "K1ABC");
        await store.SaveAsync([spot], ct);
        Assert.Empty(await Calls(Any with { HeardFrom = "EU" }));

        await store.SaveAsync([spot with { Spotters = ["K1ABC", "IK2ABC"] }], ct);

        Assert.Equal(["JA1ABC"], await Calls(Any with { HeardFrom = "EU" }));
    }

    [Fact]
    public async Task The_speed_counts_only_for_the_spots_that_have_one_in_WPM()
    {
        Spot Rbn(string call, int? speed, string? unit) => Heard(call, "IK2ABC-#") with
        {
            Program = SpotProgram.Rbn,
            Speed = speed,
            SpeedUnit = unit,
            Skimmers = [new SkimmerHeard("IK2ABC", 20, "EU")],
        };
        await store.SaveAsync([Rbn("SLOW", 14, "WPM"), Rbn("LOW", 15, "WPM"), Rbn("HIGH", 25, "WPM"), Rbn("FAST", 60, "WPM"), Rbn("RTTY", 45, "BPS"), Rbn("NONE", null, null)], TestContext.Current.CancellationToken);
        var rbn = Any with { Program = SpotProgram.Rbn };

        Assert.Equal(["HIGH", "LOW", "NONE", "RTTY"], (await Calls(rbn with { Wpm = new SpeedRange(15, 25) })).Order(StringComparer.Ordinal));
        Assert.Equal(["FAST", "NONE", "RTTY"], (await Calls(rbn with { Wpm = new SpeedRange(40, null) })).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_spot_saved_before_the_areas_existed_is_left_to_the_app()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Heard("DL1ABC", "K1ABC")], ct);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("update dx_spots set dx_areas = null, heard_from = null", cancellationToken: ct));

        Assert.Equal(["DL1ABC"], await Calls(Any with { DxContinent = "AS", HeardFrom = "EU", Dxcc = [339], DxccExcluded = [230] }));
    }

    /// <summary>The worst case: 200,000 spots in 7 days and a filter nothing passes, so that every DX row is read.</summary>
    [Fact]
    public async Task A_filter_that_finds_nothing_reads_the_archive_without_sorting_or_storing_it()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into dx_spots (program, spot_key, callsign, frequency_khz, spot_time, feeds, spotters, band, mode, mode_category, comment, dx_areas, heard_from)
            select case when n % 3 = 0 then 'rbn' else 'dx' end, 'K' || n, 'K' || n, 21074, @Now - make_interval(secs => n * 3.0), '{DXFun,HamQTH}', '{IK2ABC,DL1ABC}',
              (array['20m', '17m', '15m', '12m'])[1 + n % 4], 'FT8', (array['digital', 'phone', 'cw'])[1 + (n / 7) % 3], 'FT8 -10 dB CQ', '{NA,Z5,D291}', '{EU,Z15,D248,Z14,D230}'
            from generate_series(1, 200000) n;
            """, new { Now = Now.UtcDateTime }, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition("vacuum analyze dx_spots", cancellationToken: ct));

        async Task<string> Plan(string name, SpotFilter filter)
        {
            var text = string.Join('\n', await connection.QueryAsync<string>(new CommandDefinition(
                "explain (analyze, buffers) " + PostgresSpotStore.LatestSql, PostgresSpotStore.PageArgs(filter, GetSpots.MaxLimit, 0), cancellationToken: ct)));
            TestContext.Current.TestOutputHelper?.WriteLine($"### {name}\n{text}\n");
            return text;
        }

        await Plan("no filter", Any);
        await Plan("spotters", Any with { HeardFrom = "EU" });
        var nothing = await Plan("nothing passes", Any with { DxContinent = "AS", HeardFrom = "AF", Dxcc = [339], DxccExcluded = [1] });

        Assert.DoesNotContain("Disk", nothing, StringComparison.Ordinal);
        Assert.Contains("rows=0", nothing, StringComparison.Ordinal);
    }
}
