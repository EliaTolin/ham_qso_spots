using System.Text;
using System.Text.Json;
using HamQso.Spots.Infrastructure.Alerts;

namespace HamQso.Spots.Infrastructure.Supabase;

/// <summary>
/// A backend-only PostgREST RPC that returns rows, read whole with the secret key: PostgREST answers at most
/// <c>max_rows</c> (1000) rows, so it is read in pages of <see cref="PageSize"/> in a stable order.
/// </summary>
public static class SupabaseRpcPages
{
    public const int PageSize = 1000;

    /// <summary>The string <paramref name="column"/> of every row of <paramref name="rpc"/>, ordered by it; rows without it are skipped.</summary>
    public static async Task<IReadOnlyList<string>> ReadColumnAsync(HttpClient http, SupabaseOptions options, string rpc, string column, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        var all = new List<string>();
        for (var offset = 0; ; offset += PageSize)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(options.Url, $"{rpc}?order={column}&limit={PageSize}&offset={offset}"))
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("apikey", options.SecretKey);
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var rows = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var page = rows.RootElement.EnumerateArray().ToArray();
            all.AddRange(page
                .Select(r => r.TryGetProperty(column, out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null)
                .OfType<string>());
            if (page.Length < PageSize) return all;
        }
    }
}
