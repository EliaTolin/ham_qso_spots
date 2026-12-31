using System.Text;

namespace HamQso.UdpIngest.Parsing;

/// <summary>
/// The fields of an ADIF text (ADI), read as the app reads them (lib/common/adif/adif_codec.dart, AdifCodec.parse)
/// and the edge functions (_shared/adif-reader.ts): F285 1.15 (L21), the cases are in adif_read_cases.json of
/// ham_qso_supabase, copied in the tests.
/// <list type="bullet">
/// <item>the header is whatever comes before <c>&lt;EOH&gt;</c>; names and markers in any case, data types ignored;
/// text outside the tags ignored;</item>
/// <item>a data length is tried as UTF-8 bytes (the standard, WSJT-X), then as characters, then as Latin-1 bytes: the
/// first reading followed by a tag (or the end) wins; when none is, the length may count the characters of another
/// encoding and the value goes on to the next tag: no byte is lost (B683);</item>
/// <item>a broken record is left out, the others are kept;</item>
/// <item>a field written twice: the first value wins, a different later one is kept as
/// <c>APP_HAMQSO_DUP_&lt;NAME&gt;</c> (then <c>_2</c>...).</item>
/// </list>
/// Values are kept as written (<see cref="QsoMapper"/> trims them). Bounded for a UDP packet: at most
/// <see cref="MaxRecords"/> records of <see cref="MaxFields"/> fields.
/// </summary>
internal static class AdifReader
{
    public const int MaxRecords = 50;
    public const int MaxFields = 200;

    private const byte Lt = (byte)'<';
    private const byte Gt = (byte)'>';

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public sealed record Result(IReadOnlyDictionary<string, string> Header, IReadOnlyList<IReadOnlyDictionary<string, string>> Records);

    public static bool HasRecordEnd(string text) => text.Contains("<eor>", StringComparison.OrdinalIgnoreCase);

    public static Result Read(string text) => Read(Encoding.UTF8.GetBytes(text));

    public static Result Read(ReadOnlySpan<byte> adif)
    {
        var n = adif.Length;
        var header = new Dictionary<string, string>(StringComparer.Ordinal);
        var records = new List<IReadOnlyDictionary<string, string>>();
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        var strayLt = false; // a broken tag ('<' without its '>') seen since the last marker
        var pos = n >= 3 && adif[0] == 0xEF && adif[1] == 0xBB && adif[2] == 0xBF ? 3 : 0;
        while (pos < n && records.Count < MaxRecords)
        {
            if (adif[pos] != Lt)
            {
                pos++; // text outside the tags
                continue;
            }
            var end = pos + 1;
            while (end < n && adif[end] != Gt && adif[end] != Lt) end++;
            if (end >= n || adif[end] == Lt)
            {
                if (current.Count == 0)
                {
                    // Between records (or in the header text): a '<' without its '>' is a broken tag when it has a ':'
                    // (a field), and its record is left out at <EOR>; else it is text (F285 1.15).
                    if (adif[(pos + 1)..end].Contains((byte)':')) strayLt = true;
                    pos = end;
                }
                else
                {
                    pos = SkipRecord(adif, end, current);
                }
                continue;
            }
            var tag = Encoding.Latin1.GetString(adif[(pos + 1)..end]);
            var colon = tag.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                var marker = tag.Trim().ToUpperInvariant();
                if (marker == "EOH")
                {
                    header = current;
                    current = new Dictionary<string, string>(StringComparer.Ordinal);
                    strayLt = false; // it was header text
                }
                else if (marker == "EOR")
                {
                    if (!strayLt && current.Count > 0) records.Add(current);
                    strayLt = false;
                    current = new Dictionary<string, string>(StringComparer.Ordinal);
                }
                pos = end + 1;
                continue;
            }
            var name = tag[..colon].Trim().ToUpperInvariant();
            var rest = tag[(colon + 1)..];
            var typeColon = rest.IndexOf(':', StringComparison.Ordinal);
            var lengthText = (typeColon < 0 ? rest : rest[..typeColon]).Trim();
            if (name.Length == 0 || lengthText.Length == 0 || !lengthText.All(char.IsAsciiDigit))
            {
                pos = SkipRecord(adif, end + 1, current);
                continue;
            }
            var start = end + 1;
            // Truncated (also a length past an int, as the app and the edge functions): the record is left out,
            // reading stops.
            if (!int.TryParse(lengthText, out var length) || length > n - start) break;
            var (value, consumed) = ReadValue(adif, start, length);
            if (!current.TryGetValue(name, out var earlier))
            {
                if (current.Count < MaxFields) current[name] = value;
            }
            else if (earlier != value && current.Count < MaxFields)
            {
                current[DuplicateField(name, current.ContainsKey)] = value;
            }
            pos = start + consumed;
        }
        return new Result(header, records);
    }

    /// <summary>The name a later, different value of <paramref name="field"/> is kept under (AdifCodec.duplicateField).</summary>
    internal static string DuplicateField(string field, Func<string, bool> taken)
    {
        var first = "APP_HAMQSO_DUP_" + field;
        if (!taken(first)) return first;
        var n = 2;
        while (taken($"{first}_{n}")) n++;
        return $"{first}_{n}";
    }

    /// <summary>Leaves out the current record: resumes after the next <c>&lt;EOR&gt;</c>.</summary>
    private static int SkipRecord(ReadOnlySpan<byte> adif, int from, Dictionary<string, string> current)
    {
        current.Clear();
        var eor = IndexOfEor(adif, from);
        return eor < 0 ? adif.Length : eor + 5;
    }

    /// <summary>A value of <paramref name="length"/> at <paramref name="start"/>: its text and the bytes it takes.</summary>
    private static (string Value, int Consumed) ReadValue(ReadOnlySpan<byte> adif, int start, int length)
    {
        var slice = adif.Slice(start, length);
        var asBytes = DecodeUtf8(slice);
        var end = start + length;
        var fits = Fits(adif, end);
        if (asBytes is not null && fits) return (asBytes, length);
        var charsEnd = Utf8CharsEnd(adif, start, length) is { } e && Fits(adif, e) ? e : (int?)null;
        if (charsEnd is { } c && DecodeUtf8(adif[start..c]) is { } asChars) return (asChars, c - start);
        // Not UTF-8, or a length that ends nowhere.
        var last = fits ? end : charsEnd ?? EndByOtherLength(adif, start, end);
        var data = adif[start..last];
        return (DecodeUtf8(data) ?? Encoding.Latin1.GetString(data), last - start);
    }

    /// <summary>
    /// The end of a value whose length, in bytes, stops at <paramref name="end"/> before any tag: the next tag (the blanks
    /// before it left out) when the length counts something else, the UTF-16 units of a program in Java or JavaScript (an
    /// emoji is 2) or the characters of an encoding with more bytes each (EUC-KR, Shift JIS). <paramref name="end"/> when
    /// the rest is text outside the tags: an ASCII value, UTF-8, or a blank and then only ASCII (<c>Müller note</c>),
    /// unless the length is that of characters of two bytes.
    /// </summary>
    private static int EndByOtherLength(ReadOnlySpan<byte> adif, int start, int end)
    {
        if (Ascii.IsValid(adif[start..end])) return end;
        var tag = adif[end..].IndexOf(Lt);
        var last = tag < 0 ? adif.Length : end + tag;
        while (last > end && IsBlank(adif[last - 1])) last--;
        if (DecodeUtf8(adif[start..last]) is { } asUtf8) return asUtf8.Length == end - start ? last : end;
        var outside = IsBlank(adif[end]) && Ascii.IsValid(adif[end..last]) && NonAscii(adif[start..end]) != 2 * (last - end);
        return outside ? end : last;
    }

    private static int NonAscii(ReadOnlySpan<byte> data)
    {
        var count = 0;
        foreach (var b in data)
        {
            if (b >= 0x80) count++;
        }
        return count;
    }

    private static bool IsBlank(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    /// <summary>The next non-blank byte after a value is a tag or the end.</summary>
    private static bool Fits(ReadOnlySpan<byte> adif, int at)
    {
        while (at < adif.Length && IsBlank(adif[at])) at++;
        return at >= adif.Length || adif[at] == Lt;
    }

    /// <summary>The end of <paramref name="count"/> UTF-8 characters, null when the bytes do not have
    /// their shape (only the shape: bytes of another encoding can have it and still not decode) or the text ends first.</summary>
    private static int? Utf8CharsEnd(ReadOnlySpan<byte> adif, int start, int count)
    {
        var p = start;
        for (var i = 0; i < count; i++)
        {
            if (p >= adif.Length) return null;
            var lead = adif[p];
            var size = lead < 0x80 ? 1 : (lead & 0xE0) == 0xC0 ? 2 : (lead & 0xF0) == 0xE0 ? 3 : (lead & 0xF8) == 0xF0 ? 4 : 0;
            if (size == 0 || p + size > adif.Length) return null;
            for (var k = 1; k < size; k++)
            {
                if ((adif[p + k] & 0xC0) != 0x80) return null;
            }
            p += size;
        }
        return p;
    }

    private static string? DecodeUtf8(ReadOnlySpan<byte> data)
    {
        try
        {
            return StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static int IndexOfEor(ReadOnlySpan<byte> adif, int from)
    {
        for (var i = from; i + 4 < adif.Length; i++)
        {
            if (adif[i] == Lt && (adif[i + 1] | 0x20) == 'e' && (adif[i + 2] | 0x20) == 'o' && (adif[i + 3] | 0x20) == 'r'
                && adif[i + 4] == Gt) return i;
        }
        return -1;
    }
}
