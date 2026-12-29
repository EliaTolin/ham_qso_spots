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
        var all = new List<string>();
        await ReadRowsAsync(http, options, rpc, column, row =>
        {
            if (row.TryGetProperty(column, out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { } value) all.Add(value);
        }, cancellationToken).ConfigureAwait(false);
        return all;
    }

    /// <summary>
    /// Every row of <paramref name="rpc"/>, ordered by <paramref name="order"/>, to <paramref name="row"/> (valid only during the call).
    /// A refused request throws <see cref="HttpRequestException"/>; an answer that is not JSON, <see cref="JsonException"/>.
    /// </summary>
    public static async Task ReadRowsAsync(HttpClient http, SupabaseOptions options, string rpc, string order, Action<JsonElement> row, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(row);
        for (var offset = 0; ; offset += PageSize)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(options.Url, $"{rpc}?order={order}&limit={PageSize}&offset={offset}"))
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("apikey", options.SecretKey);
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var rows = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var page = 0;
            foreach (var r in rows.RootElement.EnumerateArray())
            {
                page++;
                row(r);
            }
            if (page < PageSize) return;
        }
    }
}
