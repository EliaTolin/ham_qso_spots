using Dapper;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;
using HamQso.Spots.Infrastructure.StationSources;
using Npgsql;
using Testcontainers.PostgreSql;

namespace HamQso.Spots.Infrastructure.Tests.StationSources;

/// <summary>F257: the station_* tables in a real Postgres.</summary>
public sealed class PostgresStationSourceStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 3, 15, 0, TimeSpan.Zero);
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private NpgsqlDataSource dataSource = null!;
    private PostgresStationSourceStore store = null!;

    public async ValueTask InitializeAsync()
    {
        await postgres.StartAsync(TestContext.Current.CancellationToken);
        dataSource = NpgsqlDataSource.Create(postgres.GetConnectionString());
        store = new PostgresStationSourceStore(dataSource);
    }

    public async ValueTask DisposeAsync()
    {
        await dataSource.DisposeAsync();
        await postgres.DisposeAsync();
    }

    private async Task<T> Scalar<T>(string sql)
    {
        await using var c = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await c.ExecuteScalarAsync<T>(sql) ?? throw new InvalidOperationException(sql);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_tables_are_created_at_the_first_use_and_runs_start_empty()
    {
        Assert.Empty(await store.RunsAsync(Ct));
        Assert.Equal(5, await Scalar<long>("select count(*) from information_schema.tables where table_name like 'station_%'"));
    }

    [Fact]
    public async Task A_LoTW_import_replaces_the_list_and_deletes_the_callsigns_gone()
    {
        await store.ReplaceLotwAsync([new LotwUser("K1ABC", Now.AddDays(-2)), new LotwUser("IU4VRB", Now.AddDays(-9))], "\"a\"", Now, Ct);
        var count = await store.ReplaceLotwAsync([new LotwUser("IU4VRB", Now.AddDays(-1)), new LotwUser("1A0C", Now.AddDays(-100))], "\"b\"", Now.AddDays(1), Ct);

        Assert.Equal(2, count);
        var rows = await store.FindAsync(["K1ABC", "IU4VRB", "1A0C"], Ct);
        Assert.Equal(["1A0C", "IU4VRB"], rows.Lotw.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Now.AddDays(-1), rows.Lotw["IU4VRB"].LastUploadAt);
        var run = (await store.RunsAsync(Ct))[StationSourceIds.Lotw];
        Assert.Equal(("\"b\"", Now.AddDays(1), 2), (run.ETag, run.LastSuccessAt, run.Rows));
    }

    [Fact]
    public async Task An_eQSL_AG_import_replaces_the_list()
    {
        await store.ReplaceEqslAgAsync(["IU4VRB", "K1ABC"], null, Now, Ct);
        await store.ReplaceEqslAgAsync(["IU4VRB", "1B/DF8AN"], "\"e\"", Now, Ct);

        var rows = await store.FindAsync(["IU4VRB", "K1ABC", "1B/DF8AN"], Ct);

        Assert.Equal(["1B/DF8AN", "IU4VRB"], rows.EqslAg.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PSK_locators_are_upserted()
    {
        await store.UpsertPskAsync([new PskLocator("IU4VRB", "JN54QI", Now), new PskLocator("K1ABC", "FN42", Now)], Ct);
        await store.UpsertPskAsync([new PskLocator("IU4VRB", "JN54QJ", Now.AddMinutes(5))], Ct);

        var rows = await store.FindAsync(["IU4VRB", "K1ABC"], Ct);

        Assert.Equal(new PskLocator("IU4VRB", "JN54QJ", Now.AddMinutes(5)), rows.Psk["IU4VRB"]);
        Assert.Equal("FN42", rows.Psk["K1ABC"].Locator);
    }

    [Fact]
    public async Task POTA_profiles_are_saved_one_at_a_time()
    {
        var thomas = new PotaProfile("K4SWL", true, Now) { Name = "Thomas", Qth = "NC", LastUploadAt = Now.AddDays(-1), Activations = 657, Parks = 165, HunterParks = 1611 };
        await store.SavePotaAsync(new PotaProfile("K4SWL", false, Now.AddDays(-40)), Ct);
        await store.SavePotaAsync(thomas, Ct);

        Assert.Equal(thomas, (await store.FindAsync(["K4SWL"], Ct)).Pota["K4SWL"]);
    }

    [Fact]
    public async Task The_checks_refuse_a_lowercase_or_too_long_callsign_and_a_bad_locator()
    {
        await Assert.ThrowsAnyAsync<PostgresException>(() => store.UpsertPskAsync([new PskLocator("iu4vrb", "JN54", Now)], Ct));
        await Assert.ThrowsAnyAsync<PostgresException>(() => store.UpsertPskAsync([new PskLocator("IU4VRB", "JN54ZZ", Now)], Ct));
        await Assert.ThrowsAnyAsync<PostgresException>(() => store.SavePotaAsync(new PotaProfile("ABCDEFGHIJ/K1ABC/MMMMM", false, Now), Ct));
    }

    [Fact]
    public async Task Successes_and_failures_are_recorded_per_source()
    {
        await store.RecordFailureAsync(StationSourceIds.Psk, "timeout", Now, Ct);
        await store.RecordSuccessAsync(StationSourceIds.Psk, Now.AddMinutes(5), 42, Ct);
        await store.RecordSuccessAsync(StationSourceIds.Psk, Now.AddMinutes(10), null, Ct);

        var run = (await store.RunsAsync(Ct))[StationSourceIds.Psk];

        Assert.Equal(new StationSourceRun(StationSourceIds.Psk, null, Now.AddMinutes(10), Now, "timeout", 42), run);
    }

    [Fact]
    public async Task The_cleanup_deletes_PSK_seen_and_POTA_checked_more_than_90_days_ago()
    {
        await store.UpsertPskAsync([new PskLocator("IU4VRB", "JN54", Now.AddDays(-91)), new PskLocator("K1ABC", "FN42", Now.AddDays(-89))], Ct);
        await store.SavePotaAsync(new PotaProfile("K4SWL", false, Now.AddDays(-91)), Ct);

        var deleted = await store.DeleteOlderThanAsync(Now.AddDays(-90), Ct);

        Assert.Equal(2, deleted);
        var rows = await store.FindAsync(["IU4VRB", "K1ABC", "K4SWL"], Ct);
        Assert.Equal(["K1ABC"], rows.Psk.Keys);
        Assert.Empty(rows.Pota);
    }

    [Fact]
    public async Task An_empty_lookup_reads_nothing()
    {
        Assert.Empty((await store.FindAsync([], Ct)).Lotw);
    }
}
