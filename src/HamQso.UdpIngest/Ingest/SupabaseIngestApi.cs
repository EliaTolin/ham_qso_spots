using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HamQso.Spots.Infrastructure.Alerts;
using HamQso.Spots.Infrastructure.Supabase;
using Microsoft.Extensions.Options;

namespace HamQso.UdpIngest.Ingest;

/// <summary>
/// The F261 RPCs through PostgREST and the F314 edge function, with the secret key (service_role): the configuration
/// "Supabase" of the spots server (<see cref="SupabaseOptions"/>; Coolify: SUPABASE_SECRET_KEY).
/// </summary>
internal sealed class SupabaseIngestApi(HttpClient http, IOptions<SupabaseOptions> options) : IIngestApi
{
    public async Task<ActivePorts> ActivePortsAsync(CancellationToken cancellationToken)
    {
        var ports = new HashSet<int>();
        var diagnosed = new HashSet<int>();
        try
        {
            await SupabaseRpcPages.ReadRowsAsync(http, options.Value, "rest/v1/rpc/log_ports_active", "port", row =>
            {
                if (!row.TryGetProperty("port", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var port)) return;
                ports.Add(port);
                // A backend without the column (before F314) samples nothing.
                if (row.TryGetProperty("diagnostics", out var d) && d.ValueKind == JsonValueKind.True) diagnosed.Add(port);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException
                                      || e is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // The list is kept as it is and asked again: the reason goes to the error tracking.
            throw new BackendUnavailableException($"log_ports_active: {e.Message}", e);
        }
        return new ActivePorts(ports, diagnosed);
    }

    public async Task<string> IngestQsoAsync(PendingQso qso, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(qso);
        var body = new JsonObject
        {
            ["p_port"] = qso.Port,
            ["p_program"] = qso.Program,
            ["p_format"] = qso.Format,
            ["p_qso"] = qso.Qso.DeepClone(),
        };
        using var result = await CallAsync("rest/v1/rpc/log_ingest_qso", body, cancellationToken).ConfigureAwait(false);
        return result.RootElement.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
    }

    public async Task<string?> StrayAsync(StrayQso stray, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stray);
        var body = new JsonObject
        {
            ["p_port"] = stray.Port,
            ["p_program"] = stray.Program,
            ["p_station"] = stray.Station,
            ["p_format"] = stray.Format,
        };
        using var result = await CallAsync("rest/v1/rpc/log_ingest_stray", body, cancellationToken).ConfigureAwait(false);
        return result.RootElement.ValueKind == JsonValueKind.Object && result.RootElement.TryGetProperty("kind", out var k)
               && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
    }

    public async Task<bool> DiagnosticAsync(UdpSample sample, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sample);
        var body = new JsonObject
        {
            ["port"] = sample.Port,
            ["line"] = sample.Line,
            ["version"] = ErrorReporter.Version,
        };
        using var result = await CallAsync("functions/v1/log_ingest_diagnostic", body, cancellationToken).ConfigureAwait(false);
        return result.RootElement.ValueKind == JsonValueKind.Object && result.RootElement.TryGetProperty("stored", out var s)
               && s.ValueKind == JsonValueKind.True;
    }

    public async Task SeenAsync(JsonObject seen, CancellationToken cancellationToken)
    {
        using var _ = await CallAsync("rest/v1/rpc/log_ports_seen", new JsonObject { ["p_seen"] = seen.DeepClone() }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReportErrorsAsync(JsonArray errors, CancellationToken cancellationToken)
    {
        using var _ = await CallAsync("rest/v1/rpc/error_ingest_server", new JsonObject { ["p_errors"] = errors.DeepClone() }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>POST to <paramref name="path"/> (an RPC or an edge function, both take the secret key as apikey).</summary>
    private async Task<JsonDocument> CallAsync(string path, JsonObject body, CancellationToken cancellationToken)
    {
        var o = options.Value;
        var rpc = path[(path.LastIndexOf('/') + 1)..];
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(o.Url, path))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("apikey", o.SecretKey);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new BackendUnavailableException($"{rpc}: {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BackendUnavailableException($"{rpc}: timeout", e);
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                try
                {
                    return JsonDocument.Parse(text.Length == 0 ? "null" : text);
                }
                catch (JsonException e)
                {
                    // A proxy page instead of PostgREST: a setup problem, the QSO is kept and sent again.
                    throw new BackendUnavailableException($"{rpc}: not JSON: {Short(text)}", e);
                }
            }
            var status = (int)response.StatusCode;
            var detail = $"{rpc}: HTTP {status} {Short(text)}";
            // A key refused or a function not deployed yet is a setup problem: keep the QSO and retry.
            if (status >= 500 || response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                    or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                throw new BackendUnavailableException(detail);
            }
            throw new BackendRejectedException(detail);
        }
    }

    private static string Short(string text) => text.Length <= 300 ? text : text[..300];
}
