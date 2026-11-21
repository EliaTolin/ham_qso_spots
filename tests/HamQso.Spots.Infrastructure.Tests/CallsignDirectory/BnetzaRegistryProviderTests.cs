using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Germany: <c>Fixtures/bnetza/lines.txt</c> is text of the Rufzeichenliste of 16/11/2026 as the columns read
/// it (titles of the lists, page footers, entries over several lines), with fictitious names and streets; the PDF the
/// provider reads is drawn in the test with the list's three columns.
/// </summary>
public sealed class BnetzaRegistryProviderTests : IDisposable
{
    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public BnetzaRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private static List<RegistryEntry> Recorded(List<string>? rejected = null) =>
        [.. BnetzaRegistryFormat.Entries(File.ReadLines(RegistryFiles.Path("bnetza", "lines.txt")), rejected is null ? null : rejected.Add)];

    private static RegistryEntry Recorded(string callsign) => Recorded().First(e => e.Callsign == callsign);

    [Fact]
    public void Every_list_but_relays_and_beacons_is_read_in_order()
    {
        var rejected = new List<string>();

        var rows = Recorded(rejected);

        Assert.Equal(
            ["DA1AA", "DA1AC", "DA1AP", "DA1DX", "DA1FZ", "DB6JD", "DK5KK", "DO1GRA", "DN9TIL", "DN1AA", "DA0A",
             "DL650ULM", "DL650ULM", "DA5UI"],
            rows.Select(r => r.Callsign));
        Assert.Empty(rejected);
    }

    [Fact]
    public void A_person_has_name_class_postcode_and_town_but_no_street()
    {
        var da1aa = Recorded("DA1AA");

        Assert.Equal(("Max Mustermann", "38124", "Braunschweig"), (da1aa.Name, da1aa.Postcode, da1aa.City));
        Assert.Equal(("A", false, null), (da1aa.Extra!["class"], da1aa.IsClub, da1aa.Locator));
        Assert.DoesNotContain(
            Recorded(),
            e => new[] { e.Name, e.City, e.Postcode, e.Region }.Any(v => v?.Contains("str", StringComparison.OrdinalIgnoreCase) == true));
    }

    [Fact]
    public void A_holder_who_objected_has_only_the_name() =>
        Assert.Equal(("Erika Beispiel", null, null), (Recorded("DA1AC").Name, Recorded("DA1AC").City, Recorded("DA1AC").Postcode));

    [Fact]
    public void A_word_cut_at_the_end_of_a_line_is_joined_back()
    {
        Assert.Equal("Barchfeld-Immelborn", Recorded("DA1AP").City);
        Assert.Equal(("Ulrike Muster", "Heilbronn"), (Recorded("DA1FZ").Name, Recorded("DA1FZ").City));
    }

    [Fact]
    public void A_name_followed_by_a_comma_ends_there() =>
        Assert.Equal(("Bernd Test", "47652", "Weeze"), (Recorded("DA1DX").Name, Recorded("DA1DX").Postcode, Recorded("DA1DX").City));

    [Fact]
    public void A_street_without_number_still_gives_the_town_and_a_foreign_address_none()
    {
        Assert.Equal(("45355", "Essen"), (Recorded("DK5KK").Postcode, Recorded("DK5KK").City));
        Assert.Equal(("Karl Fremd", null, null), (Recorded("DB6JD").Name, Recorded("DB6JD").Postcode, Recorded("DB6JD").City));
    }

    [Fact]
    public void The_place_kept_is_the_station_site_after_the_home_address()
    {
        var ulm = Recorded().Where(e => e.Callsign == "DL650ULM").ToList();

        Assert.Equal(["Blaustein", "Ulm"], ulm.Select(e => e.City));
        Assert.Equal(("Freiburg im Breisgau", "Saarbrücken"), (Recorded("DO1GRA").City, Recorded("DN9TIL").City));
    }

    [Fact]
    public void A_locator_written_as_an_address_part_is_kept() =>
        Assert.Equal(("JN68RV", "St. Oswald", "94568"), (Recorded("DA5UI").Locator, Recorded("DA5UI").City, Recorded("DA5UI").Postcode));

    [Fact]
    public void Club_stations_are_lists_3_and_4_and_the_class_is_kept()
    {
        var rows = Recorded();

        Assert.Equal(["DA0A", "DL650ULM", "DL650ULM"], rows.Where(r => r.IsClub).Select(r => r.Callsign));
        Assert.Equal(("E", "N", "A"), (Recorded("DO1GRA").Extra!["class"], Recorded("DN9TIL").Extra!["class"], Recorded("DN1AA").Extra!["class"]));
    }

    [Theory]
    [InlineData("Seite 12")]
    [InlineData("212, 38124 Braunschweig")]
    [InlineData("DA1AA, X, Max Mustermann")]
    [InlineData("DA1AA, A,")]
    public void Text_that_is_not_an_entry_is_none(string text) => Assert.Null(BnetzaRegistryFormat.Entry(1, text));

    [Fact]
    public void A_name_glued_to_its_address_is_not_kept_so_a_street_never_becomes_a_name()
    {
        var row = BnetzaRegistryFormat.Entry(1, "DA1AA, A, Max Mustermann,Feldweg 3,38124 Braunschweig")!;

        Assert.Equal(("DA1AA", null), (row.Callsign, row.Name));
        Assert.Equal("Max Mustermann", BnetzaRegistryFormat.Entry(1, "DA1AA, A, Max Mustermann")!.Name);
    }

    [Fact]
    public void The_columns_of_a_page_are_read_one_after_the_other_top_to_bottom()
    {
        PdfWord W(string text, double left, double baseline) => new(text, left, left + (4 * text.Length), baseline);
        var page = new List<PdfWord>();
        foreach (var (left, prefix) in new[] { (383.0, "DC"), (71.0, "DA"), (227.0, "DB") })
        {
            for (var i = 0; i < 3; i++)
            {
                page.Add(W($"{prefix}1A{(char)('A' + i)},", left, 783 - (24 * i)));
                page.Add(W("A,", left + 30, 783 - (24 * i)));
                page.Add(W("Name;", left + 40, 783 - (24 * i)));
                page.Add(W($"{12345 + i}", left, 773 - (24 * i)));
                page.Add(W("Ort", left + 30, 773.4 - (24 * i)));
            }
        }
        page.Add(W("Seite", 500, 38));
        page.Add(W("1", 523, 38));

        var lines = BnetzaRegistryFormat.ColumnLines(page).ToList();

        Assert.Equal(19, lines.Count);
        Assert.Equal(["DA1AA, A, Name;", "12345 Ort", "DA1AB, A, Name;"], lines[..3]);
        Assert.Equal(("DB1AA, A, Name;", "DC1AA, A, Name;", "Seite 1"), (lines[6], lines[12], lines[^1]));
    }

    [Fact]
    public async Task The_provider_reads_the_list_from_the_pdf()
    {
        server.Serve(BnetzaRegistryProvider.Url, Pdf(), "application/pdf");

        var rows = new List<RegistryEntry>();
        await foreach (var e in new BnetzaRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);

        Assert.Equal(["DA1AA", "DA1AB", "DA1AC", "DA1BA", "DA1BB", "DA1BC", "DA1CA"], rows.Select(r => r.Callsign));
        Assert.Equal(("Ute Klein", "80331", "Muenchen"), (rows[6].Name, rows[6].Postcode, rows[6].City));
        Assert.Equal(("Max Mustermann", "38124", "Braunschweig"), (rows[0].Name, rows[0].Postcode, rows[0].City));
        Assert.Equal(("Eva Probe", "Bad Soden-Salmuenster"), (rows[4].Name, rows[4].City));
        Assert.Equal(BnetzaRegistryProvider.Url, Assert.Single(server.Requests).RequestUri);
        Assert.Equal(("bnetza", 41_000), (new BnetzaRegistryProvider(http).Id, new BnetzaRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task An_error_answer_fails()
    {
        server.Serve(BnetzaRegistryProvider.Url, _ => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var _ in new BnetzaRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) { }
        });
    }

    /// <summary>
    /// A title page and a page of three columns of entries at the list's positions (A4, 8 pt), entries over one to
    /// three lines, one cut by a hyphen, the last column with a single entry as at the end of a list; the title page
    /// has the preamble text before the first list.
    /// </summary>
    private static byte[] Pdf()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var title = builder.AddPage(PageSize.A4);
        title.AddText("Verzeichnis der zugeteilten", 20, new PdfPoint(85, 477), font);
        title.AddText("1 Liste der personengebundenen Rufzeichen", 11, new PdfPoint(71, 300), font);
        var page = builder.AddPage(PageSize.A4);
        string[][] columns =
        [
            ["DA1AA, A, Max Mustermann; Lindenstr.", "212, 38124 Braunschweig", "DA1AB, A, Erika Beispiel",
             "DA1AC, A, Hans Probe; Gartenweg 1,", "36456 Barchfeld"],
            ["DA1BA, A, Karl Test; Ringstr. 3,", "10115 Berlin", "DA1BB, E, Eva Probe; Am Hang 2,", "63628 Bad Soden-",
             "Salmuenster", "DA1BC, N, Otto Neu"],
            ["DA1CA, A, Ute Klein; Weg 4, 80331", "Muenchen"],
        ];
        double[] lefts = [70.9, 226.8, 382.7];
        for (var c = 0; c < columns.Length; c++)
        {
            var y = 783.0;
            foreach (var line in columns[c])
            {
                page.AddText(line, 8, new PdfPoint(lefts[c], y), font);
                y -= 10;
            }
        }
        page.AddText("Seite 1", 8, new PdfPoint(500, 38), font);
        return builder.Build();
    }
}
