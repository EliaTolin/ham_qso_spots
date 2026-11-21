using System.Globalization;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Chile: <c>Fixtures/subtel/words.tsv</c> holds words with their positions, as the extraction gives them, of
/// rows of the two lists of November 2026 (names fictitious): page 1 is the top of the first page of the Novicio,
/// General and Superior list, 2 and 3 its rows of a glued licence number and of a name running into the region, 4 and
/// 5 rows of the Aspirantes list (a word cut in two, a comuna whose words are not on one exact baseline).
/// <c>page.html</c> is the radio amateur page trimmed to its lists. The PDFs the provider reads are drawn in the test.
/// </summary>
public sealed class SubtelRegistryProviderTests : IDisposable
{
    private static readonly Uri Gral = new("https://www.subtel.gob.cl/wp-content/uploads/2026/11/26_10_LIC_VIGENTES_NOV_GRAL_SUP.pdf");
    private static readonly Uri Aspirantes = new("https://www.subtel.gob.cl/wp-content/uploads/2026/11/26_10_LIC_VIGENTES_ASPIRANTES.pdf");

    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public SubtelRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private static List<RegistryEntry> Recorded(List<string>? rejected = null)
    {
        var pages = File.ReadLines(RegistryFiles.Path("subtel", "words.tsv"))
            .Skip(1)
            .Select(l => l.Split('\t'))
            .GroupBy(f => f[0])
            .Select(p => (IReadOnlyList<PdfWord>)[.. p.Select(f => new PdfWord(f[1], Number(f[2]), Number(f[3]), Number(f[4])))]);
        return [.. SubtelRegistryFormat.Entries(pages, rejected is null ? null : rejected.Add)];
    }

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static RegistryEntry Recorded(string callsign) => Recorded().Single(e => e.Callsign == callsign);

    [Fact]
    public void Every_row_of_the_recorded_pages_is_read()
    {
        var rejected = new List<string>();

        var rows = Recorded(rejected);

        Assert.Equal(
            ["XQ1CY", "CA1ASW", "CA1AZN", "CE1FAA", "CE1IQ", "CE2ROP", "CE2PMO", "CA2PGQ", "CE3HYE", "CE3GBJ",
             "CD1HGT", "CD1LIA", "CD2HCE", "CD2GRK", "CD2MZZ"],
            rows.Select(r => r.Callsign));
        Assert.Empty(rejected);
    }

    [Fact]
    public void A_row_has_licence_name_region_comuna_and_expiry()
    {
        var row = Recorded("CA1ASW");

        Assert.Equal(("23528-8", "NERI VERDI ANNA MARIA"), (row.RegistryId, row.Name));
        Assert.Equal(("Región de Antofagasta", "Antofagasta", new DateOnly(2030, 3, 13)), (row.Region, row.City, row.ExpiresOn));
        Assert.Equal((null, null, false), (row.Postcode, row.Locator, row.IsClub));
    }

    [Fact]
    public void A_callsign_written_with_a_space_is_one_word() =>
        Assert.Equal(("8065-9", "2034-6"), (Recorded("XQ1CY").RegistryId, Recorded("CE1IQ").RegistryId));

    [Fact]
    public void A_licence_number_glued_to_the_callsign_is_split() =>
        Assert.Equal(("3971837-5", "MARINO GRECO ELENA SOFIA"), (Recorded("CE2PMO").RegistryId, Recorded("CE2PMO").Name));

    [Fact]
    public void A_name_that_runs_up_to_the_region_stays_in_its_column()
    {
        var row = Recorded("CE3GBJ");

        Assert.Equal("RINALDI CARUSO ENZO ALDO RENATO GINO DINO ELIO", row.Name);
        Assert.Equal(("Región Metropolitana de Santiago", "Buin", new DateOnly(2027, 1, 14)), (row.Region, row.City, row.ExpiresOn));
    }

    [Fact]
    public void A_word_cut_by_the_extraction_is_joined_and_words_stay_in_order()
    {
        Assert.Equal(("Región de Antofagasta", "Calama"), (Recorded("CD1HGT").Region, Recorded("CD1HGT").City));
        Assert.Equal(("Monte Patria", new DateOnly(2028, 11, 24)), (Recorded("CD2GRK").City, Recorded("CD2GRK").ExpiresOn));
    }

    [Fact]
    public void The_lists_in_force_are_the_links_named_lic_vigentes()
    {
        var html = File.ReadAllText(RegistryFiles.Path("subtel", "page.html"));

        Assert.Equal([Gral, Aspirantes], SubtelRegistryFormat.ListLinks(html, SubtelRegistryProvider.Page));
    }

    [Fact]
    public void A_relative_or_repeated_link_is_made_absolute_once()
    {
        const string html = """
            <a href="/wp-content/uploads/2026/12/26_11_LIC_VIGENTES_ASPIRANTES.pdf">a</a>
            <a href='/wp-content/uploads/2026/12/26_11_LIC_VIGENTES_ASPIRANTES.pdf'>again</a>
            <a href="/wp-content/uploads/2026/12/26_11_REPETIDORAS_VIGENTES.pdf">r</a>
            """;

        Assert.Equal(
            [new Uri("https://www.subtel.gob.cl/wp-content/uploads/2026/12/26_11_LIC_VIGENTES_ASPIRANTES.pdf")],
            SubtelRegistryFormat.ListLinks(html, SubtelRegistryProvider.Page));
    }

    [Fact]
    public async Task A_page_linking_only_one_of_the_two_lists_fails_instead_of_deleting_the_other_lists_holders()
    {
        server.Serve(SubtelRegistryProvider.Page, System.Text.Encoding.UTF8.GetBytes(
            "<a href=\"/wp-content/uploads/2026/12/26_11_LIC_VIGENTES_ASPIRANTES.pdf\">a</a>"), "text/html");

        var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new SubtelRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
        Assert.Equal("1 LIC_VIGENTES lists linked from the SUBTEL page, 2 expected", e.Message);
    }

    [Fact]
    public async Task The_provider_reads_every_list_linked_from_the_page()
    {
        server.Serve(SubtelRegistryProvider.Page, File.ReadAllBytes(RegistryFiles.Path("subtel", "page.html")), "text/html");
        server.Serve(Gral, Pdf(("8065-9", "XQ1 CY", "ROSSI BIANCHI MARIO", "Region de Antofagasta", "Antofagasta", "31/05/2028"),
            ("23528-8", "CA1ASW", "NERI VERDI ANNA", "Region de Antofagasta", "Antofagasta", "13/03/2030")), "application/pdf");
        server.Serve(Aspirantes, Pdf(("907593-3", "CD1HGT", "ESPOSITO ROMANO TERESA", "Region del Maule", "San Javier", "26/09/2030")),
            "application/pdf");

        var rows = new List<RegistryEntry>();
        await foreach (var e in new SubtelRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);

        Assert.Equal(["XQ1CY", "CA1ASW", "CD1HGT"], rows.Select(r => r.Callsign));
        Assert.Equal(("907593-3", "ESPOSITO ROMANO TERESA", "Region del Maule", "San Javier", new DateOnly(2030, 9, 26)),
            (rows[2].RegistryId, rows[2].Name, rows[2].Region, rows[2].City, rows[2].ExpiresOn));
        Assert.Equal([SubtelRegistryProvider.Page, Gral, Aspirantes], server.Requests.Select(r => r.RequestUri));
        Assert.Equal(("subtel", 7_200), (new SubtelRegistryProvider(http).Id, new SubtelRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task A_page_without_lists_fails()
    {
        server.Serve(SubtelRegistryProvider.Page, "<html><body>en mantención</body></html>"u8.ToArray(), "text/html");

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in new SubtelRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
    }

    /// <summary>
    /// A page of the list: the header, then one row per licence at the columns of the real list (5.4 pt), the expiry
    /// a little lower than the other cells as in the November list, and the footer.
    /// </summary>
    private static byte[] Pdf(params (string Licence, string Call, string Name, string Region, string Comuna, string Expires)[] rows)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(612, 1008);
        page.AddText("LISTADO OFICIAL DE LICENCIAS VIGENTES DE RADIOAFICIONADOS", 8.4, new PdfPoint(194, 977), font);
        page.AddText("Licencia", 5.4, new PdfPoint(21.5, 921), font);
        page.AddText("Senal Distintiva", 5.4, new PdfPoint(49, 921), font);
        page.AddText("Nombre", 5.4, new PdfPoint(188, 921), font);
        var y = 912.8;
        foreach (var row in rows)
        {
            page.AddText(row.Licence, 5.4, new PdfPoint(20.1, y), font);
            page.AddText(row.Call, 5.4, new PdfPoint(46.6, y), font);
            page.AddText(row.Name, 5.4, new PdfPoint(91.1, y), font);
            page.AddText(row.Region, 5.4, new PdfPoint(306.2, y), font);
            page.AddText(row.Comuna, 5.4, new PdfPoint(461.4, y), font);
            page.AddText(row.Expires, 5.4, new PdfPoint(534.4, y - 1.8), font);
            y -= 10.2;
        }
        page.AddText("Fuente: Sistema de Gestion de Autorizaciones (SIGA) 1 / 1", 5.4, new PdfPoint(17.6, 26), font);
        return builder.Build();
    }
}
