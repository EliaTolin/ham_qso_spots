using Dapper;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using Npgsql;
using Testcontainers.PostgreSql;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>F154: callsign_directory in a real Postgres: an import replaces its register's rows, nothing else.</summary>
public sealed class PostgresCallsignDirectoryStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Week1 = new(2026, 11, 15, 3, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Week2 = Week1.AddDays(7);
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private NpgsqlDataSource dataSource = null!;
    private PostgresCallsignDirectoryStore store = null!;

    public async ValueTask InitializeAsync()
    {
        await postgres.StartAsync(TestContext.Current.CancellationToken);
        dataSource = NpgsqlDataSource.Create(postgres.GetConnectionString());
        store = new PostgresCallsignDirectoryStore(dataSource);
    }

    public async ValueTask DisposeAsync()
    {
        await dataSource.DisposeAsync();
        await postgres.DisposeAsync();
    }

    private static async IAsyncEnumerable<RegistryEntry> Rows(params RegistryEntry[] rows)
    {
        foreach (var r in rows)
        {
            await Task.Yield();
            yield return r;
        }
    }

    private Task<RegistryImportRow?> Row(string callsign) => Query<RegistryImportRow>(
        "select callsign, dxcc, registry, registry_id as RegistryId, registry_seen_at as SeenAt, expires_on as ExpiresOn, " +
        "name, first_name as FirstName, last_name as LastName, city, region, postcode, locator, is_club as IsClub, extra::text as Extra " +
        "from callsign_directory where callsign = @callsign", new { callsign });

    private async Task<T?> Query<T>(string sql, object? args = null)
    {
        await using var c = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        return await c.QuerySingleOrDefaultAsync<T>(sql, args);
    }

    [Fact]
    public async Task An_import_saves_every_field_and_records_the_run()
    {
        var import = await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("W1AW")
        {
            Dxcc = 291, RegistryId = "780866", Name = "ARRL HQ OPERATORS CLUB", City = "NEWINGTON", Region = "CT",
            Postcode = "06111", Locator = "FN31", IsClub = true, ExpiresOn = new DateOnly(2031, 2, 26),
            Extra = new Dictionary<string, string> { ["class"] = "E" },
        }), 1, Week1, TestContext.Current.CancellationToken);

        Assert.Equal(new(true, 1, 0), import);
        var row = (await Row("W1AW"))!;
        Assert.Equal(("fcc", "780866", 291, Week1.UtcDateTime), (row.Registry, row.RegistryId, row.Dxcc, row.SeenAt));
        Assert.Equal(("ARRL HQ OPERATORS CLUB", "NEWINGTON", "CT", "06111", "FN31"), (row.Name, row.City, row.Region, row.Postcode, row.Locator));
        Assert.Equal((true, new DateOnly(2031, 2, 26)), (row.IsClub, row.ExpiresOn));
        Assert.Equal("""{"class": "E"}""", row.Extra);
        Assert.Equal(Week1, (await store.LastImportsAsync(TestContext.Current.CancellationToken))["fcc"]);
    }

    [Fact]
    public async Task The_same_callsign_twice_is_one_row_with_the_first_value_of_each_field()
    {
        await store.ReplaceRegistryAsync("mic", Rows(
            new RegistryEntry("JA1ABC") { City = "古河市", RegistryId = "1" },
            new RegistryEntry("JA1ABC") { City = "水戸市", Region = "茨城県", IsClub = true, ExpiresOn = new DateOnly(2030, 1, 1) },
            new RegistryEntry("JA1ABC") { ExpiresOn = new DateOnly(2031, 7, 4) }), 1, Week1, TestContext.Current.CancellationToken);

        var row = (await Row("JA1ABC"))!;
        Assert.Equal(("古河市", "茨城県", "1", true, new DateOnly(2031, 7, 4)), (row.City, row.Region, row.RegistryId, row.IsClub, row.ExpiresOn));
        Assert.Equal("{}", row.Extra);
    }

    [Fact]
    public async Task The_next_import_updates_and_deletes_the_callsigns_gone_from_its_register_only()
    {
        await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("K1ABC") { City = "Boston" }, new RegistryEntry("K1ABD")), 1, Week1, TestContext.Current.CancellationToken);
        await store.ReplaceRegistryAsync("mic", Rows(new RegistryEntry("JA1ABC")), 1, Week1, TestContext.Current.CancellationToken);

        var import = await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("K1ABC") { City = "Salem" }), 1, Week2, TestContext.Current.CancellationToken);

        Assert.Equal(new(true, 1, 1), import);
        Assert.Equal(("Salem", Week2.UtcDateTime), ((await Row("K1ABC"))!.City, (await Row("K1ABC"))!.SeenAt));
        Assert.Null(await Row("K1ABD"));
        Assert.NotNull(await Row("JA1ABC"));
    }

    [Fact]
    public async Task A_callsign_another_register_imported_recently_stays_its_until_it_goes_stale()
    {
        await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("W1ABC") { City = "Boston" }), 1, Week1, TestContext.Current.CancellationToken);

        await store.ReplaceRegistryAsync("anatel", Rows(new RegistryEntry("W1ABC") { City = "Recife" }, new RegistryEntry("PY1ABC")), 1, Week1.AddDays(1), TestContext.Current.CancellationToken);
        await store.ReplaceRegistryAsync("anatel", Rows(new RegistryEntry("PY1ABC")), 1, Week2, TestContext.Current.CancellationToken);

        Assert.Equal(("fcc", "Boston"), ((await Row("W1ABC"))!.Registry, (await Row("W1ABC"))!.City));

        await store.ReplaceRegistryAsync("anatel", Rows(new RegistryEntry("W1ABC") { City = "Recife" }), 1, Week2.AddDays(8), TestContext.Current.CancellationToken);
        Assert.Equal(("anatel", "Recife"), ((await Row("W1ABC"))!.Registry, (await Row("W1ABC"))!.City));
    }

    [Fact]
    public async Task F155_the_stations_of_a_batch_are_found_by_callsign_the_unknown_ones_are_missing()
    {
        await store.ReplaceRegistryAsync("fcc", Rows(
            new RegistryEntry("W1AW") { Name = "ARRL HQ OPERATORS CLUB", City = "NEWINGTON", Region = "CT", Locator = "FN31" },
            new RegistryEntry("AA0AA") { Name = "WILLIAM MONKS", FirstName = "WILLIAM", LastName = "MONKS", City = "Lincoln", Region = "NE" }),
            1, Week1, TestContext.Current.CancellationToken);

        var found = await store.FindAsync(["W1AW", "AA0AA", "IK2ABC"], TestContext.Current.CancellationToken);

        Assert.Equal(["AA0AA", "W1AW"], found.Keys.Order());
        Assert.Equal(new DirectoryStation("ARRL HQ OPERATORS CLUB", null, null, "NEWINGTON", "CT", "FN31"), found["W1AW"]);
        Assert.Equal(("WILLIAM", "MONKS"), (found["AA0AA"].FirstName, found["AA0AA"].LastName));
        Assert.Empty(await store.FindAsync([], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fewer_callsigns_than_the_minimum_change_nothing_and_record_why()
    {
        await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("K1ABC"), new RegistryEntry("K1ABD")), 2, Week1, TestContext.Current.CancellationToken);

        var import = await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("K1ABC"), new RegistryEntry("K1ABC")), 2, Week2, TestContext.Current.CancellationToken);

        Assert.Equal(new(false, 1, 0), import);
        Assert.NotNull(await Row("K1ABD"));
        Assert.Equal(Week1, (await store.LastImportsAsync(TestContext.Current.CancellationToken))["fcc"]);
        Assert.Equal("1 callsigns, fewer than 2: previous import kept",
            await Query<string>("select last_error from callsign_registry_runs where registry = 'fcc'"));
    }

    [Fact]
    public async Task A_failure_is_recorded_without_losing_the_last_success()
    {
        await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("K1ABC")), 1, Week1, TestContext.Current.CancellationToken);

        await store.RecordFailureAsync("fcc", "HttpRequestException: 503", Week2, TestContext.Current.CancellationToken);
        await store.RecordFailureAsync("bnetza", "InvalidDataException: no table", Week2, TestContext.Current.CancellationToken);

        var imports = await store.LastImportsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Week1, imports["fcc"]);
        Assert.False(imports.ContainsKey("bnetza"));
        Assert.Equal(("HttpRequestException: 503", 1), (
            await Query<string>("select last_error from callsign_registry_runs where registry = 'fcc'"),
            await Query<int>("select callsigns from callsign_registry_runs where registry = 'fcc'")));
    }

    [Fact]
    public async Task An_import_that_throws_halfway_changes_nothing()
    {
        await store.ReplaceRegistryAsync("fcc", Rows(new RegistryEntry("K1ABC")), 1, Week1, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<IOException>(() => store.ReplaceRegistryAsync("fcc", Broken(), 1, Week2, TestContext.Current.CancellationToken));

        Assert.Equal(Week1.UtcDateTime, (await Row("K1ABC"))!.SeenAt);
        Assert.Null(await Row("K1ABD"));
    }

    private static async IAsyncEnumerable<RegistryEntry> Broken()
    {
        await Task.Yield();
        yield return new RegistryEntry("K1ABD");
        throw new IOException("connection reset");
    }

    private sealed record RegistryImportRow(
        string Callsign, int? Dxcc, string Registry, string? RegistryId, DateTime SeenAt, DateOnly? ExpiresOn,
        string? Name, string? FirstName, string? LastName, string? City, string? Region, string? Postcode,
        string? Locator, bool IsClub, string Extra);
}
