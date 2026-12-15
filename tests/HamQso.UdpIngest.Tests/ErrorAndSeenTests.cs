using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;

namespace HamQso.UdpIngest.Tests;

public class ErrorAndSeenTests
{
    [Fact]
    public async Task The_same_error_is_sent_once_every_10_minutes_then_with_the_count_of_the_held_ones()
    {
        var server = new Server();
        for (var i = 0; i < 5; i++) server.Errors.Report("log_ingest_receive", "SocketException", "boom", "test");
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        Assert.Single(server.Api.Errors);

        server.Time.Advance(ErrorReporter.Dedupe);
        server.Errors.Report("log_ingest_receive", "SocketException", "boom", "test");
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        Assert.Equal(2, server.Api.Errors.Count);
        Assert.Equal(4, (int)server.Api.Errors[1]["repeats"]!);
        Assert.NotEqual((string?)server.Api.Errors[0]["id"], (string?)server.Api.Errors[1]["id"]);
    }

    [Fact]
    public async Task Errors_wait_at_most_200_while_the_backend_is_unreachable()
    {
        var server = new Server();
        server.Api.Fail = () => new BackendUnavailableException("down");
        for (var i = 0; i < 250; i++) server.Errors.Report($"f{i}", "T", "m", "c");

        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        Assert.Equal(ErrorReporter.MaxWaiting, server.Errors.Waiting);
    }

    [Fact]
    public async Task Seen_ports_and_counters_are_kept_when_the_backend_does_not_answer()
    {
        var server = new Server();
        server.Seen.Packet(20001, "WSJT-X", server.Time.GetUtcNow());
        server.Seen.RefusedLimit(20001, "WSJT-X", "wsjtx", QsoVerdict.MinuteLimit);
        server.Api.Fail = () => new BackendUnavailableException("down");

        await Assert.ThrowsAsync<BackendUnavailableException>(() => server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken));
        server.Seen.RefusedLimit(20001, "WSJT-X", "wsjtx", QsoVerdict.MinuteLimit);
        server.Api.Fail = () => null;
        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        var body = Assert.Single(server.Api.Seen);
        Assert.Equal(20001, (int)Assert.Single(body["ports"]!.AsArray())!["port"]!);
        Assert.Equal(2, (int)Assert.Single(body["counters"]!.AsArray())!["refused_limit"]!);
        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        Assert.Single(server.Api.Seen);
    }
}
