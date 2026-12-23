using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Protection;
using HamQso.Spots.Application.PskReporter;
using HamQso.Spots.Infrastructure.PskReporter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HamQso.Spots.Host.Tests;

/// <summary>Who listens to PSK Reporter with each configuration: the protection (F107), the live streams (F346), both or nobody.</summary>
public class PskReporterCompositionTests
{
    private static async Task<(Type[] Listeners, Type Feed, bool Runs)> ComposeAsync(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value)))
            .Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration).AddSpotsServer(configuration);
        await using var provider = services.BuildServiceProvider();
        return (
            [.. provider.GetServices<IPskListener>().Select(l => l.GetType())],
            provider.GetRequiredService<IPskFeed>().GetType(),
            services.Any(s => s.ServiceType == typeof(IHostedService) && s.ImplementationType == typeof(PskReporterWorker)));
    }

    [Fact]
    public async Task In_production_one_connection_serves_both_the_protected_callsigns_first()
    {
        var (listeners, feed, runs) = await ComposeAsync(("Supabase:SecretKey", "test"));

        Assert.Equal([typeof(ProtectionCollector), typeof(PskHearings)], listeners);
        Assert.Equal((typeof(PskReporterFeed), true), (feed, runs));
    }

    [Fact]
    public async Task Without_any_key_the_live_streams_work_alone()
    {
        var (listeners, feed, runs) = await ComposeAsync();

        Assert.Equal([typeof(PskHearings)], listeners);
        Assert.Equal((typeof(PskReporterFeed), true), (feed, runs));
    }

    [Fact]
    public async Task With_the_live_streams_off_the_protection_still_listens()
    {
        var (listeners, feed, runs) = await ComposeAsync(("Supabase:SecretKey", "test"), ("PskReporter:Enabled", "false"));

        Assert.Equal([typeof(ProtectionCollector)], listeners);
        Assert.Equal((typeof(NoPskFeed), true), (feed, runs));
    }

    [Fact]
    public async Task With_both_off_nothing_connects()
    {
        var (listeners, feed, runs) = await ComposeAsync(("PskReporter:Enabled", "false"));

        Assert.Empty(listeners);
        Assert.Equal((typeof(NoPskFeed), false), (feed, runs));
    }
}
