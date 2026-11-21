using System.Text;

namespace HamQso.Spots.Infrastructure.CallsignDirectory;

/// <summary>F154: text helpers the register providers share (old code pages, delimited rows with quotes).</summary>
public static class RegistryText
{
    /// <summary>
    /// A Windows or DOS code page (1250 Poland, 1252 Finland, 865 Norway, ISO-8859-2 Hungary): they come with
    /// <see cref="CodePagesEncodingProvider"/>, registered here once for the whole process.
    /// </summary>
    public static Encoding CodePage(int codePage)
    {
        EnableCodePages();
        return Encoding.GetEncoding(codePage);
    }

    /// <summary>Makes the code pages known to readers that pick the encoding themselves (an XML declaration).</summary>
    public static void EnableCodePages() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Splits a delimited text row (RFC 4180 quoting: <c>"a ""b"""</c> is <c>a "b"</c>) into its fields.</summary>
    public static IReadOnlyList<string> Split(string line, char separator)
    {
        ArgumentNullException.ThrowIfNull(line);
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < line.Length && line[i + 1] == '"') field.Append(line[++i]);
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == separator)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else field.Append(c);
        }
        fields.Add(field.ToString());
        return fields;
    }
}
