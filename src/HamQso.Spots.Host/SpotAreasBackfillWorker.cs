using HamQso.Spots.Infrastructure.Postgres;

namespace HamQso.Spots.Host;

/// <summary>
/// B633: at startup, fills the areas of the spots saved before they existed, newest first, in small batches with a pause
/// so that saves and answers go on. Then it ends: every save writes the areas, so a later start finds nothing to do.
/// </summary>
public sealed partial class SpotAreasBackfillWorker(ISpotAreasBackfill archive, TimeProvider time, ILogger<SpotAreasBackfillWorker> logger) : BackgroundService
{
    private const int BatchSize = 500;

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var total = 0;
        var before = long.MaxValue;
        while (true)
        {
            var wait = Pause;
            try
            {
                var (filled, lowest) = await archive.FillAreasAsync(before, BatchSize, stoppingToken);
                // Nothing in the whole archive: done. At the bottom of it: once more from the top, for the rows a save was holding.
                if (lowest is null && before == long.MaxValue) break;
                total += filled;
                before = lowest ?? long.MaxValue;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFailed(logger, e);
                wait = RetryDelay;
            }
            await Task.Delay(wait, time, stoppingToken);
        }
        LogDone(logger, total);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Areas filled on {Rows} spots saved before they existed")]
    private static partial void LogDone(ILogger logger, int rows);

    [LoggerMessage(Level = LogLevel.Error, Message = "Filling the areas of older spots failed; trying again in a minute")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
