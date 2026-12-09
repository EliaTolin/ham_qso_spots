using System.Net;
using System.Net.Http.Headers;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.StationSources;

namespace HamQso.Spots.Infrastructure.StationSources;

/// <summary>
/// F257: the four open sources over HTTP. Rule of Elia: the requests say nothing of HamQSO or of us (no User-Agent,
/// no appcontact): this client has its own <see cref="HttpClient"/>, never the one of the spot sources.
/// </summary>
public sealed class StationSourceFeeds(HttpClient http) : IStationSourceFeeds
{
    public static readonly Uri LotwUrl = new("https://lotw.arrl.org/lotw-user-activity.csv");
    public static readonly Uri EqslAgUrl = new("https://www.eqsl.cc/qslcard/DownloadedFiles/AGMemberListDated.txt");
    public static readonly Uri PskUrl = new("https://retrieve.pskreporter.info/query?flowStartSeconds=-360&rronly=0");

    public static Uri PotaUrl(string callsign) => new($"https://api.pota.app/stats/user/{Uri.EscapeDataString(callsign)}");

    /// <summary>No default header at all; the LoTW list (about 10 MB) gets time.</summary>
    /// <summary>No cookies and no trace headers (traceparent): nothing that ties the requests to us.</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ActivityHeadersPropagator = null,
    };

    public static void Configure(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Timeout = TimeSpan.FromMinutes(2);
        http.DefaultRequestHeaders.Clear();
    }

    public Task<ListDownload<LotwUser>?> LotwAsync(string? etag, CancellationToken cancellationToken) =>
        ListAsync(LotwUrl, etag, LotwUserList.Parse, cancellationToken);

    public Task<ListDownload<string>?> EqslAgAsync(string? etag, CancellationToken cancellationToken) =>
        ListAsync(EqslAgUrl, etag, EqslAgList.Parse, cancellationToken);

    public async Task<IReadOnlyList<PskLocator>> PskLocatorsAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(PskUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return PskReporterLocators.Parse(body);
    }

    public async Task<PotaProfile> PotaAsync(string callsign, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(PotaUrl(callsign), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return new PotaProfile(callsign, false, now);
        response.EnsureSuccessStatusCode();
        return PotaUserJson.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), callsign, now);
    }

    private async Task<ListDownload<T>?> ListAsync<T>(Uri url, string? etag, Func<TextReader, IReadOnlyList<T>> parse, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (etag is not null && EntityTagHeaderValue.TryParse(etag, out var tag)) request.Headers.IfNoneMatch.Add(tag);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified) return null;
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(body);
        return new ListDownload<T>(parse(reader), response.Headers.ETag?.ToString());
    }
}
