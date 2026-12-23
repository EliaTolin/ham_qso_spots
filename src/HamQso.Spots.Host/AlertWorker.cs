using HamQso.Spots.Application.Ingestion;

namespace HamQso.Spots.Host;

/// <summary>B533: sends the alerts waiting in <see cref="AlertQueue"/> every second, apart from the ingestion.</summary>
public sealed partial class AlertWorker(AlertQueue alerts, TimeProvider time, ILogger<AlertWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await alerts.SendDueAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                LogTickFailed(logger, e);
            }
            await Task.Delay(Tick, time, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Alerts: sending failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}
