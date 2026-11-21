using System.Net;
using System.Text;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Finland: the real Traficom page of 21/11/2026 trimmed to its form (<c>Fixtures/traficom</c>, the grid cut to
/// two rows) and real rows of the file its download button answers: valid callsigns and masked ones in the waiting
/// period.
/// </summary>
public sealed class TraficomRegistryProviderTests : IDisposable
{
    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public TraficomRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private static string Page => File.ReadAllText(RegistryFiles.Path("traficom", "AmateurLicenses.html"));

    private void ServeSite(string page)
    {
        server.Serve(TraficomRegistryProvider.Url, request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var html = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page, Encoding.UTF8, "text/html") };
                html.Headers.Add("Set-Cookie", "VISASessionID=rhtu2j1t1zr5dlrwinjhe1ri; path=/; secure; HttpOnly; SameSite=Lax");
                html.Headers.Add("Set-Cookie", "BIGipServerpool=!5/qh9DzZ+VUN94a==; path=/; Httponly; Secure; SameSite=None");
                return html;
            }
            var file = new ByteArrayContent(File.ReadAllBytes(RegistryFiles.Path("traficom", "Amatooritunnukset.txt")));
            file.Headers.ContentType = new("text/plain") { CharSet = "Windows-1252" };
            file.Headers.ContentDisposition = new("attachment") { FileName = "Amatooritunnukset.txt" };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = file };
        });
    }

    private async Task<List<RegistryEntry>> ReadAsync()
    {
        var rows = new List<RegistryEntry>();
        await foreach (var e in new TraficomRegistryProvider(http).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    [Fact]
    public async Task Only_the_valid_callsigns_of_the_downloaded_file_are_read()
    {
        ServeSite(Page);

        var rows = await ReadAsync();

        Assert.Equal(["OG0C", "OG0D", "OG0J", "OG0M", "OH0A", "OH0AA", "OH0AM", "OH0AP"], rows.Select(r => r.Callsign));
        Assert.All(rows, r => Assert.Equal((null, null, null), (r.Name, r.RegistryId, r.ExpiresOn)));
        Assert.Equal(("traficom", 4_300), (new TraficomRegistryProvider(http).Id, new TraficomRegistryProvider(http).MinimumEntries));
    }

    [Fact]
    public async Task The_page_is_read_then_its_hidden_fields_and_the_button_are_posted_back_with_its_cookies()
    {
        ServeSite(Page);

        await ReadAsync();

        Assert.Equal([HttpMethod.Get, HttpMethod.Post], server.Requests.Select(r => r.Method));
        var post = server.Requests[1];
        Assert.Equal(TraficomRegistryProvider.Url, post.RequestUri);
        Assert.Equal(
            "VISASessionID=rhtu2j1t1zr5dlrwinjhe1ri; BIGipServerpool=!5/qh9DzZ+VUN94a==",
            string.Join("; ", post.Headers.GetValues("Cookie")));
        var form = Form(server.Bodies[1]!);
        Assert.Equal(
            ["MainScriptManager_HiddenField", "__VIEWSTATE", "__VIEWSTATEGENERATOR", "__VIEWSTATEENCRYPTED",
             "TelerikColumnsComboBox_ClientState", "ButtonDownload"],
            form.Select(f => f.Key));
        Assert.StartsWith("aB+trIKHK8v0URDnZuZww2SK", form[1].Value, StringComparison.Ordinal);
        Assert.Equal(("388C86F3", "Download as text file"), (form[2].Value, form[5].Value));
    }

    [Fact]
    public void Attributes_in_any_order_are_html_decoded_and_the_action_is_resolved()
    {
        const string html = """
            <form id="f" action="/Forms/Other.aspx?a=1&amp;b=2" method="post">
            <input value="x&#43;y" type="hidden" name="__VIEWSTATE" />
            <input type='hidden' name='__EVENTVALIDATION' value='ev' />
            <input type="submit" name="SearchButton" value="" />
            <input name="Download$Button" type="submit" value="Lataa" />
            </form>
            """;

        var (action, fields) = TraficomRegistryFormat.DownloadForm(html, TraficomRegistryProvider.Url);

        Assert.Equal("https://eservices.traficom.fi/Forms/Other.aspx?a=1&b=2", action.AbsoluteUri);
        Assert.Equal(
            [new("__VIEWSTATE", "x+y"), new("__EVENTVALIDATION", "ev"), new KeyValuePair<string, string>("Download$Button", "Lataa")],
            fields);
    }

    [Theory]
    [InlineData("<html><body><h1>Palvelukatko</h1><p>Service break</p></body></html>")]
    [InlineData("<form action=\"x\"><input type=\"hidden\" name=\"__VIEWSTATE\" value=\"v\" /></form>")]
    [InlineData("<form action=\"x\"><input type=\"submit\" name=\"ButtonDownload\" value=\"Download\" /></form>")]
    public void A_page_without_the_download_form_fails_clearly(string html)
    {
        var error = Assert.Throws<InvalidDataException>(() => TraficomRegistryFormat.DownloadForm(html, TraficomRegistryProvider.Url));

        Assert.Contains("no form with __VIEWSTATE and a download button", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_without_the_form_fails_before_posting()
    {
        ServeSite("<html><body>Service break</body></html>");

        await Assert.ThrowsAsync<InvalidDataException>(ReadAsync);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_download_answered_with_a_page_fails()
    {
        server.Serve(TraficomRegistryProvider.Url, _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Page, Encoding.UTF8, "text/html"),
        });

        var error = await Assert.ThrowsAsync<InvalidDataException>(ReadAsync);
        Assert.Contains("not the call sign file", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OH2BH\tVOIMASSA\t", "OH2BH")]
    [InlineData("OH2BH\tVOIMASSA", "OH2BH")]
    [InlineData("OH*AAC\tKARENSSI\t", null)]
    [InlineData("OH2BH", null)]
    [InlineData("\tVOIMASSA\t", null)]
    [InlineData("", null)]
    public void Only_a_valid_row_is_a_licence(string line, string? callsign) =>
        Assert.Equal(callsign, TraficomRegistryFormat.Licence(line)?.Callsign);

    [Fact]
    public void Only_the_name_and_value_of_each_cookie_are_sent_back()
    {
        Assert.Equal("a=1; b=2", TraficomRegistryFormat.Cookies(["a=1; path=/; secure", "b=2", "broken"]));
        Assert.Null(TraficomRegistryFormat.Cookies([]));
    }

    private static List<KeyValuePair<string, string>> Form(string body) =>
        body.Split('&').Select(p => p.Split('=', 2)).Select(p => new KeyValuePair<string, string>(
            Uri.UnescapeDataString(p[0].Replace('+', ' ')), Uri.UnescapeDataString(p[1].Replace('+', ' ')))).ToList();
}
