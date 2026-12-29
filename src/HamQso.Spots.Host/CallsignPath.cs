using System.Diagnostics.CodeAnalysis;
using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Host;

/// <summary>The callsign of a stream's path, slashes included (/v1/rbn/EA8/IU4VRB/P).</summary>
public static class CallsignPath
{
    /// <summary>The callsign in capitals; false when it is not one as written: no spaces or line breaks to trim away.</summary>
    public static bool TryRead(string? path, [NotNullWhen(true)] out string? station)
    {
        station = path is not null && path.Trim() == path && Callsign.IsPlausible(path) ? path.ToUpperInvariant() : null;
        return station is not null;
    }
}
