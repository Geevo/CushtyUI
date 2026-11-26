using System.Globalization;
using System.Text;

namespace GpuCs.Text;

/// <summary>
/// Finds the word boundaries of a piece of text by Unicode's rules (UAX #29), for Ctrl+arrows, Ctrl+Backspace
/// and a double-click. gpu-cs's text library installs one through libunibreak, with ICU's dictionaries for Thai,
/// Lao, Khmer, Myanmar, Chinese and Japanese; without one, <see cref="WordBoundaries"/> breaks where a
/// character's kind changes.
/// </summary>
public interface IWordBreaker
{
    /// <summary>
    /// Sets <c>breaks[i]</c> to 1 where a word boundary falls after character <c>i</c> of <paramref name="text"/>,
    /// else 0. The last character's entry is 1. Called from more than one thread at once.
    /// </summary>
    void FindBreaks(ReadOnlySpan<char> text, Span<byte> breaks);
}

/// <summary>Which platform's word movement and selection a text field follows.</summary>
public enum WordStyle : byte
{
    /// <summary>Ctrl+Right to the next word's start; a double-click takes the word alone.</summary>
    Linux,
    /// <summary>Ctrl+Right to the next word's start; a double-click takes the word and the spaces after it.</summary>
    Windows,
    /// <summary>Option+Right to the end of the word; a double-click takes the word alone.</summary>
    MacOS,
}

/// <summary>
/// The segments of a line of text, as a person moves through it word by word: a word, a run of spaces, or a run of
/// punctuation. Each word is a segment of its own (<c>don't</c>, <c>3.14</c>, <c>हिन्दी</c>, <c>東京</c>), spaces next
/// to spaces are one, and so is punctuation next to punctuation. A line break is a segment by itself.
/// </summary>
public static class WordBoundaries
{
    // How far either side of a position the breaker is asked about: a word longer than this is cut at its edge.
    private const int Reach = 2048;

    private static volatile IWordBreaker? s_breaker;

    [ThreadStatic]
    private static byte[]? s_breaks;

    /// <summary>The breaker in use, or null to break where a character's kind changes.</summary>
    public static IWordBreaker? Breaker
    {
        get => s_breaker;
        set => s_breaker = value;
    }

    /// <summary>The platform this process runs on, as <see cref="TextEditor"/> moves by word.</summary>
    public static WordStyle PlatformStyle { get; } = Platform();

    private static WordStyle Platform()
    {
        if (OperatingSystem.IsMacOS())
        {
            return WordStyle.MacOS;
        }

        return OperatingSystem.IsWindows() ? WordStyle.Windows : WordStyle.Linux;
    }

    internal enum SegmentKind : byte { Space, Word, Punctuation, LineBreak }

    /// <summary>The segment holding character <paramref name="index"/> (less than the text's length).</summary>
    internal static (int Start, int End, SegmentKind Kind) SegmentAt(ReadOnlySpan<char> text, int index)
    {
        if (text[index] == '\n')
        {
            return (index, index + 1, SegmentKind.LineBreak);
        }

        int lineStart = index > 0 ? text[..index].LastIndexOf('\n') + 1 : 0;
        int lineEnd = text[index..].IndexOf('\n');
        lineEnd = lineEnd < 0 ? text.Length : index + lineEnd;
        int from = Math.Max(lineStart, index - Reach);
        int to = Math.Min(lineEnd, index + Reach);
        ReadOnlySpan<char> window = text[from..to];
        Span<byte> breaks = Breaks(window);

        (int start, int end) = Around(breaks, index - from);
        SegmentKind kind = KindOf(window[start..end]);
        if (kind != SegmentKind.Word)
        {
            while (start > 0 && KindOf(window[Around(breaks, start - 1).Start..start]) == kind)
            {
                start = Around(breaks, start - 1).Start;
            }

            while (end < window.Length && KindOf(window[end..Around(breaks, end).End]) == kind)
            {
                end = Around(breaks, end).End;
            }
        }

        return (from + start, from + end, kind);
    }

    // The breaker's segment around a character of the window.
    private static (int Start, int End) Around(Span<byte> breaks, int index)
    {
        int start = index;
        while (start > 0 && breaks[start - 1] == 0)
        {
            start--;
        }

        int end = index;
        while (end < breaks.Length - 1 && breaks[end] == 0)
        {
            end++;
        }

        return (start, end + 1);
    }

    private static Span<byte> Breaks(ReadOnlySpan<char> text)
    {
        byte[] scratch = s_breaks is { } held && held.Length >= text.Length
            ? held
            : s_breaks = new byte[Math.Max(64, text.Length)];
        Span<byte> breaks = scratch.AsSpan(0, text.Length);
        IWordBreaker? breaker = s_breaker;
        if (breaker != null)
        {
            breaker.FindBreaks(text, breaks);
        }
        else
        {
            KindBreaks(text, breaks);
        }

        if (breaks.Length > 0)
        {
            breaks[^1] = 1;
        }

        return breaks;
    }

    // Without a breaker: a boundary where a character's kind changes, none inside a surrogate pair or before a
    // combining mark, and none round an apostrophe or full stop between letters (don't, e.g).
    private static void KindBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        for (int i = 0; i < text.Length - 1; i++)
        {
            char next = text[i + 1];
            bool pair = char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(next);
            bool joined = pair || IsMark(next) || BetweenLetters(text, i) || BetweenLetters(text, i + 1)
                || KindOf(text[i]) == KindOf(next);
            breaks[i] = (byte)(joined ? 0 : 1);
        }
    }

    // An apostrophe or full stop with a letter each side, which UAX #29 keeps in the word.
    private static bool BetweenLetters(ReadOnlySpan<char> text, int index)
    {
        bool joiner = text[index] is '\'' or '\u2019' or '.';
        return joiner && index > 0 && index + 1 < text.Length
            && char.IsLetter(text[index - 1]) && char.IsLetter(text[index + 1]);
    }

    private static bool IsMark(char character) => CharUnicodeInfo.GetUnicodeCategory(character)
        is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static SegmentKind KindOf(char character)
    {
        if (char.IsWhiteSpace(character))
        {
            return SegmentKind.Space;
        }

        bool word = char.IsLetterOrDigit(character) || character == '_' || char.IsSurrogate(character)
            || IsMark(character);
        return word ? SegmentKind.Word : SegmentKind.Punctuation;
    }

    // A segment is a word if it holds a letter, digit, mark or underscore, spaces if it is all spaces, and
    // punctuation otherwise: an emoji is punctuation, so two of them are one stop.
    private static SegmentKind KindOf(ReadOnlySpan<char> segment)
    {
        bool spaces = true;
        foreach (Rune rune in segment.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            bool word = Rune.IsLetterOrDigit(rune) || rune.Value == '_' || category
                is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.LetterNumber;
            if (word)
            {
                return SegmentKind.Word;
            }

            spaces &= Rune.IsWhiteSpace(rune);
        }

        return spaces ? SegmentKind.Space : SegmentKind.Punctuation;
    }
}
