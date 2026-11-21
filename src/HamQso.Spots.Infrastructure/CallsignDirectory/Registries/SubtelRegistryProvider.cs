using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Chile: the monthly "Listado oficial de licencias vigentes" of SUBTEL, PDFs linked from the radio amateur page
/// (their names change every month: every link whose file name has <c>LIC_VIGENTES</c> is read). On 21/11/2026 one
/// for Novicio, General and Superior (4,947 rows) and one for Aspirantes (7,224 rows): 12,010 distinct callsigns in
/// force. A row gives licence number, callsign, full name, region, comuna and expiry. Repeaters, special callsigns
/// and institutions are other files, not read.
/// </summary>
public sealed class SubtelRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri Page = new(
        "https://www.subtel.gob.cl/inicio-concesionario/servicios-de-telecomunicaciones/servicios-de-radio-aficionados/");

    public override string Id => "subtel";

    /// <summary>12,010 distinct callsigns in force on 21/11/2026.</summary>
    public override int MinimumEntries => 7_200;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var html = await Http.GetStringAsync(Page, cancellationToken).ConfigureAwait(false);
        var lists = SubtelRegistryFormat.ListLinks(html, Page);
        // Two lists (Novicio/General/Superior and Aspirantes): with one missing the other alone would pass the
        // minimum and delete the holders of the lost one.
        if (lists.Count < 2) throw new InvalidDataException($"{lists.Count} LIC_VIGENTES lists linked from the SUBTEL page, 2 expected");
        foreach (var url in lists)
        {
            await using var file = await DownloadAsync(url, cancellationToken).ConfigureAwait(false);
            foreach (var entry in SubtelRegistryFormat.Entries(RegistryPdf.Pages(file, cancellationToken)))
            {
                yield return entry;
            }
        }
    }
}

/// <summary>
/// The table of the SUBTEL lists: one row per licence (licence number, callsign, name, region, comuna, expiry), the
/// columns read by position because the text of a long name runs into the region and some callsigns have a space
/// ("XQ1 CY").
/// </summary>
public static partial class SubtelRegistryFormat
{
    /// <summary>The cells of a row are apart by more than this (but licence and callsign), the words of a cell by a space.</summary>
    private const double CellGap = 5;

    /// <summary>The links of <paramref name="html"/> to a list of licences in force, absolute and once each.</summary>
    public static IReadOnlyList<Uri> ListLinks(string html, Uri page)
    {
        ArgumentNullException.ThrowIfNull(html);
        return Href().Matches(html)
            .Select(m => new Uri(page, WebUtility.HtmlDecode(m.Groups["url"].Value)))
            .Where(u => u.Segments[^1].Contains("LIC_VIGENTES", StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// The rows of every page; <paramref name="rejected"/> gets the text of the rows that cannot be read (no callsign,
    /// name or expiry).
    /// </summary>
    public static IEnumerable<RegistryEntry> Entries(IEnumerable<IReadOnlyList<PdfWord>> pages, Action<string>? rejected = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        double[]? columns = null;
        foreach (var page in pages)
        {
            var lines = RegistryPdf.Lines(page, 1).Select(l => (IReadOnlyList<PdfWord>)[.. l.SelectMany(Unglued)]).ToList();
            var anchors = lines.Where(l => Licence().IsMatch(l[0].Text)).ToList();
            columns = Columns(anchors) ?? columns;
            if (columns is null) continue;
            var words = lines.SelectMany(l => l).ToList();
            for (var i = 0; i < anchors.Count; i++)
            {
                var top = anchors[i][0].Baseline + 3;
                var bottom = i + 1 < anchors.Count ? anchors[i + 1][0].Baseline + 3 : anchors[i][0].Baseline - 8;
                var row = words.Where(w => w.Baseline <= top && w.Baseline > bottom).ToList();
                if (Row(row, columns) is { } entry) yield return entry;
                else rejected?.Invoke(string.Join(' ', row.Select(w => w.Text)));
            }
        }
    }

    /// <summary>
    /// Where the licence, callsign, name, region and comuna columns start: for each, the most common left edge of
    /// that cell on the rows of the page; null when the page has no rows.
    /// </summary>
    public static double[]? Columns(IReadOnlyList<IReadOnlyList<PdfWord>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var cells = rows.Select(CellStarts).Where(c => c.Count >= 5).ToList();
        if (cells.Count == 0) return null;
        return Enumerable.Range(0, 5)
            .Select(k => cells.GroupBy(c => Math.Round(c[k])).OrderByDescending(g => g.Count()).First().Min(c => c[k]))
            .ToArray();
    }

    /// <summary>The words of one row (all its lines) as an entry, each word in the column it starts in.</summary>
    public static RegistryEntry? Row(IReadOnlyList<PdfWord> words, IReadOnlyList<double> columns)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(columns);
        var cells = new List<PdfWord>[columns.Count];
        for (var k = 0; k < cells.Length; k++) cells[k] = [];
        DateOnly? expires = null;
        foreach (var w in RegistryPdf.Lines(words, 1).SelectMany(l => l).SelectMany(Unglued))
        {
            if (Date(w.Text) is { } date && w.Left > columns[^1]) expires = date;
            else cells[Column(columns, w.Left)].Add(w);
        }
        var licence = Text(cells[0]);
        var call = string.Concat(cells[1].Select(w => w.Text));
        var name = Text(cells[2]);
        if (!Licence().IsMatch(licence) || !Callsign().IsMatch(call) || name.Length == 0 || expires is null) return null;
        return new RegistryEntry(call)
        {
            RegistryId = licence,
            Name = name,
            Region = Text(cells[3]),
            City = Text(cells[4]),
            ExpiresOn = expires,
        };
    }

    /// <summary>
    /// A long licence number touches the callsign, and the extraction makes them one word ("3971837-5CE2PMO"): split
    /// back, the callsign starting where its share of the letters does.
    /// </summary>
    public static IEnumerable<PdfWord> Unglued(PdfWord word)
    {
        ArgumentNullException.ThrowIfNull(word);
        if (Glued().Match(word.Text) is not { Success: true } m)
        {
            yield return word;
            yield break;
        }
        var licence = m.Groups["licence"].Value;
        var split = word.Left + ((word.Right - word.Left) * licence.Length / word.Text.Length);
        yield return word with { Text = licence, Right = split };
        yield return word with { Text = m.Groups["call"].Value, Left = split };
    }

    /// <summary>
    /// Where the cells of a row's first line start: the licence is its first word and the callsign the second (the
    /// two can be closer than <see cref="CellGap"/>), the next cells are apart by more than it.
    /// </summary>
    private static List<double> CellStarts(IReadOnlyList<PdfWord> line)
    {
        var starts = line.Take(2).Select(w => w.Left).ToList();
        for (var i = 2; i < line.Count; i++)
        {
            if (line[i].Left - line[i - 1].Right > CellGap) starts.Add(line[i].Left);
        }
        return starts;
    }

    private static int Column(IReadOnlyList<double> columns, double left)
    {
        var column = 0;
        for (var k = 1; k < columns.Count; k++)
        {
            if (left >= columns[k] - 1.5) column = k;
        }
        return column;
    }

    private static string Text(List<PdfWord> words) => string.Join(' ', words.Select(w => w.Text));

    private static DateOnly? Date(string text) =>
        DateOnly.TryParseExact(text, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    [GeneratedRegex(@"^\d{1,9}-[\dK]$")]
    private static partial Regex Licence();

    [GeneratedRegex(@"^(?<licence>\d{1,9}-[\dK])(?<call>[A-Z][A-Z0-9]*)$")]
    private static partial Regex Glued();

    [GeneratedRegex(@"^(?=[A-Z0-9]*\d)[A-Z0-9]{3,}$")]
    private static partial Regex Callsign();

    [GeneratedRegex(@"href\s*=\s*[""'](?<url>[^""']+\.pdf)[""']", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 2000)]
    private static partial Regex Href();
}
