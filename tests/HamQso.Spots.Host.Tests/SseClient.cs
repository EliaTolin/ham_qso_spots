namespace HamQso.Spots.Host.Tests;

/// <summary>An open event stream of the public API, read as it comes: by line or by event.</summary>
internal sealed class SseClient(HttpResponseMessage response, StreamReader reader) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public HttpResponseMessage Response { get; } = response;

    public static async Task<SseClient> OpenAsync(TestHost host, string path, string? token = TestHost.ValidToken, string? origin = null)
    {
        var http = host.Client(token: token);
        if (origin is not null) http.DefaultRequestHeaders.Add("Origin", origin);
        var response = await http.GetAsync(new Uri(path, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        return new SseClient(response, new StreamReader(await response.Content.ReadAsStreamAsync(Ct)));
    }

    /// <summary>The next line, blank ones and comments included.</summary>
    public async Task<string> NextAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await reader.ReadLineAsync(timeout.Token) ?? "<end>";
    }

    /// <summary>The next "data:" or "event:" line, skipping comments and blank lines.</summary>
    public async Task<string> NextEventAsync()
    {
        while (true)
        {
            var line = await NextAsync();
            if (line.Length > 0 && !line.StartsWith(':')) return line;
        }
    }

    /// <summary>The next event whole, its "event:" and "data:" lines, skipping comments.</summary>
    public async Task<string> NextWholeEventAsync() => $"{await NextEventAsync()}\n{await NextAsync()}";

    public void Dispose()
    {
        reader.Dispose();
        Response.Dispose();
    }
}
