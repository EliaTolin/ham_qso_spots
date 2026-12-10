using System.Text;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// The records of an ADIF text (ADI): <c>&lt;NAME:length[:type]&gt;value</c> fields up to <c>&lt;EOR&gt;</c>, after
/// the header when there is one (<c>&lt;EOH&gt;</c>). Lengths count bytes (UTF-8, as WSJT-X writes them); a program
/// that counts characters instead is still read right (<see cref="ValueLength"/>). Field names in upper case; an
/// empty value is no field. Bounded: at most <see cref="MaxRecords"/> records of <see cref="MaxFields"/> fields.
/// </summary>
internal static class AdifReader
{
    public const int MaxRecords = 50;
    public const int MaxFields = 200;

    public sealed record Result(IReadOnlyDictionary<string, string> Header, IReadOnlyList<IReadOnlyDictionary<string, string>> Records);

    public static bool HasRecordEnd(string text) => text.Contains("<eor>", StringComparison.OrdinalIgnoreCase);

    public static Result Read(string text) => Read(Encoding.UTF8.GetBytes(text));

    public static Result Read(ReadOnlySpan<byte> adif)
    {
        var header = new Dictionary<string, string>(StringComparer.Ordinal);
        var records = new List<IReadOnlyDictionary<string, string>>();
        var hasHeader = IndexOfTag(adif, "EOH"u8) >= 0;
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        var at = 0;
        while (records.Count < MaxRecords)
        {
            var open = adif[at..].IndexOf((byte)'<');
            if (open < 0) break;
            at += open + 1;
            var close = adif[at..].IndexOf((byte)'>');
            if (close < 0) break;
            var tag = Encoding.ASCII.GetString(adif.Slice(at, close)).Trim();
            at += close + 1;
            var parts = tag.Split(':');
            var name = parts[0].Trim().ToUpperInvariant();
            if (parts.Length == 1)
            {
                if (name == "EOH" && hasHeader)
                {
                    foreach (var (k, v) in current) header[k] = v;
                    current.Clear();
                    hasHeader = false;
                }
                else if (name == "EOR" && !hasHeader)
                {
                    if (current.Count > 0) records.Add(current);
                    current = new Dictionary<string, string>(StringComparer.Ordinal);
                }
                continue;
            }
            if (!int.TryParse(parts[1], out var length) || length < 0) continue;
            length = ValueLength(adif[at..], length);
            var value = Encoding.UTF8.GetString(adif.Slice(at, length)).Trim();
            at += length;
            if (name.Length == 0 || value.Length == 0 || current.Count >= MaxFields) continue;
            current[name] = value;
        }
        return new Result(header, records);
    }

    /// <summary>
    /// The bytes of a value of <paramref name="length"/>: UTF-8 bytes, unless that ends inside a character or before
    /// text that is not the next tag while counting characters ends right (a program counting characters).
    /// </summary>
    internal static int ValueLength(ReadOnlySpan<byte> rest, int length)
    {
        var bytes = Math.Min(length, rest.Length);
        if (EndsClean(rest, bytes)) return bytes;
        var chars = 0;
        for (var n = 0; n < length && chars < rest.Length; n++)
        {
            chars++;
            while (chars < rest.Length && (rest[chars] & 0xC0) == 0x80) chars++;
        }
        return chars != bytes && EndsClean(rest, chars) ? chars : bytes;
    }

    private static bool EndsClean(ReadOnlySpan<byte> rest, int at) =>
        at >= rest.Length || rest[at] is (byte)'<' or (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t';

    private static int IndexOfTag(ReadOnlySpan<byte> adif, ReadOnlySpan<byte> name)
    {
        for (var i = adif.IndexOf((byte)'<'); i >= 0 && i + name.Length + 1 < adif.Length;)
        {
            var rest = adif[(i + 1)..];
            if (rest.Length > name.Length && rest[name.Length] == '>' && Ascii.EqualsIgnoreCase(rest[..name.Length], name)) return i;
            var next = rest.IndexOf((byte)'<');
            if (next < 0) return -1;
            i += next + 1;
        }
        return -1;
    }
}
