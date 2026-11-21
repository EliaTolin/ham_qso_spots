using System.Net;
using System.Xml.Linq;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Hungary: real rows of <c>call_sign_book.xml</c> of 21/11/2026 in ISO-8859-2 (<c>Fixtures/nmhh</c>; names and
/// streets of persons and the responsible operators fictitious): a person, three club stations (one without name), a
/// licence under processing, and a row with its empty cells omitted as Excel writes them (<c>ss:Index</c>).
/// </summary>
public sealed class NmhhRegistryProviderTests : IDisposable
{
    private const string Ss = "urn:schemas-microsoft-com:office:spreadsheet";

    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public NmhhRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private async Task<List<RegistryEntry>> ReadAsync()
    {
        server.Serve(NmhhRegistryProvider.Url, File.ReadAllBytes(RegistryFiles.Path("nmhh", "call_sign_book.xml")), "text/xml");
        var rows = new List<RegistryEntry>();
        await foreach (var e in new NmhhRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    private static XDocument Book(string rows) => XDocument.Parse($"""
        <Workbook xmlns="{Ss}" xmlns:ss="{Ss}"><Worksheet ss:Name="Sheet1"><Table>
        <Row><Cell><Data ss:Type="String">Eng.Státusz</Data></Cell><Cell><Data ss:Type="String">Hívójel / Call sign</Data></Cell>
        <Cell><Data ss:Type="String">Felelős kezelő</Data></Cell><Cell><Data ss:Type="String">Név / Name of Licensee</Data></Cell></Row>
        {rows}
        </Table></Worksheet></Workbook>
        """);

    [Fact]
    public async Task Only_issued_licences_are_read()
    {
        var rows = await ReadAsync();

        Assert.Equal(["HA0SP", "HA7KLF", "HG4RUA", "HA2SPY", "HA1ADM"], rows.Select(r => r.Callsign));
        Assert.Equal(NmhhRegistryProvider.Url, Assert.Single(server.Requests).RequestUri);
        Assert.Equal(("nmhh", 1_900), (new NmhhRegistryProvider(http).Id, new NmhhRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task A_person_has_name_city_licence_number_and_validity()
    {
        var ha0sp = (await ReadAsync())[0];

        Assert.Equal(("Szűcs Ödön", "Debrecen", false), (ha0sp.Name, ha0sp.City, ha0sp.IsClub));
        Assert.Equal(("24125-2/2021", new DateOnly(2026, 11, 30)), (ha0sp.RegistryId, ha0sp.ExpiresOn));
        Assert.Equal(((string?)null, (string?)null, (string?)null), (ha0sp.FirstName, ha0sp.Region, ha0sp.Postcode));
    }

    [Fact]
    public async Task A_licence_with_a_responsible_operator_is_a_club()
    {
        var rows = await ReadAsync();

        Assert.Equal(("Jászsági Rádiósok Egyesülete", "Jászberény", true), (rows[1].Name, rows[1].City, rows[1].IsClub));
        Assert.Equal(("Magyar Rádióamatőr Szövetség", true), (rows[2].Name, rows[2].IsClub));
        Assert.Equal(((string?)null, "Tatabánya", true), (rows[3].Name, rows[3].City, rows[3].IsClub));
    }

    [Fact]
    public async Task Cells_after_omitted_ones_are_placed_by_their_index()
    {
        var ha1adm = (await ReadAsync())[4];

        Assert.Equal(("Bőrös Ügyes Tünde", "Győr", false), (ha1adm.Name, ha1adm.City, ha1adm.IsClub));
        Assert.Equal(("2093-2/2022", new DateOnly(2027, 2, 28)), (ha1adm.RegistryId, ha1adm.ExpiresOn));
    }

    [Fact]
    public void Columns_are_found_by_their_header_whatever_their_order_with_index_and_merge_gaps()
    {
        var rows = NmhhRegistryFormat.Licences(Book("""
            <Row><Cell><Data ss:Type="String">Kiadott</Data></Cell><Cell><Data ss:Type="String">HA5AA</Data></Cell>
            <Cell ss:Index="4"><Data ss:Type="String">Kovács Anna</Data></Cell></Row>
            <Row><Cell ss:MergeAcross="1"><Data ss:Type="String">Kiadott</Data></Cell>
            <Cell><Data ss:Type="String">Rádióklub vezető</Data></Cell><Cell><Data ss:Type="String">HA5KDR Klub</Data></Cell></Row>
            <Row><Cell><Data ss:Type="String">Ügyintézés alatt</Data></Cell><Cell><Data ss:Type="String">HA5BB</Data></Cell></Row>
            <Row><Cell><Data ss:Type="String">Kiadott</Data></Cell></Row>
            """)).ToList();

        var aa = Assert.Single(rows);
        Assert.Equal(("HA5AA", "Kovács Anna", false), (aa.Callsign, aa.Name, aa.IsClub));
    }

    [Fact]
    public void A_book_without_callsign_or_status_column_fails() =>
        Assert.Throws<InvalidDataException>(() => NmhhRegistryFormat.Licences(XDocument.Parse($"""
            <Workbook xmlns="{Ss}"><Worksheet><Table><Row><Cell><Data>Név / Name of Licensee</Data></Cell></Row></Table></Worksheet></Workbook>
            """)).ToList());

    [Fact]
    public async Task An_error_answer_fails()
    {
        server.Serve(NmhhRegistryProvider.Url, _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in new NmhhRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
    }
}
