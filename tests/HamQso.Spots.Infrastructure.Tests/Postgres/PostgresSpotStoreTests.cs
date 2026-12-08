using Dapper;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Spots;
using HamQso.Spots.Infrastructure.Postgres;
using Npgsql;
using Testcontainers.PostgreSql;

namespace HamQso.Spots.Infrastructure.Tests.Postgres;

/// <summary>Against a real Postgres in Docker (the same major version as on Coolify).</summary>
public sealed class PostgresSpotStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private NpgsqlDataSource dataSource = null!;
    private readonly RecordingHealth health = new();
    private PostgresSpotStore store = null!;

    public async ValueTask InitializeAsync()
    {
        await postgres.StartAsync(TestContext.Current.CancellationToken);
        dataSource = NpgsqlDataSource.Create(postgres.GetConnectionString());
        store = new PostgresSpotStore(dataSource, health);
        await store.EnsureSchemaAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await dataSource.DisposeAsync();
        await postgres.DisposeAsync();
    }

    private static Spot Dx(string call, int minutesAgo = 0) => SpotEnrichment.Enrich(new Spot
    {
        Program = SpotProgram.Dx,
        SpotKey = $"{call}_{minutesAgo}",
        Callsign = call,
        FrequencyKhz = 14025.0,
        SpotTime = Now.AddMinutes(-minutesAgo),
        Feeds = ["DXFun"],
        Spotters = ["EA4RCH-#"],
        Comment = "CW 12 dB 25 WPM CQ",
        SpotterLocator = "IN80",
    });

    private static Spot Rbn(string call) => SpotEnrichment.Enrich(new Spot
    {
        Program = SpotProgram.Rbn,
        SpotKey = $"{call}_14025_20261027115800",
        Callsign = call,
        FrequencyKhz = 14025.1,
        SpotTime = Now,
        Feeds = ["RBN"],
        Spotters = ["W3LPL-#", "DK8NE-#"],
        Mode = "CW",
        ModeSource = Domain.Radio.ModeSource.Reported,
        Skimmers = [new("W3LPL", 24, "NA"), new("DK8NE", 12, "EU")],
        Speed = 26,
        SpeedUnit = "WPM",
    });

    [Fact]
    public async Task F183_an_RBN_spot_comes_back_with_its_skimmers_and_speed_and_a_new_skimmer_is_saved_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = (await store.SaveAsync([Rbn("JA1XYZ")], ct)).Single();
        var loaded = (await store.LoadSinceAsync(Now.AddHours(-1), ct)).Single();
        Assert.Equal(first.Skimmers, loaded.Skimmers);
        Assert.Equal((26, "WPM"), (loaded.Speed, loaded.SpeedUnit));

        var better = Rbn("JA1XYZ") with { Skimmers = [new("W3LPL", 30, "NA"), new("DK8NE", 12, "EU")] };
        Assert.True(Assert.Single(await store.SaveAsync([better], ct)).Seq > first.Seq);
        Assert.Equal(30, (await store.LoadSinceAsync(Now.AddHours(-1), ct)).Single().Skimmers![0].SnrDb);
    }

    [Fact]
    public async Task A_saved_spot_comes_back_the_same()
    {
        var spot = Dx("JA1ABC") with { OperatorName = "TARO YAMADA", OperatorCity = "古河市", OperatorRegion = "茨城県", OperatorLocator = "PM96" };
        var pota = new Spot
        {
            Program = SpotProgram.Pota,
            SpotKey = "59545154",
            Callsign = "K8RLE",
            FrequencyKhz = 7074,
            SpotTime = Now,
            Feeds = ["POTA"],
            Mode = "FT8",
            ModeSource = ModeSource.Reported,
            ModeCategory = ModeCategory.Digital,
            Reference = "US-6701",
            ReferenceName = "Haymarsh Lake State Game Land",
            Location = "US-MI",
            Latitude = 43.7281,
            Longitude = -85.3554,
        };

        await store.SaveAsync([spot, pota], TestContext.Current.CancellationToken);
        var loaded = await store.LoadSinceAsync(Now.AddHours(-1), TestContext.Current.CancellationToken);

        Assert.Equal(2, loaded.Count);
        AssertSame(spot, loaded.Single(s => s.Program == SpotProgram.Dx));
        AssertSame(pota, loaded.Single(s => s.Program == SpotProgram.Pota));
    }

    [Fact]
    public async Task A_merged_duplicate_updates_the_row_with_both_feeds()
    {
        var first = Dx("JA1ABC");
        await store.SaveAsync([first], TestContext.Current.CancellationToken);

        await store.SaveAsync([first with { Feeds = ["DXFun", "HamQTH"], Spotters = ["EA4RCH-#", "DL1HBT"] }], TestContext.Current.CancellationToken);

        var loaded = Assert.Single(await store.LoadSinceAsync(Now.AddHours(-1), TestContext.Current.CancellationToken));
        Assert.Equal(["DXFun", "HamQTH"], loaded.Feeds);
        Assert.Equal(["EA4RCH-#", "DL1HBT"], loaded.Spotters);
    }

    [Fact]
    public async Task F172_a_spot_of_a_hamqso_user_comes_back_with_hamqso_and_is_saved_again_when_it_changes()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = (await store.SaveAsync([Dx("IU4FAB")], ct)).Single();
        Assert.Null(first.Hamqso);

        var again = await store.SaveAsync([Dx("IU4FAB") with { Hamqso = true }], ct);

        Assert.True(Assert.Single(again).Seq > first.Seq);
        Assert.True((await store.LoadSinceAsync(Now.AddHours(-1), ct)).Single().Hamqso);
    }

    [Fact]
    public async Task F172_a_spot_saved_before_the_member_list_is_read_keeps_its_hamqso()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Pota("F172") with { Callsign = "IU4FAB", SpotTime = Now.AddMinutes(-10), Hamqso = true }], ct);

        // The server just restarted: the list is not read yet (null), a newer spot of the same activation comes.
        var saved = await store.SaveAsync([Pota("F172") with { Callsign = "IU4FAB", SpotTime = Now.AddMinutes(-5) }], ct);

        Assert.True(Assert.Single(saved).Hamqso);
        Assert.True((await store.LoadSinceAsync(Now.AddHours(-1), ct)).Single().Hamqso);
    }

    [Fact]
    public async Task F172_a_station_that_no_longer_uses_hamqso_loses_the_mark_and_the_history_never_says_false()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Pota("F172") with { Callsign = "IU4FAB", SpotTime = Now.AddMinutes(-10), Hamqso = true }], ct);

        var saved = await store.SaveAsync([Pota("F172") with { Callsign = "IU4FAB", SpotTime = Now.AddMinutes(-5), Hamqso = false }], ct);

        Assert.False(Assert.Single(saved).Hamqso);
        Assert.Null((await store.LoadSinceAsync(Now.AddHours(-1), ct)).Single().Hamqso);
    }

    [Fact]
    public async Task F155_a_spot_whose_holder_is_found_later_is_saved_again_with_a_new_seq()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = (await store.SaveAsync([Dx("N3QE")], ct)).Single();

        var again = await store.SaveAsync([Dx("N3QE") with { OperatorName = "TIMOTHY SHOPPA" }], ct);

        Assert.True(Assert.Single(again).Seq > first.Seq);
        Assert.Equal("TIMOTHY SHOPPA", (await store.LoadSinceAsync(Now.AddHours(-1), ct)).Single().OperatorName);
    }

    [Fact]
    public async Task Spots_older_than_7_days_and_RBN_spots_older_than_24_hours_are_deleted()
    {
        var rbnOld = Rbn("RBNOLD") with { SpotTime = Now.AddHours(-25) };
        var rbnNew = Rbn("RBNNEW") with { SpotTime = Now.AddHours(-23) };
        await store.SaveAsync([Dx("OLD1", minutesAgo: 8 * 24 * 60), Dx("OLD2", minutesAgo: 7 * 24 * 60 + 1), Dx("NEW", minutesAgo: 6 * 24 * 60), rbnOld, rbnNew], TestContext.Current.CancellationToken);

        var deleted = await store.DeleteExpiredAsync(Now, TestContext.Current.CancellationToken);

        Assert.Equal(3, deleted);
        var left = await store.LoadSinceAsync(DateTimeOffset.MinValue, TestContext.Current.CancellationToken);
        Assert.Equal(["NEW", "RBNNEW"], left.Select(s => s.Callsign));
    }

    [Fact]
    public async Task The_schema_can_be_applied_at_every_startup() =>
        await store.EnsureSchemaAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Every_save_gets_a_growing_seq_and_an_update_gets_a_new_one()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await store.SaveAsync([Dx("JA1ABC"), Dx("VK2XYZ")], ct);
        var update = await store.SaveAsync([first[0] with { Feeds = ["DXFun", "HamQTH"] }], ct);

        Assert.True(first[0].Seq < first[1].Seq);
        Assert.True(update[0].Seq > first[1].Seq);
        var loaded = await store.LoadSinceAsync(Now.AddHours(-1), ct);
        Assert.Equal(update[0].Seq, loaded.Single(s => s.Callsign == "JA1ABC").Seq);
    }

    [Fact]
    public async Task The_latest_spots_of_a_filter_come_newest_first_with_the_current_seq()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Dx("OLDER", minutesAgo: 5), Dx("NEWER", minutesAgo: 1), Dx("ON40", minutesAgo: 0) with { FrequencyKhz = 7025, Band = null }], ct);
        var pota = await store.SaveAsync([Pota("1")], ct);

        var page = await store.LatestAsync(new SpotFilter(SpotProgram.Dx, ["20m"], ["cw"]), 10, ct);

        Assert.Equal(["NEWER", "OLDER"], page.Spots.Select(s => s.Callsign));
        Assert.Equal(pota[0].Seq, page.Seq);
        Assert.Equal(["NEWER"], (await store.LatestAsync(new SpotFilter(SpotProgram.Dx, [], []), 2, ct)).Spots.Skip(1).Select(s => s.Callsign));
    }

    [Fact]
    public async Task Other_band_and_other_mode_are_the_spots_without_them()
    {
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync([Dx("INBAND"), Dx("OUTBAND") with { SpotKey = "out", FrequencyKhz = 472.0, Band = null }], ct);

        var other = await store.LatestAsync(new SpotFilter(SpotProgram.Dx, ["other"], []), 10, ct);

        Assert.Equal(["OUTBAND"], other.Spots.Select(s => s.Callsign));
    }

    [Fact]
    public async Task Since_seq_gives_only_what_was_saved_after_it_oldest_first()
    {
        var ct = TestContext.Current.CancellationToken;
        var before = await store.SaveAsync([Dx("A")], ct);
        await store.SaveAsync([Dx("B")], ct);
        await store.SaveAsync([Dx("C")], ct);

        var page = await store.ChangedSinceAsync(new SpotFilter(SpotProgram.Dx, [], []), before[0].Seq!.Value, 10, ct);

        Assert.Equal(["B", "C"], page.Spots.Select(s => s.Callsign));
    }

    [Fact]
    public async Task The_table_already_in_production_without_seq_upgrades_itself()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        {
            // The table as deployed on 27/10/2026 (b341b02), with a row in it.
            await connection.ExecuteAsync("""
                drop table dx_spots;
                drop sequence dx_spots_seq_counter;
                create table dx_spots (program text not null, spot_key text not null, callsign text not null, frequency_khz double precision not null,
                  spot_time timestamptz not null, feeds text[] not null, spotters text[] not null default '{}', band text, mode text not null default '',
                  mode_source text, mode_category text, reference text, location text, dxcc integer, continent text, latitude double precision,
                  longitude double precision, comment text, spotter_locator text, received_at timestamptz not null default now(), primary key (program, spot_key));
                insert into dx_spots (program, spot_key, callsign, frequency_khz, spot_time, feeds) values ('dx', 'old', 'OLD1', 14025, now(), '{DXFun}');
                """);
        }

        await store.EnsureSchemaAsync(ct);
        var saved = await store.SaveAsync([Dx("NEW1")], ct);

        var page = await store.LatestAsync(new SpotFilter(SpotProgram.Dx, [], []), 10, ct);
        Assert.Equal(2, page.Spots.Count);
        Assert.All(page.Spots, s => Assert.NotNull(s.Seq));
        Assert.Equal(saved[0].Seq, page.Seq);
    }

    [Fact]
    public async Task A_save_shows_archive_ok_in_health()
    {
        await store.SaveAsync([Dx("JA1ABC")], TestContext.Current.CancellationToken);

        Assert.True(health.LastOf("archive"));
    }

    [Fact]
    public async Task With_Postgres_unreachable_a_save_fails_and_health_shows_archive_failing()
    {
        var down = new RecordingHealth();
        await using var nowhere = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=2;Database=spots;Username=spots;Password=x");
        var unreachable = new PostgresSpotStore(nowhere, down);

        await Assert.ThrowsAnyAsync<Exception>(() => unreachable.SaveAsync([Dx("JA1ABC")], TestContext.Current.CancellationToken));

        Assert.Equal(["archive"], down.Failures);
    }

    [Fact]
    public async Task An_older_spot_of_the_same_activation_never_overwrites_the_newer_row()
    {
        var ct = TestContext.Current.CancellationToken;
        var newer = Pota("2") with { FrequencyKhz = 7076, SpotTime = Now.AddMinutes(30) };
        await store.SaveAsync([newer], ct);

        // SOTA sends its last 50 spots every minute: an old one comes back after the dedup forgot it.
        var saved = await store.SaveAsync([Pota("1")], ct);

        Assert.Empty(saved);
        var row = Assert.Single(await store.LoadSinceAsync(Now.AddHours(-1), ct));
        Assert.Equal((7076.0, Now.AddMinutes(30)), (row.FrequencyKhz, row.SpotTime));
    }

    [Fact]
    public async Task Saving_the_same_spot_again_changes_nothing_and_gives_no_new_seq()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await store.SaveAsync([Pota("1")], ct);

        // The POTA feed keeps sending the latest spot of an activation; the dedup forgets it after 20 min.
        var again = await store.SaveAsync([Pota("1")], ct);

        Assert.Empty(again);
        Assert.Equal(first[0].Seq, Assert.Single(await store.LoadSinceAsync(Now.AddHours(-1), ct)).Seq);
    }

    [Fact]
    public async Task A_DX_spot_merged_with_another_feed_at_the_same_time_is_saved_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await store.SaveAsync([Dx("JA1ABC")], ct);

        var merged = await store.SaveAsync([first[0] with { Feeds = ["DXFun", "HamQTH"] }], ct);

        Assert.True(Assert.Single(merged).Seq > first[0].Seq);
    }

    [Fact]
    public async Task At_startup_the_xOTA_rows_keyed_by_the_program_id_are_removed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        {
            // Rows saved before the activation key (27/10/2026): the POTA spot id as key.
            await connection.ExecuteAsync("""
                insert into dx_spots (program, spot_key, callsign, frequency_khz, spot_time, feeds) values
                  ('pota', '59545154', 'K8RLE', 7074, now(), '{POTA}'),
                  ('dx', 'JA1ABC_14025.0_202610271200', 'JA1ABC', 14025, now(), '{DXFun}');
                """);
        }
        await store.SaveAsync([Pota("1")], ct);

        await store.EnsureSchemaAsync(ct);

        var keys = (await store.LoadSinceAsync(Now.AddDays(-1), ct)).Select(s => s.SpotKey).Order().ToArray();
        Assert.Equal(["JA1ABC_14025.0_202610271200", "K8RLE_US-6701_40m"], keys);
    }

    private static Spot Pota(string id) => SpotEnrichment.Enrich(new Spot
    {
        Program = SpotProgram.Pota,
        SpotKey = id,
        Callsign = "K8RLE",
        FrequencyKhz = 7074,
        SpotTime = Now,
        Feeds = ["POTA"],
        Mode = "FT8",
        Reference = "US-6701",
    });

    private static void AssertSame(Spot expected, Spot actual)
    {
        Assert.Equal(expected with { Feeds = [], Spotters = [], Seq = null }, actual with { Feeds = [], Spotters = [], Seq = null });
        Assert.Equal(expected.Feeds, actual.Feeds);
        Assert.Equal(expected.Spotters, actual.Spotters);
    }

    // F88: the candidates of GET /v1/spots/on-frequency.

    private static Spot Near(string call, double khz, string mode, DateTimeOffset time, bool qrt = false, SpotProgram program = SpotProgram.Dx, string? comment = null) => new()
    {
        Program = program,
        SpotKey = call,
        Callsign = call,
        FrequencyKhz = khz,
        Mode = mode,
        SpotTime = time,
        Feeds = ["DXFun"],
        Qrt = qrt,
        Comment = comment,
    };

    [Fact]
    public async Task The_candidates_are_the_recent_spots_of_the_frequency_range_in_any_program()
    {
        await store.SaveAsync(
            [
                Near("INSIDE", 14285, "USB", Now.AddMinutes(-1)),
                Near("POTA", 14286, "USB", Now.AddMinutes(-2), program: SpotProgram.Pota),
                Near("LOW_EDGE", 14282, "USB", Now.AddMinutes(-3)),
                Near("HIGH_EDGE", 14288, "USB", Now.AddMinutes(-3)),
                Near("TIME_EDGE", 14285, "USB", Now.AddMinutes(-10)),
                Near("QRT", 14285, "USB", Now.AddMinutes(-1), qrt: true),
                Near("BELOW", 14281.9, "USB", Now),
                Near("ABOVE", 14288.1, "USB", Now),
                Near("OLD", 14285, "USB", Now.AddMinutes(-10).AddSeconds(-1)),
            ],
            TestContext.Current.CancellationToken);

        var spots = await store.RecentNearAsync(14282, 14288, Now.AddMinutes(-10), Now.AddMinutes(5), TestContext.Current.CancellationToken);

        Assert.Equal(["HIGH_EDGE", "INSIDE", "LOW_EDGE", "POTA", "QRT", "TIME_EDGE"], spots.Select(s => s.Callsign).Order(StringComparer.Ordinal));
        Assert.True(spots.Single(s => s.Callsign == "QRT").Qrt);
    }

    [Fact]
    public async Task The_candidates_stop_at_the_time_asked_ends_included()
    {
        await store.SaveAsync(
            [
                Near("AHEAD_EDGE", 14285, "USB", Now.AddMinutes(5)),
                Near("TOO_FAR", 14285, "USB", Now.AddMinutes(5).AddSeconds(1)),
            ],
            TestContext.Current.CancellationToken);

        var spots = await store.RecentNearAsync(14282, 14288, Now.AddMinutes(-10), Now.AddMinutes(5), TestContext.Current.CancellationToken);

        Assert.Equal("AHEAD_EDGE", Assert.Single(spots).Callsign);
    }

    [Fact]
    public async Task A_spot_in_the_future_or_with_QRT_in_the_comment_is_not_suggested_through_the_real_archive()
    {
        await store.SaveAsync(
            [
                Near("FUTURE", 14285, "USB", Now.AddMinutes(6)),
                Near("QRT_COMMENT", 14285, "USB", Now.AddMinutes(-1), comment: "qrt off to next peak"),
                Near("ON_AIR", 14285, "USB", Now.AddMinutes(-3)),
            ],
            TestContext.Current.CancellationToken);
        var getSpot = new HamQso.Spots.Application.Reading.GetSpotOnFrequency(store, new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now));

        var spot = await getSpot.ExecuteAsync(14285, TestContext.Current.CancellationToken);

        Assert.Equal("ON_AIR", spot?.Callsign);
    }

    [Fact]
    public async Task An_FT8_spot_off_the_dial_is_found_through_the_real_archive()
    {
        await store.SaveAsync(
            [
                Near("JA1FT8", 14075.8, "FT8", Now.AddMinutes(-2)),
                Near("OLD_FT8", 14075.8, "FT8", Now.AddMinutes(-11)),
            ],
            TestContext.Current.CancellationToken);
        var getSpot = new HamQso.Spots.Application.Reading.GetSpotOnFrequency(store, new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now));

        var spot = await getSpot.ExecuteAsync(14074.0, TestContext.Current.CancellationToken);

        Assert.Equal("JA1FT8", spot?.Callsign);
    }

    [Fact]
    public async Task The_candidates_use_the_index_on_the_spot_time_with_7_days_in_the_archive()
    {
        await using var connection = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        // About 200,000 spots over the 7 days the archive keeps, on the whole HF range.
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into dx_spots (program, spot_key, callsign, frequency_khz, spot_time, feeds)
            select 'dx', 'K' || n, 'K' || n, 1800 + (n % 27000), @Now - make_interval(secs => n * 3.0), '{DXFun}'
            from generate_series(1, 200000) n;
            analyze dx_spots;
            """,
            new { Now = Now.UtcDateTime },
            cancellationToken: TestContext.Current.CancellationToken));

        var plan = await connection.QueryAsync<string>(new CommandDefinition(
            "explain " + PostgresSpotStore.RecentNearSql,
            new { FromKhz = 14070.7, ToKhz = 14077.3, Since = Now.AddMinutes(-10).UtcDateTime, Until = Now.AddMinutes(5).UtcDateTime },
            cancellationToken: TestContext.Current.CancellationToken));

        var text = string.Join('\n', plan);
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        Assert.Contains("dx_spots_spot_time", text, StringComparison.Ordinal);
        Assert.Contains(plan, line => line.Contains("Index Cond", StringComparison.Ordinal) && line.Contains("spot_time >=", StringComparison.Ordinal) && line.Contains("spot_time <=", StringComparison.Ordinal));
        Assert.DoesNotContain("Seq Scan", text, StringComparison.Ordinal);
    }

    // F247: the candidates of GET /v1/spots/search.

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
            new { Pattern = "IU4V%", Since = Now.AddHours(-24).UtcDateTime, Until = Now.AddMinutes(5).UtcDateTime },
            cancellationToken: ct));

        var text = string.Join('\n', plan);
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        Assert.Contains("Index Scan", text, StringComparison.Ordinal);
        Assert.Contains("dx_spots_base_callsign", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan", text, StringComparison.Ordinal);
    }
}
