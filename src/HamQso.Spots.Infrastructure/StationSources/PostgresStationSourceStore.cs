using Dapper;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;
using Npgsql;
using NpgsqlTypes;

namespace HamQso.Spots.Infrastructure.StationSources;

/// <summary>
/// F257: the station_* tables in the archive's Postgres. A list import streams into a temporary table with binary
/// COPY, then upserts it and deletes the callsigns gone, in one transaction with its run. Creates its tables when
/// needed (idempotent). The checks keep out what the parsers already drop: a lowercase or too long callsign, a bad locator.
/// </summary>
public sealed class PostgresStationSourceStore(NpgsqlDataSource dataSource) : IStationSourceStore
{
    private const int ImportTimeoutSeconds = 600;

    private const string CallsignCheck = "check (callsign = upper(callsign) and length(callsign) between 3 and 20)";

    private const string Schema = $$"""
        create table if not exists station_lotw (
            callsign        text primary key {{CallsignCheck}},
            last_upload_at  timestamptz not null
        );
        create table if not exists station_eqsl_ag (
            callsign        text primary key {{CallsignCheck}}
        );
        create table if not exists station_psk (
            callsign        text primary key {{CallsignCheck}},
            locator         text not null check (locator ~ '^[A-R]{2}[0-9]{2}([A-X]{2})?$'),
            seen_at         timestamptz not null
        );
        create index if not exists station_psk_seen_at on station_psk (seen_at);
        create table if not exists station_pota (
            callsign        text primary key {{CallsignCheck}},
            found           boolean not null,
            checked_at      timestamptz not null,
            name            text,
            qth             text,
            last_upload_at  timestamptz,
            activations     integer,
            parks           integer,
            hunter_parks    integer
        );
        create index if not exists station_pota_checked_at on station_pota (checked_at);
        create table if not exists station_source_runs (
            source           text primary key,
            etag             text,
            last_success_at  timestamptz,
            last_error_at    timestamptz,
            last_error       text,
            row_count        integer
        );
        """;

    private const string ImportedSuccess = """
        insert into station_source_runs (source, etag, last_success_at, row_count) values (@Source, @ETag, @At, @Rows)
        on conflict (source) do update set etag = excluded.etag, last_success_at = excluded.last_success_at, row_count = excluded.row_count
        """;

    private volatile bool schemaReady;

    public async Task<IReadOnlyDictionary<string, StationSourceRun>> RunsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<RunRow>(new CommandDefinition(
            "select source, etag, last_success_at as LastSuccessAt, last_error_at as LastErrorAt, last_error as LastError, row_count as Rows from station_source_runs",
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToDictionary(
            r => r.Source,
            r => new StationSourceRun(r.Source, r.ETag, Utc(r.LastSuccessAt), Utc(r.LastErrorAt), r.LastError, r.Rows),
            StringComparer.Ordinal);
    }

    public Task<int> ReplaceLotwAsync(IReadOnlyList<LotwUser> users, string? etag, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        return ReplaceAsync(
            StationSourceIds.Lotw,
            "create temp table station_import (callsign text not null, last_upload_at timestamptz not null) on commit drop",
            "copy station_import (callsign, last_upload_at) from stdin (format binary)",
            users,
            async (writer, u, ct) =>
            {
                await writer.WriteAsync(u.Callsign, NpgsqlDbType.Text, ct).ConfigureAwait(false);
                await writer.WriteAsync(u.LastUploadAt.UtcDateTime, NpgsqlDbType.TimestampTz, ct).ConfigureAwait(false);
            },
            """
            insert into station_lotw (callsign, last_upload_at) select callsign, max(last_upload_at) from station_import group by callsign
            on conflict (callsign) do update set last_upload_at = excluded.last_upload_at
            where station_lotw.last_upload_at is distinct from excluded.last_upload_at;
            delete from station_lotw l where not exists (select 1 from station_import i where i.callsign = l.callsign);
            """,
            etag,
            at,
            cancellationToken);
    }

    public Task<int> ReplaceEqslAgAsync(IReadOnlyList<string> callsigns, string? etag, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callsigns);
        return ReplaceAsync(
            StationSourceIds.EqslAg,
            "create temp table station_import (callsign text not null) on commit drop",
            "copy station_import (callsign) from stdin (format binary)",
            callsigns,
            (writer, c, ct) => writer.WriteAsync(c, NpgsqlDbType.Text, ct),
            """
            insert into station_eqsl_ag (callsign) select distinct callsign from station_import on conflict (callsign) do nothing;
            delete from station_eqsl_ag e where not exists (select 1 from station_import i where i.callsign = e.callsign);
            """,
            etag,
            at,
            cancellationToken);
    }

    public async Task RecordSuccessAsync(string source, DateTimeOffset at, int? rows, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into station_source_runs (source, last_success_at, row_count) values (@Source, @At, @Rows)
            on conflict (source) do update set last_success_at = excluded.last_success_at,
                row_count = coalesce(excluded.row_count, station_source_runs.row_count)
            """,
            new { Source = source, At = at.UtcDateTime, Rows = rows },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task RecordFailureAsync(string source, string message, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into station_source_runs (source, last_error_at, last_error) values (@Source, @At, @Message)
            on conflict (source) do update set last_error_at = excluded.last_error_at, last_error = excluded.last_error
            """,
            new { Source = source, At = at.UtcDateTime, Message = message },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task UpsertPskAsync(IReadOnlyList<PskLocator> locators, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locators);
        if (locators.Count == 0) return;
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into station_psk (callsign, locator, seen_at)
            select * from unnest(@Callsigns::text[], @Locators::text[], @SeenAt::timestamptz[])
            on conflict (callsign) do update set locator = excluded.locator, seen_at = excluded.seen_at
            """,
            new
            {
                Callsigns = locators.Select(l => l.Callsign).ToArray(),
                Locators = locators.Select(l => l.Locator).ToArray(),
                SeenAt = locators.Select(l => l.SeenAt.UtcDateTime).ToArray(),
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task SavePotaAsync(PotaProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into station_pota (callsign, found, checked_at, name, qth, last_upload_at, activations, parks, hunter_parks)
            values (@Callsign, @Found, @CheckedAt, @Name, @Qth, @LastUploadAt, @Activations, @Parks, @HunterParks)
            on conflict (callsign) do update set found = excluded.found, checked_at = excluded.checked_at,
                name = excluded.name, qth = excluded.qth, last_upload_at = excluded.last_upload_at,
                activations = excluded.activations, parks = excluded.parks, hunter_parks = excluded.hunter_parks
            """,
            new
            {
                profile.Callsign,
                profile.Found,
                CheckedAt = profile.CheckedAt.UtcDateTime,
                profile.Name,
                profile.Qth,
                LastUploadAt = profile.LastUploadAt?.UtcDateTime,
                profile.Activations,
                profile.Parks,
                profile.HunterParks,
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<StationRows> FindAsync(IReadOnlyCollection<string> callsigns, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callsigns);
        if (callsigns.Count == 0) return StationRows.Empty;
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(
            """
            select callsign, last_upload_at as LastUploadAt from station_lotw where callsign = any(@Callsigns);
            select callsign from station_eqsl_ag where callsign = any(@Callsigns);
            select callsign, locator, seen_at as SeenAt from station_psk where callsign = any(@Callsigns);
            select callsign, found, checked_at as CheckedAt, name, qth, last_upload_at as LastUploadAt, activations, parks,
                hunter_parks as HunterParks
            from station_pota where callsign = any(@Callsigns);
            """,
            new { Callsigns = callsigns.ToArray() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        var lotw = (await results.ReadAsync<LotwRow>().ConfigureAwait(false))
            .ToDictionary(r => r.Callsign, r => new LotwUser(r.Callsign, Utc(r.LastUploadAt)!.Value), StringComparer.Ordinal);
        var eqsl = (await results.ReadAsync<string>().ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        var psk = (await results.ReadAsync<PskRow>().ConfigureAwait(false))
            .ToDictionary(r => r.Callsign, r => new PskLocator(r.Callsign, r.Locator, Utc(r.SeenAt)!.Value), StringComparer.Ordinal);
        var pota = (await results.ReadAsync<PotaRow>().ConfigureAwait(false)).ToDictionary(
            r => r.Callsign,
            r => new PotaProfile(r.Callsign, r.Found, Utc(r.CheckedAt)!.Value)
            {
                Name = r.Name,
                Qth = r.Qth,
                LastUploadAt = Utc(r.LastUploadAt),
                Activations = r.Activations,
                Parks = r.Parks,
                HunterParks = r.HunterParks,
            },
            StringComparer.Ordinal);
        return new StationRows(lotw, eqsl, psk, pota);
    }

    public async Task<int> DeleteOlderThanAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var args = new { Before = before.UtcDateTime };
        var psk = await connection.ExecuteAsync(new CommandDefinition(
            "delete from station_psk where seen_at < @Before", args, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var pota = await connection.ExecuteAsync(new CommandDefinition(
            "delete from station_pota where checked_at < @Before", args, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return psk + pota;
    }

    private async Task<int> ReplaceAsync<T>(
        string source,
        string staging,
        string copy,
        IReadOnlyList<T> rows,
        Func<NpgsqlBinaryImporter, T, CancellationToken, Task> write,
        string merge,
        string? etag,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(staging, transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await using (var writer = await connection.BeginBinaryImportAsync(copy, cancellationToken).ConfigureAwait(false))
        {
            writer.Timeout = TimeSpan.FromSeconds(ImportTimeoutSeconds);
            foreach (var row in rows)
            {
                await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                await write(writer, row, cancellationToken).ConfigureAwait(false);
            }
            await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
        await connection.ExecuteAsync(new CommandDefinition(merge, transaction: transaction, commandTimeout: ImportTimeoutSeconds, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "select count(distinct callsign)::int from station_import", transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            ImportedSuccess,
            new { Source = source, ETag = etag, At = at.UtcDateTime, Rows = count },
            transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return count;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (schemaReady) return connection;
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(Schema, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        schemaReady = true;
        return connection;
    }

    private static DateTimeOffset? Utc(DateTime? at) =>
        at is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;

    private sealed record RunRow(string Source, string? ETag, DateTime? LastSuccessAt, DateTime? LastErrorAt, string? LastError, int? Rows);

    private sealed record LotwRow(string Callsign, DateTime LastUploadAt);

    private sealed record PskRow(string Callsign, string Locator, DateTime SeenAt);

    private sealed record PotaRow(
        string Callsign,
        bool Found,
        DateTime CheckedAt,
        string? Name,
        string? Qth,
        DateTime? LastUploadAt,
        int? Activations,
        int? Parks,
        int? HunterParks);
}
