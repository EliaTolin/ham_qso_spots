using System.Net;
using System.Net.Sockets;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Udp;
using Microsoft.Extensions.Logging.Abstractions;

namespace HamQso.UdpIngest.Tests;

/// <summary>Real sockets on loopback, high ports far from WSJT-X's 2237.</summary>
public class UdpListenerTests
{
    private static int FreeRange(int count)
    {
        for (var first = 41000 + Random.Shared.Next(0, 200) * 20; ; first += 20)
        {
            var probes = new List<Socket>();
            try
            {
                for (var p = first; p < first + count; p++)
                {
                    var s = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
                    probes.Add(s);
                    s.Bind(new IPEndPoint(IPAddress.IPv6Any, p));
                }
                return first;
            }
            catch (SocketException)
            {
            }
            finally
            {
                foreach (var s in probes) s.Dispose();
            }
        }
    }

    /// <summary>StartAsync returns before the ports are open (BackgroundService runs ExecuteAsync in the background).</summary>
    private static async Task Listening(UdpListener listener, int ports)
    {
        for (var i = 0; i < 250 && listener.OpenPorts < ports; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Every_port_listens_reads_a_logged_QSO_and_never_answers_nor_refuses()
    {
        var first = FreeRange(4);
        var server = new Server(new IngestOptions { FirstPort = first, LastPort = first + 3 });
        server.Directory.Set(new HashSet<int> { first + 1 });
        using var listener = new UdpListener(server.Handler, server.Errors, server.Options, NullLogger<UdpListener>.Instance);
        await listener.StartAsync(TestContext.Current.CancellationToken);
        await Listening(listener, 4);
        Assert.Equal(4, listener.OpenPorts);

        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        client.ReceiveTimeout = 500;
        var packets = new[]
        {
            Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif()), Packets.Hex(Packets.RealHeartbeat),
            Packets.Hex(Packets.RealStatus), System.Text.Encoding.UTF8.GetBytes("hello?"), new byte[20_000],
        };
        for (var port = first; port <= first + 3; port++)
        {
            foreach (var p in packets) client.SendTo(p, new IPEndPoint(IPAddress.Loopback, port));
        }

        for (var i = 0; i < 100 && server.Stats.Received < 4 * packets.Length; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(4 * packets.Length, server.Stats.Received);
        var qso = Assert.Single(server.Outbox.Snapshot());
        Assert.Equal(first + 1, qso.Port);

        // Nothing comes back: no answer, and no ICMP "port unreachable" (it would surface as ConnectionReset).
        var buffer = new byte[100];
        var e = Assert.Throws<SocketException>(() => client.Receive(buffer));
        Assert.Equal(SocketError.TimedOut, e.SocketErrorCode);

        await listener.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void A_port_nobody_listens_on_does_refuse_so_the_check_above_means_something()
    {
        var port = FreeRange(1);
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        client.Connect(new IPEndPoint(IPAddress.Loopback, port));
        client.ReceiveTimeout = 500;

        client.Send([1, 2, 3]);
        var e = Assert.Throws<SocketException>(() => client.Receive(new byte[10]));

        Assert.Equal(SocketError.ConnectionRefused, e.SocketErrorCode);
    }

    [Fact]
    public async Task A_port_already_taken_is_reported_and_the_others_still_listen()
    {
        var first = FreeRange(3);
        using var taken = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
        taken.Bind(new IPEndPoint(IPAddress.IPv6Any, first + 1));
        var server = new Server(new IngestOptions { FirstPort = first, LastPort = first + 2 });
        using var listener = new UdpListener(server.Handler, server.Errors, server.Options, NullLogger<UdpListener>.Instance);

        await listener.StartAsync(TestContext.Current.CancellationToken);
        await Listening(listener, 2);
        await server.Errors.FlushAsync(server.Api, TestContext.Current.CancellationToken);

        Assert.Equal(2, listener.OpenPorts);
        Assert.Equal("log_ingest_bind_failed", Code(Assert.Single(server.Api.Errors)));
        await listener.StopAsync(TestContext.Current.CancellationToken);
    }
}
