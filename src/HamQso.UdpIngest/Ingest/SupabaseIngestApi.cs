using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace HamQso.UdpIngest.Ingest;

/// <summary>Configuration section "Supabase": the project and its secret key (Coolify: SUPABASE_SECRET_KEY).</summary>
internal sealed class SupabaseOptions
{
    public const string Section = "Supabase";

    public Uri Url { get; set; } = new("https://mpyvdejoqfgsupiqtkcp.supabase.co");

    public string SecretKey { get; set; } = "";
}

/// <summary>The F261 RPCs through PostgREST, with the secret key (service_role).</summary>
internal sealed class SupabaseIngestApi(HttpClient http, IOptions<SupabaseOptions> options) : IIngestApi
{
    public async Task<IReadOnlySet<int>> ActivePortsAsync(CancellationToken cancellationToken)
    {
        var ports = new HashSet<int>();
        // PostgREST answers at most 1000 rows: read in pages, ordered by port.
        for (var offset = 0; ; offset += 1000)
        {
            using var rows = await CallAsync($"log_ports_active?order=port&limit=1000&offset={offset}", new JsonObject(), cancellationToken).ConfigureAwait(false);
            var page = 0;
            foreach (var row in rows.RootElement.EnumerateArray())
            {
                page++;
                if (row.TryGetProperty("port", out var p) && p.TryGetInt32(out var port)) ports.Add(port);
            }
            if (page < 1000) return ports;
        }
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
        using var result = await CallAsync("log_ingest_qso", body, cancellationToken).ConfigureAwait(false);
        return result.RootElement.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
    }

    public async Task SeenAsync(JsonObject seen, CancellationToken cancellationToken)
    {
        using var _ = await CallAsync("log_ports_seen", new JsonObject { ["p_seen"] = seen.DeepClone() }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReportErrorsAsync(JsonArray errors, CancellationToken cancellationToken)
    {
        using var _ = await CallAsync("error_ingest_server", new JsonObject { ["p_errors"] = errors.DeepClone() }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonDocument> CallAsync(string rpc, JsonObject body, CancellationToken cancellationToken)
    {
        var o = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(o.Url, $"rest/v1/rpc/{rpc}"))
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
            if (response.IsSuccessStatusCode) return JsonDocument.Parse(text.Length == 0 ? "null" : text);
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
