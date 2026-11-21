using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HamQso.Spots.Domain.CallsignDirectory;

namespace HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

/// <summary>
/// Slovenia: the AKOS register of radio amateurs (akos-rs.si, «Radioamaterji»), whole, from the JSON export of its
/// table (the page's «JSON» button: one request of ~450 KB instead of 49 pages of 100 of the table's endpoint). A row
/// gives the callsign, the class (A, N), the licence's validity («Velja do») and the date the callsign falls free
/// («Datum zapadlosti», 5 years after an expired licence, 10 after a valid one). The licence's validity is the
/// expiry: a lapsed licence keeps its callsign reserved, but the holder may not transmit. No name nor place.
/// </summary>
public sealed class AkosRegistryProvider(HttpClient http) : CallsignRegistryProvider(http)
{
    public static readonly Uri Url = new("https://www.akos-rs.si/?type=1452982642&o=Radioamaterji&no_cache=1&e=json");

    public override string Id => "akos";

    /// <summary>4,847 callsigns on 21/11/2026, 3,958 of them with a valid licence.</summary>
    public override int MinimumEntries => 2_400;

    public override async IAsyncEnumerable<RegistryEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        List<RegistryEntry> entries;
        using (var response = await Http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                try
                {
                    using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
                    entries = AkosRegistryFormat.Licences(json.RootElement);
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException("the AKOS export is not JSON", e);
                }
            }
        }
        foreach (var entry in entries) yield return entry;
    }
}

/// <summary>The JSON export of the AKOS register table: an array of rows keyed by the column titles.</summary>
public static class AkosRegistryFormat
{
    /// <summary>Every row of the export with a callsign; anything but an array fails.</summary>
    public static List<RegistryEntry> Licences(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) throw new InvalidDataException("the AKOS export is not an array");
        var entries = new List<RegistryEntry>();
        foreach (var row in root.EnumerateArray())
        {
            if (row.ValueKind == JsonValueKind.Object && Licence(row) is { } entry) entries.Add(entry);
        }
        return entries;
    }

    /// <summary>One row: callsign, licence validity as the expiry, class and callsign expiry kept apart.</summary>
    public static RegistryEntry? Licence(JsonElement row)
    {
        var call = Text(row, "Klicni znak");
        if (call.Length == 0) return null;
        var extra = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Text(row, "Razred") is { Length: > 0 } licenceClass) extra["class"] = licenceClass;
        if (Date(Text(row, "Datum zapadlosti")) is { } callsignExpires)
        {
            extra["callsign_expires"] = callsignExpires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return new RegistryEntry(call)
        {
            ExpiresOn = Date(Text(row, "Velja do")),
            Extra = extra,
        };
    }

    /// <summary>"10.01.2038" → 2038-01-10; anything else null.</summary>
    public static DateOnly? Date(string value) =>
        DateOnly.TryParseExact(value.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string Text(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
}
