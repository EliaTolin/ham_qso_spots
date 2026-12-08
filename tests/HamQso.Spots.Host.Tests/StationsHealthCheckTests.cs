using System.Text.Json;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Time.Testing;

namespace HamQso.Spots.Host.Tests;

/// <summary>F257: "stations" in /health, ok or failing after the dates of station_source_runs.</summary>
public sealed class StationsHealthCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);
    private readonly FakeStationStore store = new();

    private void Succeeded(string source, DateTimeOffset at) => store.Runs[source] = new StationSourceRun(source, null, at, null, null, 1);

    private Task<HealthCheckResult> Check() =>
        new StationsHealthCheck(store, new FakeTimeProvider(Now)).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Every_source_recent_is_ok()
    {
        Succeeded(StationSourceIds.Lotw, Now.AddDays(-8));
        Succeeded(StationSourceIds.EqslAg, Now.AddDays(-2));
        Succeeded(StationSourceIds.Psk, Now.AddMinutes(-6));

        var result = await Check();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal("ok", result.Data["stations"]);
    }

    [Fact]
    public async Task A_source_too_old_is_failing_and_Degraded()
    {
        Succeeded(StationSourceIds.Lotw, Now.AddDays(-10));
        Succeeded(StationSourceIds.EqslAg, Now);
        Succeeded(StationSourceIds.Psk, Now);

        var result = await Check();

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("failing", result.Data["stations"]);
    }

    [Fact]
    public async Task A_database_that_does_not_answer_is_failing()
    {
        store.Broken = true;

        Assert.Equal("failing", (await Check()).Data["stations"]);
    }

    [Fact]
    public async Task Health_shows_stations_only_when_the_sources_are_on()
    {
        using (var off = new TestHost())
        {
            using var response = await off.Client(token: null).GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.False(doc.RootElement.GetProperty("sources").TryGetProperty("stations", out _));
        }

        using var on = new TestHost();
        on.Settings["Stations:Enabled"] = "true";
        using var enabled = await on.Client(token: null).GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
        using var body = JsonDocument.Parse(await enabled.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("failing", body.RootElement.GetProperty("sources").GetProperty("stations").GetString());
        Assert.IsType<FakeStationStore>(on.Services.GetRequiredService<IStationSourceStore>());
    }
}
