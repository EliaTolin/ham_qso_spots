using System.Net;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Norway: the radio amateur page of nkom.no of 21/11/2026 trimmed to its links (<c>Fixtures/nkom</c>) and real
/// rows of the list of 5/10/2026 in its code page (names and streets of persons fictitious): organisations, a school,
/// an authority, persons in Norway and abroad, an expired licence, a row without type and the empty last row.
/// </summary>
public sealed class NkomRegistryProviderTests : IDisposable
{
    private static readonly Uri List = new(
        "https://nkom.no/frekvenser-og-elektronisk-utstyr/radioamator/_/attachment/download/e7908c8f-ab3e-47b3-9e1e-8aa86e13664f:f8ebb6eca08183433a5ecd4307744d0031af99d6/Liste%20over%20norske%20kallesignaler%205.10.2026.csv");

    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public NkomRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private static string PageHtml() => File.ReadAllText(RegistryFiles.Path("nkom", "radioamator.html"));

    private async Task<List<RegistryEntry>> ReadAsync()
    {
        server.Serve(NkomRegistryProvider.Page, System.Text.Encoding.UTF8.GetBytes(PageHtml()), "text/html");
        server.Serve(List, File.ReadAllBytes(RegistryFiles.Path("nkom", "kallesignaler.csv")), "text/csv");
        var rows = new List<RegistryEntry>();
        await foreach (var e in new NkomRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    private static RegistryEntry Row(List<RegistryEntry> rows, string callsign) => rows.Single(r => r.Callsign == callsign);

    [Fact]
    public void The_csv_list_is_found_in_the_page_and_not_the_xlsx_one() =>
        Assert.Equal(List, NkomRegistryFormat.ListLink(PageHtml(), NkomRegistryProvider.Page));

    [Fact]
    public void A_csv_named_after_the_callsigns_wins_over_another_csv_and_a_page_without_csv_has_none()
    {
        var html = """
            <a href="/files/frekvenser.csv">x</a>
            <a class="document" href='/files/Kallesignaler%20ny.CSV?v=2&amp;x=1'>y</a>
            """;

        Assert.Equal(new Uri("https://nkom.no/files/Kallesignaler%20ny.CSV?v=2&x=1"), NkomRegistryFormat.ListLink(html, NkomRegistryProvider.Page));
        Assert.Equal(new Uri("https://nkom.no/files/frekvenser.csv"), NkomRegistryFormat.ListLink("<a href=\"/files/frekvenser.csv\">", NkomRegistryProvider.Page));
        Assert.Null(NkomRegistryFormat.ListLink("<a href=\"/liste.xlsx\">liste.csv</a>", NkomRegistryProvider.Page));
    }

    [Fact]
    public async Task The_page_then_the_list_are_downloaded_and_every_row_with_a_callsign_is_read()
    {
        var rows = await ReadAsync();

        Assert.Equal([NkomRegistryProvider.Page, List], server.Requests.Select(r => r.RequestUri));
        Assert.Equal(
            ["JW5E", "LA0HQ", "LA1A", "LA1HIG", "LA1BP", "LB8VA", "LA0CW", "LA9XIA", "LA1SOE", "LB3CK"],
            rows.Select(r => r.Callsign));
        Assert.Equal(("nkom", 4_400), (new NkomRegistryProvider(http).Id, new NkomRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task A_person_has_first_and_last_name_postcode_city_and_expiry()
    {
        var lb8va = Row(await ReadAsync(), "LB8VA");

        Assert.Equal(("Håkon Strøm", "Håkon", "Strøm", false), (lb8va.Name, lb8va.FirstName, lb8va.LastName, lb8va.IsClub));
        Assert.Equal(("0169", "OSLO", (string?)null), (lb8va.Postcode, lb8va.City, lb8va.Region));
        Assert.Equal(new DateOnly(2034, 12, 31), lb8va.ExpiresOn);
    }

    [Fact]
    public async Task The_code_page_gives_ae_oe_and_aa()
    {
        var rows = await ReadAsync();

        Assert.Equal(("Bjørn Sæther", "TROMSØ"), (Row(rows, "LA1BP").Name, Row(rows, "LA1BP").City));
        Assert.Equal("Norsk Radio Relæ Liga", Row(rows, "LA0HQ").Name);
        Assert.Equal(("Øyvind Ås", "NUUK"), (Row(rows, "LA0CW").Name, Row(rows, "LA0CW").City));
    }

    [Fact]
    public async Task Organisations_schools_and_authorities_are_clubs_named_by_the_organisation()
    {
        var rows = await ReadAsync();

        foreach (var (call, name) in new[]
        {
            ("JW5E", "Svalbardgruppen av NRRL"), ("LA0HQ", "Norsk Radio Relæ Liga"),
            ("LA1A", "Nasjonal kommunikasjonsmyndighet"), ("LA1HIG", "Høgskolen i Gjøvik"),
        })
        {
            var row = Row(rows, call);
            Assert.Equal((name, null, null, true), (row.Name, row.FirstName, row.LastName, row.IsClub));
        }
        Assert.Equal(("9171", "LONGYEARBYEN"), (Row(rows, "JW5E").Postcode, Row(rows, "JW5E").City));
    }

    [Fact]
    public async Task A_person_without_names_takes_the_organisation_and_a_row_without_type_is_a_person()
    {
        var rows = await ReadAsync();

        var soe = Row(rows, "LA1SOE");
        Assert.Equal(("Oladalens Venner", false, new DateOnly(2023, 12, 31)), (soe.Name, soe.IsClub, soe.ExpiresOn));
        var lb3ck = Row(rows, "LB3CK");
        Assert.Equal((null, false, null), (lb3ck.Name, lb3ck.IsClub, lb3ck.City));
    }

    [Fact]
    public async Task Free_text_in_the_expiry_column_is_no_date()
    {
        var la9xia = Row(await ReadAsync(), "LA9XIA");

        Assert.Equal(((DateOnly?)null, "Dublin", (string?)null), (la9xia.ExpiresOn, la9xia.City, la9xia.Postcode));
    }

    [Fact]
    public async Task A_page_without_the_list_or_an_error_answer_fails()
    {
        server.Serve(NkomRegistryProvider.Page, "<a href=\"/liste.xlsx\">"u8.ToArray(), "text/html");
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new NkomRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });

        server.Serve(NkomRegistryProvider.Page, _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in new NkomRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
    }

    [Fact]
    public void Columns_are_found_by_their_header_name_and_the_callsign_must_be_there()
    {
        var row = NkomRegistryFormat.FromHeader("Type;Etternavn;Fornavn;Kallesignal").Holder("Personlig;Hansen;Kari;LA9ZZ")!;

        Assert.Equal(("LA9ZZ", "Kari Hansen"), (row.Callsign, row.Name));
        Assert.Throws<InvalidDataException>(() => NkomRegistryFormat.FromHeader("Navn;Type"));
    }
}
