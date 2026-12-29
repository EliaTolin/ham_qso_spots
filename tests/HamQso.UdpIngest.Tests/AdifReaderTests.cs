using System.Text;
using System.Text.Json;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Tests;

public class AdifReaderTests
{
    private static readonly Lazy<Dictionary<string, JsonElement>> ReadCases = new(() =>
    {
        var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "adif_read_cases.json")));
        return doc.RootElement.GetProperty("cases").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
    });

    public static TheoryData<string> CaseNames() => new(ReadCases.Value.Keys);

    /// <summary>F285 1.15 (L21): the one way to read an ADI file, shared with the app and the edge functions.</summary>
    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Reads_ADIF_as_the_app_reads_it(string name)
    {
        var c = ReadCases.Value[name];
        var text = c.GetProperty("adif").GetString()!;
        var bytes = c.TryGetProperty("latin1", out var l1) && l1.GetBoolean() ? Encoding.Latin1.GetBytes(text) : Encoding.UTF8.GetBytes(text);

        var r = AdifReader.Read(bytes);

        Assert.Equal(Fields(c.GetProperty("header")), r.Header);
        Assert.Equal(c.GetProperty("records").EnumerateArray().Select(Fields), r.Records);
    }

    private static Dictionary<string, string> Fields(JsonElement o) =>
        o.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);

    [Fact]
    public void At_most_50_records_a_packet()
    {
        var text = string.Concat(Enumerable.Repeat("<call:5>K1ABC <eor>", 80));

        Assert.Equal(50, AdifReader.Read(text).Records.Count);
    }
}
