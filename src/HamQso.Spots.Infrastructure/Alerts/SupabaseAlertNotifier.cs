using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.Http;
using Microsoft.Extensions.Options;
using Supabase.Functions;

namespace HamQso.Spots.Infrastructure.Alerts;

/// <summary>
/// Hands alertable spots (new spots and respots, F101) to the alerts edge function with the official C# client.
/// The function checks the secret key; matching, anti-spam, US states, pushes
/// and statistics stay in Supabase, in one place. Every call tells /health
/// ("alerts"): a refused key or the function down shows there.
/// </summary>
public sealed class SupabaseAlertNotifier(IOptions<SupabaseOptions> options, HttpClient http, ISourceHealth health, SupabaseTimeouts timeouts) : IAlertNotifier
{
    /// <summary>Name of the alerts call in /health.</summary>
    public const string HealthName = "alerts";

    /// <summary>
    /// B532: the function answers in 0.2 s, 99% of the calls within 5 s (103,000 calls, December 2026). A call past
    /// this is tried again by <see cref="Application.Ingestion.AlertQueue"/>.
    /// </summary>
    public static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(10);

    private readonly Client functions = new(
        new Uri(options.Value.Url, "functions/v1").ToString(),
        null,
        new ClientOptions { HttpClient = http });

    public async Task NotifyAsync(IReadOnlyList<AlertSpot> spots, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spots);
        if (spots.Count == 0) return;
        var key = options.Value.SecretKey;
        try
        {
            await functions.Invoke(options.Value.AlertsFunction, key, new Client.InvokeFunctionOptions
            {
                Headers = { ["apikey"] = key },
                Body = { ["spots"] = spots.Select(a => AlertSpotPayload.From(a.Spot, a.Respot)).ToArray() },
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            if (e is TaskCanceledException) timeouts.Add(HealthName, http.Timeout);
            health.Failed(HealthName, e.Message);
            throw;
        }
        health.Succeeded(HealthName);
    }
}
