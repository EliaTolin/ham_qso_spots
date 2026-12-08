using System.Text.RegularExpressions;
using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Domain.Spots;

/// <summary>
/// F247: what the app's palette finds (GET /v1/spots/search). The archive gives
/// the candidates of the window, this rule chooses and orders them, so that the
/// answer never depends on the order of the rows. Times reach
/// <see cref="Spot.FutureTolerance"/> ahead, as in F88.
/// </summary>
public static partial class SpotSearch
{
    /// <summary>A callsign is searched over the last 24 hours, every program, RBN and QRT included.</summary>
    public static readonly TimeSpan CallWindow = TimeSpan.FromHours(24);

    /// <summary>A frequency: the last 30 minutes, with the tolerances of <see cref="SpotOnFrequency"/>.</summary>
    public static readonly TimeSpan FrequencyWindow = TimeSpan.FromMinutes(30);

    /// <summary>A POTA, SOTA or WWFF reference: the last 24 hours.</summary>
    public static readonly TimeSpan ReferenceWindow = TimeSpan.FromHours(24);

    public const int MaxByCall = 20;

    public const int MaxOnFrequency = 10;

    public const int MaxOfReference = 10;

    /// <summary>Fewer characters than this find too many stations.</summary>
    public const int MinCallLength = 3;

    private const int DistanceDecimals = 6;

    /// <summary>
    /// The base callsign to search for (<see cref="Callsign.Base"/>), in capitals, or
    /// null when the text is not 3 to <see cref="Callsign.MaxLength"/> letters,
    /// digits or "/". Only those characters: the prefix goes into a LIKE as it is.
    /// </summary>
    public static string? CallPrefix(string call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var c = call.Trim().ToUpperInvariant();
        if (c.Length < MinCallLength || c.Length > Callsign.MaxLength) return null;
        if (!c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '/')) return null;
        var prefix = Callsign.Base(c);
        return prefix.Length < MinCallLength ? null : prefix;
    }

    /// <summary>A POTA, SOTA or WWFF reference, with the patterns of the app's Programs.ofReference.</summary>
    public static bool IsReference(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var r = reference.Trim().ToUpperInvariant();
        return PotaReference().IsMatch(r) || SotaReference().IsMatch(r) || WwffReference().IsMatch(r);
    }

    /// <summary>
    /// The recent spots of the stations whose base callsign starts with the one
    /// written: one per callsign and program (the most recent), the same base first,
    /// then the newest; at most <see cref="MaxByCall"/>.
    /// </summary>
    public static IReadOnlyList<Spot> ByCall(string call, IEnumerable<Spot> spots, DateTimeOffset now)
    {
        if (CallPrefix(call) is not { } prefix) return [];
        return [.. Latest(InWindow(spots, now, CallWindow)
                .Where(s => Callsign.Base(s.Callsign).StartsWith(prefix, StringComparison.Ordinal)),
                s => (s.Callsign.ToUpperInvariant(), s.Program))
            .OrderByDescending(s => Callsign.Base(s.Callsign) == prefix)
            .ThenByDescending(s => s.SpotTime)
            .ThenByDescending(s => s.Seq)
            .ThenBy(s => s.Program)
            .ThenBy(s => s.SpotKey, StringComparer.Ordinal)
            .Take(MaxByCall)];
    }

    /// <summary>
    /// The latest spots on <paramref name="khz"/> (F88 tolerances and calling dials):
    /// one per station, the most recent, left out when it says QRT; RBN included.
    /// The newest minute first, then the clusters before RBN, then the nearest; at
    /// most <see cref="MaxOnFrequency"/>.
    /// </summary>
    public static IReadOnlyList<Spot> OnFrequency(double khz, IEnumerable<Spot> spots, DateTimeOffset now) =>
        [.. Latest(InWindow(spots, now, FrequencyWindow)
                .Where(s => s.FrequencyKhz > 0 && SpotOnFrequency.DistanceIfOnFrequency(khz, s) is not null),
                s => s.Callsign.ToUpperInvariant())
            .Where(s => !SpotOnFrequency.IsQrt(s))
            .OrderByDescending(s => Minute(s.SpotTime))
            .ThenBy(s => s.Program == SpotProgram.Rbn)
            .ThenBy(s => Math.Round(SpotOnFrequency.DistanceIfOnFrequency(khz, s)!.Value, DistanceDecimals))
            .ThenByDescending(s => s.SpotTime)
            .ThenByDescending(s => s.Seq)
            .ThenBy(s => s.Program)
            .ThenBy(s => s.SpotKey, StringComparer.Ordinal)
            .Take(MaxOnFrequency)];

    /// <summary>
    /// The active spots of a POTA, SOTA or WWFF reference: one per band (the most
    /// recent), left out when it says QRT; the newest first, at most <see cref="MaxOfReference"/>.
    /// </summary>
    public static IReadOnlyList<Spot> OfReference(string reference, IEnumerable<Spot> spots, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var r = reference.Trim();
        return [.. Latest(InWindow(spots, now, ReferenceWindow)
                .Where(s => s.Program is SpotProgram.Pota or SpotProgram.Sota or SpotProgram.Wwff
                    && string.Equals(s.Reference, r, StringComparison.OrdinalIgnoreCase)),
                s => s.Band ?? "")
            .Where(s => !SpotOnFrequency.IsQrt(s))
            .OrderByDescending(s => s.SpotTime)
            .ThenByDescending(s => s.Seq)
            .ThenBy(s => s.SpotKey, StringComparer.Ordinal)
            .Take(MaxOfReference)];
    }

    private static IEnumerable<Spot> InWindow(IEnumerable<Spot> spots, DateTimeOffset now, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(spots);
        var since = now - window;
        var until = now + Spot.FutureTolerance;
        return spots.Where(s => s.SpotTime >= since && s.SpotTime <= until);
    }

    /// <summary>The most recent spot of every key (then the last saved, then the spot key).</summary>
    private static IEnumerable<Spot> Latest<TKey>(IEnumerable<Spot> spots, Func<Spot, TKey> key) =>
        spots.GroupBy(key).Select(g => g
            .OrderByDescending(s => s.SpotTime)
            .ThenByDescending(s => s.Seq)
            .ThenBy(s => s.SpotKey, StringComparer.Ordinal)
            .First());

    private static DateTimeOffset Minute(DateTimeOffset t) => new(t.Ticks - (t.Ticks % TimeSpan.TicksPerMinute), t.Offset);

    [GeneratedRegex("^[A-Z0-9]{1,4}-[0-9]{4,5}$", RegexOptions.CultureInvariant)]
    private static partial Regex PotaReference();

    [GeneratedRegex("^[A-Z0-9]{1,4}/[A-Z0-9]{2}-[0-9]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex SotaReference();

    [GeneratedRegex("^[A-Z0-9]{1,4}FF-[0-9]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex WwffReference();
}
