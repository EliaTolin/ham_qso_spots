using System.Data;
using Dapper;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Callsigns;
using HamQso.Spots.Domain.Spots;
using Npgsql;

namespace HamQso.Spots.Infrastructure.Postgres;

/// <summary>
/// The archive in Postgres (dx_spots, 7 days), next to the server on Coolify.
/// Every save gives the spot a new seq (dx_spots_seq_counter). Saves come one
/// batch at a time (IngestSpots), so a reader never sees a seq whose earlier
/// seqs are not committed yet. Saves tell /health ("archive").
/// </summary>
public sealed class PostgresSpotStore(NpgsqlDataSource dataSource, ISourceHealth health) : ISpotStore, ISpotReader, ISpotArchiveSchema, ISpotAreasBackfill
{
    /// <summary>Name of the archive in /health.</summary>
    public const string HealthName = "archive";

    private const string Columns =
        "program, spot_key, callsign, frequency_khz, spot_time, feeds, spotters, band, mode, mode_source, mode_category, " +
        "reference, location, dxcc, continent, latitude, longitude, comment, spotter_locator, " +
        "reference_name, activator_name, altitude_m, points, lotw, eqsl, qrt, operator_name, operator_city, operator_region, operator_locator, hamqso, skimmers, speed, speed_unit, base_callsign, dx_areas, heard_from";

    private const string Upsert =
        $"insert into dx_spots ({Columns}) values (@Program, @SpotKey, @Callsign, @FrequencyKhz, @SpotTime, @Feeds, @Spotters, " +
        "@Band, @Mode, @ModeSource, @ModeCategory, @Reference, @Location, @Dxcc, @Continent, @Latitude, @Longitude, @Comment, @SpotterLocator, " +
        "@ReferenceName, @ActivatorName, @AltitudeM, @Points, @Lotw, @Eqsl, @Qrt, @OperatorName, @OperatorCity, @OperatorRegion, @OperatorLocator, @Hamqso, " +
        "@Skimmers::jsonb, @Speed, @SpeedUnit, @BaseCallsign, @DxAreas, @HeardFrom) " +
        "on conflict (program, spot_key) do update set callsign = excluded.callsign, frequency_khz = excluded.frequency_khz, " +
        "spot_time = excluded.spot_time, feeds = excluded.feeds, spotters = excluded.spotters, band = excluded.band, " +
        "mode = excluded.mode, mode_source = excluded.mode_source, mode_category = excluded.mode_category, " +
        "reference = excluded.reference, location = excluded.location, dxcc = excluded.dxcc, continent = excluded.continent, " +
        "latitude = excluded.latitude, longitude = excluded.longitude, comment = excluded.comment, spotter_locator = excluded.spotter_locator, " +
        "reference_name = excluded.reference_name, activator_name = excluded.activator_name, altitude_m = excluded.altitude_m, " +
        "points = excluded.points, lotw = excluded.lotw, eqsl = excluded.eqsl, qrt = excluded.qrt, " +
        "operator_name = excluded.operator_name, operator_city = excluded.operator_city, " +
        "operator_region = excluded.operator_region, operator_locator = excluded.operator_locator, " +
        "skimmers = excluded.skimmers, speed = excluded.speed, speed_unit = excluded.speed_unit, base_callsign = excluded.base_callsign, " +
        "dx_areas = excluded.dx_areas, heard_from = excluded.heard_from, " +
        // F172: no answer (the member list not read yet, right after a start) keeps the archive's.
        "hamqso = coalesce(excluded.hamqso, dx_spots.hamqso), " +
        // A newer spot of the same row is one more spot of the activation (xOTA; a DX key has the time in it).
        "spot_count = dx_spots.spot_count + (case when excluded.spot_time > dx_spots.spot_time then 1 else 0 end), " +
        "seq = nextval('dx_spots_seq_counter') " +
        // Only a newer spot, or the same moment with something changed (a DX spot confirmed by another feed).
        // An older or identical one changes nothing and gets no seq: SOTA resends its last 50 spots, POTA the
        // latest of every activation, and the dedup forgets after 20 min.
        "where excluded.spot_time > dx_spots.spot_time or (excluded.spot_time = dx_spots.spot_time and (" +
        "excluded.callsign, excluded.frequency_khz, excluded.feeds, excluded.spotters, excluded.band, excluded.mode, " +
        "excluded.mode_source, excluded.mode_category, excluded.reference, excluded.location, excluded.dxcc, " +
        "excluded.continent, excluded.latitude, excluded.longitude, excluded.comment, excluded.spotter_locator, " +
        "excluded.reference_name, excluded.activator_name, excluded.altitude_m, excluded.points, excluded.lotw, excluded.eqsl, excluded.qrt, " +
        "excluded.operator_name, excluded.operator_city, excluded.operator_region, excluded.operator_locator, coalesce(excluded.hamqso, dx_spots.hamqso), " +
        "excluded.skimmers, excluded.speed, excluded.speed_unit" +
        ") is distinct from (" +
        "dx_spots.callsign, dx_spots.frequency_khz, dx_spots.feeds, dx_spots.spotters, dx_spots.band, dx_spots.mode, " +
        "dx_spots.mode_source, dx_spots.mode_category, dx_spots.reference, dx_spots.location, dx_spots.dxcc, " +
        "dx_spots.continent, dx_spots.latitude, dx_spots.longitude, dx_spots.comment, dx_spots.spotter_locator, " +
        "dx_spots.reference_name, dx_spots.activator_name, dx_spots.altitude_m, dx_spots.points, dx_spots.lotw, dx_spots.eqsl, dx_spots.qrt, " +
        "dx_spots.operator_name, dx_spots.operator_city, dx_spots.operator_region, dx_spots.operator_locator, dx_spots.hamqso, " +
        "dx_spots.skimmers, dx_spots.speed, dx_spots.speed_unit)) " +
        "returning seq, spot_count as SpotCount, hamqso";

    private const string Select =
        "select program, seq, spot_key as SpotKey, callsign, frequency_khz as FrequencyKhz, spot_time as SpotTime, feeds, spotters, band, mode, " +
        "mode_source as ModeSource, mode_category as ModeCategory, reference, location, dxcc, continent, latitude, longitude, comment, " +
        "spotter_locator as SpotterLocator, reference_name as ReferenceName, activator_name as ActivatorName, altitude_m as AltitudeM, " +
        "points, spot_count as SpotCount, lotw, eqsl, qrt, operator_name as OperatorName, operator_city as OperatorCity, " +
        "operator_region as OperatorRegion, operator_locator as OperatorLocator, hamqso, " +
        "skimmers::text as Skimmers, speed, speed_unit as SpeedUnit from dx_spots";

    /// <summary>
    /// A <see cref="SpotFilter"/>, applied before the limit (B633); "other" is a null band or mode. A row saved before
    /// the areas existed has none (null) and passes until <see cref="FillAreasAsync"/> gets to it: the app filters it.
    /// </summary>
    private const string Where =
        " where program = @Program" +
        " and (@AnyBand or band = any(@Bands) or (@OtherBand and band is null))" +
        " and (@AnyMode or mode_category = any(@Modes) or (@OtherMode and mode_category is null))" +
        " and (@DxContinent::text is null or dx_areas is null or @DxContinent = any(dx_areas))" +
        " and (cardinality(@Dxcc::text[]) = 0 or dx_areas is null or dx_areas && @Dxcc)" +
        " and (cardinality(@DxccExcluded::text[]) = 0 or dx_areas is null or not dx_areas && @DxccExcluded)" +
        " and (@HeardFrom::text is null or heard_from is null or @HeardFrom = any(heard_from))";

    /// <summary>Creates the table and indexes when missing, upgrades an older one (Postgres/Schema.sql).</summary>
    public async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        using var stream = typeof(PostgresSpotStore).Assembly.GetManifestResourceStream("Schema.sql")
            ?? throw new InvalidOperationException("Schema.sql is not embedded");
        using var reader = new StreamReader(stream);
        var sql = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Saves new and newer spots; returns those saved, with their seq (an older spot of a newer row is left out).</summary>
    public async Task<IReadOnlyList<Spot>> SaveAsync(IReadOnlyCollection<Spot> spots, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spots);
        if (spots.Count == 0) return [];
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var saved = new List<Spot>(spots.Count);
            foreach (var spot in spots)
            {
                // No row back: an older or identical spot of a row already saved, not saved again.
                var row = await connection.QuerySingleOrDefaultAsync<SavedRow>(new CommandDefinition(Upsert, SpotRow.From(spot), transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
                if (row is not null) saved.Add(spot with { Seq = row.Seq, SpotCount = row.SpotCount, Hamqso = row.Hamqso });
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            health.Succeeded(HealthName);
            return saved;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            health.Failed(HealthName, e.Message);
            throw;
        }
    }

    public async Task<IReadOnlyList<Spot>> LoadSinceAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<SpotRow>(new CommandDefinition($"{Select} where spot_time >= @Since order by spot_time", new { Since = since.UtcDateTime }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToSpot()).ToArray();
    }

    public async Task<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var programs = Enum.GetValues<SpotProgram>();
        var args = new
        {
            Programs = programs.Select(SpotJson.Name).ToArray(),
            Befores = programs.Select(p => (now - SpotRetention.Of(p)).UtcDateTime).ToArray(),
        };
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteAsync(new CommandDefinition(
            "delete from dx_spots d using unnest(@Programs::text[], @Befores::timestamptz[]) as k(program, before) " +
            "where d.program = k.program and d.spot_time < k.before", args, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// The seq stays the same: nothing changed for the apps, so nothing is sent again. The rows are locked while their
    /// areas are worked out, and the ones a save holds are skipped, never waited for: no deadlock with a save.
    /// </summary>
    public async Task<(int Filled, long? LowestSeq)> FillAreasAsync(long beforeSeq, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // The lock of the update, taken before the select's weaker one: raising it halfway could deadlock with Schema.sql at a start.
        await connection.ExecuteAsync(new CommandDefinition("lock table dx_spots in row exclusive mode", transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var old = (await connection.QueryAsync<SpotRow>(new CommandDefinition(
            $"{Select} where seq < @Before and (dx_areas is null or heard_from is null) order by seq desc limit @Limit for update skip locked",
            new { Before = beforeSeq, Limit = limit }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
        if (old.Count == 0) return (0, null);
        var filled = old.Select(r => SpotRow.From(r.ToSpot())).ToArray();
        // An array of arrays must be rectangular in Postgres: each one goes as text, joined by commas (no code has one).
        await connection.ExecuteAsync(new CommandDefinition(
            "update dx_spots d set dx_areas = string_to_array(k.dx_areas, ','), heard_from = string_to_array(k.heard_from, ',') " +
            "from unnest(@Seqs, @DxAreas, @HeardFrom) as k(seq, dx_areas, heard_from) where d.seq = k.seq",
            new
            {
                Seqs = old.Select(r => r.Seq!.Value).ToArray(),
                DxAreas = filled.Select(r => string.Join(',', r.DxAreas!)).ToArray(),
                HeardFrom = filled.Select(r => string.Join(',', r.HeardFrom!)).ToArray(),
            }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (old.Count, old[^1].Seq);
    }

    internal const string LatestSql = $"{Select}{Where} order by spot_time desc, seq desc limit @Limit";

    public Task<SpotPage> LatestAsync(SpotFilter filter, int limit, CancellationToken cancellationToken) =>
        PageAsync(LatestSql, filter, limit, 0, cancellationToken);

    public Task<SpotPage> ChangedSinceAsync(SpotFilter filter, long sinceSeq, int limit, CancellationToken cancellationToken) =>
        PageAsync($"{Select}{Where} and seq > @Since order by seq limit @Limit", filter, limit, sinceSeq, cancellationToken);

    /// <summary>
    /// F88: the minutes around now in the archive, through the index on spot_time,
    /// then the frequency range. By range and not by band: a request near a band edge
    /// still sees a spot just outside it, and spots without a band.
    /// </summary>
    internal const string RecentNearSql = $"{Select} where spot_time between @Since and @Until and frequency_khz between @FromKhz and @ToKhz";

    public async Task<IReadOnlyList<Spot>> RecentNearAsync(double fromKhz, double toKhz, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<SpotRow>(new CommandDefinition(RecentNearSql, new { FromKhz = fromKhz, ToKhz = toKhz, Since = since.UtcDateTime, Until = until.UtcDateTime }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return [.. rows.Select(r => r.ToSpot())];
    }

    /// <summary>
    /// F247: the stations whose base callsign starts with the prefix (@Pattern is the prefix and "%"),
    /// through dx_spots_base_callsign; the most recent row of every callsign and program, at most
    /// <see cref="MaxSearchCandidates"/>, the exact base first, then the newest. Rows saved before the
    /// column existed have no base callsign and are not found (no backfill, 24 h window).
    /// </summary>
    internal static readonly string RecentByBaseCallsignSql =
        "select * from (select distinct on (callsign, program) base_callsign as search_base, " + Select["select ".Length..] +
        " where base_callsign like @Pattern and spot_time between @Since and @Until order by callsign, program, spot_time desc, seq desc) t" +
        $" order by (search_base = @Exact) desc, spottime desc, seq desc limit {MaxSearchCandidates}";

    /// <summary>F247: the most candidates of a callsign search (a short prefix matches many stations).</summary>
    internal const int MaxSearchCandidates = 200;

    /// <summary>F247: the xOTA spots of a reference, through dx_spots_program_time_idx.</summary>
    internal const string RecentOfReferenceSql =
        $"{Select} where program in ('pota', 'sota', 'wwff') and spot_time between @Since and @Until and reference = @Reference";

    public async Task<IReadOnlyList<Spot>> RecentByBaseCallsignAsync(string prefix, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (!prefix.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Only letters and digits: it goes into a LIKE pattern.", nameof(prefix));
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<SpotRow>(new CommandDefinition(RecentByBaseCallsignSql, new { Pattern = prefix + "%", Exact = prefix, Since = since.UtcDateTime, Until = until.UtcDateTime }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return [.. rows.Select(r => r.ToSpot())];
    }

    public async Task<IReadOnlyList<Spot>> RecentOfReferenceAsync(string reference, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<SpotRow>(new CommandDefinition(RecentOfReferenceSql, new { Reference = reference, Since = since.UtcDateTime, Until = until.UtcDateTime }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return [.. rows.Select(r => r.ToSpot())];
    }

    /// <summary>The spots and the current seq, read in one snapshot so they agree.</summary>
    private async Task<SpotPage> PageAsync(string sql, SpotFilter filter, int limit, long since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var args = PageArgs(filter, limit, since);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var seq = await connection.ExecuteScalarAsync<long>(new CommandDefinition("select coalesce(max(seq), 0) from dx_spots", transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var rows = await connection.QueryAsync<SpotRow>(new CommandDefinition(sql, args, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SpotPage(seq, false, [.. rows.Select(r => r.ToSpot())]);
    }

    internal static object PageArgs(SpotFilter filter, int limit, long since)
    {
        var bands = filter.Bands.Where(b => b != SpotTopics.Other).ToArray();
        var modes = filter.Modes.Where(m => m != SpotTopics.Other).ToArray();
        return new
        {
            Program = SpotJson.Name(filter.Program),
            AnyBand = filter.Bands.Count == 0,
            Bands = bands,
            OtherBand = filter.Bands.Contains(SpotTopics.Other),
            AnyMode = filter.Modes.Count == 0,
            Modes = modes,
            OtherMode = filter.Modes.Contains(SpotTopics.Other),
            filter.DxContinent,
            Dxcc = filter.Dxcc.Select(CtyArea.DxccCode).ToArray(),
            DxccExcluded = filter.DxccExcluded.Select(CtyArea.DxccCode).ToArray(),
            filter.HeardFrom,
            Limit = limit,
            Since = since,
        };
    }

    /// <summary>What a save returns: the new seq and the spot count of the row.</summary>
    private sealed record SavedRow(long Seq, int SpotCount, bool? Hamqso);
}
