using System.Text;
using HamQso.UdpIngest.Ingest;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// F314 (Elia): of a packet the server does not recognize, the diagnostic log gets its first
/// <see cref="SampleChars"/> characters, with why it was not read and its size. The line has the prefix of the area
/// udp, as the lines of the app. Control characters become '.', so a binary packet stays one readable line.
/// </summary>
internal static class PacketSample
{
    public const int SampleChars = 200;

    /// <summary>The reason given when the decoder threw (the error tracking has it): no <see cref="DecodedPacket.Ignored"/>.</summary>
    public const string DecodeError = "decode_error";

    public static UdpSample Of(int port, string? ignored, ReadOnlySpan<byte> packet) =>
        new(port, $"UDP: unrecognized packet on port {port} ({ignored ?? DecodeError}, {packet.Length} bytes): {Text(packet)}");

    /// <summary>The first <see cref="SampleChars"/> characters (code points) of the packet read as UTF-8.</summary>
    public static string Text(ReadOnlySpan<byte> packet)
    {
        // A character is at most 4 bytes in UTF-8: no need to read more.
        var text = Encoding.UTF8.GetString(packet[..Math.Min(packet.Length, SampleChars * 4)]);
        var sample = new StringBuilder(SampleChars);
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count++ == SampleChars) break;
            sample.Append(Rune.IsControl(rune) ? "." : rune.ToString());
        }
        return sample.ToString();
    }
}
