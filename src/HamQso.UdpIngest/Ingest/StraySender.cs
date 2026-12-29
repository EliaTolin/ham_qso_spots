namespace HamQso.UdpIngest.Ingest;

/// <summary>A QSO that arrived on a port that is not active: only its port, program, format and station callsign.</summary>
internal sealed record StrayQso(int Port, string Program, string Format, string Station);

/// <summary>
/// F261, the "old or wrong port" alert: sends each <see cref="StrayQso"/> to log_ingest_stray once, in the background
/// (<see cref="OneShotSender{T}"/>). A call that fails, or one that finds the line full, is only counted (stray_failed
/// of log_ports_seen). The logs carry the port, the program and the kind, never the address.
/// </summary>
internal sealed partial class StraySender(IIngestApi api, SeenTracker seen, ILogger<StraySender> logger) : OneShotSender<StrayQso>(Capacity)
{
    internal const int Capacity = 1000;

    /// <summary>Queues the alert; a full line counts it as failed.</summary>
    public void Add(StrayQso stray)
    {
        ArgumentNullException.ThrowIfNull(stray);
        if (!TryAdd(stray)) seen.StrayFailed(stray.Program, stray.Format);
    }

    internal override async Task SendAsync(StrayQso stray, CancellationToken cancellationToken)
    {
        try
        {
            var kind = await api.StrayAsync(stray, cancellationToken).ConfigureAwait(false);
            LogStray(logger, stray.Port, stray.Program, kind ?? "none");
        }
        catch (Exception e) when (e is BackendUnavailableException or BackendRejectedException)
        {
            seen.StrayFailed(stray.Program, stray.Format);
            LogStrayFailed(logger, stray.Port, stray.Program);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Stray QSO on port {Port} from {Program}: {Kind}")]
    private static partial void LogStray(ILogger logger, int port, string program, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stray QSO on port {Port} from {Program}: not sent")]
    private static partial void LogStrayFailed(ILogger logger, int port, string program);
}
