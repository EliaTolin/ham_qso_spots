using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HamQso.Spots.Application.Ports;
using HamQso.Spots.Application.Protection;
using HamQso.Spots.Application.PskReporter;
using HamQso.Spots.Domain.Protection;
using Microsoft.Extensions.DependencyInjection;

namespace HamQso.Spots.Host.Tests;

/// <summary>GET /v1/psk/{callsign} (F346) on the real Host, the PSK Reporter feed faked.</summary>
public sealed class PskApiTests : IDisposable
{
    private readonly TestHost host = new();

    public PskApiTests()
    {
        host.Settings["PskReporter:Heartbeat"] = "00:00:00.300";
        host.Settings["PskReporter:MaxStreamDuration"] = "00:00:03";
    }

    public void Dispose() => host.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PskHearings Hearings => host.Services.GetRequiredService<PskHearings>();

    private Task<SseClient> Open(string callsign, string? token = TestHost.ValidToken, string? origin = null) =>
        SseClient.OpenAsync(host, $"/v1/psk/{callsign}", token, origin);

    private static async Task<string?> ErrorOf(SseClient stream) =>
        JsonElement.Parse(await stream.Response.Content.ReadAsStringAsync(Ct)).GetProperty("error").GetString();

    private async Task Protect(string callsign)
    {
        host.Protected.Callsigns.Add(callsign);
        await host.Services.GetRequiredService<ProtectedCallsignRegistry>().RefreshAsync(Ct);
    }

    private void Hear(string receivedAt, string receiver, string? locator, int? snr, string heardAt, string sender = "IU2DEMO")
    {
        var at = DateTimeOffset.Parse(receivedAt, System.Globalization.CultureInfo.InvariantCulture);
        host.PskClock.SetUtcNow(at);
        Hearings.Offer(new PskReport(sender, receiver, locator, "20m", 14075.12, "FT8", snr, DateTimeOffset.Parse(heardAt, System.Globalization.CultureInfo.InvariantCulture)), at);
    }

    private static void AssertSame(string expected, string actual)
    {
        var (e, a) = (expected.Split('\n'), actual.Split('\n'));
        Assert.Equal((2, e[0]), (a.Length, a[0]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(e[1]["data: ".Length..]), JsonNode.Parse(a[1]["data: ".Length..])), actual);
    }

    [Fact]
    public async Task The_stream_is_the_shared_fixture_the_last_hour_first_then_each_hearing_and_the_state_of_the_feed()
    {
        var fixture = (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "psk_sse_v1.txt"), Ct)).ReplaceLineEndings("\n").Split("\n\n");
        Hearings.Open("IU2DEMO").Dispose();
        Hear("2026-12-22T17:40:02.120Z", "EA8DEMO/P", "il18", -14, "2026-12-22T17:38:30Z");
        Hear("2026-12-22T17:41:48.007Z", "PY2DEMO", null, null, "2026-12-22T17:41:15Z");
        host.PskClock.SetUtcNow(new DateTimeOffset(2026, 12, 22, 17, 42, 10, TimeSpan.Zero));

        using var stream = await Open("IU2DEMO/P");
        Assert.Equal("text/event-stream", stream.Response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(fixture[0], await stream.NextAsync());
        AssertSame(fixture[1], await stream.NextWholeEventAsync());
        Hear("2026-12-22T17:42:12.418Z", "OH2DEMO", "KP20le", -3, "2026-12-22T17:41:45Z");
        AssertSame(fixture[2], await stream.NextWholeEventAsync());
        host.Psk.SetStatus(new RbnFeedStatus(RbnFeedState.Reconnecting, DateTimeOffset.UtcNow));
        AssertSame(fixture[3], await stream.NextWholeEventAsync());

        Assert.Equal(1, host.Psk.Resyncs);
    }

    [Fact]
    public async Task With_the_feed_down_the_snapshot_still_comes_first_then_the_state()
    {
        host.Psk.SetStatus(new RbnFeedStatus(RbnFeedState.Down, null));
        using var stream = await Open("IU2DEMO", origin: "http://localhost:5173");

        Assert.Equal("http://localhost:5173", stream.Response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal(": connected", await stream.NextAsync());
        Assert.StartsWith("event: snapshot\n", await stream.NextWholeEventAsync(), StringComparison.Ordinal);
        Assert.Equal("event: status\ndata: {\"feed\":\"down\"}", await stream.NextWholeEventAsync());
    }

    [Fact]
    public async Task A_quiet_stream_gets_a_ping_and_ends_at_its_time_limit_and_its_callsign_stays_for_the_grace()
    {
        using var stream = await Open("IU2DEMO");

        var lines = new List<string>();
        for (var line = await stream.NextAsync(); line != "<end>"; line = await stream.NextAsync()) lines.Add(line);

        Assert.Contains(": ping", lines);
        Assert.Equal(["event: end", "data: time_limit"], lines.Where(l => l.Length > 0).TakeLast(2));
        Assert.Equal(["IU2DEMO"], Hearings.Callsigns());
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized, null)]
    [InlineData("forged", HttpStatusCode.Unauthorized, null)]
    [InlineData(TestHost.ReaderToken, HttpStatusCode.Forbidden, "not_allowed")]
    public async Task Only_HamQSO_users_may_listen(string? token, HttpStatusCode status, string? error)
    {
        using var stream = await Open("IU2DEMO", token);

        Assert.Equal(status, stream.Response.StatusCode);
        if (error is not null) Assert.Equal(error, await ErrorOf(stream));
        Assert.Empty(Hearings.Callsigns());
    }

    [Theory]
    [InlineData("IU4VRB-7")]
    [InlineData("ABCDEF")]
    [InlineData("%20IU4VRB")]
    [InlineData("IU4VRB//P")]
    public async Task Something_that_is_not_a_callsign_is_a_400(string callsign)
    {
        using var stream = await Open(callsign);

        Assert.Equal(HttpStatusCode.BadRequest, stream.Response.StatusCode);
        Assert.Equal("invalid_callsign", await ErrorOf(stream));
    }

    [Fact]
    public async Task A_protected_callsign_is_for_the_account_that_protects_it_only()
    {
        await Protect("IU4VRB");
        foreach (var token in new[] { TestHost.AnonymousToken, $"{TestHost.UserTokenPrefix}someone" })
        {
            using var other = await Open("IU4VRB/P", token);
            Assert.Equal(HttpStatusCode.Forbidden, other.Response.StatusCode);
            Assert.Equal("callsign_protected", await ErrorOf(other));
        }
        Assert.Empty(Hearings.Callsigns());

        using var owner = await Open("IU4VRB/P");
        Assert.Equal(HttpStatusCode.OK, owner.Response.StatusCode);
    }

    [Fact]
    public async Task Another_signed_in_account_does_not_see_a_protected_callsign_and_its_place_is_given_back()
    {
        await Protect("IN3FOB");

        for (var i = 0; i < 3; i++)
        {
            using var stream = await Open("IN3FOB");
            Assert.Equal(HttpStatusCode.Forbidden, stream.Response.StatusCode);
        }
    }

    [Fact]
    public async Task When_the_profile_cannot_be_read_the_owner_is_told_to_try_again()
    {
        await Protect("IU4VRB");
        host.Profiles.Failure = new HttpRequestException("supabase down");

        using var stream = await Open("IU4VRB");

        Assert.Equal(HttpStatusCode.TooManyRequests, stream.Response.StatusCode);
        Assert.Equal("30", stream.Response.Headers.GetValues("Retry-After").Single());
        Assert.Equal("busy", await ErrorOf(stream));
    }

    [Fact]
    public async Task While_the_protected_callsigns_were_never_read_nobody_listens_and_after_the_first_read_they_do()
    {
        host.Protected.Failure = new HttpRequestException("supabase down");
        using (var stream = await Open("K1ABC"))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, stream.Response.StatusCode);
            Assert.Equal("30", stream.Response.Headers.GetValues("Retry-After").Single());
            Assert.Equal("busy", await ErrorOf(stream));
        }
        Assert.Empty(Hearings.Callsigns());

        host.Protected.Failure = null;
        await host.Services.GetRequiredService<ProtectedCallsignRegistry>().RefreshAsync(Ct);
        using var again = await Open("K1ABC");
        Assert.Equal(HttpStatusCode.OK, again.Response.StatusCode);
    }

    [Fact]
    public async Task A_stream_ends_when_its_callsign_becomes_protected_and_opening_it_again_is_refused()
    {
        host.Settings["PskReporter:MaxStreamDuration"] = "00:01:00";
        using var other = await Open("IU4VRB", TestHost.AnonymousToken);
        using var owner = await Open("IU4VRB");
        await other.NextWholeEventAsync();
        await owner.NextWholeEventAsync();

        await Protect("IU4VRB");

        var line = await other.NextAsync();
        while (line.Length == 0 || line == ": ping") line = await other.NextAsync();
        Assert.Equal("<end>", line);
        using var again = await Open("IU4VRB", TestHost.AnonymousToken);
        Assert.Equal(HttpStatusCode.Forbidden, again.Response.StatusCode);
        Assert.Equal("callsign_protected", await ErrorOf(again));
        Hear("2026-12-22T17:42:12.418Z", "OH2DEMO", "KP20LE", -3, "2026-12-22T17:41:45Z", "IU4VRB");
        Assert.StartsWith("event: heard\n", await owner.NextWholeEventAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_has_two_streams_at_most_not_counting_the_ones_of_the_RBN()
    {
        using var rbn = await host.Client().GetAsync(new Uri("/v1/rbn/IU4VRB", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var first = await Open("IU2DEMO");
        using var second = await Open("K1ABC");
        using var third = await Open("IU2DEMO");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests), (rbn.StatusCode, first.Response.StatusCode, second.Response.StatusCode, third.Response.StatusCode));
        Assert.Equal("30", third.Response.Headers.GetValues("Retry-After").Single());
        Assert.Equal("too_many_streams", await ErrorOf(third));
    }

    [Fact]
    public async Task Anonymous_users_of_one_address_have_four_streams()
    {
        var open = new List<SseClient>();
        for (var i = 0; i < 4; i++) open.Add(await Open("IU2DEMO", $"{TestHost.UserTokenPrefix}anon{i}"));
        using var fifth = await Open("IU2DEMO", $"{TestHost.UserTokenPrefix}anon5");

        Assert.All(open, s => Assert.Equal(HttpStatusCode.OK, s.Response.StatusCode));
        Assert.Equal(HttpStatusCode.TooManyRequests, fifth.Response.StatusCode);
        foreach (var s in open) s.Dispose();
    }
}
