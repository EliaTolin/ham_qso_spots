using System.Net;
using System.Text;
using HamQso.UdpIngest.Ingest;
using HamQso.UdpIngest.Limits;
using HamQso.UdpIngest.Parsing;
using HamQso.UdpIngest.Udp;

namespace HamQso.UdpIngest.Tests;

/// <summary>
/// F314 (Elia): a packet not recognized leaves the first 200 characters in the diagnostic log of the owner of the port,
/// only while the diagnostics of that account is on; otherwise nothing is kept.
/// </summary>
public class UdpSampleTests
{
    private static readonly IPAddress Home = IPAddress.Parse("192.0.2.10");
    private const int Port = 20001;

    private static Server ServerWithDiagnostics(bool on)
    {
        var server = new Server();
        server.Directory.Set(new ActivePorts(new HashSet<int> { Port }, on ? new HashSet<int> { Port } : new HashSet<int>()));
        return server;
    }

    [Fact]
    public void Of_an_unknown_packet_the_log_gets_the_first_200_characters_with_the_reason_and_the_size()
    {
        var packet = Encoding.UTF8.GetBytes(new string('a', 150) + new string('b', 100));

        var sample = PacketSample.Of(Port, "unknown", packet);

        Assert.Equal(Port, sample.Port);
        Assert.Equal($"UDP: unrecognized packet on port {Port} (unknown, 250 bytes): {new string('a', 150)}{new string('b', 50)}", sample.Line);
    }

    [Fact]
    public void Characters_are_counted_as_characters_and_control_bytes_become_dots()
    {
        var text = PacketSample.Text([.. Encoding.UTF8.GetBytes("Ciao 73 è 📻"), 0x00, 0x0A, (byte)'x']);

        Assert.Equal("Ciao 73 è 📻..x", text);
        Assert.Equal(PacketSample.SampleChars, PacketSample.Text(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("è", 300)))).Length);
    }

    [Fact]
    public void A_packet_the_decoder_could_not_read_is_marked_as_a_decode_error()
    {
        Assert.Contains("(decode_error, 3 bytes): abc", PacketSample.Of(Port, null, "abc"u8).Line);
    }

    [Fact]
    public async Task With_the_diagnostics_on_an_unknown_packet_goes_to_the_log_of_its_port()
    {
        var server = ServerWithDiagnostics(on: true);

        Assert.Equal(PacketOutcome.Ignored, server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes("hello")));
        await server.SendSamplesAsync();

        var sample = Assert.Single(server.Api.Samples);
        Assert.Equal(Port, sample.Port);
        Assert.Equal($"UDP: unrecognized packet on port {Port} (unknown, 5 bytes): hello", sample.Line);
        Assert.Empty(server.Outbox.Snapshot());
    }

    [Fact]
    public async Task With_the_diagnostics_off_nothing_is_kept()
    {
        var server = ServerWithDiagnostics(on: false);

        server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes("hello"));
        await server.SendSamplesAsync();

        Assert.Empty(server.Api.Samples);
        Assert.Equal(0, server.SampleSender.Waiting);
    }

    [Fact]
    public async Task Before_the_list_of_ports_is_read_nothing_is_kept()
    {
        var server = new Server();

        server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes("hello"));
        await server.SendSamplesAsync();

        Assert.Empty(server.Api.Samples);
    }

    [Fact]
    public async Task Only_the_port_with_the_diagnostics_on_is_sampled_not_the_port_of_another_account()
    {
        var server = new Server();
        server.Directory.Set(new ActivePorts(new HashSet<int> { Port, Port + 1 }, new HashSet<int> { Port }));

        server.Handler.Handle(Port + 1, Home, Encoding.UTF8.GetBytes("other"));
        server.Handler.Handle(Port + 2, Home, Encoding.UTF8.GetBytes("nobody"));
        server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes("mine"));
        await server.SendSamplesAsync();

        Assert.Equal([Port], server.Api.Samples.Select(s => s.Port));
    }

    [Fact]
    public async Task A_recognized_packet_is_not_sampled()
    {
        var server = ServerWithDiagnostics(on: true);

        Assert.Equal(PacketOutcome.Known, server.Handler.Handle(Port, Home, Packets.Wsjtx(12, "WSJT-X", Packets.WsjtxAdif())));
        await server.SendSamplesAsync();

        Assert.Empty(server.Api.Samples);
    }

    [Fact]
    public async Task At_most_10_samples_a_minute_for_a_port_then_again_the_next_minute()
    {
        var server = ServerWithDiagnostics(on: true);

        for (var i = 0; i < IngestLimits.SamplesPerMinute + 5; i++) server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes($"p{i}"));
        await server.SendSamplesAsync();
        Assert.Equal(IngestLimits.SamplesPerMinute, server.Api.Samples.Count);

        server.Time.Advance(TimeSpan.FromMinutes(1));
        server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes("again"));
        await server.SendSamplesAsync();
        Assert.Equal(IngestLimits.SamplesPerMinute + 1, server.Api.Samples.Count);
    }

    [Fact]
    public async Task A_backend_that_fails_loses_the_sample_and_the_server_goes_on()
    {
        var server = ServerWithDiagnostics(on: true);
        server.Api.Fail = () => new BackendUnavailableException("log_ingest_diagnostic: HTTP 503");

        server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes("hello"));
        await server.SendSamplesAsync();

        Assert.Equal(0, server.SampleSender.Waiting);
        Assert.Empty(server.Api.Samples);

        server.Api.Fail = () => new InvalidOperationException("unexpected");
        server.Handler.Handle(Port, Home, Encoding.UTF8.GetBytes("again"));
        await server.SendSamplesAsync();
        Assert.Empty(server.Api.Samples);
    }
}
