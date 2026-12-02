using HamQso.Spots.Application.Health;
using HamQso.Spots.Application.Members;

namespace HamQso.Spots.Host;

/// <summary>
/// F172: reads the HamQSO members at start and every <see cref="HamqsoMemberRegistry.RefreshEvery"/>, so a new
/// account gets its mark on the next spots within minutes. A failed read keeps the last list (the registry says so).
/// </summary>
public sealed class HamqsoMemberWorker(HamqsoMemberRegistry registry, SourceHealthRegistry health, TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        health.Register(HamqsoMemberRegistry.HealthName);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await registry.RefreshAsync(stoppingToken);
                await Task.Delay(HamqsoMemberRegistry.RefreshEvery, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
