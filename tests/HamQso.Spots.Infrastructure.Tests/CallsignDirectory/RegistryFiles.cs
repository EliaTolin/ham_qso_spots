using System.IO.Compression;
using System.Net;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>F154: the recorded register files of <c>Fixtures/</c> and a fake web server that serves them.</summary>
internal static class RegistryFiles
{
    public static string Path(params string[] parts) =>
        System.IO.Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    /// <summary>A zip with the given fixture files, as a register publishes it.</summary>
    public static byte[] Zip(params (string Name, string Fixture)[] members)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, fixture) in members)
            {
                var entry = zip.CreateEntry(name);
                using var target = entry.Open();
                using var source = File.OpenRead(fixture);
                source.CopyTo(target);
            }
        }
        return buffer.ToArray();
    }
}

/// <summary>Answers every request with the body registered for its URL (404 otherwise) and remembers the requests.</summary>
internal sealed class FakeRegistryServer : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> routes = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string?> Bodies { get; } = [];

    public FakeRegistryServer Serve(Uri url, byte[] body, string contentType = "application/octet-stream") =>
        Serve(url, _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new(contentType) } },
        });

    public FakeRegistryServer Serve(Uri url, Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        routes[url.AbsoluteUri] = answer;
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
        return routes.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer)
            ? answer(request)
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
