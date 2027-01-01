using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI.Text;

/// <summary>Index of a font registered with the host's font library. 0 = regular, 1 = bold by convention.</summary>
public readonly record struct FontId(int Value)
{
    /// <summary>The app's text font.</summary>
    public static FontId Regular => new(0);
    /// <summary>The text font in bold.</summary>
    public static FontId Bold => new(1);
    /// <summary>Registered by <c>FontLibrary.CreateDefault</c> (the regular font if no italic is found).</summary>
    public static FontId Italic => new(2);
    /// <summary>The text font, bold and italic.</summary>
    public static FontId BoldItalic => new(3);

    /// <summary>
    /// The system's monospace face, registered by <c>FontLibrary.CreateDefault</c> (Noto Sans Mono, Liberation Mono,
    /// DejaVu Sans Mono, Consolas or Menlo; the regular font where none is found): for code, checksums and columns of
    /// figures, as CSS's <c>ui-monospace</c>.
    /// </summary>
    public static FontId Monospace => new(4);

    /// <summary>
    /// The monospace family's bold, registered by <c>FontLibrary.CreateDefault</c> (its regular where it has none).
    /// </summary>
    public static FontId MonospaceBold => new(5);

    /// <summary>The monospace family's italic (its regular leaned where it has none, as Noto Sans Mono).</summary>
    public static FontId MonospaceItalic => new(6);

    /// <summary>The monospace family, bold and italic.</summary>
    public static FontId MonospaceBoldItalic => new(7);

    /// <summary>
    /// The italic of the same family: the UI's, the monospace one or one asked for by name (a font registered by
    /// itself is returned unchanged).
    /// </summary>
    public FontId WithItalic() => HasStyles ? new FontId(Value | ItalicBit) : this;

    /// <summary>
    /// The bold of the same family: the UI's, the monospace one or one asked for by name (a font registered by itself
    /// becomes <see cref="Bold"/>).
    /// </summary>
    public FontId WithBold() => HasStyles ? new FontId(Value | BoldBit) : Bold;

    /// <summary>Bold or italic as <paramref name="other"/> is, for a family put in the place of another.</summary>
    internal FontId WithStyleOf(FontId other) =>
        HasStyles && other.HasStyles ? new FontId(Value | (other.Value & (BoldBit | ItalicBit))) : this;

    /// <summary>The first id of the families asked for by name, past any font registered one by one.</summary>
    internal const int FirstNamed = 0x4000;

    internal bool IsBold => HasStyles && (Value & BoldBit) != 0;

    internal bool IsItalic => HasStyles && (Value & ItalicBit) != 0;

    // The UI's family, the monospace one and each asked for by name take four ids together: regular, bold, italic and
    // bold italic, so the lowest two bits are the style.
    private const int BoldBit = 1, ItalicBit = 2;

    private bool HasStyles => Value is >= 0 and <= 7 or >= FirstNamed;
}

/// <summary>
/// One style run of a paragraph: characters up to <see cref="End"/> (UTF-16, exclusive) are shaped with this
/// font and size. Runs are given in order and the last one ends at the text's length. <see cref="PadStart"/> and
/// <see cref="PadEnd"/> are space before the run's first character and after its last, as CSS pads an inline box:
/// the room a filled span (inline code) gets round its text. <see cref="Rise"/> lifts the run's glyphs off the line's
/// baseline, in logical px (lowers them when negative), as a superscript or subscript sits: the line makes room for it.
/// <see cref="Language"/> is the OpenType language its glyphs are chosen for, 0 for the app's
/// (<see cref="TextLanguage"/>).
/// </summary>
public readonly record struct TextRun(
    int End,
    FontId Font,
    float Size,
    float PadStart = 0,
    float PadEnd = 0,
    float Rise = 0,
    uint Language = 0);

/// <summary>
/// Underline and strikethrough position and thickness in logical px (offsets are below the baseline when positive).
/// </summary>
public readonly record struct DecorationMetrics(float UnderlineOffset, float UnderlineThickness, float StrikeOffset,
    float StrikeThickness)
{
    /// <summary>Common proportions when the font has none.</summary>
    public static DecorationMetrics Approximate(float size) =>
        new(size * 0.1f, MathF.Max(size / 14f, 0.5f), -size * 0.3f, MathF.Max(size / 14f, 0.5f));
}

/// <summary>Lines drawn with text, in the text colour.</summary>
[Flags]
public enum TextDecoration : byte
{
    /// <summary>No line.</summary>
    None = 0,
    /// <summary>A line under the text.</summary>
    Underline = 1,
    /// <summary>A line through the middle of the text.</summary>
    Strikethrough = 2,
}

/// <summary>
/// Vertical metrics in logical pixels at a given size. <see cref="Descent"/> is positive (below the baseline).
/// </summary>
public readonly record struct FontMetrics(float Ascent, float Descent, float LineGap)
{
    /// <summary>From one baseline to the next: the ascent, the descent and the gap together.</summary>
    public float LineHeight => Ascent + Descent + LineGap;
}

/// <summary>
/// One shaped glyph of a paragraph, in logical (reading) order. <see cref="X"/> is the logical pen
/// position plus <see cref="OffsetX"/>, in logical px.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct ShapedGlyph
{
    /// <summary>
    /// Glyph index in the low 16 bits. The high 16 bits are 0 for the run's font, or the
    /// <see cref="FontId"/> + 1 of a fallback font (see <see cref="GlyphIds"/>).
    /// </summary>
    public uint Glyph;
    /// <summary>From the start of the text, along the line, logical px.</summary>
    public float X;
    /// <summary>Up or down from the baseline (marks), logical px.</summary>
    public float Y;
    /// <summary>How far the pen moves for it, logical px.</summary>
    public float Advance;
    /// <summary>UTF-16 index of the first character this glyph came from.</summary>
    public int Cluster;
    /// <summary>Horizontal offset from the pen (marks), already included in <see cref="X"/>.</summary>
    public float OffsetX;
    /// <summary>Bidi embedding level: even = left-to-right, odd = right-to-left.</summary>
    public byte Level;
}

/// <summary>Packing of a fallback font into a glyph id (OpenType glyph ids are 16-bit).</summary>
internal static class GlyphIds
{
    public static uint Pack(uint glyph, FontId font, FontId runFont) =>
        font == runFont ? glyph & 0xFFFF : (glyph & 0xFFFF) | (uint)(font.Value + 1) << 16;

    /// <summary>The font a packed glyph is drawn with: its fallback font, else the run's font.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FontId Font(uint packed, FontId runFont) =>
        packed >> 16 is var font and not 0 ? new FontId((int)font - 1) : runFont;

    public static uint Glyph(uint packed) => packed & 0xFFFF;

    /// <summary>Whether a packed glyph, or one of several or-ed together, is drawn with a fallback font.</summary>
    public static bool HasFont(uint packed) => packed >> 16 != 0;
}

/// <summary>Line-break opportunity after a UTF-16 code unit (UAX #14, as the line breaker reports it).</summary>
public static class LineBreak
{
    /// <summary>The line ends here, may end here, may not, or this is inside a character.</summary>
    public const byte Must = 0, Allow = 1, No = 2, InsideChar = 3;
}

// The glyphs of one run, kept between calls of the default run-by-run Shape so it allocates nothing once warm.
internal static class DefaultRunScratch
{
    [ThreadStatic]
    internal static ShapedGlyph[]? Part;
}

/// <summary>
/// Turns text into positioned glyphs (application thread). Implementations keep their own scratch
/// buffers so shaping allocates nothing once warmed up.
/// </summary>
public interface ITextShaper
{
    /// <summary>How high a line of this font is at this size.</summary>
    FontMetrics GetMetrics(FontId font, float size);

    /// <summary>
    /// Looks again for fonts for the characters it had none for, if the system's fonts changed since: true when they
    /// did (text is then laid out again). The host asks as a window is activated and as it comes to rest.
    /// </summary>
    bool RefreshFonts() => false;

    /// <summary>
    /// A shaper for a window whose theme sets its text in <paramref name="theme"/>, and what that leaves out in
    /// <paramref name="app"/>, the fonts of every window; with neither, one for those the app started with. The default
    /// has no fonts but its own, as in a browser.
    /// </summary>
    internal ITextShaper WithFonts(UiFontFiles? theme, UiFontFiles? app = null) => this;

    /// <summary>
    /// The regular of a family installed on the system, by name, or of a font file; null where there is none, as in a
    /// browser, whose text keeps its own fonts.
    /// </summary>
    internal FontId? FindFont(string name) => null;

    /// <summary>
    /// Shapes <paramref name="text"/> as one line. Grows <paramref name="glyphs"/> if needed and returns
    /// the glyph count. Pen positions start at 0.
    /// </summary>
    int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs);

    /// <summary>
    /// Shapes <paramref name="text"/> as one line made of style runs (<paramref name="runs"/> cover the text in
    /// order). Bidi levels are worked out over the whole text, so right-to-left text reorders across runs. A
    /// glyph's packed font (see <see cref="GlyphIds"/>) is relative to its own run's font. The default shapes
    /// each run on its own and lays them end to end (no bidi across runs).
    /// </summary>
    int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, ref ShapedGlyph[] glyphs)
    {
        ref ShapedGlyph[]? scratch = ref DefaultRunScratch.Part;
        scratch ??= new ShapedGlyph[64];
        ShapedGlyph[] part = scratch;
        int total = 0, start = 0;
        float pen = 0;
        bool rtl = false;
        foreach (TextRun run in runs)
        {
            int end = Math.Min(run.End, text.Length);
            int count = end > start ? Shape(text[start..end], run.Font, run.Size, ref part) : 0;
            if (start == 0)
            {
                rtl = LastParagraphRtl;
            }

            if (glyphs.Length < total + count)
            {
                Array.Resize(ref glyphs, Math.Max(total + count, glyphs.Length * 2));
            }

            float width = 0;
            for (int i = 0; i < count; i++)
            {
                ShapedGlyph glyph = part[i];
                glyph.Cluster += start;
                glyph.X += pen;
                glyphs[total++] = glyph;
                width += glyph.Advance;
            }

            pen += width;
            start = end;
        }

        scratch = part;
        return total;
    }

    /// <summary>
    /// Shapes as <see cref="Shape(ReadOnlySpan{char}, ReadOnlySpan{TextRun}, ref ShapedGlyph[])"/>, the paragraph
    /// running <paramref name="direction"/> rather than its first strong character's way. The default ignores it.
    /// </summary>
    int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs) =>
        Shape(text, runs, ref glyphs);

    /// <summary>
    /// Finds the fonts that <paramref name="text"/> needs where <paramref name="font"/> lacks a character, so that the
    /// shapers <see cref="ForAnotherThread"/> gives from then on shape it as this one does.
    /// </summary>
    internal void FindFonts(ReadOnlySpan<char> text, FontId font)
    {
    }

    /// <summary>
    /// A shaper of the same fonts for another thread, disposed of by the caller; null where there is only this one.
    /// </summary>
    internal ITextShaper? ForAnotherThread() => null;

    /// <summary>Underline and strikethrough metrics of <paramref name="font"/> at <paramref name="size"/>.</summary>
    DecorationMetrics GetDecorationMetrics(FontId font, float size) => DecorationMetrics.Approximate(size);

    /// <summary>
    /// Whether the paragraph last passed to <see cref="Shape"/> runs right to left (its first strong
    /// character is right-to-left).
    /// </summary>
    bool LastParagraphRtl => false;

    /// <summary>
    /// Fills <paramref name="breaks"/> (one entry per UTF-16 unit of <paramref name="text"/>) with the
    /// <see cref="LineBreak"/> class of the position after it. The default allows breaks after spaces only.
    /// </summary>
    void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        for (int i = 0; i < text.Length; i++)
        {
            breaks[i] = text[i] == ' ' ? LineBreak.Allow : LineBreak.No;
        }
    }
}

/// <summary>
/// A bitmap produced by a rasterizer, valid until its next call: 8-bit coverage, or for colour glyphs
/// (<see cref="Color"/>) premultiplied BGRA, 4 bytes a pixel.
/// </summary>
public readonly ref struct GlyphImage
{
    /// <summary>The picture's bytes, <see cref="Pitch"/> for each row, the top one first.</summary>
    public readonly ReadOnlySpan<byte> Pixels;
    /// <summary>Premultiplied BGRA (emoji) rather than coverage.</summary>
    public readonly bool Color;
    /// <summary>How wide it is, physical px.</summary>
    public readonly int Width;
    /// <summary>How high it is, physical px.</summary>
    public readonly int Height;
    /// <summary>Bytes from one row to the next.</summary>
    public readonly int Pitch;
    /// <summary>Offset from the pen position to the bitmap's left edge (physical px).</summary>
    public readonly int Left;
    /// <summary>Offset from the baseline up to the bitmap's top edge (physical px).</summary>
    public readonly int Top;

    /// <summary>A picture of a glyph over <paramref name="pixels"/>, which it reads and doesn't copy.</summary>
    public GlyphImage(ReadOnlySpan<byte> pixels, int width, int height, int pitch, int left, int top,
        bool color = false)
    {
        Pixels = pixels;
        Color = color;
        Width = width;
        Height = height;
        Pitch = pitch;
        Left = left;
        Top = top;
    }
}

/// <summary>Rasterizes glyphs at physical pixel sizes (render thread).</summary>
public interface IGlyphRasterizer
{
    /// <summary>Draws a glyph at a size in physical px. False where the font has none, or it draws nothing.</summary>
    /// <param name="subpixelX">Horizontal pen offset in [0, 1) physical px.</param>
    bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image);

    /// <summary>
    /// Times the rasterizer's own buffers or per-font tables grew: new high-water marks, each allocating once.
    /// </summary>
    int Growths { get; }
}

/// <summary>Rasterizes no glyphs: a <see cref="GlyphCache"/> for vector paths alone when there are no fonts.</summary>
internal sealed class NoGlyphs : IGlyphRasterizer
{
    public static readonly NoGlyphs Instance = new();

    private NoGlyphs() { }

    public int Growths => 0;

    public bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        image = default;
        return false;
    }
}

/// <summary>Where a line of text sits in the width it has.</summary>
public enum TextAlign : byte
{
    /// <summary>Where reading starts: the left, or the right in a right-to-left text.</summary>
    Start,
    /// <summary>In the middle.</summary>
    Center,
    /// <summary>Where reading ends: the right, or the left in a right-to-left text.</summary>
    End,
}

/// <summary>
/// Where an ellipsised line gives way when it's too long: its end, its start (keeping the end, as CSS's
/// <c>direction: rtl</c> with <c>text-overflow: ellipsis</c> does for a path) or its middle (keeping both ends).
/// </summary>
public enum EllipsisAt : byte
{
    /// <summary>The end is cut: "A long na…". It's the end of the words, whichever way the page runs.</summary>
    End,
    /// <summary>The start is cut: "…folder/file.txt".</summary>
    Start,
    /// <summary>The middle is cut: "holiday…042.jpg".</summary>
    Middle,
}

/// <summary>
/// Which way a paragraph runs, as CSS's <c>direction</c>: set, or from its first strong character
/// (<see cref="Auto"/>, as HTML's <c>dir="auto"</c>, so a line of Arabic runs and aligns right to left). A page's text
/// takes the theme's, left to right unless set; a <see cref="TextStyle"/> made by hand is Auto.
/// </summary>
public enum TextDirection : byte
{
    /// <summary>From the first letter that has a direction.</summary>
    Auto,
    /// <summary>Left to right, as English.</summary>
    LeftToRight,
    /// <summary>Right to left, as Arabic and Hebrew.</summary>
    RightToLeft,
}

/// <summary>Layout-affecting text properties (colour lives in <c>PaintStyle</c>).</summary>
public record struct TextStyle
{
    /// <summary>Which of the registered fonts.</summary>
    public FontId Font;
    /// <summary>The font's size, logical px.</summary>
    public float Size;
    /// <summary>Line height as a multiple of the font size; 0 = the font's natural line height.</summary>
    public float LineHeight;
    /// <summary>Where its lines sit in the width they have.</summary>
    public TextAlign Align;
    /// <summary>Wrap at spaces to the element's fixed width or max width.</summary>
    public bool Wrap;
    /// <summary>Truncate lines that don't fit the arranged width with "…".</summary>
    public bool Ellipsis;
    /// <summary>
    /// Where an <see cref="Ellipsis"/> cuts a line: at its end, by default, at its start (a path, whose end says
    /// most) or in its middle.
    /// </summary>
    public EllipsisAt EllipsisAt;
    /// <summary>Sit at the top of a taller box instead of in its middle (a multiline text field).</summary>
    public bool Top;
    /// <summary>
    /// Logical px added after each character, as CSS's <c>letter-spacing</c>: negative tightens a heading
    /// (-0.75 at 30 px), positive spaces out small capitals. The last character keeps its spacing too, as in a browser.
    /// </summary>
    public float LetterSpacing;
    /// <summary>
    /// How many spaces apart a tab's stops are, as CSS's <c>tab-size</c>: a tab reaches the next stop from its
    /// paragraph's start. 0 is 8, CSS's default; code and a text viewer often want 4.
    /// </summary>
    public byte TabSize;
    /// <summary>
    /// Which way each paragraph runs, as CSS's <c>direction</c>: from its first strong character unless set. A
    /// page's text starts from the theme's (<c>Theme.TextDirection</c>), left to right unless set.
    /// </summary>
    public TextDirection Direction;
    /// <summary>The OpenType language its glyphs are chosen for (<see cref="TextLanguage.TagOf"/>), 0 for the app's.
    /// </summary>
    public uint Language;
}
