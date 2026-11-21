using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Czech Republic: real rows of the ČTÚ export of 21/11/2026 (<c>Fixtures/ctu</c>, UTF-8, CRLF; no personal
/// data): a quoted callsign with a leading space, one in mixed case, a licence expiring this month.
/// </summary>
public sealed class CtuRegistryProviderTests : IDisposable
{
    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public CtuRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private async Task<List<RegistryEntry>> ReadAsync()
    {
        server.Serve(CtuRegistryProvider.Url, File.ReadAllBytes(RegistryFiles.Path("ctu", "amateri.csv")), "text/csv");
        var rows = new List<RegistryEntry>();
        await foreach (var e in new CtuRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    [Fact]
    public async Task Every_row_is_a_licence_with_its_reference_and_expiry()
    {
        var rows = await ReadAsync();

        Assert.Equal([" OK8AW", "OK0AA", "OK1AD", "Ok1OMV", "OK2A"], rows.Select(r => r.Callsign));
        Assert.Equal(("325896", new DateOnly(2031, 3, 31)), (rows[1].RegistryId, rows[1].ExpiresOn));
        Assert.Equal(new DateOnly(2026, 11, 30), rows[2].ExpiresOn);
        Assert.All(rows, r => Assert.Equal((null, null, false), (r.Name, r.City, r.IsClub)));
    }

    [Fact]
    public async Task The_export_is_downloaded_once_from_the_database_url()
    {
        await ReadAsync();

        var request = Assert.Single(server.Requests);
        Assert.Equal(CtuRegistryProvider.Url, request.RequestUri);
        Assert.Contains("format=csv", request.RequestUri!.Query, StringComparison.Ordinal);
        Assert.Equal(("ctu", 3_000), (new CtuRegistryProvider(http).Id, new CtuRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task The_normalized_callsigns_are_upper_case_without_spaces()
    {
        var today = new DateOnly(2026, 11, 21);

        var calls = (await ReadAsync()).Select(r => RegistryEntries.Normalize(r, today)?.Callsign);

        Assert.Equal(["OK8AW", "OK0AA", "OK1AD", "OK1OMV", "OK2A"], calls);
    }

    [Theory]
    [InlineData("2029-07-31 00:00:00", 2029, 7, 31)]
    [InlineData("2029-07-31", 2029, 7, 31)]
    [InlineData(" 2031-01-01 00:00:00 ", 2031, 1, 1)]
    public void The_expiry_is_the_date_of_the_timestamp(string value, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), CtuRegistryFormat.Date(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("31.07.2029")]
    [InlineData("2029-13-01 00:00:00")]
    public void An_unreadable_expiry_is_none(string? value) => Assert.Null(CtuRegistryFormat.Date(value));

    [Fact]
    public void Quoted_fields_may_hold_commas_and_quotes_and_columns_are_found_by_name()
    {
        var columns = CtuRegistryFormat.Header("\"Platnost do\",\"Volací značka\",ID,\"Číslo reference\"");

        var row = CtuRegistryFormat.Licence("\"2030-01-31 00:00:00\",\"OK1\"\"X\",7,\"12,3\"", columns)!;

        Assert.Equal(("OK1\"X", "12,3", new DateOnly(2030, 1, 31)), (row.Callsign, row.RegistryId, row.ExpiresOn));
        Assert.Null(CtuRegistryFormat.Licence("\"2030-01-31 00:00:00\",\"\",7,1", columns));
    }

    [Fact]
    public async Task A_file_without_the_callsign_column_or_an_error_answer_fails()
    {
        Assert.Throws<InvalidDataException>(() => CtuRegistryFormat.Header("ID,Callsign,Expiry"));

        server.Serve(CtuRegistryProvider.Url, _ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in new CtuRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
    }
}
