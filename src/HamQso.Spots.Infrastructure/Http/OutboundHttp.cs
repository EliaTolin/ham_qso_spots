using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace HamQso.Spots.Infrastructure.Http;

/// <summary>
/// B361, rule of Elia: what the server sends to the outside services says nothing of HamQSO or of us (no User-Agent
/// of ours, no appcontact, no callsign, no hamqso.app). Only SOTA, which asked for them, gets the app name and a
/// callsign (<see cref="Sources.Http.SotaFeed.AppUserAgent"/>).
/// </summary>
public static class OutboundHttp
{
    /// <summary>
    /// For a service that refuses requests without a User-Agent (only the MIC register of Japan, 09/12/2026): the one of
    /// a common browser, which says nothing of us.
    /// </summary>
    public const string GenericUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>The handler of every client that calls outside: no cookies and no trace headers (traceparent).</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ActivityHeadersPropagator = null,
    };

    /// <summary>
    /// Every client that calls an outside service is registered with this: the handler above. <paramref name="configure"/>
    /// may change the rest (the proxy turns off automatic redirects), never cookies or trace headers.
    /// </summary>
    public static IHttpClientBuilder AsOutbound(this IHttpClientBuilder builder, Action<SocketsHttpHandler>? configure = null) =>
        builder.ConfigurePrimaryHttpMessageHandler(() =>
        {
            var handler = CreateHandler();
            configure?.Invoke(handler);
            handler.UseCookies = false;
            handler.ActivityHeadersPropagator = null;
            return handler;
        });
}
