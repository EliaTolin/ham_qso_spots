using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Tests;

public class AdifReaderTests
{
    [Fact]
    public void Lengths_count_UTF8_bytes_as_WSJTX_writes_them()
    {
        var r = AdifReader.Read("<name:6>Jösé <call:5>K1ABC <eor>");

        var record = Assert.Single(r.Records);
        Assert.Equal("Jösé", record["NAME"]);
        Assert.Equal("K1ABC", record["CALL"]);
    }

    [Theory]
    [InlineData("<name:4>Jösé<call:5>K1ABC <eor>")]
    [InlineData("<name:4>Jösé <call:5>K1ABC <eor>")]
    [InlineData("<name:2>Jö<call:5>K1ABC <eor>")]
    public void A_program_counting_characters_instead_of_bytes_is_read_right(string adif)
    {
        var record = Assert.Single(AdifReader.Read(adif).Records);

        Assert.StartsWith("J", record["NAME"], StringComparison.Ordinal);
        Assert.DoesNotContain("<", record["NAME"], StringComparison.Ordinal);
        Assert.Equal("K1ABC", record["CALL"]);
    }

    [Fact]
    public void The_header_is_read_apart_from_the_records()
    {
        var r = AdifReader.Read("export <programid:6>WSJT-X <eoh> <call:5>K1ABC <eor>");

        Assert.Equal("WSJT-X", r.Header["PROGRAMID"]);
        Assert.False(Assert.Single(r.Records).ContainsKey("PROGRAMID"));
    }

    [Theory]
    [InlineData("<call:99>K1ABC <eor>")]
    [InlineData("<call:x>K1ABC <eor>")]
    [InlineData("<call:-1>K1ABC <eor>")]
    [InlineData("<call:5")]
    [InlineData("<<<<<<eor>")]
    public void Broken_ADIF_reads_without_throwing(string text)
    {
        var r = AdifReader.Read(text);

        Assert.All(r.Records, rec => Assert.NotEqual("K1ABC", rec.GetValueOrDefault("CALL")));
    }

    [Fact]
    public void At_most_50_records_a_packet()
    {
        var text = string.Concat(Enumerable.Repeat("<call:5>K1ABC <eor>", 80));

        Assert.Equal(50, AdifReader.Read(text).Records.Count);
    }
}
