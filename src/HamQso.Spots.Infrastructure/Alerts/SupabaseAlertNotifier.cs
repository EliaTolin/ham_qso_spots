using HamQso.Spots.Application.Ports;
using Microsoft.Extensions.Options;
using Supabase.Functions;

namespace HamQso.Spots.Infrastructure.Alerts;

/// <summary>
/// Hands alertable spots (new spots and respots, F101) to the alerts edge function with the official C# client.
/// The function checks the secret key; matching, anti-spam, US states, pushes
/// and statistics stay in Supabase, in one place. Every call tells /health
/// ("alerts"): a refused key or the function down shows there.
/// </summary>
public sealed class SupabaseAlertNotifier(IOptions<SupabaseOptions> options, HttpClient http, ISourceHealth health) : IAlertNotifier
{
    /// <summary>Name of the alerts call in /health.</summary>
    public const string HealthName = "alerts";

    /// <summary>
    /// Spots in one call: the function reads at most this many (MAX_SPOTS in alert_spots/api/parse-spots.ts);
    /// a bigger batch (the RBN drain, F183) goes in more calls, none dropped.
    /// </summary>
    public const int MaxSpotsPerCall = 500;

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
            foreach (var chunk in spots.Chunk(MaxSpotsPerCall))
            {
                await functions.Invoke(options.Value.AlertsFunction, key, new Client.InvokeFunctionOptions
                {
                    Headers = { ["apikey"] = key },
                    Body = { ["spots"] = chunk.Select(a => AlertSpotPayload.From(a.Spot, a.Respot)).ToArray() },
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            health.Failed(HealthName, e.Message);
            throw;
        }
        health.Succeeded(HealthName);
    }
}
