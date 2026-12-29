using Dapper;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Reading;
using HamQso.Spots.Domain.Radio;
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

    /// <summary>
    /// The same report on the archive of 27/12/2026 at 23:40: the rows saved before the areas existed passed every
    /// filter and took the 200 places (200 spots, 0 or 1 of them Asian and heard in Europe).
    /// </summary>
    [Fact]
    public async Task Rows_saved_before_the_areas_existed_do_not_take_the_places_of_the_ones_that_pass()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync(
            [
                .. Enumerable.Range(0, 5).Select(n => Heard($"JA1A{(char)('A' + n)}", "IK2ABC", minutesAgo: 600 + n)),
                .. Enumerable.Range(0, 250).Select(n => Heard($"K1{(char)('A' + (n / 26))}{(char)('A' + (n % 26))}", "K1ABC", 60 + n, "USB", ModeCategory.Phone)),
            ],
            ct);
        await ForgetAreas();
        await store.SaveAsync([Heard("JA1XYZ", "IK2ABC"), Heard("DL1ABC", "IK2ABC")], ct);
        var asia = Any with { Bands = ["17m", "15m", "12m"], DxContinent = "AS", HeardFrom = "EU" };

        await FillAll();

        var digital = await Calls(asia with { Modes = ["digital"] });
        Assert.Equal(["JA1XYZ", "JA1AA", "JA1AB", "JA1AC", "JA1AD", "JA1AE"], digital);
        Assert.Equal(digital, await Calls(asia with { Modes = ["digital", "phone"] }));
        Assert.Equal(digital, await Calls(asia));
    }

    private async Task FillAll(int limit = 100)
    {
        for (long? before = long.MaxValue; before is not null;)
            before = (await store.FillAreasAsync(before.Value, limit, TestContext.Current.CancellationToken)).LowestSeq;
    }

    private sealed record AreaRow
    {
        public long Seq { get; init; }

        public string SpotKey { get; init; } = "";

        public int SpotCount { get; init; }

        public string[]? DxAreas { get; init; }

        public string[]? HeardFrom { get; init; }
    }

    private async Task<AreaRow[]> Rows()
    {
        await using var connection = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return [.. await connection.QueryAsync<AreaRow>("select seq, spot_key as SpotKey, spot_count as SpotCount, dx_areas as DxAreas, heard_from as HeardFrom from dx_spots order by seq")];
    }

    /// <summary>The filled areas are those of a save, whatever the program and with nothing known too; the seq is not touched, so no app gets the spot again.</summary>
    [Fact]
    public async Task Filling_writes_what_a_save_writes_and_leaves_the_seq()
    {
        var skimmed = Heard("DL1ABC", "K1ABC") with { Program = SpotProgram.Rbn, Skimmers = [new("K1ABC", 12, "NA"), new("Q1XYZ", 7, "EU")] };
        await store.SaveAsync(
            [Heard("JA1ABC", "IK2ABC"), Heard("DL1ABC", "K1ABC") with { Spotters = ["K1ABC", "IK2ABC"], Continent = "EU" }, Heard("Q1ABC", "Q1XYZ"), Heard("IK4XYZ", "DL1ABC") with { Spotters = [] }, skimmed],
            TestContext.Current.CancellationToken);
        var saved = await Rows();
        await ForgetAreas();

        await FillAll(limit: 2);

        Assert.Equivalent(saved, await Rows(), strict: true);
        Assert.Contains(saved, r => r.DxAreas is []);
        Assert.Contains(saved, r => r.HeardFrom is []);
        Assert.Equal((0, null), await store.FillAreasAsync(long.MaxValue, 2, TestContext.Current.CancellationToken));
    }

    /// <summary>A save in progress holds its row: the fill goes on without waiting, and what the save wrote stays.</summary>
    [Fact]
    public async Task Filling_skips_the_rows_a_save_is_holding()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Heard("JA1ABC", "IK2ABC"), Heard("DL1ABC", "IK2ABC")], ct);
        await ForgetAreas();
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var saving = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("select 1 from dx_spots where callsign = 'JA1ABC' for update", transaction: saving, cancellationToken: ct));

        var (filled, _) = await store.FillAreasAsync(long.MaxValue, 100, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.Equal(1, filled);
        await saving.RollbackAsync(ct);
        Assert.Null((await Rows())[0].DxAreas);
        await FillAll();
        Assert.All(await Rows(), r => Assert.NotNull(r.DxAreas));
    }

    /// <summary>Schema.sql, run at the same start, takes a share lock (create index) and then an exclusive one (alter table): the fill waits for it holding nothing.</summary>
    [Fact]
    public async Task Filling_does_not_deadlock_with_the_schema_script()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Heard("JA1ABC", "IK2ABC")], ct);
        await ForgetAreas();
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var schema = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("create index if not exists dx_spots_seq_idx on dx_spots (seq)", transaction: schema, cancellationToken: ct));

        var fill = store.FillAreasAsync(long.MaxValue, 100, ct);
        await using var watch = await dataSource.OpenConnectionAsync(ct);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!await watch.ExecuteScalarAsync<bool>(new CommandDefinition("select exists (select 1 from pg_locks where not granted)", cancellationToken: ct)))
        {
            Assert.True(DateTime.UtcNow < deadline, "the fill never waited for the schema");
            await Task.Delay(20, ct);
        }
        await connection.ExecuteAsync(new CommandDefinition("alter table dx_spots add column if not exists dx_areas text[]", transaction: schema, cancellationToken: ct));
        await schema.CommitAsync(ct);

        Assert.Equal(1, (await fill).Filled);
    }

    private async Task ForgetAreas()
    {
        await using var connection = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("update dx_spots set dx_areas = null, heard_from = null", cancellationToken: TestContext.Current.CancellationToken));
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

    /// <summary>
    /// B648 (28/12/2026): "Tutte mostra 185 spot, dopodiché ho selezionato telegrafia, fonia e digitali e mi mostra 172
    /// di 176, mi aspetto che il totale sia presente sempre": every choice fills its 200 places.
    /// </summary>
    [Fact]
    public async Task The_total_is_the_same_with_every_choice_of_modes()
    {
        // Every minute a spot of each mode; the same 20 stations for an hour in CW, for 40 minutes in FT8, for 30 in USB.
        await using (var connection = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into dx_spots (program, spot_key, callsign, frequency_khz, spot_time, feeds, spotters, band, mode, mode_category)
                select 'dx', c.category || n, 'K' || n % 20 || c.category || n / c.minutes, 21074, @Now - make_interval(mins => n), '{DXFun}', '{IK2ABC}', '15m', c.mode, c.category
                from generate_series(0, 899) n, (values ('cw', 'CW', 60), ('digital', 'FT8', 40), ('phone', 'USB', 30)) c (category, mode, minutes);
                """, new { Now = Now.UtcDateTime }, cancellationToken: TestContext.Current.CancellationToken));
        }

        foreach (var modes in new string[][] { [], ["cw"], ["cw", "phone"], ["cw", "phone", "digital"], ["digital"] })
        {
            var calls = await Calls(Any with { Modes = modes });
            Assert.Equal(200, calls.Distinct().Count());
            Assert.Equal(200, calls.Length);
        }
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
    public async Task A_spot_saved_before_the_areas_existed_is_left_to_the_app()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Heard("DL1ABC", "K1ABC")], ct);
        await ForgetAreas();

        Assert.Equal(["DL1ABC"], await Calls(Any with { DxContinent = "AS", HeardFrom = "EU", Dxcc = [339], DxccExcluded = [230] }));
    }

    /// <summary>The worst case: 200,000 spots in 7 days and a filter nothing passes, so that every DX row is read.</summary>
    [Fact]
    public async Task A_filter_that_finds_nothing_reads_the_archive_without_temporary_files()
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

        async Task<string> Plan(string name, SpotFilter filter, int limit = 2 * GetSpots.MaxLimit)
        {
            var text = string.Join('\n', await connection.QueryAsync<string>(new CommandDefinition(
                "explain (analyze, buffers) " + PostgresSpotStore.LatestSql, PostgresSpotStore.PageArgs(filter, limit, 0), cancellationToken: ct)));
            TestContext.Current.TestOutputHelper?.WriteLine($"### {name}\n{text}\n");
            return text;
        }

        // B648: the longest read of a list full of repeats.
        var most = await Plan("no filter, most spots read", Any, GetSpots.MaxRead);
        await Plan("no filter", Any);
        var common = await Plan("spotters", Any with { HeardFrom = "EU" });
        var nothing = await Plan("nothing passes", Any with { DxContinent = "AS", HeardFrom = "AF", Dxcc = [339], DxccExcluded = [1] });

        // B648: the counts of the bands cost one list, not a walk of the archive.
        var counts = new GetSpots(store);
        await counts.BandCountsAsync(Any, ct);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) await counts.BandCountsAsync(Any with { Bands = ["20m"] }, ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"### counts of the bands: {watch.Elapsed.TotalMilliseconds / 20:0.0} ms each");
        Assert.InRange(watch.Elapsed.TotalMilliseconds / 20, 0, 250);

        // A filter many spots pass stops at the newest ones: it walks an index by time, never the whole table.
        Assert.Contains("Index Scan", most, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", most, StringComparison.Ordinal);
        Assert.Contains("Index Scan", common, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", common, StringComparison.Ordinal);
        Assert.DoesNotContain("Disk", nothing, StringComparison.Ordinal);
        Assert.Contains("rows=0", nothing, StringComparison.Ordinal);
    }
}
