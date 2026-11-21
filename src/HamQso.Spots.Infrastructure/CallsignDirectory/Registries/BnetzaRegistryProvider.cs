using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using HamQso.Spots.Domain.CallsignDirectory;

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
            // No separator: only a name (a holder who objected), unless digits show a street or postcode glued to
            // it; then the name cannot be told apart from the address and none is kept (never a street as a name).
            name = rest.Any(char.IsAsciiDigit) ? "" : rest;
        }
        if (rest.Length == 0) return null;
        name = name.Trim().TrimEnd(',');
        var town = Town().Matches(address) is { Count: > 0 } towns ? towns[^1] : null;
        return new RegistryEntry(head.Groups["call"].Value)
        {
            // A club list prints the person responsible for the station, not a club name: not the station's name.
            Name = ClubLists.Contains(list) || name.Length == 0 ? null : name,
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
