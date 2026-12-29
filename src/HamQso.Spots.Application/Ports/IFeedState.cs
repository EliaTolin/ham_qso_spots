namespace HamQso.Spots.Application.Ports;

/// <summary>The state of a live feed (RBN, PSK Reporter) as its readers see it.</summary>
public interface IFeedState
{
    /// <summary>The state now.</summary>
    RbnFeedStatus Status { get; }

    /// <summary>Completes at the next change of <see cref="Status"/> (up, reconnecting, down).</summary>
    Task WaitForChangeAsync(CancellationToken cancellationToken);
}
