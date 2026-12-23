using HamQso.Spots.Infrastructure.PskReporter;

namespace HamQso.Spots.Host;

/// <summary>Keeps the one connection to PSKReporter, for the protection (F107) and the live streams (F346).</summary>
public sealed class PskReporterWorker(PskReporterFeed feed) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => feed.RunAsync(stoppingToken);
}
