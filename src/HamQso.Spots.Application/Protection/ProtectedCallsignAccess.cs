using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Callsigns;

namespace HamQso.Spots.Application.Protection;

/// <summary>May a user look at a callsign: <see cref="Unknown"/> when it cannot be told now (the protected callsigns never read yet, or the profile not readable).</summary>
public enum CallsignAccess
{
    Allowed,
    Protected,
    Unknown,
}

/// <summary>
/// Who may see where a protected callsign (F107) is heard: only the account that protects it, the one with that
/// callsign in its profile (the backend lets one account have it). Any other callsign is open to everyone.
/// Without the protection (<paramref name="registry"/> null, a local run) no callsign is protected.
/// </summary>
public sealed class ProtectedCallsignAccess(IProfileReader profiles, ProtectedCallsignRegistry? registry = null)
{
    public async Task<CallsignAccess> OfAsync(TokenUser user, string callsign, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (registry is null) return CallsignAccess.Allowed;
        if (!registry.HasLoaded) return CallsignAccess.Unknown;
        if (registry.Current.Match(callsign) is not { } owned) return CallsignAccess.Allowed;
        if (user.IsAnonymous || user.IsReader) return CallsignAccess.Protected;
        try
        {
            var own = await profiles.CallsignAsync(user.UserId, cancellationToken).ConfigureAwait(false);
            return own is not null && Callsign.Base(own.Trim()) == owned ? CallsignAccess.Allowed : CallsignAccess.Protected;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return CallsignAccess.Unknown;
        }
    }

    /// <summary>For who is already looking: ends when the user may no longer, asked again at every change of the protected callsigns.</summary>
    public async Task WaitUntilRefusedAsync(TokenUser user, string callsign, CancellationToken cancellationToken)
    {
        while (true)
        {
            var change = registry?.NextChange ?? Task.Delay(Timeout.Infinite, cancellationToken);
            if (await OfAsync(user, callsign, cancellationToken).ConfigureAwait(false) != CallsignAccess.Allowed) return;
            await change.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
