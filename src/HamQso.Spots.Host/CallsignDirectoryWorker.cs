using HamQso.Spots.Application.CallsignDirectory;

namespace HamQso.Spots.Host;

/// <summary>
/// F154: at start and every <see cref="CheckEvery"/> asks <see cref="RefreshCallsignDirectory"/>, which reads again
/// only the registers imported more than a week ago: each register is imported once a week, also across restarts.
/// </summary>
public sealed partial class CallsignDirectoryWorker(RefreshCallsignDirectory refresh, TimeProvider time, ILogger<CallsignDirectoryWorker> logger) : BackgroundService
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var r in await refresh.RunAsync(stoppingToken))
                {
                    Log(r);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFailed(logger, e);
            }
            await Task.Delay(CheckEvery, time, stoppingToken);
        }
    }

    private void Log(RegistryRefresh r)
    {
        switch (r.Outcome)
        {
            case RegistryRefreshOutcome.Imported:
                LogImported(logger, r.Registry, r.Callsigns, r.Deleted);
                break;
            case RegistryRefreshOutcome.TooFew:
                LogTooFew(logger, r.Registry, r.Callsigns);
                break;
            case RegistryRefreshOutcome.Failed:
                LogRegistryFailed(logger, r.Registry, r.Error);
                break;
            case RegistryRefreshOutcome.NotDue:
            default:
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Callsign directory: {Registry} imported, {Callsigns} callsigns, {Deleted} gone from the register deleted")]
    private static partial void LogImported(ILogger logger, string registry, int callsigns, int deleted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Callsign directory: {Registry} read only {Callsigns} callsigns, previous import kept")]
    private static partial void LogTooFew(ILogger logger, string registry, int callsigns);

    [LoggerMessage(Level = LogLevel.Error, Message = "Callsign directory: {Registry} failed: {Error}")]
    private static partial void LogRegistryFailed(ILogger logger, string registry, string? error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Callsign directory: refresh failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
