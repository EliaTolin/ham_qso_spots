using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Domain.CallsignDirectory;

/// <summary>F154: the rules every register's rows go through before <c>callsign_directory</c>, whatever the provider.</summary>
public static class RegistryEntries
{
    /// <summary>
    /// The row as the table keeps it, or null when it cannot be one (not a callsign, or the licence expired before
    /// <paramref name="today"/>): base callsign (one row per station, "W6/K1ABC/P" → "K1ABC"), DXCC from the prefix,
    /// texts trimmed with single spaces, masked or empty values dropped ("＊＊＊＊＊", "*-*-*"), locator kept only
    /// when it is a valid 4 or 6 character one.
    /// </summary>
    public static RegistryEntry? Normalize(RegistryEntry entry, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ExpiresOn is { } expires && expires < today) return null;
        var call = Callsign.Base(entry.Callsign.Trim());
        if (!Callsign.IsPlausible(call)) return null;
        return entry with
        {
            Callsign = call,
            Dxcc = Dxcc.OfCallsign(call),
            RegistryId = Text(entry.RegistryId),
            Name = Text(entry.Name),
            FirstName = Text(entry.FirstName),
            LastName = Text(entry.LastName),
            City = Text(entry.City),
            Region = Text(entry.Region),
            Postcode = Text(entry.Postcode),
            Locator = Locator(entry.Locator),
            Extra = entry.Extra is { Count: > 0 } extra ? extra : null,
        };
    }

    /// <summary>Trimmed, inner runs of spaces made one; null when empty or masked by the register.</summary>
    public static string? Text(string? value)
    {
        if (value is null) return null;
        var t = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length == 0 || t.All(IsMask) ? null : t;
    }

    /// <summary>"jn45ab" → "JN45AB", "jn45" → "JN45"; anything else null.</summary>
    public static string? Locator(string? locator)
    {
        var l = locator?.Trim().ToUpperInvariant();
        return l switch
        {
            { Length: 4 } when Field(l) => l,
            { Length: 6 } when Field(l) && Between(l[4], 'A', 'X') && Between(l[5], 'A', 'X') => l,
            _ => null,
        };
    }

    private static bool Field(string l) =>
        Between(l[0], 'A', 'R') && Between(l[1], 'A', 'R') && char.IsAsciiDigit(l[2]) && char.IsAsciiDigit(l[3]);

    private static bool Between(char c, char min, char max) => c >= min && c <= max;

    /// <summary>The characters registers mask withheld data with (Japan "＊", Austria "*-*-*").</summary>
    private static bool IsMask(char c) => c is '*' or '＊' or '-' or ' ';
}
