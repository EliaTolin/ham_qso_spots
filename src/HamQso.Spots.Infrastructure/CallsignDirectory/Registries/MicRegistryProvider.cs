using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.Http;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Japan: the amateur stations (<c>OW=AT</c>) of the MIC 電波利用ポータル Web-API, list API without details
/// (<c>DA=0</c>), JSON, pages of 10,000 (<c>DC=3</c>) read one after the other with a pause between them (the terms,
/// art. 6, forbid many requests in a short time; a busy server answers 429 <c>EQ00429</c> and is retried after a wait).
/// A row gives the callsign (in the name, between the last full-width brackets), the holder's name (masked with ＊ for
/// persons: only clubs and companies are named) and the station location (prefecture + city). It has no licence
/// number nor expiry: those are only in the detail rows, 500 per request. CloudFront refuses user agents that do not
/// start with <c>Mozilla</c> (no User-Agent: 403), so the requests send <see cref="UserAgent"/>, a common browser's, which
/// says nothing of HamQSO (B361).
/// <para>
/// The terms require this notice wherever the data is shown: 「このサービスは、総務省 電波利用ポータルのWeb-API
/// 機能を利用して取得した情報をもとに作成しているが、サービスの内容は総務省によって保証されたものではない」.
/// </para>
/// </summary>
public sealed class MicRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    /// <summary>Rows per page of <c>DC=3</c>.</summary>
    public const int PageSize = 10_000;

    /// <summary>A <c>Mozilla/5.0</c> user agent, the only kind CloudFront lets through: the generic one (B361).</summary>
    public const string UserAgent = OutboundHttp.GenericUserAgent;

    public override string Id => "mic";

    /// <summary>302,104 distinct callsigns (319,734 stations) on 21/11/2026, data of 20/11/2026.</summary>
    public override int MinimumEntries => 180_000;

    /// <summary>The pause between two pages, so the read is not a burst of requests.</summary>
    public TimeSpan PagePause { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The wait before asking again a page answered with 429 (busy).</summary>
    public TimeSpan BusyPause { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How many times a busy page is asked again before the read fails.</summary>
    public int BusyRetries { get; init; } = 3;

    /// <summary>The page of the list starting at the 1-based <paramref name="start"/>.</summary>
    public static Uri PageUrl(int start) => new(string.Create(
        CultureInfo.InvariantCulture,
        $"https://www.tele.soumu.go.jp/musen/list?ST=1&OW=AT&OF=2&DA=0&DC=3&SC={start}"));

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var total = int.MaxValue;
        for (var start = 1; start <= total; start += PageSize)
        {
            if (start > 1) await Task.Delay(PagePause, cancellationToken).ConfigureAwait(false);
            var page = await PageAsync(start, cancellationToken).ConfigureAwait(false);
            if (page.Rows == 0 && start <= page.Total)
            {
                throw new InvalidDataException($"MIC page {start} of {page.Total} has no rows");
            }
            total = page.Total;
            foreach (var entry in page.Entries) yield return entry;
        }
    }

    private async Task<MicRegistryPage> PageAsync(int start, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, PageUrl(start));
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < BusyRetries)
            {
                await Task.Delay(BusyPause, cancellationToken).ConfigureAwait(false);
                continue;
            }
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                try
                {
                    using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
                    return MicRegistryFormat.Page(json.RootElement);
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"MIC page {start} is not JSON", e);
                }
            }
        }
    }
}

/// <summary>One answer of the list API: the total of the search, its rows, the stations read from them.</summary>
public sealed record MicRegistryPage(int Total, int Rows, IReadOnlyList<RegistryEntry> Entries);

/// <summary>The JSON of the MIC list API (「無線局等情報検索 Web-APIのリクエストの設定方法及び提供データの内容について」 6.2).</summary>
public static class MicRegistryFormat
{
    private const string CorporateNumber = "法人番号";

    /// <summary>The page in <paramref name="root"/>; an error answer (<c>errs</c>) or a page without its total fails.</summary>
    public static MicRegistryPage Page(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("MIC answer is not an object");
        if (root.TryGetProperty("err", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            var codes = string.Join(", ", errors.EnumerateArray().Select(e => Text(e, "errCd")));
            throw new InvalidDataException($"MIC error answer: {codes}");
        }
        if (!root.TryGetProperty("musenInformation", out var info)
            || !int.TryParse(Text(info, "totalCount"), NumberStyles.None, CultureInfo.InvariantCulture, out var total))
        {
            throw new InvalidDataException("MIC answer without totalCount");
        }
        var entries = new List<RegistryEntry>();
        var rows = 0;
        if (root.TryGetProperty("musen", out var musen) && musen.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in musen.EnumerateArray())
            {
                rows++;
                if (!row.TryGetProperty("listInfo", out var list)) continue;
                if (Station(Text(list, "name"), Text(list, "tdfkCd")) is { } entry) entries.Add(entry);
            }
        }
        return new MicRegistryPage(total, rows, entries);
    }

    /// <summary>
    /// The station of a list row: "ＪＡＲＬ（8J1JCS）" + "東京都豊島区". A name made only of mask characters is a person:
    /// no name and not a club; any other name is a club or company. Null when the name has no callsign in brackets.
    /// </summary>
    public static RegistryEntry? Station(string name, string location)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(location);
        name = name.Trim();
        var open = name.LastIndexOf('（');
        if (open < 0 || !name.EndsWith('）')) return null;
        var call = name[(open + 1)..^1].Trim();
        if (call.Length == 0) return null;
        var holder = name[..open];
        var corporate = holder.IndexOf(CorporateNumber, StringComparison.Ordinal);
        if (corporate >= 0) holder = holder[..corporate];
        holder = holder.Trim();
        var named = holder.Any(c => !IsMask(c));
        var (region, city) = Place(location);
        return new RegistryEntry(call)
        {
            Name = named ? holder : null,
            IsClub = named,
            Region = region,
            City = city,
        };
    }

    /// <summary>
    /// "茨城県古河市" → ("茨城県", "古河市"): the prefecture is 北海道, 東京都, 京都府, 大阪府 or a name ending with its first
    /// 県 (a search for the first 都 would cut 京都府 and 大阪府大阪市都島区). Blank (satellites) or unknown: no place.
    /// </summary>
    public static (string? Region, string? City) Place(string location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var l = location.Trim();
        foreach (var named in (ReadOnlySpan<string>)["北海道", "東京都", "京都府", "大阪府"])
        {
            if (l.StartsWith(named, StringComparison.Ordinal)) return (named, l[named.Length..]);
        }
        var ken = l.IndexOf('県', StringComparison.Ordinal);
        return ken is >= 2 and <= 3 ? (l[..(ken + 1)], l[(ken + 1)..]) : (null, null);
    }

    private static bool IsMask(char c) => c is '＊' or '*' or 'ー' or '-' or ' ' or '　';

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
