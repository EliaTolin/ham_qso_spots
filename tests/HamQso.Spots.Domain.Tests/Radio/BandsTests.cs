using System.Text.Json;
using HamQso.Spots.Domain.Radio;

namespace HamQso.Spots.Domain.Tests.Radio;

/// <summary>
/// F285 L01: one band table for the spots, the app, the server and the site, on the shared fixture
/// ("bands" and "band_cases" of Fixtures/band_plan_cases.json). The spots list only the bands with app true; the log of an
/// ADIF record (F285 1.15) uses every band.
/// </summary>
public class BandsTests
{
    private static JsonElement Fixture(string key)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "band_plan_cases.json")));
        return doc.RootElement.GetProperty(key).Clone();
    }

    private static IEnumerable<(string Band, long LowHz, long HighHz, bool App)> FixtureBands() =>
        Fixture("bands").EnumerateArray().Select(b =>
            (b.GetProperty("band").GetString()!, b.GetProperty("low_hz").GetInt64(), b.GetProperty("high_hz").GetInt64(), b.GetProperty("app").GetBoolean()));

    [Fact]
    public void Lists_the_app_bands_of_the_fixture() =>
        Assert.Equal(FixtureBands().Where(b => b.App).Select(b => b.Band), Bands.Labels);

    [Fact]
    public void Both_edges_of_every_band_are_in_it_one_hz_out_is_not()
    {
        foreach (var (band, low, high, app) in FixtureBands())
        {
            var expected = app ? band : null;
            Assert.True(expected == Bands.Of(low / 1000.0), $"{band} low");
            Assert.True(expected == Bands.Of(high / 1000.0), $"{band} high");
            Assert.True(band != Bands.Of((low - 1) / 1000.0), $"{band} low - 1 Hz");
            Assert.True(band != Bands.Of((high + 1) / 1000.0), $"{band} high + 1 Hz");
        }
    }

    [Fact]
    public void A_spot_on_5_1_MHz_is_on_60m_one_on_70_7_MHz_on_4m()
    {
        var app = FixtureBands().Where(b => b.App).Select(b => b.Band).ToHashSet();
        foreach (var c in Fixture("band_cases").EnumerateArray())
        {
            var hz = c.GetProperty("hz").GetInt64();
            var band = c.GetProperty("band").GetString();
            Assert.True((band is not null && app.Contains(band) ? band : null) == Bands.Of(hz / 1000.0), $"{hz} Hz");
        }
    }

    [Fact]
    public void An_ADIF_record_is_in_every_band_of_the_fixture()
    {
        foreach (var (band, low, high, _) in FixtureBands())
        {
            var adif = band.ToUpperInvariant();
            Assert.True(adif == Bands.AdifOf(low), $"{band} low");
            Assert.True(adif == Bands.AdifOf(high), $"{band} high");
            Assert.True(adif != Bands.AdifOf(low - 1), $"{band} low - 1 Hz");
            Assert.True(adif != Bands.AdifOf(high + 1), $"{band} high + 1 Hz");
        }
    }
}
