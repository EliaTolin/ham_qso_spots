namespace HamQso.Spots.Domain.StationSources;

/// <summary>F257: a LoTW user and the last time they uploaded (lotw-user-activity.csv).</summary>
public sealed record LotwUser(string Callsign, DateTimeOffset LastUploadAt);

/// <summary>F257: the locator a station has in its program, as PSKReporter last saw it (full callsign, also with /P).</summary>
public sealed record PskLocator(string Callsign, string Locator, DateTimeOffset SeenAt);

/// <summary>F257: the public POTA profile of a callsign; <see cref="Found"/> false when POTA answered 404.</summary>
public sealed record PotaProfile(string Callsign, bool Found, DateTimeOffset CheckedAt)
{
    public string? Name { get; init; }

    public string? Qth { get; init; }

    public DateTimeOffset? LastUploadAt { get; init; }

    public int? Activations { get; init; }

    public int? Parks { get; init; }

    public int? HunterParks { get; init; }
}

/// <summary>F257: the rows of the station tables for some callsigns.</summary>
public sealed record StationRows(
    IReadOnlyDictionary<string, LotwUser> Lotw,
    IReadOnlySet<string> EqslAg,
    IReadOnlyDictionary<string, PskLocator> Psk,
    IReadOnlyDictionary<string, PotaProfile> Pota)
{
    public static readonly StationRows Empty = new(
        new Dictionary<string, LotwUser>(),
        new HashSet<string>(),
        new Dictionary<string, PskLocator>(),
        new Dictionary<string, PotaProfile>());
}

/// <summary>F257: what /v1/stations answers for one callsign (null: the source has nothing).</summary>
public sealed record StationData(string Callsign, LotwUser? Lotw, bool EqslAg, PskLocator? Psk, PotaProfile? Pota);

/// <summary>F257: the names of the sources in <c>station_source_runs</c>.</summary>
public static class StationSourceIds
{
    public const string Lotw = "lotw";
    public const string EqslAg = "eqsl_ag";
    public const string Psk = "psk";
    public const string Pota = "pota";
}
