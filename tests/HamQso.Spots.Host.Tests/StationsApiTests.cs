using HamQso.Spots.Application.Ports;
using System.Net;
using System.Text.Json;
using HamQso.Spots.Application.StationSources;
using HamQso.Spots.Domain.StationSources;
using Microsoft.Extensions.DependencyInjection;

namespace HamQso.Spots.Host.Tests;

/// <summary>F257: GET /v1/stations on the real Host (see <see cref="TestHost"/>).</summary>
public sealed class StationsApiTests : IDisposable
{
    private readonly TestHost host = new();
    private readonly DateTimeOffset now = DateTimeOffset.UtcNow;

    public void Dispose() => host.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpResponseMessage> Get(string query, string? token = TestHost.ValidToken) =>
        host.Client(token: token).GetAsync(new Uri("/v1/stations" + query, UriKind.Relative), Ct);

    private static async Task<JsonDocument> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

    [Theory]
    [InlineData(null)]
    [InlineData("forged.token")]
    public async Task Without_a_valid_Supabase_token_it_is_a_401(string? token)
    {
        using var response = await Get("?call=IU4VRB", token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(TestHost.AnonymousToken, "account_required")]
    [InlineData(TestHost.ReaderToken, "not_allowed")]
    public async Task Only_users_with_an_account_get_the_data(string token, string error)
    {
        using var response = await Get("?call=IU4VRB", token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var body = await Json(response);
        Assert.Equal(error, body.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?call=")]
    [InlineData("?call=NOTACALL")]
    [InlineData("?call=ABCDEFGHIJ%2FK1ABC%2FMMMMM")]
    public async Task An_empty_long_or_strange_callsign_is_a_400(string query)
    {
        using var response = await Get(query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = await Json(response);
        Assert.Equal("invalid_callsign", body.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task An_unknown_callsign_is_a_200_with_every_field_null()
    {
        using var response = await Get("?call=k1abc");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = await Json(response);
        var root = body.RootElement;
        Assert.Equal("K1ABC", root.GetProperty("callsign").GetString());
        foreach (var field in new[] { "lotw", "psk", "pota" }) Assert.Equal(JsonValueKind.Null, root.GetProperty(field).ValueKind);
        Assert.False(root.GetProperty("eqsl_ag").GetBoolean());
        Assert.True(root.GetProperty("pota_pending").GetBoolean());
    }

    /// <summary>B701: the browser kept the answer without the name for an hour, so asking again never got the name.</summary>
    [Fact]
    public async Task While_the_POTA_profile_is_on_its_way_the_browser_must_not_keep_the_answer()
    {
        using var response = await Get("?call=K1ABC");

        using var body = await Json(response);
        Assert.True(body.RootElement.GetProperty("pota_pending").GetBoolean());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task With_nothing_on_its_way_the_browser_keeps_the_answer_for_an_hour()
    {
        var stations = (FakeStationStore)host.Services.GetRequiredService<IStationSourceStore>();
        stations.Pota.Add(new PotaProfile("K1ABC", true, now) { Name = "Ann" });

        using var response = await Get("?call=K1ABC");

        using var body = await Json(response);
        Assert.False(body.RootElement.GetProperty("pota_pending").GetBoolean());
        Assert.Equal("max-age=3600, private", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task LoTW_eQSL_and_POTA_from_the_base_callsign_PSKReporter_only_from_the_full_one()
    {
        var stations = (FakeStationStore)host.Services.GetRequiredService<Application.Ports.IStationSourceStore>();
        stations.Lotw.Add(new LotwUser("IU4VRB", new DateTimeOffset(2026, 12, 7, 15, 21, 3, TimeSpan.Zero)));
        stations.EqslAg.Add("IU4VRB");
        stations.Psk.Add(new PskLocator("IU4VRB", "JN54QI", now));
        stations.Psk.Add(new PskLocator("EA8/IU4VRB/P", "IL18QI", now.AddDays(-29)));
        stations.Pota.Add(new PotaProfile("IU4VRB", true, now) { Name = "Elia", Qth = "Modena", LastUploadAt = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), Activations = 3, Parks = 2, HunterParks = 40 });

        using var response = await Get("?call=EA8%2FIU4VRB%2FP");

        using var body = await Json(response);
        var root = body.RootElement;
        Assert.Equal("EA8/IU4VRB/P", root.GetProperty("callsign").GetString());
        Assert.Equal("2026-12-07T15:21:03Z", root.GetProperty("lotw").GetProperty("last_upload_at").GetString());
        Assert.True(root.GetProperty("eqsl_ag").GetBoolean());
        Assert.Equal("IL18QI", root.GetProperty("psk").GetProperty("locator").GetString());
        var pota = root.GetProperty("pota");
        Assert.Equal(("Elia", "Modena", "2026-12-01T08:00:00Z"), (pota.GetProperty("name").GetString(), pota.GetProperty("qth").GetString(), pota.GetProperty("last_upload_at").GetString()));
        Assert.Equal((3, 2, 40), (pota.GetProperty("activations").GetInt32(), pota.GetProperty("parks").GetInt32(), pota.GetProperty("hunter_parks").GetInt32()));
        Assert.False(root.GetProperty("pota_pending").GetBoolean());
    }

    [Fact]
    public async Task A_missing_POTA_profile_is_queued_once()
    {
        using (await Get("?call=K4SWL")) { }
        using (await Get("?call=K4SWL%2FP")) { }

        Assert.Equal(1, host.Services.GetRequiredService<PotaQueue>().Count);
    }

    [Fact]
    public async Task More_than_120_lookups_a_minute_is_a_429_with_Retry_After()
    {
        var limiter = host.Services.GetRequiredService<StationLookupLimiter>();
        for (var i = 0; i < 120; i++) Assert.Null(limiter.TryAcquire(TestHost.UserId));

        using var response = await Get("?call=IU4VRB");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task The_callsign_looked_up_never_ends_in_the_log()
    {
        using (await Get("?call=IU4VRB")) { }

        Assert.Contains(host.Logs.Lines, l => l.Contains($"Stations {TestHost.UserId} 200 in", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, l => l.Contains("IU4VRB", StringComparison.Ordinal));
    }
}
