using HamQso.Spots.Application.Ports;

namespace HamQso.Spots.Application.PskReporter;

/// <summary>The feed when it is switched off (PskReporter:Enabled): always down.</summary>
public sealed class NoPskFeed : IPskFeed, IFeedState
{
    public RbnFeedStatus Status { get; } = new(RbnFeedState.Down, null);

    public Task WaitForChangeAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);

    public IFeedState StateOf(string callsign) => this;

    public void Resync()
    {
    }
}
