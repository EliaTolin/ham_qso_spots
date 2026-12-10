using System.Threading.Channels;

namespace HamQso.UdpIngest.Ingest;

/// <summary>A QSO that arrived on a port that is not active: only its port, program, format and station callsign.</summary>
internal sealed record StrayQso(int Port, string Program, string Format, string Station);

/// <summary>
/// F261, the "old or wrong port" alert: sends each <see cref="StrayQso"/> to log_ingest_stray once, in the background.
/// No spool and no retry: the alert is not worth a QSO. A call that fails, or one that finds the line full, is only
/// counted (stray_failed of log_ports_seen). The logs carry the port, the program and the kind, never the address.
/// </summary>
internal sealed partial class StraySender(IIngestApi api, SeenTracker seen, ILogger<StraySender> logger) : BackgroundService
{
    internal const int Capacity = 1000;

    private readonly Channel<StrayQso> line = Channel.CreateBounded<StrayQso>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public int Waiting => line.Reader.Count;

    /// <summary>Queues the alert; a full line counts it as failed.</summary>
    public void Add(StrayQso stray)
    {
        ArgumentNullException.ThrowIfNull(stray);
        if (!line.Writer.TryWrite(stray)) seen.StrayFailed(stray.Program, stray.Format);
    }

    internal bool TryTake(out StrayQso stray) => line.Reader.TryRead(out stray!);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var stray in line.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await SendAsync(stray, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping: what is still in line is lost, as the alert allows.
        }
    }

    internal async Task SendAsync(StrayQso stray, CancellationToken cancellationToken)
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
