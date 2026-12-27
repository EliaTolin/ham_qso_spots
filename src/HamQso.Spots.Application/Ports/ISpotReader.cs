using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Application.Ports;

/// <summary>The archive read for the apps (GET /v1/spots, /v1/spots/on-frequency, /v1/spots/search). Every page carries the current seq.</summary>
public interface ISpotReader
{
    /// <summary>The newest spots of the filter, by spot time.</summary>
    Task<SpotPage> LatestAsync(SpotFilter filter, int limit, CancellationToken cancellationToken);

    /// <summary>Spots of the filter saved after <paramref name="sinceSeq"/>, oldest first, at most <paramref name="limit"/>.</summary>
    Task<SpotPage> ChangedSinceAsync(SpotFilter filter, long sinceSeq, int limit, CancellationToken cancellationToken);

    /// <summary>Spots of every program from <paramref name="since"/> to <paramref name="until"/> (ends included), with a frequency in the range (ends included), QRT too: the candidates of GET /v1/spots/on-frequency.</summary>
    Task<IReadOnlyList<Spot>> RecentNearAsync(double fromKhz, double toKhz, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>
    /// F247: spots of every program from <paramref name="since"/> to <paramref name="until"/> (ends included) whose base
    /// callsign starts with <paramref name="prefix"/> (letters and digits in capitals), QRT too; at least the most recent
    /// of every callsign and program. The candidates of GET /v1/spots/search?call.
    /// </summary>
    Task<IReadOnlyList<Spot>> RecentByBaseCallsignAsync(string prefix, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>F247: POTA, SOTA and WWFF spots of the reference (in capitals) in the window, QRT too: the candidates of GET /v1/spots/search?ref.</summary>
    Task<IReadOnlyList<Spot>> RecentOfReferenceAsync(string reference, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken);
}

/// <summary>
/// Which spots: one program, optionally some bands and modes. Bands and modes
/// are the topic segments ("20m", "cw"; "other" when unknown); empty means all.
/// </summary>
public sealed record SpotFilter(SpotProgram Program, IReadOnlyList<string> Bands, IReadOnlyList<string> Modes)
{
    /// <summary>B633: the continent of the station ("AS"), null means any.</summary>
    public string? DxContinent { get; init; }

    /// <summary>B633: only these DXCC entities; empty means all.</summary>
    public IReadOnlyList<int> Dxcc { get; init; } = [];

    /// <summary>B633: every DXCC entity but these.</summary>
    public IReadOnlyList<int> DxccExcluded { get; init; } = [];

    /// <summary>B633: at least one spotter or skimmer is there: "EU", "Z15" or "D248"; null means anywhere.</summary>
    public string? HeardFrom { get; init; }

    /// <summary>B633: the CW speed in WPM; a spot without one passes. Null means any.</summary>
    public SpeedRange? Wpm { get; init; }
}

/// <summary>From <paramref name="Min"/> to <paramref name="Max"/>, ends included; no <paramref name="Max"/> means and faster.</summary>
public sealed record SpeedRange(int Min, int? Max);

/// <summary>
/// A list of spots and the archive seq it is current to. The same shape goes
/// to the apps by REST and by MQTT: full = the whole current list, otherwise
/// only what changed.
/// </summary>
public sealed record SpotPage(long Seq, bool Full, IReadOnlyList<Spot> Spots);
