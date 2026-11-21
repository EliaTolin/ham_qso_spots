using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using HamQso.Spots.Domain.CallsignDirectory;
using UglyToad.PdfPig;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Germany: the Bundesnetzagentur "Rufzeichenliste" (<c>rufzeichenliste_afu.pdf</c>, ~9.6 MB, 684 pages; an official
/// work under § 5 UrhG). On 21/11/2026, from the list of 16/11/2026: 68,636 entries, 68,619 distinct callsigns (a few
/// special-occasion club callsigns appear once per station site), none unreadable. Read: list 1 (personal
/// callsigns), 2 (training callsigns), 3 and 4 (club stations, also for special occasions) and 6 (experimental
/// studies); not list 5 (relays and beacons): they are not stations one works. An entry gives callsign, class
/// (A, E, N), holder name and addresses: the station site follows the home address when it differs, and the postcode
/// and town kept are those of the last one, the station. Holders who objected have no address; ~50 live abroad and
/// keep no town (only German 5-digit postcodes are read).
/// </summary>
public sealed class BnetzaRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri Url = new(
        "https://data.bundesnetzagentur.de/Bundesnetzagentur/SharedDocs/Downloads/DE/Sachgebiete/Telekommunikation/" +
        "Unternehmen_Institutionen/Frequenzen/Amateurfunk/Rufzeichenliste/rufzeichenliste_afu.pdf");

    public override string Id => "bnetza";

    /// <summary>68,619 distinct callsigns on 21/11/2026.</summary>
    public override int MinimumEntries => 41_000;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var file = await DownloadAsync(Url, cancellationToken).ConfigureAwait(false);
        var lines = BnetzaRegistryFormat.Lines(RegistryPdf.Pages(file, cancellationToken));
        foreach (var entry in BnetzaRegistryFormat.Entries(lines))
        {
            yield return entry;
        }
    }
}

/// <summary>
/// The text of the Rufzeichenliste: three columns of entries per page, an entry over several lines
/// ("DA1AA, A, Name; Street 1, 38124 Braunschweig"), the lists headed by a title page ("3 Liste der Rufzeichen…").
/// </summary>
public static partial class BnetzaRegistryFormat
{
    /// <summary>Lists 3 and 4: club stations.</summary>
    private static readonly HashSet<int> ClubLists = [3, 4];

    /// <summary>The lists read: all but 5 (relays and beacons).</summary>
    private static readonly HashSet<int> Lists = [1, 2, 3, 4, 6];

    /// <summary>The text lines of every page in reading order (see <see cref="ColumnLines"/>).</summary>
    public static IEnumerable<string> Lines(IEnumerable<IReadOnlyList<PdfWord>> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        return pages.SelectMany(ColumnLines);
    }

    /// <summary>
    /// The entries of the lists read, from the text lines of the whole list in reading order; <paramref name="rejected"/>
    /// gets the text of the entries that cannot be read.
    /// </summary>
    public static IEnumerable<RegistryEntry> Entries(IEnumerable<string> lines, Action<string>? rejected = null)
    {
        foreach (var (list, text) in Paragraphs(lines))
        {
            if (!Lists.Contains(list)) continue;
            if (Entry(list, text) is { } entry) yield return entry;
            else rejected?.Invoke(text);
        }
    }

    /// <summary>
    /// Every entry's text joined over its lines and columns (a word cut by a hyphen at the end of a line joined back),
    /// with the number of its list; text before the first entry of a list is dropped.
    /// </summary>
    public static IEnumerable<(int List, string Text)> Paragraphs(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var list = 0;
        StringBuilder? entry = null;
        foreach (var line in lines)
        {
            if (Footer().IsMatch(line)) continue;
            if (ListTitle().Match(line) is { Success: true } title)
            {
                if (entry is not null) yield return (list, entry.ToString());
                entry = null;
                list = title.Groups["n"].Value[0] - '0';
            }
            else if (EntryStart().IsMatch(line))
            {
                if (entry is not null) yield return (list, entry.ToString());
                entry = new StringBuilder(line);
            }
            else if (entry is not null)
            {
                var cut = entry.Length > 1 && entry[^1] == '-' && entry[^2] != ' ';
                if (!cut) entry.Append(' ');
                entry.Append(line);
            }
        }
        if (entry is not null) yield return (list, entry.ToString());
    }

    /// <summary>
    /// One entry: callsign, class, name (before the ";", or the first "," when the list writes none) and the
    /// postcode and town of the last address. Street addresses are not kept. Null when it is not an entry.
    /// </summary>
    public static RegistryEntry? Entry(int list, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Head().Match(text) is not { Success: true } head) return null;
        var rest = head.Groups["rest"].Value.Trim();
        string name;
        var address = "";
        if (rest.IndexOf(';', StringComparison.Ordinal) is var semicolon and >= 0)
        {
            name = rest[..semicolon];
            address = rest[(semicolon + 1)..];
        }
        else if (rest.IndexOf(", ", StringComparison.Ordinal) is var comma and >= 0)
        {
            name = rest[..comma];
            address = rest[(comma + 2)..];
        }
        else
        {
            name = rest;
        }
        name = name.Trim().TrimEnd(',');
        if (name.Length == 0) return null;
        var town = Town().Matches(address) is { Count: > 0 } towns ? towns[^1] : null;
        return new RegistryEntry(head.Groups["call"].Value)
        {
            Name = name,
            City = town?.Groups["town"].Value.Trim(),
            Postcode = town?.Groups["plz"].Value,
            Locator = address.Split(',').Select(s => s.Trim()).FirstOrDefault(s => Locator().IsMatch(s)),
            IsClub = ClubLists.Contains(list),
            Extra = new Dictionary<string, string> { ["class"] = head.Groups["class"].Value },
        };
    }

    /// <summary>
    /// The lines of a page in reading order: the first column top to bottom, then the second and the third. The
    /// columns start where the entries do (the left edge of the callsigns); a page without entries is one column.
    /// </summary>
    public static IEnumerable<string> ColumnLines(IReadOnlyList<PdfWord> page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var starts = ColumnStarts(page);
        return page
            .GroupBy(w => Column(starts, w.Left))
            .OrderBy(c => c.Key)
            .SelectMany(c => RegistryPdf.Lines(c, 2))
            .Select(line => string.Join(' ', line.Select(w => w.Text)));
    }

    /// <summary>
    /// The left edges of the entries' callsigns ("DA1AA," followed on its line by the class "A,"), those within 3
    /// points one column; a column with a single entry (the end of a list) is a column too.
    /// </summary>
    private static List<double> ColumnStarts(IReadOnlyList<PdfWord> page)
    {
        var classes = page.Where(w => w.Text is "A," or "E," or "N,").ToList();
        var lefts = page
            .Where(w => CallsignWord().IsMatch(w.Text)
                && classes.Exists(c => Math.Abs(c.Baseline - w.Baseline) < 1 && c.Left > w.Right && c.Left - w.Right < 12))
            .Select(w => w.Left)
            .Order()
            .ToList();
        var starts = new List<double>();
        for (var i = 0; i < lefts.Count;)
        {
            starts.Add(lefts[i]);
            var j = i;
            while (j < lefts.Count && lefts[j] - lefts[i] < 3) j++;
            i = j;
        }
        return starts;
    }

    private static int Column(List<double> starts, double left)
    {
        var column = 0;
        for (var i = 1; i < starts.Count; i++)
        {
            if (left >= starts[i] - 2) column = i;
        }
        return column;
    }

    [GeneratedRegex(@"^(?=[A-Z0-9/]*\d)(?=[A-Z0-9/]*[A-Z])[A-Z0-9/]{3,},$")]
    private static partial Regex CallsignWord();

    [GeneratedRegex(@"^(?=[A-Z0-9/]*\d)(?=[A-Z0-9/]*[A-Z])[A-Z0-9/]{3,}, [AEN],(?: |$)")]
    private static partial Regex EntryStart();

    [GeneratedRegex(@"^(?<call>[A-Z0-9/]+), (?<class>[AEN]),(?<rest>.*)$")]
    private static partial Regex Head();

    [GeneratedRegex(@"^(?<n>[1-6]) Liste der ")]
    private static partial Regex ListTitle();

    [GeneratedRegex(@"^Seite \d+$")]
    private static partial Regex Footer();

    /// <summary>A German postcode and its town (after a comma, or a space when the street has no number).</summary>
    [GeneratedRegex(@"(?:^|[,\s])(?<plz>\d{5})\s+(?<town>[^,;]+)")]
    private static partial Regex Town();

    [GeneratedRegex(@"^[A-R]{2}\d{2}(?:[A-X]{2})?$")]
    private static partial Regex Locator();
}

/// <summary>
/// A word of a PDF page: its text, where its letters' baseline starts and ends, and the baseline's height, in points
/// from the bottom left corner. The baseline, not the glyph boxes: some registers' fonts declare boxes far wider than
/// the letters, so that the boxes of words a space apart overlap.
/// </summary>
public sealed record PdfWord(string Text, double Left, double Right, double Baseline);

/// <summary>
/// The text of the registers published as PDF (Germany, Chile) as positioned words, so that their formats read
/// columns by position and stay pure functions of the words.
/// </summary>
public static class RegistryPdf
{
    /// <summary>The words of each page of <paramref name="pdf"/>, one page at a time.</summary>
    public static IEnumerable<IReadOnlyList<PdfWord>> Pages(Stream pdf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        using var document = PdfDocument.Open(pdf);
        foreach (var page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return page.GetWords()
                .Select(w => new PdfWord(
                    w.Text, w.Letters[0].StartBaseLine.X, w.Letters.Max(l => l.EndBaseLine.X), w.Letters[0].StartBaseLine.Y))
                .ToList();
        }
    }

    /// <summary>
    /// <paramref name="words"/> as lines, top to bottom, each left to right: a word belongs to a line when its baseline
    /// is within <paramref name="tolerance"/> points of the line's first word. Words the extraction cut without a
    /// space between them ("Antofagast" "a", "Friedr." "-Ebert-Str.") are joined back.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<PdfWord>> Lines(IEnumerable<PdfWord> words, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(words);
        var lines = new List<IReadOnlyList<PdfWord>>();
        var line = new List<PdfWord>();
        foreach (var word in words.OrderByDescending(w => w.Baseline).ThenBy(w => w.Left))
        {
            if (line.Count > 0 && line[0].Baseline - word.Baseline > tolerance)
            {
                lines.Add(Joined(line));
                line = [];
            }
            line.Add(word);
        }
        if (line.Count > 0) lines.Add(Joined(line));
        return lines;
    }

    /// <summary>The gap under which two words are one: the extraction cuts some words with no space at all.</summary>
    private const double Cut = 0.6;

    private static List<PdfWord> Joined(List<PdfWord> line)
    {
        line.Sort((a, b) => a.Left.CompareTo(b.Left));
        var joined = new List<PdfWord>(line.Count);
        foreach (var word in line)
        {
            if (joined.Count > 0 && joined[^1] is var last && word.Left - last.Right < Cut)
            {
                joined[^1] = last with { Text = last.Text + word.Text, Right = Math.Max(last.Right, word.Right) };
            }
            else
            {
                joined.Add(word);
            }
        }
        return joined;
    }
}
