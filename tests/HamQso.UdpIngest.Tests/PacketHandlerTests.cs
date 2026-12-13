using System.Net;
using System.Text;
using HamQso.UdpIngest.Parsing;
using HamQso.UdpIngest.Udp;

namespace HamQso.UdpIngest.Tests;

public class PacketHandlerTests
{
    private static readonly IPAddress Home = IPAddress.Parse("192.0.2.10");

    private static byte[] LoggedAdif(string call = "K1ABC") => Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif(call: call));

    [Fact]
    public void A_logged_QSO_on_an_active_port_waits_for_the_backend_with_its_port_and_program()
    {
        var server = new Server();
        server.Directory.Set(new HashSet<int> { 20001 });

        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, LoggedAdif()));

        var qso = Assert.Single(server.Outbox.Snapshot());
        Assert.Equal(20001, qso.Port);
        Assert.Equal("WSJT-X", qso.Program);
        Assert.Equal(PacketFormat.Wsjtx, qso.Format);
        Assert.Equal("K1ABC", (string?)qso.Qso["call"]);
    }

    [Fact]
    public void A_QSO_ending_after_the_last_day_of_the_calendar_is_read_and_the_port_goes_on()
    {
        var server = new Server();
        server.Directory.Set(new HashSet<int> { 20001 });
        var adif = System.Text.Encoding.ASCII.GetBytes(
            "<CALL:5>K1ABC<QSO_DATE:8>99991231<TIME_ON:4>2359<TIME_OFF:4>0001<STATION_CALLSIGN:6>IU0AAA<EOR>");

        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, adif));
        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, LoggedAdif()));
        Assert.Equal(2, server.Outbox.Snapshot().Length);
    }

    [Fact]
    public void A_port_without_an_account_never_logs_the_QSO()
    {
        var server = new Server();
        server.Directory.Set(new HashSet<int> { 20001 });

        Assert.Equal(PacketOutcome.InactivePort, server.Handler.Handle(20002, Home, LoggedAdif()));
        Assert.Empty(server.Outbox.Snapshot());
    }

    [Fact]
    public void Before_the_ports_are_read_every_port_is_tried_the_backend_checks_it()
    {
        var server = new Server();

        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(25000, Home, LoggedAdif()));
        Assert.Single(server.Outbox.Snapshot());
    }

    [Theory]
    [InlineData(Packets.RealHeartbeat)]
    [InlineData(Packets.RealStatus)]
    public void Heartbeats_and_status_mark_the_program_connected_but_log_nothing(string hex)
    {
        var server = new Server();

        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, Packets.Hex(hex)));
        Assert.Empty(server.Outbox.Snapshot());
    }

    [Fact]
    public async Task F295_the_Fldigi_TEST_marks_ADIF_connected_and_logs_nothing()
    {
        var server = new Server();
        server.Directory.Set(new HashSet<int> { 20001 });

        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, Encoding.ASCII.GetBytes(Packets.FldigiTest)));
        Assert.Empty(server.Outbox.Snapshot());

        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        var port = Assert.Single(Assert.Single(server.Api.Seen)["ports"]!.AsArray())!;
        Assert.Equal(20001, (int)port["port"]!);
        Assert.Equal("ADIF", (string?)port["program"]);
    }

    [Fact]
    public void F295_a_Fldigi_QSO_waits_for_the_backend_from_program_ADIF()
    {
        var server = new Server();
        server.Directory.Set(new HashSet<int> { 20001 });

        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, Encoding.ASCII.GetBytes(Packets.FldigiQso)));

        var qso = Assert.Single(server.Outbox.Snapshot());
        Assert.Equal("ADIF", qso.Program);
        Assert.Equal("K1ABC", (string?)qso.Qso["call"]);
    }

    [Fact]
    public void Unknown_packets_are_ignored()
    {
        var server = new Server();

        Assert.Equal(PacketOutcome.Ignored, server.Handler.Handle(20001, Home, Encoding.UTF8.GetBytes("hello")));
        Assert.Empty(server.Outbox.Snapshot());
    }

    [Fact]
    public void Past_30_QSO_a_minute_the_rest_are_counted_as_refused_not_sent()
    {
        var server = new Server();

        for (var i = 0; i < 35; i++) server.Handler.Handle(20001, Home, LoggedAdif($"K{i}ABC"));

        Assert.Equal(30, server.Outbox.Count);
        Assert.Equal(5, server.Stats.Snapshot()["qso_limit"]);
    }

    [Fact]
    public void A_flooded_port_stops_being_read_and_a_scanner_is_ignored()
    {
        var server = new Server();
        var spoofed = IPAddress.Parse("198.51.100.7");
        for (var i = 0; i < 600; i++) server.Handler.Handle(20001, spoofed, [0]);

        Assert.Equal(PacketOutcome.PortFlood, server.Handler.Handle(20001, Home, LoggedAdif()));
        Assert.Empty(server.Outbox.Snapshot());

        var scanner = IPAddress.Parse("203.0.113.66");
        for (var p = 0; p < 5; p++) server.Handler.Handle(21000 + p, scanner, [0]);
        Assert.Equal(PacketOutcome.AddressBlocked, server.Handler.Handle(21005, scanner, LoggedAdif()));
    }

    [Fact]
    public void A_program_already_sending_keeps_logging_through_a_spoofed_flood_and_a_busy_band()
    {
        var server = new Server();
        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, Packets.Hex(Packets.RealHeartbeat)));

        var spoofed = IPAddress.Parse("198.51.100.7");
        for (var i = 0; i < 700; i++) server.Handler.Handle(20001, spoofed, [0]);
        for (var i = 0; i < 700; i++) server.Handler.Handle(20001, Home, Packets.Hex(Packets.RealStatus));

        Assert.Equal(PacketOutcome.PortFlood, server.Handler.Handle(20001, spoofed, LoggedAdif("K1SPF")));
        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(20001, Home, LoggedAdif()));
        Assert.Equal("K1ABC", (string?)Assert.Single(server.Outbox.Snapshot()).Qso["call"]);
    }

    [Fact]
    public void Users_behind_the_same_address_are_not_taken_for_a_scanner()
    {
        var server = new Server();
        var nat = IPAddress.Parse("192.0.2.200");

        for (var p = 0; p < 8; p++) Assert.Equal(PacketOutcome.Known, server.Handler.Handle(22000 + p, nat, LoggedAdif($"K{p}AAA")));

        Assert.Equal(8, server.Outbox.Snapshot().Length);
    }

    [Fact]
    public async Task With_the_outbox_full_a_QSO_is_dropped_counted_and_reported()
    {
        var server = new Server(new IngestOptions { MaxPending = 2 });

        for (var i = 0; i < 3; i++) server.Handler.Handle(20001, Home, LoggedAdif($"K{i}ABC"));

        Assert.Equal(2, server.Outbox.Count);
        Assert.Equal(1, server.Stats.Snapshot()["dropped"]);
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        Assert.Equal("log_ingest_outbox_full", Code(Assert.Single(server.Api.Errors)));
        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        var counter = Assert.Single(server.Api.Seen.Single()["counters"]!.AsArray())!;
        Assert.Equal(1, (int)counter["dropped"]!);
    }
}
