using System.Buffers;
using System.Net;
using System.Net.Sockets;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Parsing;

namespace HamQso.UdpIngest.Udp;

/// <summary>
/// F261: listens on every personal port (FirstPort..LastPort), whether assigned or not: a port without an account
/// looks like any other (no ICMP "port unreachable" that would tell a scanner which ports are in use), and a port
/// assigned a moment ago works at once. RECEIVE ONLY: no socket here ever sends, connects or answers.
/// <para>
/// Memory: each socket waits with a 1-byte peek (the datagram stays queued), then the datagram is read into a pooled
/// buffer; 10,000 sockets do not hold 10,000 buffers. A datagram larger than the limit is read truncated and dropped.
/// </para>
/// </summary>
internal sealed partial class UdpListener(
    PacketHandler handler,
    ErrorReporter errors,
    IngestOptions options,
    ILogger<UdpListener> logger) : BackgroundService
{
    private static readonly byte[] PeekByte = new byte[1];
    private readonly List<Socket> sockets = [];
    private volatile int open;

    public int OpenPorts => open;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var address = IPAddress.Parse(options.BindAddress);
        var failed = 0;
        for (var port = options.FirstPort; port <= options.LastPort; port++)
        {
            var socket = Bind(ref address, port);
            if (socket is null)
            {
                failed++;
                continue;
            }
            sockets.Add(socket);
        }
        open = sockets.Count;
        LogListening(logger, sockets.Count, address, options.FirstPort, options.LastPort);
        if (failed > 0)
        {
            errors.Report("log_ingest_bind_failed", "BindFailed", $"{failed} ports could not be opened", "UdpListener.ExecuteAsync",
                new System.Text.Json.Nodes.JsonObject { ["failed"] = failed });
        }
        return Task.WhenAll(sockets.Select(s => ReceiveLoopAsync(s, stoppingToken)));
    }

    /// <summary>The socket of the port; "::" falls back to 0.0.0.0 for good when the host has no IPv6.</summary>
    private Socket? Bind(ref IPAddress address, int port)
    {
        try
        {
            return Open(address, port);
        }
        catch (SocketException e) when (address.Equals(IPAddress.IPv6Any) && e.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.AddressNotAvailable)
        {
            address = IPAddress.Any;
            return Bind(ref address, port);
        }
        catch (SocketException e)
        {
            LogBindFailed(logger, port, e.SocketErrorCode.ToString());
            return null;
        }
    }

    private static Socket Open(IPAddress address, int port)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (address.AddressFamily == AddressFamily.InterNetworkV6) socket.DualMode = true;
            socket.Bind(new IPEndPoint(address, port));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task ReceiveLoopAsync(Socket socket, CancellationToken stoppingToken)
    {
        var port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        EndPoint any = socket.AddressFamily == AddressFamily.InterNetworkV6 ? new IPEndPoint(IPAddress.IPv6Any, 0) : new IPEndPoint(IPAddress.Any, 0);
        var size = PacketDecoder.MaxPacketBytes + 1;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await socket.ReceiveFromAsync(PeekByte, SocketFlags.Peek, any, stoppingToken).ConfigureAwait(false);
                var buffer = ArrayPool<byte>.Shared.Rent(size);
                try
                {
                    var from = any;
                    var n = socket.ReceiveFrom(buffer, 0, size, SocketFlags.None, ref from);
                    // n == size: larger than MaxPacketBytes (truncated): the decoder drops it unread.
                    handler.Handle(port, (from as IPEndPoint)?.Address, buffer.AsSpan(0, n));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.MessageSize or SocketError.ConnectionReset)
            {
                // A datagram larger than the buffer (Windows reports it) or an ICMP error of an earlier packet: skip it.
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                errors.Report("log_ingest_receive", e.GetType().Name, e.Message, "UdpListener.ReceiveLoopAsync",
                    new System.Text.Json.Nodes.JsonObject { ["port"] = port }, e);
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    public override void Dispose()
    {
        foreach (var s in sockets) s.Dispose();
        base.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Listening on {Count} UDP ports of {Address} ({First}-{Last}), receive only")]
    private static partial void LogListening(ILogger logger, int count, IPAddress address, int first, int last);

    [LoggerMessage(Level = LogLevel.Error, Message = "UDP port {Port} not opened: {Error}")]
    private static partial void LogBindFailed(ILogger logger, int port, string error);
}
