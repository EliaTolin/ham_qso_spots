using System.Text.Json;
using Dapper;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.CallsignDirectory;
using Npgsql;
using NpgsqlTypes;

namespace HamQso.Spots.Infrastructure.CallsignDirectory;

/// <summary>
/// F154: <c>callsign_directory</c> in the archive's Postgres. An import streams the register into a temporary table
/// with binary COPY (822k FCC rows in seconds, never all in memory), then merges it in the same transaction: one row
/// per callsign (the first value of each field in register order), callsigns gone from the register deleted. Creates
/// its tables when needed (idempotent).
/// </summary>
public sealed class PostgresCallsignDirectoryStore(NpgsqlDataSource dataSource) : ICallsignDirectoryStore, ICallsignDirectoryReader
{
    /// <summary>The merge of a big register (FCC, 738k callsigns) takes minutes on a small server, not 30 s.</summary>
    private const int ImportTimeoutSeconds = 1800;

    /// <summary>
    /// A callsign another register imported less than this ago stays that register's: two registers listing the same
    /// callsign ("PY/W1ABC" is W1ABC) must not take the row from each other every week.
    /// </summary>
    private static readonly TimeSpan OwnedFor = TimeSpan.FromDays(14);

    private volatile bool schemaReady;

    private const string Schema = """
        create table if not exists callsign_directory (
            callsign          text primary key,
            dxcc              integer,
            registry          text,
            registry_id       text,
            registry_seen_at  timestamptz,
            expires_on        date,
            name              text,
            first_name        text,
            last_name         text,
            city              text,
            region            text,
            postcode          text,
            locator           text,
            is_club           boolean not null default false,
            extra             jsonb not null default '{}'
        );
        create index if not exists callsign_directory_registry on callsign_directory (registry, registry_seen_at);
        create table if not exists callsign_registry_runs (
            registry          text primary key,
            last_attempt_at   timestamptz not null,
            last_success_at   timestamptz,
            callsigns         integer,
            last_error        text
        );
        """;

    private const string Staging = """
        create temp table callsign_directory_import (
            ord          bigint not null,
            callsign     text not null,
            dxcc         integer,
            registry_id  text,
            expires_on   date,
            name         text,
            first_name   text,
            last_name    text,
            city         text,
            region       text,
            postcode     text,
            locator      text,
            is_club      boolean not null,
            extra        jsonb
        ) on commit drop
        """;

    /// <summary>One row per callsign: the first non-empty value of each field, in the order of the register.</summary>
    private const string Merge = """
        insert into callsign_directory as d (callsign, dxcc, registry, registry_id, registry_seen_at, expires_on,
            name, first_name, last_name, city, region, postcode, locator, is_club, extra)
        select callsign,
            (array_agg(dxcc order by ord) filter (where dxcc is not null))[1],
            @Registry,
            (array_agg(registry_id order by ord) filter (where registry_id is not null))[1],
            @At,
            max(expires_on),
            (array_agg(name order by ord) filter (where name is not null))[1],
            (array_agg(first_name order by ord) filter (where first_name is not null))[1],
            (array_agg(last_name order by ord) filter (where last_name is not null))[1],
            (array_agg(city order by ord) filter (where city is not null))[1],
            (array_agg(region order by ord) filter (where region is not null))[1],
            (array_agg(postcode order by ord) filter (where postcode is not null))[1],
            (array_agg(locator order by ord) filter (where locator is not null))[1],
            bool_or(is_club),
            coalesce((array_agg(extra order by ord) filter (where extra is not null))[1], '{}')
        from callsign_directory_import
        group by callsign
        on conflict (callsign) do update set
            dxcc = excluded.dxcc, registry = excluded.registry, registry_id = excluded.registry_id,
            registry_seen_at = excluded.registry_seen_at, expires_on = excluded.expires_on, name = excluded.name,
            first_name = excluded.first_name, last_name = excluded.last_name, city = excluded.city,
            region = excluded.region, postcode = excluded.postcode, locator = excluded.locator,
            is_club = excluded.is_club, extra = excluded.extra
        where d.registry = excluded.registry or d.registry_seen_at < @Stale
        """;

    private const string RecordRun = """
        insert into callsign_registry_runs (registry, last_attempt_at, last_success_at, callsigns, last_error)
        values (@Registry, @At, @Success, @Callsigns, @Error)
        on conflict (registry) do update set
            last_attempt_at = excluded.last_attempt_at,
            last_success_at = coalesce(excluded.last_success_at, callsign_registry_runs.last_success_at),
            callsigns = coalesce(excluded.callsigns, callsign_registry_runs.callsigns),
            last_error = excluded.last_error
        """;

    /// <summary>F155: one query by primary key for the spots of a batch (well under a millisecond).</summary>
    public async Task<IReadOnlyDictionary<string, DirectoryStation>> FindAsync(IReadOnlyCollection<string> callsigns, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callsigns);
        if (callsigns.Count == 0) return new Dictionary<string, DirectoryStation>();
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<StationRow>(new CommandDefinition(
            "select callsign, name, first_name as FirstName, last_name as LastName, city, region, locator " +
            "from callsign_directory where callsign = any(@Callsigns)",
            new { Callsigns = callsigns.ToArray() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Callsign, r => new DirectoryStation(r.Name, r.FirstName, r.LastName, r.City, r.Region, r.Locator));
    }

    private sealed record StationRow(string Callsign, string? Name, string? FirstName, string? LastName, string? City, string? Region, string? Locator);

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> LastImportsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<(string Registry, DateTime At)>(new CommandDefinition(
            "select registry, last_success_at from callsign_registry_runs where last_success_at is not null",
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Registry, r => new DateTimeOffset(DateTime.SpecifyKind(r.At, DateTimeKind.Utc)));
    }

    public async Task<RegistryImport> ReplaceRegistryAsync(
        string registry,
        IAsyncEnumerable<RegistryEntry> entries,
        int minimum,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(Staging, transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await CopyAsync(connection, entries, cancellationToken).ConfigureAwait(false);


        var callsigns = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "select count(distinct callsign)::int from callsign_directory_import",
            transaction: transaction, commandTimeout: ImportTimeoutSeconds, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var utc = at.UtcDateTime;
        if (callsigns < minimum)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await RecordFailureAsync(registry, $"{callsigns} callsigns, fewer than {minimum}: previous import kept", at, cancellationToken).ConfigureAwait(false);
            return new RegistryImport(false, callsigns, 0);
        }

        var args = new { Registry = registry, At = utc, Stale = utc - OwnedFor };
        await connection.ExecuteAsync(new CommandDefinition(Merge, args, transaction, ImportTimeoutSeconds, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var deleted = await connection.ExecuteAsync(new CommandDefinition(
            "delete from callsign_directory where registry = @Registry and registry_seen_at < @At",
            args, transaction, ImportTimeoutSeconds, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            RecordRun,
            new { Registry = registry, At = utc, Success = (DateTime?)utc, Callsigns = (int?)callsigns, Error = (string?)null },
            transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RegistryImport(true, callsigns, deleted);
    }

    public async Task RecordFailureAsync(string registry, string reason, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            RecordRun,
            new { Registry = registry, At = at.UtcDateTime, Success = (DateTime?)null, Callsigns = (int?)null, Error = reason },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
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

    private static async Task CopyAsync(NpgsqlConnection connection, IAsyncEnumerable<RegistryEntry> entries, CancellationToken cancellationToken)
    {
        await using var writer = await connection.BeginBinaryImportAsync(
            "copy callsign_directory_import (ord, callsign, dxcc, registry_id, expires_on, name, first_name, last_name, " +
            "city, region, postcode, locator, is_club, extra) from stdin (format binary)",
            cancellationToken).ConfigureAwait(false);
        writer.Timeout = TimeSpan.FromSeconds(ImportTimeoutSeconds);
        long ord = 0;
        await foreach (var e in entries.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(ord++, NpgsqlDbType.Bigint, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(e.Callsign, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.Dxcc, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.RegistryId, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.ExpiresOn, NpgsqlDbType.Date, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.Name, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.FirstName, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.LastName, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.City, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.Region, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.Postcode, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.Locator, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(e.IsClub, NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
            await WriteAsync(writer, e.Extra is { Count: > 0 } extra ? JsonSerializer.Serialize(extra) : null, NpgsqlDbType.Jsonb, cancellationToken).ConfigureAwait(false);
        }
        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Task WriteAsync<T>(NpgsqlBinaryImporter writer, T? value, NpgsqlDbType type, CancellationToken cancellationToken) =>
        value is null ? writer.WriteNullAsync(cancellationToken) : writer.WriteAsync(value, type, cancellationToken);
}
