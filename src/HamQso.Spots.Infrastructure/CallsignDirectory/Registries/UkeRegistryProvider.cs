using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Domain.Geo;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Poland: the amateur register of UKE (Urząd Komunikacji Elektronicznej), exported every day as two semicolon CSV
/// files in Windows-1250. Individuals (~17,700 permits) give the permit number, expiry, callsign, category and the
/// station's town, no names; clubs (~700) give the club, its owner and the station's address with optional
/// coordinates. 18,289 distinct callsigns on 21/11/2026 (17,606 individuals, 686 clubs). Street addresses are not read.
/// </summary>
public sealed class UkeRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri IndividualsUrl = new("https://amator.uke.gov.pl/en/individuals/export.csv");

    public static readonly Uri ClubsUrl = new("https://amator.uke.gov.pl/en/clubs/export.csv");

    private static readonly Encoding Windows1250 = CodePage(1250);

    public override string Id => "uke";

    /// <summary>18,289 distinct callsigns on 21/11/2026.</summary>
    public override int MinimumEntries => 11_000;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var e in TableAsync(IndividualsUrl, UkeRegistryFormat.Individual, cancellationToken).ConfigureAwait(false))
        {
            yield return e;
        }
        await foreach (var e in TableAsync(ClubsUrl, UkeRegistryFormat.Club, cancellationToken).ConfigureAwait(false))
        {
            yield return e;
        }
    }

    private async IAsyncEnumerable<RegistryEntry> TableAsync(
        Uri url,
        Func<string, IReadOnlyDictionary<string, int>, RegistryEntry?> row,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var file = await DownloadAsync(url, cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, int>? columns = null;
        await foreach (var line in LinesAsync(file, Windows1250, cancellationToken).ConfigureAwait(false))
        {
            if (columns is null)
            {
                columns = UkeRegistryFormat.Header(line);
            }
            else if (row(line, columns) is { } entry)
            {
                yield return entry;
            }
        }
        if (columns is null) throw new InvalidDataException($"{url} is empty");
    }

    internal static Encoding CodePage(int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(codePage);
    }
}

/// <summary>The rows of the UKE exports, found by the header's column names (the order is not relied on).</summary>
public static class UkeRegistryFormat
{
    private static readonly string[] Required = ["number", "valid_to", "call_sign"];

    /// <summary>Column name → index of a header row; fails when the columns every row needs are missing.</summary>
    public static IReadOnlyDictionary<string, int> Header(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var names = RegistryCsv.Split(line, ';');
        for (var i = 0; i < names.Count; i++) columns.TryAdd(names[i].Trim(), i);
        var missing = Required.Where(c => !columns.ContainsKey(c)).ToList();
        return missing.Count == 0
            ? columns
            : throw new InvalidDataException($"the UKE export has no column {string.Join(", ", missing)}");
    }

    /// <summary>A row of <c>individuals/export.csv</c>: permit, expiry, callsign, category, the station's town.</summary>
    public static RegistryEntry? Individual(string line, IReadOnlyDictionary<string, int> columns)
    {
        var f = Fields(line, columns);
        if (f is null) return null;
        return Permit(f, columns) with { City = Field(f, columns, "station_location") };
    }

    /// <summary>
    /// A row of <c>clubs/export.csv</c>: the club (the end user, else the applicant), the station's town and, when the
    /// register gives valid coordinates, their 6-character locator.
    /// </summary>
    public static RegistryEntry? Club(string line, IReadOnlyDictionary<string, int> columns)
    {
        var f = Fields(line, columns);
        if (f is null) return null;
        var enduser = Field(f, columns, "enduser_name");
        return Permit(f, columns) with
        {
            Name = string.IsNullOrWhiteSpace(enduser) ? Field(f, columns, "applicant_name") : enduser,
            City = Field(f, columns, "station_city"),
            Locator = Locator(Field(f, columns, "lat"), Field(f, columns, "lng")),
            IsClub = true,
        };
    }

    /// <summary>The locator of a latitude and longitude written with a point or a comma; null when not a valid point.</summary>
    public static string? Locator(string? lat, string? lng) =>
        Degrees(lat, 90) is { } y && Degrees(lng, 180) is { } x && (x, y) != (0, 0) ? Maidenhead.Locator6(y, x) : null;

    private static RegistryEntry Permit(List<string> f, IReadOnlyDictionary<string, int> columns)
    {
        var category = Field(f, columns, "category");
        return new RegistryEntry(Field(f, columns, "call_sign")!)
        {
            RegistryId = Field(f, columns, "number"),
            ExpiresOn = DateOnly.TryParseExact(Field(f, columns, "valid_to"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out var d) ? d : null,
            Extra = string.IsNullOrWhiteSpace(category) ? null : new Dictionary<string, string> { ["category"] = category },
        };
    }

    /// <summary>The fields of a row with a callsign, or null (blank line, no callsign).</summary>
    private static List<string>? Fields(string line, IReadOnlyDictionary<string, int> columns)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(columns);
        if (line.Length == 0) return null;
        var f = RegistryCsv.Split(line, ';');
        return string.IsNullOrWhiteSpace(Field(f, columns, "call_sign")) ? null : f;
    }

    private static string? Field(List<string> f, IReadOnlyDictionary<string, int> columns, string name) =>
        columns.TryGetValue(name, out var i) && i < f.Count ? f[i] : null;

    private static double? Degrees(string? value, double max) =>
        double.TryParse(value?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
        && double.IsFinite(d) && Math.Abs(d) <= max ? d : null;
}

/// <summary>Splits a delimited text row (RFC 4180 quoting: <c>"a ""b"""</c> is <c>a "b"</c>) into its fields.</summary>
internal static class RegistryCsv
{
    public static List<string> Split(string line, char separator)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < line.Length && line[i + 1] == '"') field.Append(line[++i]);
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == separator)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else field.Append(c);
        }
        fields.Add(field.ToString());
        return fields;
    }
}
