using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Hungary: NMHH's "Rádióamatőr hívójelkönyv" (<c>call_sign_book.xml</c>, rebuilt every night), an Excel 2003 XML
/// spreadsheet in ISO-8859-2 (~2 MB). 3,261 licences on 21/11/2026, 3,129 of them issued ("Kiadott"), the other 132
/// under processing ("Ügyintézés alatt"). The street is not read.
/// </summary>
public sealed class NmhhRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri Url = new("https://nmhh.hu/amator/call_sign_book.xml");

    public override string Id => "nmhh";

    /// <summary>3,129 issued on 21/11/2026.</summary>
    public override int MinimumEntries => 1_900;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        XDocument book;
        await using (var file = await DownloadAsync(Url, cancellationToken).ConfigureAwait(false))
        {
            book = await NmhhRegistryFormat.LoadAsync(file, cancellationToken).ConfigureAwait(false);
        }
        foreach (var entry in NmhhRegistryFormat.Licences(book)) yield return entry;
    }
}

/// <summary>
/// The SpreadsheetML book of NMHH: the first worksheet's table, columns found by their (Hungarian/English) header.
/// A cell after omitted empty ones carries <c>ss:Index</c> (1-based), a merged one <c>ss:MergeAcross</c>.
/// </summary>
public static class NmhhRegistryFormat
{
    private static readonly XNamespace Ss = "urn:schemas-microsoft-com:office:spreadsheet";

    /// <summary>The header texts (or a part of them) of the columns read.</summary>
    private const string Callsign = "Call sign";
    private const string Name = "Name of Licensee";
    private const string City = "City";
    private const string Licence = "License Number";
    private const string Validity = "Validity";
    private const string Responsible = "Felelős kezelő";
    private const string Status = "Státusz";

    /// <summary>The status of an issued licence.</summary>
    private const string Issued = "Kiadott";

    /// <summary>The book, in the encoding its XML declaration names (ISO-8859-2 needs the code pages).</summary>
    public static async Task<XDocument> LoadAsync(Stream stream, CancellationToken cancellationToken)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var settings = new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(stream, settings);
        return await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The issued licences of the book; the others (under processing) are skipped. A licence with a responsible
    /// operator ("Felelős kezelő") is a club's or a society's station: <see cref="RegistryEntry.IsClub"/>.
    /// </summary>
    public static IEnumerable<RegistryEntry> Licences(XDocument book)
    {
        ArgumentNullException.ThrowIfNull(book);
        var table = book.Descendants(Ss + "Table").FirstOrDefault()
            ?? throw new InvalidDataException("NMHH: the book has no table");
        using var rows = table.Elements(Ss + "Row").Select(Cells).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("NMHH: the table is empty");
        var header = rows.Current;
        int? Column(string name)
        {
            var i = header.FindIndex(h => h?.Contains(name, StringComparison.OrdinalIgnoreCase) == true);
            return i < 0 ? null : i;
        }
        var callsign = Column(Callsign) ?? throw new InvalidDataException($"NMHH: no \"{Callsign}\" column");
        var status = Column(Status) ?? throw new InvalidDataException($"NMHH: no \"{Status}\" column");
        var name = Column(Name);
        var city = Column(City);
        var licence = Column(Licence);
        var validity = Column(Validity);
        var responsible = Column(Responsible);
        while (rows.MoveNext())
        {
            var row = rows.Current;
            if (!string.Equals(Value(row, status), Issued, StringComparison.OrdinalIgnoreCase)) continue;
            if (Value(row, callsign) is not { } call) continue;
            yield return new RegistryEntry(call)
            {
                RegistryId = Value(row, licence),
                Name = Value(row, name),
                City = Value(row, city),
                IsClub = Value(row, responsible) is not null,
                ExpiresOn = Date(Value(row, validity)),
            };
        }
    }

    /// <summary>The texts of a row by column (0-based), placing every cell at its <c>ss:Index</c> when it has one.</summary>
    public static List<string?> Cells(XElement row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var cells = new List<string?>();
        var column = 0;
        foreach (var cell in row.Elements(Ss + "Cell"))
        {
            if (int.TryParse((string?)cell.Attribute(Ss + "Index"), CultureInfo.InvariantCulture, out var index) && index >= 1)
            {
                column = index - 1;
            }
            while (cells.Count <= column) cells.Add(null);
            cells[column] = cell.Element(Ss + "Data")?.Value;
            var merged = int.TryParse((string?)cell.Attribute(Ss + "MergeAcross"), CultureInfo.InvariantCulture, out var across) ? Math.Max(across, 0) : 0;
            column += 1 + merged;
        }
        return cells;
    }

    private static string? Value(List<string?> row, int? column)
    {
        if (column is not { } i || i >= row.Count) return null;
        var value = row[i]?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>A <c>DateTime</c> cell: "2029-03-31T00:00:00.000".</summary>
    private static DateOnly? Date(string? value) =>
        value is { Length: >= 10 } && DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
