using System.Net;
using System.Text;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;
using HamQso.UdpIngest.Parsing;
using HamQso.UdpIngest.Udp;
using Microsoft.Extensions.Logging;

namespace HamQso.UdpIngest.Tests;

/// <summary>F261, the "old or wrong port" alert: QSO on a port that is not active.</summary>
public class StrayTests
{
    private static readonly IPAddress Home = IPAddress.Parse("192.0.2.10");
    private const int Active = 20001;
    private const int Old = 24817;

    private static Server ServerWithOnePort(IngestOptions? options = null)
    {
        var server = new Server(options);
        server.Directory.Set(new HashSet<int> { Active });
        return server;
    }

    private static byte[] Wsjtx(string station = "IU0AAA") =>
        Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif(station: station));

    [Fact]
    public async Task A_WSJTX_QSO_on_an_old_port_sends_only_port_program_and_station_and_logs_nothing()
    {
        var server = ServerWithOnePort();

        Assert.Equal(PacketOutcome.InactivePort, server.Handler.Handle(Old, Home, Wsjtx("iu0aaa/p")));
        await server.SendStraysAsync();

        Assert.Empty(server.Outbox.Snapshot());
        Assert.Equal(new StrayQso(Old, "WSJT-X", PacketFormat.Wsjtx, "IU0AAA/P"), Assert.Single(server.Api.Strays));
        Assert.Empty(server.Api.Ingested);
    }

    [Fact]
    public async Task N1MM_gives_the_station_of_mycall()
    {
        var server = ServerWithOnePort();

        server.Handler.Handle(Old, Home, Encoding.UTF8.GetBytes(Packets.N1mmContact(mycall: "IU0BBB")));
        await server.SendStraysAsync();

        var stray = Assert.Single(server.Api.Strays);
        Assert.Equal(("N1MM", PacketFormat.N1mm, "IU0BBB"), (stray.Program, stray.Format, stray.Station));
    }

    [Fact]
    public async Task Plain_ADIF_gives_the_station_else_the_operator()
    {
        var server = ServerWithOnePort();

        server.Handler.Handle(Old, Home, Encoding.ASCII.GetBytes(
            "<PROGRAMID:6>Log4OM<EOH><CALL:5>K1ABC<QSO_DATE:8>20261209<TIME_ON:4>1015<OPERATOR:6>IU0CCC<EOR>"));
        await server.SendStraysAsync();

        var stray = Assert.Single(server.Api.Strays);
        Assert.Equal(("Log4OM", PacketFormat.Adif, "IU0CCC"), (stray.Program, stray.Format, stray.Station));
    }

    [Theory]
    [InlineData(Packets.RealHeartbeat)]
    [InlineData(Packets.RealStatus)]
    public async Task Heartbeats_and_status_on_an_old_port_send_nothing(string hex)
    {
        var server = ServerWithOnePort();

        Assert.Equal(PacketOutcome.InactivePort, server.Handler.Handle(Old, Home, Packets.Hex(hex)));
        await server.SendStraysAsync();

        Assert.Empty(server.Api.Strays);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NOCALL")]
    public async Task A_QSO_without_a_station_callsign_sends_nothing(string station)
    {
        var server = ServerWithOnePort();
        var adif = "<CALL:5>K1ABC<QSO_DATE:8>20261209<TIME_ON:4>1015" +
                   (station.Length == 0 ? "" : $"<STATION_CALLSIGN:{station.Length}>{station}") + "<EOR>";

        server.Handler.Handle(Old, Home, Encoding.ASCII.GetBytes(adif));
        server.Handler.Handle(Old, Home, Encoding.UTF8.GetBytes("hello"));
        await server.SendStraysAsync();

        Assert.Empty(server.Api.Strays);
    }

    [Fact]
    public async Task One_call_an_hour_for_the_port_and_the_base_callsign()
    {
        var server = ServerWithOnePort();

        server.Handler.Handle(Old, Home, Wsjtx("IU0AAA"));
        server.Handler.Handle(Old, Home, Wsjtx("IU0AAA/P"));
        server.Handler.Handle(Old + 1, Home, Wsjtx("IU0AAA"));
        server.Handler.Handle(Old, Home, Wsjtx("IU0BBB"));
        await server.SendStraysAsync();
        Assert.Equal([(Old, "IU0AAA"), (Old + 1, "IU0AAA"), (Old, "IU0BBB")], server.Api.Strays.Select(s => (s.Port, s.Station)));

        server.Time.Advance(IngestLimits.StrayEvery - TimeSpan.FromSeconds(1));
        server.Handler.Handle(Old, Home, Wsjtx("IU0AAA"));
        await server.SendStraysAsync();
        Assert.Equal(3, server.Api.Strays.Count);

        server.Time.Advance(TimeSpan.FromSeconds(1));
        server.Handler.Handle(Old, Home, Wsjtx("IU0AAA"));
        await server.SendStraysAsync();
        Assert.Equal(4, server.Api.Strays.Count);
    }

    [Fact]
    public async Task A_scanner_is_blocked_on_old_ports_too()
    {
        var server = ServerWithOnePort();
        var scanner = IPAddress.Parse("198.51.100.7");

        for (var i = 0; i <= server.Options.AddressMaxPorts; i++) server.Handler.Handle(Old + i, scanner, Wsjtx($"IU0A{i}A"));
        Assert.Equal(PacketOutcome.AddressBlocked, server.Handler.Handle(Old + 50, scanner, Wsjtx("IU0ZZZ")));
        await server.SendStraysAsync();

        Assert.Equal(server.Options.AddressMaxPorts, server.Api.Strays.Count);
        Assert.DoesNotContain(server.Api.Strays, s => s.Station == "IU0ZZZ");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_call_is_counted_as_stray_failed_and_never_retried(bool unavailable)
    {
        var server = ServerWithOnePort();
        server.Api.Fail = () => unavailable ? new BackendUnavailableException("down") : new BackendRejectedException("400");

        server.Handler.Handle(Old, Home, Wsjtx());
        await server.SendStraysAsync();
        server.Api.Fail = () => null;
        await server.SendStraysAsync();
        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        Assert.Empty(server.Api.Strays);
        var counter = Assert.Single(server.Api.Seen.Single()["counters"]!.AsArray())!;
        Assert.Equal(("WSJT-X", "wsjtx", 1), ((string?)counter["program"], (string?)counter["format"], (int)counter["stray_failed"]!));
    }

    [Fact]
    public async Task A_full_line_counts_the_alert_as_failed()
    {
        var server = ServerWithOnePort();
        for (var i = 0; i <= StraySender.Capacity; i++) server.StraySender.Add(new StrayQso(Old, "WSJT-X", "wsjtx", $"IU0A{i}A"));

        Assert.Equal(StraySender.Capacity, server.StraySender.Waiting);
        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);
        Assert.Equal(1, (int)server.Api.Seen.Single()["counters"]![0]!["stray_failed"]!);
    }

    [Fact]
    public async Task The_logs_carry_port_program_and_kind_never_the_address_nor_the_callsign()
    {
        var logger = new ListLogger<StraySender>();
        var server = ServerWithOnePort();
        var sender = new StraySender(server.Api, server.Seen, logger);

        await sender.SendAsync(new StrayQso(Old, "WSJT-X", "wsjtx", "IU0AAA"), TestContext.Current.CancellationToken);
        server.Api.Fail = () => new BackendUnavailableException("down");
        await sender.SendAsync(new StrayQso(Old, "WSJT-X", "wsjtx", "IU0AAA"), TestContext.Current.CancellationToken);

        Assert.Equal(2, logger.Lines.Count);
        Assert.Contains("24817", logger.Lines[0]);
        Assert.Contains("wrong", logger.Lines[0]);
        Assert.All(logger.Lines, l => Assert.DoesNotContain("192.0.2", l));
        Assert.All(logger.Lines, l => Assert.DoesNotContain("IU0AAA", l));
    }

    [Fact]
    public async Task A_QSO_refused_by_the_minute_limit_is_counted_on_its_port()
    {
        var server = ServerWithOnePort();
        for (var i = 0; i <= server.Options.PortQsosPerMinute; i++) server.Handler.Handle(Active, Home, Wsjtx());

        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        var port = Assert.Single(server.Api.Seen.Single()["ports"]!.AsArray())!;
        Assert.Equal((Active, 1, "WSJT-X"), ((int)port["port"]!, (int)port["refused_limit"]!, (string?)port["program"]));
        Assert.Null(port["refused_daily_limit"]);
        Assert.NotNull(port["at"]);
    }

    // B437 (F5PBG): past the QSO of the day the app said «too many QSO in one minute»; the day has its own reason.
    [Fact]
    public async Task A_QSO_refused_by_the_day_limit_is_counted_apart_on_its_port_and_its_program()
    {
        var server = ServerWithOnePort(new IngestOptions { PortQsosPerDay = 2 });
        for (var i = 0; i < 3; i++) server.Handler.Handle(Active, Home, Wsjtx());

        await server.Seen.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        var body = server.Api.Seen.Single();
        var port = Assert.Single(body["ports"]!.AsArray())!;
        Assert.Equal((1, null), ((int)port["refused_daily_limit"]!, (int?)port["refused_limit"]));
        var counter = Assert.Single(body["counters"]!.AsArray())!;
        Assert.Equal((1, 0), ((int)counter["refused_daily_limit"]!, (int)counter["refused_limit"]!));
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}
