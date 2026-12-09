using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Infrastructure.Http;
using Microsoft.Extensions.Options;

namespace HamQso.Spots.Infrastructure.Proxy;

/// <summary>
/// Forwards a call to an allowlisted service and reads its answer, bounded by
/// <see cref="ProxyOptions"/>. Only Accept, Authorization, User-Agent and the
/// body's Content-Type go out (no cookies, no hop-by-hop headers); only the
/// status, Content-Type and body come back. Redirects are followed only on the
/// service's own host, at most <see cref="MaxRedirects"/>. Nothing of the call
/// is logged here (the HttpClient has no loggers, see the Host).
/// The web app cannot set User-Agent: it sends <see cref="AppUserAgentHeader"/>, never forwarded as itself
/// (F240, Club Log wants program and station). B369 (Elia): the app name stays here; the service gets
/// <see cref="OutboundHttp.GenericUserAgent"/> followed by the user's callsign.
/// </summary>
public sealed partial class UpstreamProxy(HttpClient http, ProxyAllowlist allowlist, IOptions<ProxyOptions> options) : IUpstreamProxy
{
    /// <summary>The name of the HttpClient: no cookies, no automatic redirects, no logging.</summary>
    public const string ClientName = "proxy";

    public const int MaxRedirects = 5;

    /// <summary>The request headers that go to the service, besides the body's Content-Type.</summary>
    public static readonly IReadOnlyList<string> ForwardedHeaders = ["Accept", "Authorization", "User-Agent"];

    /// <summary>The user agent of the web app, "HamQSO/&lt;version&gt; (&lt;CALL&gt;)": only the callsign goes out.</summary>
    public const string AppUserAgentHeader = "X-HamQSO-User-Agent";

    [GeneratedRegex(@"^HamQSO/[0-9.+A-Za-z-]+ \((?<call>[A-Z0-9/]{3,15})\)$", RegexOptions.CultureInvariant)]
    private static partial Regex AppUserAgent();

    public bool Knows(string service) => allowlist.BaseOf(service) is not null;

    public async Task<ProxyReply> SendAsync(ProxyCall request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (allowlist.BaseOf(request.Service) is not { } service) return ProxyReply.Failed(ProxyOutcome.UnknownService);
        if (UpstreamUri.Build(service, request.Path, request.Query) is not { } uri) return ProxyReply.Failed(ProxyOutcome.BadPath);
        string? agent = null;
        if (request.Headers.TryGetValue(AppUserAgentHeader, out var app))
        {
            if (AppUserAgent().Match(app) is not { Success: true } match) return ProxyReply.Failed(ProxyOutcome.BadUserAgent);
            agent = StationUserAgent(match.Groups["call"].Value);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Value.Timeout);
        var method = new HttpMethod(request.Method);
        var body = request.Body;
        try
        {
            for (var redirects = 0; ; redirects++)
            {
                using var message = Message(method, uri, request, agent, body);
                using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (IsRedirect(response.StatusCode) && response.Headers.Location is { } location)
                {
                    var target = new Uri(uri, location);
                    if (!UpstreamUri.IsSameOrigin(target, service) || redirects >= MaxRedirects) return ProxyReply.Failed(ProxyOutcome.UpstreamRedirect);
                    // 301/302/303 turn into a GET without body, as browsers do; 307/308 repeat the request.
                    if (response.StatusCode is not (HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) && method != HttpMethod.Head)
                    {
                        method = HttpMethod.Get;
                        body = null;
                    }
                    uri = target;
                    continue;
                }
                var content = await ReadBoundedAsync(response.Content, options.Value.MaxBodyBytes, timeout.Token).ConfigureAwait(false);
                return content is null
                    ? ProxyReply.Failed(ProxyOutcome.UpstreamTooLarge)
                    : new ProxyReply(ProxyOutcome.Answered, (int)response.StatusCode, response.Content.Headers.ContentType?.ToString(), content);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ProxyReply.Failed(ProxyOutcome.UpstreamTimeout);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            // Unreachable, or the answer broke off while read. The message may hold the address: it is not logged.
            return ProxyReply.Failed(ProxyOutcome.UpstreamUnavailable);
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => (int)status is >= 300 and < 400 and not 304;

    /// <summary>B369: a common client followed by the station, never the app name, our domain or our callsign.</summary>
    private static string StationUserAgent(string call) => $"{OutboundHttp.GenericUserAgent} ({call})";

    /// <summary>The request to the service; <c>agent</c> is the User-Agent in place of the client's one (Club Log), or null.</summary>
    private static HttpRequestMessage Message(HttpMethod method, Uri uri, ProxyCall request, string? agent, byte[]? body)
    {
        var message = new HttpRequestMessage(method, uri);
        foreach (var name in ForwardedHeaders)
        {
            if (request.Headers.TryGetValue(name, out var value)) message.Headers.TryAddWithoutValidation(name, value);
        }
        if (agent is not null)
        {
            message.Headers.UserAgent.Clear();
            message.Headers.TryAddWithoutValidation("User-Agent", agent);
        }
        if (body is not null)
        {
            message.Content = new ByteArrayContent(body);
            if (request.ContentType is { } type && MediaTypeHeaderValue.TryParse(type, out var parsed)) message.Content.Headers.ContentType = parsed;
        }
        return message;
    }

    /// <summary>The body, or null when it is over <paramref name="max"/> bytes.</summary>
    private static async Task<byte[]?> ReadBoundedAsync(HttpContent content, int max, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > max) return null;
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
