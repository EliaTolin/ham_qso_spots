using System.Globalization;
using HamQso.Spots.Domain.Callsigns;
using HamQso.Spots.Domain.Radio;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Domain.Rbn;

/// <summary>A skimmer that heard the station: its call (without "-#"), its best SNR and its continent.</summary>
public sealed record SkimmerHeard(string Call, int SnrDb, string? Continent);

/// <summary>
/// F183: the RBN lines folded into spots, one per station and frequency (kHz rounded, as <see cref="DuplicateRule"/>).
/// Only stations calling CQ in CW or RTTY on an amateur band count; a station is a spot once
/// <see cref="MinSkimmers"/> skimmers heard it, and its episode ends after <see cref="Window"/> without hearing it.
/// Not thread-safe: the caller holds the lock.
/// </summary>
public sealed class RbnAggregate
{
    public const int MinSkimmers = 2;

    public const string Feed = "RBN";

    public static readonly TimeSpan Window = DuplicateRule.Window;

    private static readonly HashSet<string> Modes = ["CW", "RTTY"];

    private readonly Dictionary<string, Episode> episodes = [];

    /// <summary>Whether a line of the RBN says something for the cluster.</summary>
    public static bool Counts(RbnSpot spot)
    {
        ArgumentNullException.ThrowIfNull(spot);
        return spot.Kind == "CQ" && Modes.Contains(spot.Mode) && Bands.Of(spot.Khz) is not null;
    }

    public void Add(RbnSpot spot, DateTimeOffset heardAt)
    {
        if (!Counts(spot)) return;
        var key = FormattableString.Invariant($"{spot.Call}_{Math.Round(spot.Khz, MidpointRounding.AwayFromZero):0}");
        if (!episodes.TryGetValue(key, out var episode) || heardAt - episode.LastHeard > Window)
        {
            episode = new Episode(key, heardAt);
            episodes[key] = episode;
        }
        episode.Hear(spot, heardAt);
    }

    /// <summary>The spots heard by enough skimmers that changed since the last drain; forgets the episodes that went silent.</summary>
    public IReadOnlyList<Spot> Drain(DateTimeOffset now)
    {
        var spots = episodes.Values.Where(e => e.Changed && e.Skimmers.Count >= MinSkimmers).Select(e => e.Take()).ToArray();
        foreach (var (key, _) in episodes.Where(kv => now - kv.Value.LastHeard > Window).ToArray()) episodes.Remove(key);
        return spots;
    }

    private sealed class Episode(string key, DateTimeOffset firstHeard)
    {
        private readonly string spotKey = $"{key}_{firstHeard.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}";

        private RbnSpot last = null!;

        public Dictionary<string, int> Skimmers { get; } = [];

        public DateTimeOffset LastHeard { get; private set; } = DateTimeOffset.MinValue;

        public bool Changed { get; private set; }

        public void Hear(RbnSpot spot, DateTimeOffset heardAt)
        {
            Skimmers[spot.Skimmer] = Skimmers.TryGetValue(spot.Skimmer, out var snr) ? Math.Max(snr, spot.SnrDb) : spot.SnrDb;
            last = spot;
            if (heardAt > LastHeard) LastHeard = heardAt;
            Changed = true;
        }

        public Spot Take()
        {
            Changed = false;
            var skimmers = Skimmers
                .OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal)
                .Select(s => new SkimmerHeard(s.Key, s.Value, Dxcc.ContinentOf(Dxcc.OfCallsign(s.Key))))
                .ToArray();
            return new Spot
            {
                Program = SpotProgram.Rbn,
                SpotKey = spotKey,
                Callsign = last.Call,
                FrequencyKhz = last.Khz,
                SpotTime = LastHeard,
                Feeds = [Feed],
                Spotters = [.. skimmers.Select(s => RbnSpotLine.SkimmerSpotter(s.Call))],
                Mode = last.Mode,
                ModeSource = ModeSource.Reported,
                Skimmers = skimmers,
                Speed = last.Speed,
                SpeedUnit = last.SpeedUnit,
            };
        }
    }
}
