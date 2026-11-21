using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Czech Republic: the ČTÚ database of the amateur authorisations (radiové kmitočty podle vydaných přídělů a
/// individuálních oprávnění, CSVW schema <c>radiove_kmitocty_opravneni.json</c>), a UTF-8 comma CSV: row id, callsign,
/// reference number, expiry. No personal data. 5,362 rows, 5,171 distinct callsigns on 21/11/2026.
/// </summary>
public sealed class CtuRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri Url = new(
        "https://ctu.gov.cz/vyhledavaci-databaze/databaze-pridelenych-radiovych-kmitoctu-podle-vydanych-pridelu-a-individualnich-opravneni/amateri"
        + "?export=1&db_sluzby=1&format=csv&use_pager=0");

    public override string Id => "ctu";

    /// <summary>5,171 distinct callsigns on 21/11/2026.</summary>
    public override int MinimumEntries => 3_000;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var file = await DownloadAsync(Url, cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, int>? columns = null;
        await foreach (var line in LinesAsync(file, Encoding.UTF8, cancellationToken).ConfigureAwait(false))
        {
            if (columns is null)
            {
                columns = CtuRegistryFormat.Header(line);
            }
            else if (CtuRegistryFormat.Licence(line, columns) is { } entry)
            {
                yield return entry;
            }
        }
        if (columns is null) throw new InvalidDataException("the ČTÚ export is empty");
    }
}

/// <summary>The rows of the ČTÚ export, found by the header's (Czech) column names.</summary>
public static class CtuRegistryFormat
{
    public const string CallsignColumn = "Volací značka";

    public const string ReferenceColumn = "Číslo reference";

    public const string ExpiryColumn = "Platnost do";

    /// <summary>Column name → index of the header row; fails when the callsign column is missing.</summary>
    public static IReadOnlyDictionary<string, int> Header(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var names = RegistryText.Split(line, ',');
        for (var i = 0; i < names.Count; i++) columns.TryAdd(names[i].Trim().Normalize(NormalizationForm.FormC), i);
        return columns.ContainsKey(CallsignColumn)
            ? columns
            : throw new InvalidDataException($"the ČTÚ export has no column {CallsignColumn}");
    }

    /// <summary>A row: callsign (as written, e.g. " OK8AW" or "Ok1OMV"), reference number, expiry; null without a callsign.</summary>
    public static RegistryEntry? Licence(string line, IReadOnlyDictionary<string, int> columns)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(columns);
        var f = RegistryText.Split(line, ',');
        var call = Field(f, columns, CallsignColumn);
        if (string.IsNullOrWhiteSpace(call)) return null;
        return new RegistryEntry(call)
        {
            RegistryId = Field(f, columns, ReferenceColumn),
            ExpiresOn = Date(Field(f, columns, ExpiryColumn)),
        };
    }

    /// <summary>"2029-07-31 00:00:00" (or only the date) → 31/07/2029; anything else null.</summary>
    public static DateOnly? Date(string? value)
    {
        var v = value?.Trim();
        if (v is not { Length: >= 10 }) return null;
        return DateOnly.TryParseExact(v[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    private static string? Field(IReadOnlyList<string> f, IReadOnlyDictionary<string, int> columns, string name) =>
        columns.TryGetValue(name, out var i) && i < f.Count ? f[i] : null;
}
