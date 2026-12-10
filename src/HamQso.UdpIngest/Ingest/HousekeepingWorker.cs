using HamQso.UdpIngest.Udp;

namespace HamQso.UdpIngest.Ingest;

/// <summary>
/// F261, the periodic work: reads the active ports (every PortsRefresh), sends what was seen and the waiting errors
/// (every SeenFlush) and, while the backend answers, pushes to Uptime Kuma (PushUrl).
/// </summary>
internal sealed partial class HousekeepingWorker(
    IIngestApi api,
    PortDirectory directory,
    SeenTracker seen,
    ErrorReporter errors,
    BackendStatus backend,
    IHttpClientFactory httpClients,
    IngestOptions options,
    TimeProvider time,
    ILogger<HousekeepingWorker> logger) : BackgroundService
{
    public const string PushClient = "push";

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(PortsLoopAsync(stoppingToken), FlushLoopAsync(stoppingToken));

    private async Task PortsLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await RefreshPortsAsync(stoppingToken).ConfigureAwait(false);
            // Until the first list arrives, try again sooner.
            var wait = directory.Loaded ? options.PortsRefresh : TimeSpan.FromSeconds(5);
            if (!await DelayAsync(wait, stoppingToken).ConfigureAwait(false)) return;
        }
    }

    internal async Task RefreshPortsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var ports = await api.ActivePortsAsync(cancellationToken).ConfigureAwait(false);
            directory.Set(ports);
            backend.Ok();
        }
        catch (Exception e) when (e is BackendUnavailableException or BackendRejectedException)
        {
            errors.Report("log_ingest_ports_refresh", e.GetType().Name, e.Message, "HousekeepingWorker.RefreshPortsAsync");
        }
    }

    private async Task FlushLoopAsync(CancellationToken stoppingToken)
    {
        while (await DelayAsync(options.SeenFlush, stoppingToken).ConfigureAwait(false))
        {
            await FlushAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    internal async Task FlushAsync(CancellationToken cancellationToken)
    {
        try
        {
            await seen.FlushAsync(api, cancellationToken).ConfigureAwait(false);
        }
        catch (BackendUnavailableException e)
        {
            errors.Report("log_ingest_seen", e.GetType().Name, e.Message, "HousekeepingWorker.FlushAsync");
        }
        catch (BackendRejectedException e)
        {
            errors.Report("log_ingest_seen", e.GetType().Name, e.Message, "HousekeepingWorker.FlushAsync");
        }
        await errors.FlushAsync(api, cancellationToken).ConfigureAwait(false);
        await PushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Uptime Kuma: "up" only while the backend answered in the last two minutes.</summary>
    private async Task PushAsync(CancellationToken cancellationToken)
    {
        if (options.PushUrl.Length == 0 || backend.LastOk is not { } ok || time.GetUtcNow() - ok > TimeSpan.FromMinutes(2)) return;
        try
        {
            using var response = await httpClients.CreateClient(PushClient).GetAsync(new Uri(options.PushUrl), cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            LogPushFailed(logger, e.Message);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogPushFailed(logger, "timeout");
        }
    }

    private async Task<bool> DelayAsync(TimeSpan wait, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Uptime Kuma push failed: {Reason}")]
    private static partial void LogPushFailed(ILogger logger, string reason);
}
