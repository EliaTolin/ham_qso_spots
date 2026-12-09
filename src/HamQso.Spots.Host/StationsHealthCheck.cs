using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HamQso.Spots.Host;

/// <summary>
/// F257: "stations" in /health, ok when LoTW, eQSL AG and PSKReporter worked recently (<see cref="StationHealth"/>);
/// failing, and the server Degraded, otherwise. POTA is on demand and does not count.
/// </summary>
public sealed class StationsHealthCheck(IStationSourceStore store, TimeProvider time) : IHealthCheck
{
    public const string Name = "stations";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        bool ok;
        try
        {
            var runs = await store.RunsAsync(cancellationToken);
            ok = StationHealth.IsOk(
                runs.GetValueOrDefault(StationSourceIds.Lotw)?.LastSuccessAt,
                runs.GetValueOrDefault(StationSourceIds.EqslAg)?.LastSuccessAt,
                runs.GetValueOrDefault(StationSourceIds.Psk)?.LastSuccessAt,
                time.GetUtcNow());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ok = false;
        }
        var data = new Dictionary<string, object> { [Name] = ok ? "ok" : "failing" };
        return ok ? HealthCheckResult.Healthy("station sources ok", data) : HealthCheckResult.Degraded("station sources failing", data: data);
    }
}
