using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Norway: Nkom's "Liste over norske kallesignaler", a CSV linked from its radio amateur page under a name that
/// changes with the date of the list (the page is read to follow the link). 7,335 callsigns on 21/11/2026 (list of
/// 5/10/2026): 7,017 personal, 272 organisations, plus schools, companies and authorities. The street address is not
/// read.
/// </summary>
public sealed class NkomRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    /// <summary>The page that links the current list.</summary>
    public static readonly Uri Page = new("https://nkom.no/frekvenser-og-elektronisk-utstyr/radioamator");

    public override string Id => "nkom";

    /// <summary>7,300 not expired on 21/11/2026 (7,335 in the list).</summary>
    public override int MinimumEntries => 4_400;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var html = await Http.GetStringAsync(Page, cancellationToken).ConfigureAwait(false);
        var list = NkomRegistryFormat.ListLink(html, Page)
            ?? throw new InvalidDataException($"{Page} links no CSV list of callsigns");
        await using var file = await DownloadAsync(list, cancellationToken).ConfigureAwait(false);
        NkomRegistryFormat? format = null;
        await foreach (var line in LinesAsync(file, NkomRegistryFormat.FileEncoding, cancellationToken).ConfigureAwait(false))
        {
            if (format is null)
            {
                format = NkomRegistryFormat.FromHeader(line);
            }
            else if (format.Holder(line) is { } entry)
            {
                yield return entry;
            }
        }
    }
}

/// <summary>
/// The <c>;</c>-separated list of Nkom, in the DOS Nordic code page (IBM 865: <c>0x9B</c> is "ø", <c>0x91</c> "æ",
/// <c>0x86</c> "å"), columns found by their header name.
/// </summary>
public sealed partial class NkomRegistryFormat
{
    private const string Callsign = "Kallesignal";
    private const string Organisation = "Organisasjon";
    private const string FirstName = "Fornavn";
    private const string LastName = "Etternavn";
    private const string Postcode = "Postnr";
    private const string City = "Poststed";
    private const string Type = "Type";
    private const string Expiry = "Utløpsdato";

    /// <summary>The holder type of a person; any other (Organisasjon, Skole, Bedrift, Myndighet) is not one.</summary>
    private const string Personal = "Personlig";

    private readonly Dictionary<string, int> columns;

    private NkomRegistryFormat(Dictionary<string, int> columns) => this.columns = columns;

    /// <summary>IBM 865, the code page of the list.</summary>
    public static Encoding FileEncoding { get; } = CodePage(865);

    /// <summary>The format of the header line; the callsign must be there.</summary>
    public static NkomRegistryFormat FromHeader(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var names = header.Split(';');
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < names.Length; i++) columns.TryAdd(names[i].Trim(), i);
        if (!columns.ContainsKey(Callsign)) throw new InvalidDataException($"Nkom: no \"{Callsign}\" column");
        return new NkomRegistryFormat(columns);
    }

    /// <summary>
    /// The holder of a row, or null for a row without a callsign. A person is named first and last name (the
    /// organisation when both are missing); any other holder type is a club named by its organisation.
    /// </summary>
    public RegistryEntry? Holder(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var f = line.Split(';');
        if (Field(f, Callsign) is not { } callsign) return null;
        var type = Field(f, Type);
        var club = type is not null && !string.Equals(type, Personal, StringComparison.OrdinalIgnoreCase);
        var first = Field(f, FirstName);
        var last = Field(f, LastName);
        var person = string.Join(' ', new[] { first, last }.OfType<string>());
        return new RegistryEntry(callsign)
        {
            Name = club || person.Length == 0 ? Field(f, Organisation) : person,
            FirstName = club ? null : first,
            LastName = club ? null : last,
            City = Field(f, City),
            Postcode = Field(f, Postcode),
            IsClub = club,
            ExpiresOn = Date(Field(f, Expiry)),
        };
    }

    /// <summary>
    /// The CSV list linked by the page: the first link to a <c>.csv</c> file named after the callsigns
    /// ("kallesignal"), else the first <c>.csv</c> link; null when the page links none.
    /// </summary>
    public static Uri? ListLink(string html, Uri page)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(page);
        var csv = new List<Uri>();
        foreach (Match m in Href().Matches(html))
        {
            if (!Uri.TryCreate(page, WebUtility.HtmlDecode(m.Groups["href"].Value).Trim(), out var link)) continue;
            if (link.Scheme is not ("http" or "https")) continue;
            if (link.AbsolutePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) csv.Add(link);
        }
        return csv.FirstOrDefault(l => Uri.UnescapeDataString(l.AbsolutePath).Contains("kallesignal", StringComparison.OrdinalIgnoreCase))
            ?? csv.FirstOrDefault();
    }

    private string? Field(string[] fields, string column)
    {
        if (!columns.TryGetValue(column, out var i) || i >= fields.Length) return null;
        var value = fields[i].Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>"31.12.2036"; free text found in the column ("DUBLIN, IRELAND") is no date.</summary>
    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static Encoding CodePage(int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(codePage);
    }

    [GeneratedRegex("""<a\b[^>]*?\bhref\s*=\s*(["'])(?<href>.*?)\1""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Href();
}
