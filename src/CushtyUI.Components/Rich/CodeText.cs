using System.Runtime.InteropServices;

namespace CushtyUI.Text;

/// <summary>
/// A code block's text and colours, for drawing: pieces of so many lines, a paragraph each under the other. A long
/// block read again with more at its end, as a reply streams in, keeps the pieces before the last, and the page the
/// spans it made of them, so a line that comes costs its own piece and not the whole block.
/// </summary>
internal sealed class CodeText
{
    /// <summary>A piece ends at the first line break from this many lines on: a shorter block is one piece.</summary>
    internal const int PieceLines = 64;

    private readonly List<StyledText> _pieces = [];

    private CodeText()
    {
    }

    /// <summary>The pieces, top to bottom. The line break between two is in neither.</summary>
    public IReadOnlyList<StyledText> Pieces => _pieces;

    /// <summary>
    /// Reads <paramref name="code"/>, keeping what it can of <paramref name="previous"/>, the text of the same block
    /// in the same language as it was before.
    /// </summary>
    public static CodeText Read(string code, string language, CodeText? previous)
    {
        var text = new CodeText();
        int start = previous == null ? 0 : text.Keep(previous, code);
        CodeTokenizer.Traits traits = CodeTokenizer.TraitsOf(language);
        var runs = new List<StyledRun>();
        int lines = 1;
        for (int at = start; at < code.Length;)
        {
            // Only a line break that is a token of its own ends a piece: a string that goes on over it stays whole.
            if (code[at] == '\n' && lines++ == PieceLines)
            {
                text.Add(code[start..at], runs);
                start = ++at;
                lines = 1;
                continue;
            }

            (CodeToken kind, int length) = CodeTokenizer.Next(code, at, traits);
            if (kind != CodeToken.Plain)
            {
                runs.Add(new StyledRun(at - start, length, (int)kind));
            }

            at += length;
        }

        text.Add(code[start..], runs);
        return text;
    }

    // Takes the pieces the new code starts with too, whole; returns where the next one starts. The last is read again,
    // as what comes after it may change what it is: a name becomes a call at its bracket.
    private int Keep(CodeText previous, string code)
    {
        int start = 0;
        for (int index = 0; index < previous._pieces.Count - 1; index++)
        {
            StyledText piece = previous._pieces[index];
            int end = start + piece.Text.Length;
            if (end >= code.Length || code[end] != '\n' || !code.AsSpan(start).StartsWith(piece.Text))
            {
                break;
            }

            _pieces.Add(piece);
            start = end + 1;
        }

        return start;
    }

    private void Add(string piece, List<StyledRun> runs)
    {
        _pieces.Add(new StyledText(piece, CollectionsMarshal.AsSpan(runs)));
        runs.Clear();
    }
}
