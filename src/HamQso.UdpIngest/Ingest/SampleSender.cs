namespace HamQso.UdpIngest.Ingest;

/// <summary>F314: the line of the diagnostic log for a packet not recognized on <see cref="Port"/> (<see cref="Parsing.PacketSample"/>).</summary>
internal sealed record UdpSample(int Port, string Line);

/// <summary>
/// F314: sends each <see cref="UdpSample"/> once, in the background (<see cref="OneShotSender{T}"/>), to the edge
/// function log_ingest_diagnostic, which cleans the line like every diagnostic line and stores it only for the owner of
/// the port and only while its diagnostics is on. A sample that fails or finds the line full is lost: the diagnostics
/// is a help, not a record. The logs carry the port, never the content of the packet.
/// </summary>
internal sealed partial class SampleSender(IIngestApi api, ILogger<SampleSender> logger) : OneShotSender<UdpSample>(Capacity)
{
    internal const int Capacity = 200;

    public void Add(UdpSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (!TryAdd(sample)) LogNotSent(logger, sample.Port, "line full");
    }

    internal override async Task SendAsync(UdpSample sample, CancellationToken cancellationToken)
    {
        try
        {
            var stored = await api.DiagnosticAsync(sample, cancellationToken).ConfigureAwait(false);
            LogSent(logger, sample.Port, stored);
        }
        catch (Exception e) when (e is BackendUnavailableException or BackendRejectedException)
        {
            LogNotSent(logger, sample.Port, e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A help, not a record: whatever goes wrong here must not stop the service.
            LogNotSent(logger, sample.Port, e.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Diagnostic sample of port {Port}: stored {Stored}")]
    private static partial void LogSent(ILogger logger, int port, bool stored);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Diagnostic sample of port {Port}: not sent ({Reason})")]
    private static partial void LogNotSent(ILogger logger, int port, string reason);
}
