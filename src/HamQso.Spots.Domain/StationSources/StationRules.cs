using System.Text.RegularExpressions;
using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Domain.StationSources;

/// <summary>F257: a callsign of the open sources: uppercase, no spaces, 3 to 20 characters; anything else is dropped, never truncated.</summary>
public static class StationCallsign
{
    public const int MinLength = 3;

    public static string? Normalize(string? raw)
    {
        if (raw is null) return null;
        var callsign = string.Concat(raw.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        return callsign.Length >= MinLength && Callsign.IsPlausible(callsign) ? callsign : null;
    }
}

/// <summary>F257: a Maidenhead locator of 4 or 6 characters, uppercase; 8 characters keep the first 6; AA00 is "no locator".</summary>
public static partial class StationLocator
{
    public static string? Normalize(string? raw)
    {
        var locator = raw?.Trim().ToUpperInvariant();
        if (locator is null || !Valid().IsMatch(locator)) return null;
        if (locator.Length == 8) locator = locator[..6];
        return locator.StartsWith("AA00", StringComparison.Ordinal) ? null : locator;
    }

    [GeneratedRegex("^[A-R]{2}[0-9]{2}([A-X]{2}([0-9]{2})?)?$")]
    private static partial Regex Valid();
}

/// <summary>
/// F257: a locator PSKReporter sees again is written only when it changed or the last write is an hour old, so its
/// "heard" time lags at most an hour (a portable call lasts 24 hours in the app).
/// </summary>
public static class PskWrites
{
    public static readonly TimeSpan RewriteAfter = TimeSpan.FromHours(1);

    public static bool ShouldWrite(PskLocator seen, PskLocator? lastWritten)
    {
        ArgumentNullException.ThrowIfNull(seen);
        return lastWritten is null
            || !string.Equals(lastWritten.Locator, seen.Locator, StringComparison.Ordinal)
            || seen.SeenAt - lastWritten.SeenAt >= RewriteAfter;
    }
}

/// <summary>F257: a POTA profile is asked again after 7 days, a "not a POTA user" after 30.</summary>
public static class PotaFreshness
{
    public static readonly TimeSpan Found = TimeSpan.FromDays(7);
    public static readonly TimeSpan NotFound = TimeSpan.FromDays(30);

    public static bool IsStale(PotaProfile? profile, DateTimeOffset now) =>
        profile is null || now - profile.CheckedAt >= (profile.Found ? Found : NotFound);
}

/// <summary>F257: PSKReporter's query endpoint at most once every 5 minutes; 15 after 3 errors in a row, then 30.</summary>
public static class PskPollDelay
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    public static TimeSpan After(int consecutiveErrors) => consecutiveErrors switch
    {
        < 3 => Every,
        3 => TimeSpan.FromMinutes(15),
        _ => TimeSpan.FromMinutes(30),
    };
}

/// <summary>
/// F257: a list downloaded once a day at <c>slot</c> UTC: due when the last success is before the latest slot (a list
/// never imported: at once). A failure is tried again after <see cref="RetryAfter"/>, at most <see cref="MaxAttempts"/>
/// times after the slot.
/// </summary>
public static class DailySchedule
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
    public const int MaxAttempts = 3;

    public static bool IsDue(TimeSpan slot, DateTimeOffset now, DateTimeOffset? lastSuccess, IReadOnlyCollection<DateTimeOffset> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero) + slot;
        var latestSlot = now >= today ? today : today.AddDays(-1);
        if (lastSuccess is { } success && success >= latestSlot) return false;
        var since = failures.Where(f => f >= latestSlot && (lastSuccess is null || f > lastSuccess)).ToArray();
        if (since.Length >= MaxAttempts) return false;
        return since.Length == 0 || now - since.Max() >= RetryAfter;
    }
}

/// <summary>F257: "stations" ok in /health when LoTW worked in the last 9 days, eQSL in the last 3 and PSKReporter in the last 30 minutes.</summary>
public static class StationHealth
{
    public static bool IsOk(DateTimeOffset? lotw, DateTimeOffset? eqslAg, DateTimeOffset? psk, DateTimeOffset now) =>
        lotw >= now - TimeSpan.FromDays(9)
        && eqslAg >= now - TimeSpan.FromDays(3)
        && psk >= now - TimeSpan.FromMinutes(30);
}

/// <summary>
/// F257: the lookup of /v1/stations (the rule lives only here, the app does not repeat it). LoTW, eQSL AG and POTA on
/// the full callsign first, then on the base one; the PSKReporter locator only on the full callsign and only when
/// seen in the last 30 days.
/// </summary>
public static class StationLookup
{
    public static readonly TimeSpan PskWithin = TimeSpan.FromDays(30);

    public static IReadOnlyList<string> Keys(string callsign)
    {
        ArgumentNullException.ThrowIfNull(callsign);
        var home = Callsign.Base(callsign);
        return home.Length == 0 || home == callsign ? [callsign] : [callsign, home];
    }

    public static StationData Pick(string callsign, StationRows rows, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var keys = Keys(callsign);
        var psk = rows.Psk.GetValueOrDefault(callsign);
        return new StationData(
            callsign,
            keys.Select(k => rows.Lotw.GetValueOrDefault(k)).FirstOrDefault(l => l is not null),
            keys.Any(rows.EqslAg.Contains),
            psk is not null && psk.SeenAt >= now - PskWithin ? psk : null,
            keys.Select(k => rows.Pota.GetValueOrDefault(k)).FirstOrDefault(p => p is { Found: true }));
    }

    /// <summary>The callsign POTA must be asked about (the base one: POTA users sign up with it), or null when its profile is fresh.</summary>
    public static string? PotaToAsk(string callsign, StationRows rows, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var home = Callsign.Base(callsign);
        return PotaFreshness.IsStale(rows.Pota.GetValueOrDefault(home), now) ? home : null;
    }
}
