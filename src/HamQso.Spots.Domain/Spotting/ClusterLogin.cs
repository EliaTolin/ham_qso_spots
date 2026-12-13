using System.Globalization;
using System.Text.RegularExpressions;

namespace HamQso.Spots.Domain.Spotting;

/// <summary>
/// The telnet login of a user who spots through the server: the callsign of
/// their profile with the SSID of their install (<c>IU4VRB-7</c>), as the app
/// logs in. The SSID keeps two installs of the same user apart on the node.
/// </summary>
public static partial class ClusterLogin
{
    public const int MinSsid = 1;

    public const int MaxSsid = 99;

    public static bool IsValidSsid(int? ssid) => ssid is >= MinSsid and <= MaxSsid;

    /// <summary>
    /// The callsign as it goes in the login (trimmed and uppercase, as the trigger on
    /// <c>public.profiles</c> does), or null when a profile would not accept it.
    /// </summary>
    public static string? NormalizeCallsign(string? callsign) =>
        callsign?.Trim().ToUpperInvariant() is { } c && IsProfileCallsign(c) ? c : null;

    /// <summary>
    /// The rule of a profile callsign, <c>public.callsign_valid</c> (the check on
    /// <c>public.profiles.callsign</c>, F285): a prefix of 1-4, an optional slash, a base of
    /// 1-8 and an optional suffix of 1-4, so 2-18 characters. Cases:
    /// <c>profile_callsign_cases.json</c> of the backend. Checked again here so nothing
    /// else ever reaches the node as a login.
    /// </summary>
    public static bool IsProfileCallsign(string callsign) => ProfileCallsign().IsMatch(callsign);

    public static string Create(string callsign, int ssid)
    {
        var call = NormalizeCallsign(callsign) ?? throw new ArgumentException($"'{callsign}' is not a callsign", nameof(callsign));
        ArgumentOutOfRangeException.ThrowIfLessThan(ssid, MinSsid);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ssid, MaxSsid);
        return $"{call}-{ssid.ToString(CultureInfo.InvariantCulture)}";
    }

    // \z, not $: $ would let a final newline through.
    [GeneratedRegex(@"^[A-Z0-9]{1,4}/?[A-Z0-9]{1,8}(?:/[A-Z0-9]{1,4})?\z")]
    private static partial Regex ProfileCallsign();
}
