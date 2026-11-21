using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Finland: the call signs in use of the Traficom e-service, an ASP.NET WebForms page whose "Download as text file"
/// button posts the form back and answers <c>Amatooritunnukset.txt</c> (tab-separated, Windows-1252, no header):
/// callsign and status, <c>VOIMASSA</c> valid, <c>KARENSSI</c> in the waiting period after a cancellation (masked as
/// "OH*AAC", not read). Callsigns only. 7,654 rows, 7,165 valid on 21/11/2026.
/// </summary>
public sealed class TraficomRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri Url = new("https://eservices.traficom.fi/Licensesservices/Forms/AmateurLicenses.aspx?langid=en");

    private static readonly Encoding Windows1252 = UkeRegistryProvider.CodePage(1252);

    public override string Id => "traficom";

    /// <summary>7,165 valid callsigns on 21/11/2026.</summary>
    public override int MinimumEntries => 4_300;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string html;
        string? cookies;
        using (var page = await Http.GetAsync(Url, cancellationToken).ConfigureAwait(false))
        {
            page.EnsureSuccessStatusCode();
            html = await page.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            cookies = TraficomRegistryFormat.Cookies(page.Headers.TryGetValues("Set-Cookie", out var set) ? set : []);
        }
        var (action, fields) = TraficomRegistryFormat.DownloadForm(html, Url);
        using var post = new HttpRequestMessage(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields) };
        if (cookies is not null) post.Headers.TryAddWithoutValidation("Cookie", cookies);
        using var response = await Http.SendAsync(post, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType is "text/html")
        {
            throw new InvalidDataException("Traficom answered the download with a page, not the call sign file");
        }
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var line in LinesAsync(body, Windows1252, cancellationToken).ConfigureAwait(false))
        {
            if (TraficomRegistryFormat.Licence(line) is { } entry) yield return entry;
        }
    }
}

/// <summary>The Traficom page's postback form and the rows of the file it downloads.</summary>
public static partial class TraficomRegistryFormat
{
    /// <summary>
    /// The postback of the download button: the form's action (resolved against <paramref name="page"/>), its hidden
    /// fields (<c>__VIEWSTATE</c>, <c>__VIEWSTATEGENERATOR</c>, <c>__EVENTVALIDATION</c> when present…) and the button's
    /// name and value. Fails when the page has no such form.
    /// </summary>
    public static (Uri Action, IReadOnlyList<KeyValuePair<string, string>> Fields) DownloadForm(string html, Uri page)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(page);
        foreach (Match form in FormPattern().Matches(html))
        {
            var fields = new List<KeyValuePair<string, string>>();
            KeyValuePair<string, string>? button = null;
            foreach (Match input in InputPattern().Matches(form.Groups["body"].Value))
            {
                var a = Attributes(input.Value);
                if (!a.TryGetValue("name", out var name)) continue;
                var type = a.GetValueOrDefault("type", "text");
                var value = a.GetValueOrDefault("value", "");
                if (type.Equals("hidden", StringComparison.OrdinalIgnoreCase)) fields.Add(new(name, value));
                else if (type.Equals("submit", StringComparison.OrdinalIgnoreCase)
                    && name.Contains("Download", StringComparison.OrdinalIgnoreCase)) button ??= new(name, value);
            }
            if (button is null || !fields.Exists(f => f.Key == "__VIEWSTATE")) continue;
            fields.Add(button.Value);
            var action = Attributes(form.Groups["tag"].Value).GetValueOrDefault("action", "");
            return (action.Length == 0 ? page : new Uri(page, action), fields);
        }
        throw new InvalidDataException("the Traficom page has no form with __VIEWSTATE and a download button");
    }

    /// <summary>The <c>Cookie</c> header that sends back the cookies of these <c>Set-Cookie</c> values, or null.</summary>
    public static string? Cookies(IEnumerable<string> setCookies)
    {
        ArgumentNullException.ThrowIfNull(setCookies);
        var pairs = setCookies.Select(c => c.Split(';', 2)[0].Trim()).Where(c => c.Contains('=', StringComparison.Ordinal)).ToList();
        return pairs.Count == 0 ? null : string.Join("; ", pairs);
    }

    /// <summary>A row "OH2BH\tVOIMASSA\t": its callsign when valid; null for any other status or line.</summary>
    public static RegistryEntry? Licence(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var f = line.Split('\t');
        return f.Length >= 2 && f[1].Trim() == "VOIMASSA" && f[0].Trim().Length > 0 ? new RegistryEntry(f[0]) : null;
    }

    private static Dictionary<string, string> Attributes(string tag)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AttributePattern().Matches(tag))
        {
            attributes.TryAdd(m.Groups["name"].Value, WebUtility.HtmlDecode(m.Groups["value"].Value));
        }
        return attributes;
    }

    [GeneratedRegex(@"(?<tag><form\b[^>]*>)(?<body>.*?)</form>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex FormPattern();

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InputPattern();

    [GeneratedRegex(@"\b(?<name>[\w-]+)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex AttributePattern();
}
