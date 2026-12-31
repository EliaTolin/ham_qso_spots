using System.Buffers.Binary;
using System.Text;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// A WSJT-X UDP message (Network/NetworkMessage.hpp, QDataStream big endian), also sent by JTDX and MSHV:
/// magic, schema, type, the Id of the program (a utf8 QByteArray), then the fields of the type. Only the header
/// and <c>Logged ADIF</c> (type 12, the ADIF text of a logged QSO) are read: every other type is ignored.
/// <see cref="LoggedAdif"/> stays bytes: <see cref="AdifReader"/> reads also a text that is not utf8 (B683).
/// </summary>
internal sealed record WsjtxMessage(uint Schema, uint Type, string Id, byte[]? LoggedAdif)
{
    public const uint Magic = 0xADBCCBDA;
    public const uint LoggedAdifType = 12;

    public static bool HasMagic(ReadOnlySpan<byte> packet) =>
        packet.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(packet) == Magic;

    /// <summary>The message, or null when the packet is not a whole WSJT-X header (or a type 12 without its text).</summary>
    public static WsjtxMessage? Read(ReadOnlySpan<byte> packet)
    {
        if (!HasMagic(packet) || packet.Length < 12) return null;
        var schema = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
        var type = BinaryPrimitives.ReadUInt32BigEndian(packet[8..]);
        var at = 12;
        if (!TryReadBytes(packet, ref at, out var idBytes)) return null;
        var id = Encoding.UTF8.GetString(idBytes ?? []);
        if (type != LoggedAdifType) return new WsjtxMessage(schema, type, id, null);
        if (!TryReadBytes(packet, ref at, out var adif) || adif is null) return null;
        return new WsjtxMessage(schema, type, id, adif);
    }

    /// <summary>A QByteArray: length (u32, 0xffffffff = null) and bytes; false when it runs past the packet.</summary>
    private static bool TryReadBytes(ReadOnlySpan<byte> packet, ref int at, out byte[]? data)
    {
        data = null;
        if (packet.Length - at < 4) return false;
        var length = BinaryPrimitives.ReadUInt32BigEndian(packet[at..]);
        at += 4;
        if (length == uint.MaxValue) return true;
        if (length > (uint)(packet.Length - at)) return false;
        data = packet.Slice(at, (int)length).ToArray();
        at += (int)length;
        return true;
    }
}
