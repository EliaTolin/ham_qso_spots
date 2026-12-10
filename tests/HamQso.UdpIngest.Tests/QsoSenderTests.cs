using System.Net;
using System.Text.Json.Nodes;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Tests;

public sealed class QsoSenderTests : IDisposable
{
    private readonly string spool = Path.Combine(Path.GetTempPath(), $"f261-spool-{Guid.NewGuid():N}.jsonl");

    public void Dispose() => File.Delete(spool);

    private static PendingQso Qso(string call) =>
        new(20001, "WSJT-X", PacketFormat.Wsjtx, new JsonObject { ["call"] = call }, DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task A_QSO_answered_by_the_backend_leaves_the_outbox()
    {
        var server = new Server();
        var qso = Qso("K1ABC");
        server.Outbox.TryAdd(qso);

        Assert.True(await server.Sender().SendAsync(qso, TestContext.Current.CancellationToken));

        Assert.Empty(server.Outbox.Snapshot());
        Assert.Same(qso, Assert.Single(server.Api.Ingested));
    }

    [Fact]
    public async Task Backend_unreachable_the_QSO_stays_first_and_the_error_is_reported_when_it_is_back()
    {
        var server = new Server();
        var sender = server.Sender();
        var qso = Qso("K1ABC");
        server.Outbox.TryAdd(qso);
        server.Outbox.TryAdd(Qso("K2DEF"));
        server.Api.Fail = () => new BackendUnavailableException("connection refused");

        Assert.False(await sender.SendAsync(qso, TestContext.Current.CancellationToken));
        Assert.False(await sender.SendAsync(qso, TestContext.Current.CancellationToken));
        Assert.Equal(["K1ABC", "K2DEF"], server.Outbox.Snapshot().Select(q => (string?)q.Qso["call"]));
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        Assert.Empty(server.Api.Errors);
        Assert.Equal(1, server.Errors.Waiting);

        server.Api.Fail = () => null;
        Assert.True(await sender.SendAsync(qso, TestContext.Current.CancellationToken));
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        Assert.Equal(["K2DEF"], server.Outbox.Snapshot().Select(q => (string?)q.Qso["call"]));
        var error = Assert.Single(server.Api.Errors);
        Assert.Equal("log_ingest_backend_unavailable", Code(error));
        Assert.Equal("log_ingest", (string?)error["function_name"]);
        Assert.Equal(0, server.Errors.Waiting);
    }

    [Fact]
    public async Task A_QSO_refused_for_good_is_dropped_counted_and_reported()
    {
        var server = new Server();
        var qso = Qso("K1ABC");
        server.Outbox.TryAdd(qso);
        server.Api.Fail = () => new BackendRejectedException("400 bad request");
        var sender = server.Sender();

        Assert.True(await sender.SendAsync(qso, TestContext.Current.CancellationToken));

        Assert.Empty(server.Outbox.Snapshot());
        Assert.Equal(1, sender.Results["dropped"]);
        server.Api.Fail = () => null;
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        Assert.Equal("log_ingest_qso_rejected", Code(Assert.Single(server.Api.Errors)));
    }

    [Fact]
    public async Task The_sender_retries_until_the_backend_answers()
    {
        var server = new Server(new IngestOptions { RetryInterval = TimeSpan.FromSeconds(30) });
        var calls = 0;
        server.Api.Fail = () => ++calls <= 2 ? new BackendUnavailableException("timeout") : null;
        server.Outbox.TryAdd(Qso("K1ABC"));
        var sender = server.Sender();

        await sender.StartAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 50 && server.Api.Ingested.Count == 0; i++)
        {
            server.Time.Advance(TimeSpan.FromSeconds(30));
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        var attempts = calls;
        await sender.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal("K1ABC", (string?)Assert.Single(server.Api.Ingested).Qso["call"]);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task What_waits_when_the_server_stops_is_written_to_the_spool_and_sent_after_the_restart()
    {
        var down = new Server(new IngestOptions { SpoolPath = spool });
        down.Api.Fail = () => new BackendUnavailableException("connection refused");
        down.Outbox.TryAdd(Qso("K1ABC") with { ReceivedAt = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero) });
        down.Outbox.TryAdd(Qso("K2DEF"));
        var first = down.Sender();
        await first.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await first.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, File.ReadAllLines(spool).Length);

        var up = new Server(new IngestOptions { SpoolPath = spool });
        var second = up.Sender();
        await second.StartAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 100 && up.Api.Ingested.Count < 2; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        await second.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["K1ABC", "K2DEF"], up.Api.Ingested.Select(q => (string?)q.Qso["call"]));
        Assert.Equal(20001, up.Api.Ingested[0].Port);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), up.Api.Ingested[0].ReceivedAt);
        Assert.False(File.Exists(spool));
    }

    [Fact]
    public async Task Without_a_spool_the_QSO_lost_on_stop_are_reported()
    {
        var server = new Server();
        server.Api.Fail = () => new BackendUnavailableException("connection refused");
        server.Outbox.TryAdd(Qso("K1ABC"));
        var sender = server.Sender();
        await sender.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await sender.StopAsync(TestContext.Current.CancellationToken);

        server.Api.Fail = () => null;
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        Assert.Contains(server.Api.Errors, e => Code(e) == "log_ingest_lost_on_stop");
    }

    [Fact]
    public async Task The_errors_of_the_stop_are_sent_before_the_server_exits()
    {
        var server = new Server();
        server.Outbox.TryAdd(Qso("K1ABC"));

        await server.Sender().StopAsync(TestContext.Current.CancellationToken);

        Assert.Contains(server.Api.Errors, e => Code(e) == "log_ingest_lost_on_stop");
        Assert.Equal(0, server.Errors.Waiting);
    }

    [Fact]
    public void A_QSO_the_backend_keeps_failing_on_goes_to_the_end_of_the_line_and_is_never_dropped()
    {
        var server = new Server();
        var sender = server.Sender();
        var stuck = Qso("K1ABC");
        server.Outbox.TryAdd(stuck);
        server.Outbox.TryAdd(Qso("K2DEF"));

        for (var i = 1; i < QsoSender.FailuresBeforeRotating; i++) sender.Failed(stuck);
        Assert.Equal(["K1ABC", "K2DEF"], server.Outbox.Snapshot().Select(q => (string?)q.Qso["call"]));

        sender.Failed(stuck);
        Assert.Equal(["K2DEF", "K1ABC"], server.Outbox.Snapshot().Select(q => (string?)q.Qso["call"]));
    }

    [Fact]
    public async Task A_spool_with_a_broken_line_loads_the_others_and_reports_what_is_lost()
    {
        var down = new Server(new IngestOptions { SpoolPath = spool });
        down.Api.Fail = () => new BackendUnavailableException("connection refused");
        down.Outbox.TryAdd(Qso("K1ABC"));
        down.Outbox.TryAdd(Qso("K2DEF"));
        var first = down.Sender();
        await first.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await first.StopAsync(TestContext.Current.CancellationToken);
        var lines = File.ReadAllLines(spool);
        File.WriteAllLines(spool, [lines[0], "{\"Port\":20001,\"Pro", lines[1]]);

        var up = new Server(new IngestOptions { SpoolPath = spool });
        var second = up.Sender();
        await second.StartAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 100 && up.Api.Ingested.Count < 2; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        await second.StopAsync(TestContext.Current.CancellationToken);
        await up.Errors.FlushAsync(up.Api, TestContext.Current.CancellationToken);

        Assert.Equal(["K1ABC", "K2DEF"], up.Api.Ingested.Select(q => (string?)q.Qso["call"]));
        var error = Assert.Single(up.Api.Errors, e => Code(e) == "log_ingest_spool_read");
        Assert.Contains("1 unreadable", (string?)error["message"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_QSO_read_from_a_packet_keeps_the_address_out_of_what_is_sent()
    {
        var server = new Server();
        server.Handler.Handle(20001, IPAddress.Parse("192.0.2.10"), Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif()));

        var json = Assert.Single(server.Outbox.Snapshot()).Qso.ToJsonString();

        Assert.DoesNotContain("192.0.2.10", json, StringComparison.Ordinal);
    }
}
