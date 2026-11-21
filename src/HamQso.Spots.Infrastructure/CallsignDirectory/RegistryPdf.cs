using UglyToad.PdfPig;

namespace HamQso.Spots.Infrastructure.CallsignDirectory;

/// <summary>
/// A word of a PDF page: its text, where its letters' baseline starts and ends, and the baseline's height, in points
/// from the bottom left corner. The baseline, not the glyph boxes: some registers' fonts declare boxes far wider than
/// the letters, so that the boxes of words a space apart overlap.
/// </summary>
public sealed record PdfWord(string Text, double Left, double Right, double Baseline);

/// <summary>
/// The text of the registers published as PDF (Germany, Chile) as positioned words, so that their formats read
/// columns by position and stay pure functions of the words.
/// </summary>
public static class RegistryPdf
{
    /// <summary>The words of each page of <paramref name="pdf"/>, one page at a time.</summary>
    public static IEnumerable<IReadOnlyList<PdfWord>> Pages(Stream pdf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        using var document = PdfDocument.Open(pdf);
        foreach (var page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return page.GetWords()
                .Select(w => new PdfWord(
                    w.Text, w.Letters[0].StartBaseLine.X, w.Letters.Max(l => l.EndBaseLine.X), w.Letters[0].StartBaseLine.Y))
                .ToList();
        }
    }

    /// <summary>
    /// <paramref name="words"/> as lines, top to bottom, each left to right: a word belongs to a line when its baseline
    /// is within <paramref name="tolerance"/> points of the line's first word. Words the extraction cut without a
    /// space between them ("Antofagast" "a", "Friedr." "-Ebert-Str.") are joined back.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<PdfWord>> Lines(IEnumerable<PdfWord> words, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(words);
        var lines = new List<IReadOnlyList<PdfWord>>();
        var line = new List<PdfWord>();
        foreach (var word in words.OrderByDescending(w => w.Baseline).ThenBy(w => w.Left))
        {
            if (line.Count > 0 && line[0].Baseline - word.Baseline > tolerance)
            {
                lines.Add(Joined(line));
                line = [];
            }
            line.Add(word);
        }
        if (line.Count > 0) lines.Add(Joined(line));
        return lines;
    }

    /// <summary>The gap under which two words are one: the extraction cuts some words with no space at all.</summary>
    private const double Cut = 0.6;

    private static List<PdfWord> Joined(List<PdfWord> line)
    {
        line.Sort((a, b) => a.Left.CompareTo(b.Left));
        var joined = new List<PdfWord>(line.Count);
        foreach (var word in line)
        {
            if (joined.Count > 0 && joined[^1] is var last && word.Left - last.Right < Cut)
            {
                joined[^1] = last with { Text = last.Text + word.Text, Right = Math.Max(last.Right, word.Right) };
            }
            else
            {
                joined.Add(word);
            }
        }
        return joined;
    }
}
