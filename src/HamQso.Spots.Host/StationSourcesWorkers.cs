using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.StationSources;

namespace HamQso.Spots.Host;

/// <summary>
/// F257: every <see cref="CheckEvery"/> asks <see cref="RefreshStationLists"/> (each list once a day after its slot,
/// also across restarts) and once a day after <see cref="CleanupAt"/> UTC deletes the PSKReporter and POTA rows
/// older than <see cref="KeepFor"/>.
/// </summary>
public sealed partial class StationSourcesWorker(
    RefreshStationLists refresh,
    IStationSourceStore store,
    TimeProvider time,
    ILogger<StationSourcesWorker> logger) : BackgroundService
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan CleanupAt = new(4, 0, 0);
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(90);

    private DateOnly cleanedOn;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(CheckEvery, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            foreach (var r in await refresh.RunAsync(stoppingToken))
            {
                if (r.Outcome is StationListOutcome.Imported) LogImported(logger, r.Source, r.Rows ?? 0);
                else if (r.Outcome is StationListOutcome.TooFew or StationListOutcome.Failed) LogListFailed(logger, r.Source, r.Outcome.ToString());
            }
            var now = time.GetUtcNow();
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            if (today != cleanedOn && now.UtcDateTime.TimeOfDay >= CleanupAt)
            {
                var deleted = await store.DeleteOlderThanAsync(now - KeepFor, stoppingToken);
                LogCleaned(logger, deleted);
                cleanedOn = today;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogFailed(logger, e);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Stations: {Source} imported, {Rows} callsigns")]
    private static partial void LogImported(ILogger logger, string source, int rows);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stations: {Source} {Outcome}, previous import kept")]
    private static partial void LogListFailed(ILogger logger, string source, string outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stations: cleanup deleted {Rows} rows")]
    private static partial void LogCleaned(ILogger logger, int rows);

    [LoggerMessage(Level = LogLevel.Error, Message = "Stations: refresh failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>F257: PSKReporter's locators, starting 0-30 s after the server (no two servers in step), then when allowed.</summary>
public sealed partial class PskReporterLocatorWorker(PollPskReporter poll, TimeProvider time, ILogger<PskReporterLocatorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(0, 31)), time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await poll.RunAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogFailed(logger, e);
                }
                var wait = poll.NextCallAt - time.GetUtcNow();
                await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1), time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Stations: PSKReporter poll failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>F257: the POTA queue, one call every 2 s while there is something to ask, a look every 5 s when empty.</summary>
public sealed partial class PotaProfileWorker(RefreshPotaProfiles refresh, TimeProvider time, ILogger<PotaProfileWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan BudgetPause = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = RefreshPotaProfiles.Spacing;
                try
                {
                    wait = await refresh.StepAsync(stoppingToken) switch
                    {
                        PotaStep.Empty => Idle,
                        PotaStep.BudgetSpent => BudgetPause,
                        _ => RefreshPotaProfiles.Spacing,
                    };
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogFailed(logger, e);
                }
                await Task.Delay(wait, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Stations: POTA profile failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
