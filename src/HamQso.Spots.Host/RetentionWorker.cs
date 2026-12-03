using HamQso.Spots.Application.Ports;

namespace HamQso.Spots.Host;

/// <summary>Keeps the archive to its window (<see cref="Domain.Spots.SpotRetention"/>: 7 days, RBN spots 24 hours) and the RBN activity to 48 hours (F71): deletes older rows every hour.</summary>
public sealed partial class RetentionWorker(ISpotStore store, IRbnActivityStore rbnActivity, TimeProvider time, ILogger<RetentionWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var deleted = await store.DeleteExpiredAsync(time.GetUtcNow(), stoppingToken);
                LogDeleted(logger, deleted);
                var minutes = await rbnActivity.DeleteOlderThanAsync(time.GetUtcNow() - Domain.Rbn.SkimmerActivity.History, stoppingToken);
                LogRbnDeleted(logger, minutes);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFailed(logger, e);
            }
            await Task.Delay(Every, time, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention: {Deleted} expired spots deleted")]
    private static partial void LogDeleted(ILogger logger, int deleted);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention: {Rows} RBN activity rows older than 48 hours deleted")]
    private static partial void LogRbnDeleted(ILogger logger, int rows);

    [LoggerMessage(Level = LogLevel.Error, Message = "Retention failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
