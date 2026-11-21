using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, USA: real rows of the ULS dump of 15/11/2026 (<c>Fixtures/fcc</c>; street and attention line blanked, they
/// are not read): a club, two persons, an expired licence, a contact row of the club.
/// </summary>
public sealed class FccRegistryProviderTests : IDisposable
{
    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public FccRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private async Task<List<RegistryEntry>> ReadAsync()
    {
        server.Serve(FccRegistryProvider.Url, RegistryFiles.Zip(
            ("HD.dat", RegistryFiles.Path("fcc", "HD.dat")),
            ("EN.dat", RegistryFiles.Path("fcc", "EN.dat"))));
        var rows = new List<RegistryEntry>();
        await foreach (var e in new FccRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    [Fact]
    public async Task Only_the_licensee_of_an_active_licence_is_read()
    {
        var rows = await ReadAsync();

        Assert.Equal(["W1AW", "AA0AA", "WA2TAM"], rows.Select(r => r.Callsign));
    }

    [Fact]
    public async Task A_person_has_first_and_last_name_city_state_and_the_5_digit_zip()
    {
        var aa0aa = (await ReadAsync())[1];

        Assert.Equal(("WILLIAM MONKS", "WILLIAM", "MONKS"), (aa0aa.Name, aa0aa.FirstName, aa0aa.LastName));
        Assert.Equal(("Lincoln", "NE", "68588"), (aa0aa.City, aa0aa.Region, aa0aa.Postcode));
        Assert.Equal(("215001", new DateOnly(2030, 12, 15), false), (aa0aa.RegistryId, aa0aa.ExpiresOn, aa0aa.IsClub));
    }

    [Fact]
    public async Task A_club_keeps_its_name_without_first_and_last_name()
    {
        var w1aw = (await ReadAsync())[0];

        Assert.Equal(("ARRL HQ OPERATORS CLUB", null, null, true), (w1aw.Name, w1aw.FirstName, w1aw.LastName, w1aw.IsClub));
        Assert.Equal(("NEWINGTON", "CT", "06111"), (w1aw.City, w1aw.Region, w1aw.Postcode));
    }

    [Fact]
    public async Task The_dump_is_downloaded_once_with_the_hamqso_user_agent()
    {
        await ReadAsync();

        var request = Assert.Single(server.Requests);
        Assert.Equal(FccRegistryProvider.Url, request.RequestUri);
        Assert.Contains("HamQSO", http.DefaultRequestHeaders.UserAgent.ToString(), StringComparison.Ordinal);
        Assert.Equal(("fcc", 500_000), (new FccRegistryProvider(http).Id, new FccRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task A_dump_without_its_files_or_an_error_answer_fails()
    {
        server.Serve(FccRegistryProvider.Url, RegistryFiles.Zip(("HD.dat", RegistryFiles.Path("fcc", "HD.dat"))));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new FccRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });

        server.Serve(FccRegistryProvider.Url, _ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in new FccRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
    }

    [Theory]
    [InlineData("HD|1|x||K1ABC|E|HA|01/01/2020|01/01/2030")]
    [InlineData("HD|1|x||K1ABC|A")]
    [InlineData("AM|1|x||K1ABC|A|HA|01/01/2020|01/01/2030")]
    public void Other_rows_than_an_active_licence_are_not_licences(string line) =>
        Assert.Null(FccRegistryFormat.ActiveLicence(line));

    [Fact]
    public void An_active_licence_without_a_readable_expiry_has_none() =>
        Assert.Equal(("1", (DateOnly?)null), FccRegistryFormat.ActiveLicence("HD|1|x||K1ABC|A|HA|01/01/2020|soon"));

    [Fact]
    public void A_person_without_first_or_last_name_keeps_the_entity_name()
    {
        var line = "EN|1|||K1ABC|L|L1|SMITH|||||||||Boston|MA|0211|||000|1|I||";
        var row = FccRegistryFormat.Holder(line, new Dictionary<string, DateOnly?> { ["1"] = null })!;

        Assert.Equal(("SMITH", "0211"), (row.Name, row.Postcode));
    }
}
