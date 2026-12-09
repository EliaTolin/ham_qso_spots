using System.Net;
using HamQso.Spots.Domain.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory;
using HamQso.Spots.Infrastructure.CallsignDirectory.Registries;

namespace HamQso.Spots.Infrastructure.Tests.CallsignDirectory;

/// <summary>
/// F154, Japan: real rows of the MIC list API of 21/11/2026 (<c>Fixtures/mic</c>, data of 20/11/2026) on three pages
/// whose total says 20,006: two satellite clubs without a place, persons (masked names) in 北海道, 東京都, 京都府 and
/// 茨城県, a club in 大阪府, a club whose name holds a ＊, a person masked with a dash.
/// </summary>
public sealed class MicRegistryProviderTests : IDisposable
{
    private readonly FakeRegistryServer server = new();
    private readonly HttpClient http;

    public MicRegistryProviderTests()
    {
        http = new HttpClient(server);
        CallsignRegistryProvider.ConfigureClient(http);
    }

    public void Dispose() => http.Dispose();

    private MicRegistryProvider Provider() => new(http) { PagePause = TimeSpan.Zero, BusyPause = TimeSpan.Zero };

    private static byte[] Fixture(string name) => File.ReadAllBytes(RegistryFiles.Path("mic", name));

    private void ServePages()
    {
        server.Serve(MicRegistryProvider.PageUrl(1), Fixture("list_1.json"), "application/json");
        server.Serve(MicRegistryProvider.PageUrl(10_001), Fixture("list_2.json"), "application/json");
        server.Serve(MicRegistryProvider.PageUrl(20_001), Fixture("list_3.json"), "application/json");
    }

    private async Task<List<RegistryEntry>> ReadAsync(MicRegistryProvider? provider = null)
    {
        var rows = new List<RegistryEntry>();
        await foreach (var e in (provider ?? Provider()).ReadAsync(TestContext.Current.CancellationToken)) rows.Add(e);
        return rows;
    }

    [Fact]
    public async Task Every_page_is_read_from_start_1_by_10000_until_the_total()
    {
        ServePages();

        var rows = await ReadAsync();

        Assert.Equal(
            ["JS1YSD", "8J1JCS", "JF8DTR", "7K4LJY", "JH3FYB", "JL3ZHL", "JH1CUG", "JL3ZBS", "JI2ZZX"],
            rows.Select(r => r.Callsign));
        Assert.Equal(
            [MicRegistryProvider.PageUrl(1), MicRegistryProvider.PageUrl(10_001), MicRegistryProvider.PageUrl(20_001)],
            server.Requests.Select(r => r.RequestUri));
        Assert.Equal(
            "https://www.tele.soumu.go.jp/musen/list?ST=1&OW=AT&OF=2&DA=0&DC=3&SC=10001",
            MicRegistryProvider.PageUrl(10_001).AbsoluteUri);
    }

    [Fact]
    public async Task Requests_carry_a_generic_browser_user_agent_that_says_nothing_of_hamqso()
    {
        ServePages();

        await ReadAsync();

        var agent = server.Requests[0].Headers.UserAgent.ToString();
        Assert.Equal(HamQso.Spots.Infrastructure.Http.OutboundHttp.GenericUserAgent, agent);
        Assert.DoesNotContain("HamQSO", agent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IU4VRB", agent, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(("mic", 180_000), (Provider().Id, Provider().MinimumEntries));
    }

    [Fact]
    public async Task A_masked_person_has_no_name_and_is_not_a_club()
    {
        ServePages();

        var rows = (await ReadAsync()).ToDictionary(r => r.Callsign);

        Assert.Equal((null, false), (rows["JF8DTR"].Name, rows["JF8DTR"].IsClub));
        Assert.Equal((null, false), (rows["JI2ZZX"].Name, rows["JI2ZZX"].IsClub));
        Assert.Equal(("北海道", "札幌市中央区"), (rows["JF8DTR"].Region, rows["JF8DTR"].City));
        Assert.Equal((null, null, null), (rows["JF8DTR"].RegistryId, rows["JF8DTR"].ExpiresOn, rows["JF8DTR"].Locator));
    }

    [Fact]
    public async Task A_named_holder_is_a_club_with_its_name()
    {
        ServePages();

        var rows = (await ReadAsync()).ToDictionary(r => r.Callsign);

        Assert.Equal(("青山学院大学坂本研究室", true, null, null), (rows["JS1YSD"].Name, rows["JS1YSD"].IsClub, rows["JS1YSD"].Region, rows["JS1YSD"].City));
        Assert.Equal(("Ｄ＊ＳＴＡＲ　ＮＥＴＷＯＲＫ", true), (rows["JL3ZBS"].Name, rows["JL3ZBS"].IsClub));
        Assert.Equal(("大阪府", "大阪市都島区"), (rows["JL3ZHL"].Region, rows["JL3ZHL"].City));
    }

    [Theory]
    [InlineData("東京都千代田区", "東京都", "千代田区")]
    [InlineData("北海道札幌市中央区", "北海道", "札幌市中央区")]
    [InlineData("京都府京都市北区", "京都府", "京都市北区")]
    [InlineData("大阪府大阪市都島区", "大阪府", "大阪市都島区")]
    [InlineData("茨城県古河市", "茨城県", "古河市")]
    [InlineData("神奈川県横浜市中区", "神奈川県", "横浜市中区")]
    [InlineData("千葉県印旛郡酒々井町", "千葉県", "印旛郡酒々井町")]
    [InlineData(" ", null, null)]
    public void The_location_is_split_into_prefecture_and_city(string location, string? region, string? city) =>
        Assert.Equal((region, city), MicRegistryFormat.Place(location));

    [Fact]
    public void The_callsign_is_in_the_last_brackets_and_the_corporate_number_is_not_in_the_name()
    {
        var club = MicRegistryFormat.Station("北海道広域移動通信ネットワーク（ゆゆてつハムクラブ）（JR8YQN）", "北海道札幌市")!;
        var company = MicRegistryFormat.Station("総務無線株式会社 法人番号1000000000002（JA1ZZZ）", "東京都千代田区")!;

        Assert.Equal(("JR8YQN", "北海道広域移動通信ネットワーク（ゆゆてつハムクラブ）"), (club.Callsign, club.Name));
        Assert.Equal(("JA1ZZZ", "総務無線株式会社"), (company.Callsign, company.Name));
        Assert.Null(MicRegistryFormat.Station("＊＊＊＊＊", "東京都千代田区"));
    }

    [Fact]
    public async Task A_busy_answer_is_asked_again_after_a_pause()
    {
        ServePages();
        var calls = 0;
        server.Serve(MicRegistryProvider.PageUrl(10_001), _ => ++calls < 3
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Fixture("list_2.json")) });

        var rows = await ReadAsync();

        Assert.Equal(9, rows.Count);
        Assert.Equal(5, server.Requests.Count);
    }

    [Fact]
    public async Task A_server_busy_for_good_fails_after_the_retries()
    {
        server.Serve(MicRegistryProvider.PageUrl(1), _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAsync());

        Assert.Equal(4, server.Requests.Count);
    }

    [Fact]
    public async Task An_error_answer_fails()
    {
        server.Serve(MicRegistryProvider.PageUrl(1), _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new ByteArrayContent(Fixture("error.json")),
        });
        await Assert.ThrowsAsync<HttpRequestException>(() => ReadAsync());

        server.Serve(MicRegistryProvider.PageUrl(1), Fixture("error.json"), "application/json");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync());
        Assert.Contains("EQ00008", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_page_before_the_total_or_an_html_page_fails()
    {
        ServePages();
        server.Serve(MicRegistryProvider.PageUrl(10_001), """{"musen":[],"musenInformation":{"totalCount":"20006","lastUpdateDate":"2026-11-20"}}"""u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync());

        server.Serve(MicRegistryProvider.PageUrl(1), "<!doctype html><html></html>"u8.ToArray(), "text/html");
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync());
    }
}
