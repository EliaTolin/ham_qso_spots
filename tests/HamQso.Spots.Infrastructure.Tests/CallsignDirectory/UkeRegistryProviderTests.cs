using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Poland: real rows of the UKE exports of 21/11/2026 in their Windows-1250 bytes (<c>Fixtures/uke</c>; the
/// individuals file has no names; the clubs are real). That export has no club coordinates at all: the SP7PL row got
/// its station's (Skierniewice) to test the locator.
/// </summary>
public sealed class UkeRegistryProviderTests : IDisposable
{
    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public UkeRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private async Task<List<RegistryEntry>> ReadAsync()
    {
        server.Serve(UkeRegistryProvider.IndividualsUrl, File.ReadAllBytes(RegistryFiles.Path("uke", "individuals.csv")), "text/csv");
        server.Serve(UkeRegistryProvider.ClubsUrl, File.ReadAllBytes(RegistryFiles.Path("uke", "clubs.csv")), "text/csv");
        var rows = new List<RegistryEntry>();
        await foreach (var e in new UkeRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    [Fact]
    public async Task Both_files_are_read_individuals_first_then_clubs()
    {
        var rows = await ReadAsync();

        Assert.Equal(
            ["SP4QK", "SP4HKJ", "SQ2JAN", "SO7T", "SQ7X", "SP6DZ", "SQ5BM", "SP9HZL", "SN9AT", "SN9AT", "SP5OPLB",
             "SP2ZIE", "SP7PL", "SP5ZIP", "SP1ZES"],
            rows.Select(r => r.Callsign));
        Assert.Equal(
            [UkeRegistryProvider.IndividualsUrl, UkeRegistryProvider.ClubsUrl],
            server.Requests.Select(r => r.RequestUri));
        Assert.Equal(("uke", 11_000), (new UkeRegistryProvider(http).Id, new UkeRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task An_individual_has_permit_expiry_category_and_town_but_no_name()
    {
        var sp4qk = (await ReadAsync())[0];

        Assert.Equal(("16/I/C/2016", new DateOnly(2026, 12, 20)), (sp4qk.RegistryId, sp4qk.ExpiresOn));
        Assert.Equal(("Białystok", null, false), (sp4qk.City, sp4qk.Name, sp4qk.IsClub));
        Assert.Equal("Kategoria1", sp4qk.Extra!["category"]);
    }

    [Fact]
    public async Task Polish_letters_are_read_from_windows_1250()
    {
        var rows = await ReadAsync();

        Assert.Equal(
            ["Supraśl", "Toruń", "Wąchock", "Łódź", "Dzierżoniów", "Borzęcin Duży"],
            rows.Skip(1).Take(6).Select(r => r.City));
        Assert.Equal("Polski Związek Krótkofalowców", rows[11].Name);
    }

    [Fact]
    public async Task Quoted_fields_and_an_empty_expiry_are_read()
    {
        var rows = await ReadAsync();

        Assert.Equal("Huta Stara \"A\"", rows[7].City);
        Assert.Equal("", rows[8].City);
        Assert.Equal(("Dodatkowe", new DateOnly(2031, 9, 2)), (rows[9].Extra!["category"], rows[9].ExpiresOn));
        Assert.Equal(("DC.WLA.5101.987.2026.3", null), (rows[10].RegistryId, rows[10].ExpiresOn));
    }

    [Fact]
    public async Task A_club_has_its_name_the_station_town_and_the_locator_of_its_coordinates()
    {
        var sp7pl = (await ReadAsync()).Single(r => r.Callsign == "SP7PL");

        Assert.Equal(("Skierniewicki Klub Krótkofalowców", "Skierniewice", true), (sp7pl.Name, sp7pl.City, sp7pl.IsClub));
        Assert.Equal(("183/K/L/2016", new DateOnly(2026, 11, 3), "KO01BW"), (sp7pl.RegistryId, sp7pl.ExpiresOn, sp7pl.Locator));
        Assert.Null(sp7pl.FirstName);
    }

    [Fact]
    public async Task A_club_without_coordinates_has_no_locator()
    {
        var rows = await ReadAsync();
        var sp1zes = rows.Single(r => r.Callsign == "SP1ZES");

        Assert.Equal(("Radioklub \"PARSĘTA\"", "Gościno", null), (sp1zes.Name, sp1zes.City, sp1zes.Locator));
        Assert.All(rows.Where(r => r.Callsign != "SP7PL"), r => Assert.Null(r.Locator));
    }

    [Theory]
    [InlineData("51.9547", "20.1580", "KO01BW")]
    [InlineData("51,9547", "20,1580", "KO01BW")]
    [InlineData(" 51.9547 ", "20.158", "KO01BW")]
    [InlineData("", "", null)]
    [InlineData(null, "20.158", null)]
    [InlineData("0", "0", null)]
    [InlineData("91", "20", null)]
    [InlineData("51.9", "181", null)]
    [InlineData("north", "20", null)]
    public void The_locator_comes_only_from_valid_coordinates(string? lat, string? lng, string? locator) =>
        Assert.Equal(locator, UkeRegistryFormat.Locator(lat, lng));

    [Fact]
    public void Columns_are_found_by_name_in_any_order()
    {
        var columns = UkeRegistryFormat.Header("station_location;call_sign;valid_to;number;category");

        var row = UkeRegistryFormat.Individual("Kraków;SP9ABC;2030-01-02;7/K/2020;Kategoria3", columns)!;

        Assert.Equal(("SP9ABC", "Kraków", "7/K/2020", new DateOnly(2030, 1, 2)), (row.Callsign, row.City, row.RegistryId, row.ExpiresOn));
        Assert.Null(UkeRegistryFormat.Individual(";;;;", columns));
        Assert.Null(UkeRegistryFormat.Individual("", columns));
    }

    [Fact]
    public void A_club_without_an_end_user_has_the_applicant_s_name()
    {
        var columns = UkeRegistryFormat.Header("number;valid_to;call_sign;applicant_name;enduser_name;station_city;lat;lng");

        var row = UkeRegistryFormat.Club("1/K/2020;2030-01-02;SP9KAA;Klub X;\"\";Kraków;;", columns)!;

        Assert.Equal(("Klub X", "Kraków", true, null), (row.Name, row.City, row.IsClub, row.Locator));
    }

    [Fact]
    public async Task A_file_without_the_expected_columns_or_an_error_answer_fails()
    {
        Assert.Throws<InvalidDataException>(() => UkeRegistryFormat.Header("permit;callsign"));

        server.Serve(UkeRegistryProvider.IndividualsUrl, "numer;znak\n1;SP1A\n"u8.ToArray(), "text/csv");
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new UkeRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });

        server.Serve(UkeRegistryProvider.IndividualsUrl, _ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in new UkeRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
    }
}
