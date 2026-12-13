using GpuCs;

namespace GpuCs.UI;

/// <summary>
/// A paragraph's text and the looks of its stretches, given whole to <c>ui.Paragraph(text, looks)</c>: highlighted
/// code, a log with its levels coloured. Make it when the text or its highlighting changes, off the app's thread if
/// it's big, and give the same one each render: the paragraph keeps the spans it made from it, so a render costs
/// nothing for them however many there are. It can't be changed once made.
/// </summary>
/// <remarks>
/// A run names its look by number, an index into the looks the render gives, as a highlighter names a token's kind
/// and a theme says how each kind looks: the colours are read at render, and a theme change needs no new text.
/// </remarks>
/// <example>
/// <code>
/// // When the file is highlighted: a run a token, its look the token's kind.
/// _code = new StyledText(source, tokens.Select(token => new StyledRun(token.Start, token.Length, (int)token.Kind)));
///
/// // In Render:
/// ReadOnlySpan&lt;SpanLook&gt; looks =
///     [new(theme.Text), new(theme.Accent, Bold: true), new(theme.MutedText, Italic: true)];
/// ui.Paragraph(_code, looks, id: "code", wrap: true, font: FontId.Monospace);
/// </code>
/// </example>
public sealed class StyledText
{
    private static long s_made;
    private readonly StyledRun[] _runs;

    /// <summary>
    /// The text and its runs, in order and not overlapping; text in no run takes the paragraph's own look.
    /// </summary>
    public StyledText(string text, IEnumerable<StyledRun> runs)
        : this(text, [.. runs])
    {
    }

    /// <inheritdoc cref="StyledText(string, IEnumerable{StyledRun})"/>
    public StyledText(string text, ReadOnlySpan<StyledRun> runs)
    {
        ArgumentNullException.ThrowIfNull(text);
        int end = 0;
        foreach (StyledRun run in runs)
        {
            if (run.Start < end || run.Length < 0 || run.Start + run.Length > text.Length)
            {
                throw new ArgumentException(
                    $"A run from {run.Start}, {run.Length} long, overlaps the one before it or runs past the text's "
                        + $"{text.Length} characters: runs go in order and don't overlap.",
                    nameof(runs));
            }

            end = run.Start + run.Length;
        }

        Text = text;
        _runs = runs.ToArray();
        Id = Interlocked.Increment(ref s_made);
    }

    /// <summary>The whole text.</summary>
    public string Text { get; }

    /// <summary>The runs, in order.</summary>
    public ReadOnlySpan<StyledRun> Runs => _runs;

    // Which one this is, for the paragraph to know it again.
    internal long Id { get; }
}

/// <summary>
/// A stretch of a <see cref="StyledText"/>: <paramref name="Length"/> characters from <paramref name="Start"/>, drawn
/// with the look at <paramref name="Look"/> in the looks the paragraph is given, or the paragraph's own past their end.
/// </summary>
public readonly record struct StyledRun(int Start, int Length, int Look);

/// <summary>
/// A stretch of a text field's text with a wavy line under it, in its kind's colour: an error, a warning or a hint, as
/// an editor marks what a compiler or a linter found. <see cref="Element{TMsg}.TextMarks"/> gives a field its marks.
/// </summary>
public readonly record struct TextMark(int Start, int Length, NoticeKind Kind = NoticeKind.Error);

/// <summary>
/// A stretch of a text field's text that a search found, highlighted behind it in the theme's match colour.
/// <see cref="Element{TMsg}.TextMatches"/> gives a field its matches.
/// </summary>
public readonly record struct TextMatch(int Start, int Length);

/// <summary>
/// How a run of a <see cref="StyledText"/> looks: its colour, the paragraph's where none, and whether it's bold,
/// italic, underlined or struck through.
/// </summary>
public readonly record struct SpanLook(
    ColorF? TextColor = null, bool Bold = false, bool Italic = false, bool Underline = false,
    bool Strikethrough = false);
