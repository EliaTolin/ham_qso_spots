using System.Text.Json;
using System.Text.Json.Serialization;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Domain.Spots;

namespace HamQso.Spots.Infrastructure;

/// <summary>
/// The one spot format of the server: snake_case fields and enum values
/// ("program": "dx", "mode_source": "band_plan"), the same as the dx_spots
/// columns. Used by the MQTT news, the REST answers and the archive.
/// </summary>
public static class SpotJson
{
    private static readonly JsonNamingPolicy Naming = JsonNamingPolicy.SnakeCaseLower;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = Naming,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(Naming) },
    };

    /// <summary>{"seq", "full", "spots"}: the MQTT news and the REST answers.</summary>
    public static string Serialize(SpotPage page) => JsonSerializer.Serialize(page, Options);

    public static SpotPage Deserialize(string json) =>
        JsonSerializer.Deserialize<SpotPage>(json, Options) ?? throw new JsonException("empty spot page");

    /// <summary>{"spot": {…}} or {"spot": null}: the answer of GET /v1/spots/on-frequency.</summary>
    public static string SerializeOnFrequency(Spot? spot) => JsonSerializer.Serialize(new OnFrequencyAnswer(spot), Options);

    /// <summary>{"spots": […]}: the answer of GET /v1/spots/search (F247), every spot as in the lists.</summary>
    public static string SerializeSearch(IReadOnlyList<Spot> spots) => JsonSerializer.Serialize(new SearchAnswer(spots), Options);

    /// <summary>{"bands": {"20m": 57, …}}: the answer of GET /v1/spots/bands (B648).</summary>
    public static string SerializeBands(IReadOnlyDictionary<string, int> bands) => JsonSerializer.Serialize(new BandsAnswer(bands), Options);

    /// <summary>The text of an enum value ("BandPlan" is "band_plan").</summary>
    public static string Name<T>(T value)
        where T : struct, Enum => Naming.ConvertName(value.ToString());

    public static T Parse<T>(string name)
        where T : struct, Enum =>
        Enum.GetValues<T>().First(v => Name(v) == name);

    private sealed record BandsAnswer(IReadOnlyDictionary<string, int> Bands);

    private sealed record SearchAnswer(IReadOnlyList<Spot> Spots);

    /// <summary>Never: "no spot" is said, against the rule of leaving out fields without a value.</summary>
    private sealed record OnFrequencyAnswer([property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] Spot? Spot);
}
