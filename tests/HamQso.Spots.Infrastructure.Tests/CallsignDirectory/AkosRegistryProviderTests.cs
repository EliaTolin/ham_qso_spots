using System.Net;
using System.Text.Json;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Slovenia: real rows of the AKOS export of 21/11/2026 (<c>Fixtures/akos</c>): a valid class A licence, two
/// lapsed ones (A and N) whose callsign is still reserved, a class XXX licence.
/// </summary>
public sealed class AkosRegistryProviderTests : IDisposable
{
    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public AkosRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private async Task<List<RegistryEntry>> ReadAsync()
    {
        var rows = new List<RegistryEntry>();
        await foreach (var e in new AkosRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    private void ServeExport() =>
        server.Serve(AkosRegistryProvider.Url, File.ReadAllBytes(RegistryFiles.Path("akos", "radioamaterji.json")), "application/json");

    [Fact]
    public async Task The_whole_register_is_read_with_one_request_of_the_json_export()
    {
        ServeExport();

        var rows = await ReadAsync();

        Assert.Equal(["S50A", "S50AC", "S50AK", "S50LC"], rows.Select(r => r.Callsign));
        var request = Assert.Single(server.Requests);
        Assert.Equal("https://www.akos-rs.si/?type=1452982642&o=Radioamaterji&no_cache=1&e=json", request.RequestUri!.AbsoluteUri);
        Assert.Contains("HamQSO", http.DefaultRequestHeaders.UserAgent.ToString(), StringComparison.Ordinal);
        Assert.Equal(("akos", 2_400), (new AkosRegistryProvider(http).Id, new AkosRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task The_licence_validity_is_the_expiry_and_class_and_callsign_expiry_are_extra()
    {
        ServeExport();

        var rows = (await ReadAsync()).ToDictionary(r => r.Callsign);

        Assert.Equal(new DateOnly(2038, 1, 10), rows["S50A"].ExpiresOn);
        Assert.Equal(new Dictionary<string, string> { ["class"] = "A", ["callsign_expires"] = "2048-01-10" }, rows["S50A"].Extra);
        Assert.Equal(new DateOnly(2024, 11, 6), rows["S50AK"].ExpiresOn);
        Assert.Equal("N", rows["S50AK"].Extra!["class"]);
        Assert.Equal((null, null, false), (rows["S50A"].Name, rows["S50A"].City, rows["S50A"].IsClub));
    }

    [Fact]
    public async Task A_lapsed_licence_is_dropped_by_the_normalization()
    {
        ServeExport();

        var kept = (await ReadAsync())
            .Select(r => RegistryEntries.Normalize(r, new DateOnly(2026, 11, 21)))
            .OfType<RegistryEntry>()
            .Select(r => r.Callsign);

        Assert.Equal(["S50A", "S50LC"], kept);
    }

    [Theory]
    [InlineData("10.01.2038", 2038, 1, 10)]
    [InlineData(" 04.11.2040 ", 2040, 11, 4)]
    public void Dates_are_day_month_year(string value, int year, int month, int day) =>
        Assert.Equal(new DateOnly(year, month, day), AkosRegistryFormat.Date(value));

    [Theory]
    [InlineData("")]
    [InlineData("2038-01-10")]
    [InlineData("31.02.2038")]
    public void Other_dates_are_none(string value) => Assert.Null(AkosRegistryFormat.Date(value));

    [Fact]
    public void A_row_without_callsign_is_skipped()
    {
        using var json = JsonDocument.Parse("""[{"Klicni znak":"","Razred":"A","Velja do":"10.01.2038"},{"Klicni znak":"S51X"}]""");

        var row = Assert.Single(AkosRegistryFormat.Licences(json.RootElement));
        Assert.Equal(("S51X", null), (row.Callsign, row.ExpiresOn));
    }

    [Fact]
    public async Task An_error_answer_fails()
    {
        server.Serve(AkosRegistryProvider.Url, "Oops, an error occurred! Request: c46a82ddc73e2"u8.ToArray(), "application/json");
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync());

        server.Serve(AkosRegistryProvider.Url, """{"recordsTotal":0}"""u8.ToArray(), "application/json");
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync());

        server.Serve(AkosRegistryProvider.Url, _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAsync());
    }
}
