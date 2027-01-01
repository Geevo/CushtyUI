using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Text;

/// <summary>A glyph positioned relative to its text box: <see cref="Y"/> is the baseline.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct LayoutGlyph
{
    /// <inheritdoc cref="ShapedGlyph.Glyph"/>
    public uint Glyph;
    /// <summary>From the text box's left edge, logical px.</summary>
    public float X;
    /// <summary>The baseline, down from the text box's top, logical px.</summary>
    public float Y;
    /// <summary>How far the pen moves for it, logical px.</summary>
    public float Advance;
    /// <summary>UTF-16 index of the first character this glyph came from.</summary>
    public int Cluster;
    /// <summary>Bidi embedding level: odd = right-to-left.</summary>
    public byte Level;
}

/// <summary>One line of a <see cref="TextLayout"/>: its glyphs, its characters and its place.</summary>
public struct TextLine
{
    /// <summary>Glyph range.</summary>
    public int Start;
    /// <summary>How many glyphs, from <see cref="Start"/>.</summary>
    public int Count;
    /// <summary>How wide the line is, logical px.</summary>
    public float Width;
    /// <summary>
    /// Character index where the line starts, and where a caret at its end goes (before a wrapping space or the line
    /// break).
    /// </summary>
    public int CharStart, CharEnd;
    /// <summary>The line's paragraph runs right to left: Start alignment means the right edge.</summary>
    public bool Rtl;
    /// <summary>
    /// Top edge and height in layout coordinates. With a natural line height each line fits the fonts it
    /// uses (a line with CJK or Thai from a taller fallback font is taller than a Latin one); with an
    /// explicit <see cref="TextStyle.LineHeight"/> every line has that height.
    /// </summary>
    public float Top, Height;
    /// <summary>
    /// Baseline in layout coordinates (glyphs' <see cref="LayoutGlyph.Y"/> is relative to the layout too).
    /// </summary>
    public float Baseline;
}

/// <summary>
/// Shaped, line-broken text for one element (application thread). Owns reusable buffers, so
/// re-laying out text of similar length allocates nothing. Shaping and line breaking are separate:
/// a new wrap width (the element was arranged narrower or wider) only re-breaks the already shaped
/// glyphs. Lines break where the shaper reports a break opportunity (UAX #14: after
/// spaces, between ideographs, after hyphens...), mid-word when a single word is too long, and at '\n'.
/// Glyphs are kept in logical order until a line is emitted; each line is then reordered for display
/// with the bidi algorithm's rule L2, and right-to-left paragraphs align to the right.
/// </summary>
public sealed partial class TextLayout
{
    [ThreadStatic] private static ShapedGlyph[]? s_scratch;

    // Largest label laid out so far (app thread). Buffers that must grow jump straight to it, so a
    // layout that is recycled for different labels (a virtualised list's rows) grows at most once
    // instead of once per new length record. Racy reads are harmless: it is only a size hint.
    // Capped: one long text (a document in a text field) must not make every small label's buffers
    // that big; past the cap, buffers just double.
    private static int s_highWater = 16;
    private const int HighWaterCap = 512;

    // What a buffer starts with room for, once it has grown from what its first text took.
    private const int UsualLabel = 16;

    private static int GrowTo(int current, int needed)
    {
        // Most labels are given one short text and keep it: the first takes what it needs. Another in its place says
        // the layout is recycled, and makes room for any.
        if (current == 0)
        {
            return (needed + 3) & ~3;
        }

        if (needed <= UsualLabel)
        {
            return UsualLabel;
        }

        if (needed > s_highWater)
        {
            s_highWater = Math.Min(needed, HighWaterCap);
        }

        // A long document grows by a quarter, not twice over: a character typed into its last free place mustn't
        // take as much again as the whole of it.
        int grown = current >= LargeBuffer ? current + (current / 4) : current * 2;
        return Math.Max(Math.Max(grown, needed), s_highWater);
    }

    private const int LargeBuffer = 1 << 20;

    // A long document's buffer made at its size has a little room to be typed into before it grows by a quarter.
    private static int WithRoom(int size) => size + (size / 32);

    private ShapedGlyph[] _shaped = [];   // all paragraphs; Cluster indexes Text
    private int _shapedCount;
    private struct Paragraph
    {
        public int Start, Count;        // shaped glyphs
        public float Width;
        public int CharStart, CharEnd;  // characters, excluding the '\n' and a '\r' before it
        public bool Rtl;
    }
    private byte[] _breaks = [];  // per character: LineBreak class of the position after it
    private Paragraph[] _paragraphs = new Paragraph[1];
    private int _paragraphCount;
    private float _baseline;   // explicit line height: baseline within each line

    // Vertical metrics of each (font, size) the shaped text uses; slot 0 is the requested font. Few per layout.
    private struct FontSlot
    {
        public int Font;
        public float Size, Ascent, Descent;
    }

    private FontSlot[] _slots = new FontSlot[1];
    private int _slotCount;
    private float _lineGap, _nextTop;

    // Style runs (rich text). _runCount 0: one run in Style's font and size. Per run: its own font's metrics
    // (line gap, explicit line height), and per character the run it belongs to.
    private TextRun[] _runs = [];
    private int _runCount;
    private float[] _runAscent = [], _runDescent = [], _runGap = [];
    private ushort[] _charRun = [];
    private TextRun[] _paraRuns = [];

    // The placed glyphs of lines _windowFirst up to _windowEnd, the first of them glyph _windowBase: what was last
    // read (a long document's lines drawn), laid out from the shaped glyphs then. A text only placed has none: see
    // PlaceWhole and PlaceInPassing.
    private LayoutGlyph[] _window = [];
    private int _windowFirst, _windowEnd, _windowBase;
    private int _windowRead; // the most of its lines read at once
    private TextLine[] _lines = new TextLine[1]; // a text not laid out yet reads as one empty line
    private uint _ellipsisGlyph;
    private float _ellipsisAdvance;
    private bool _hasEllipsis;

    private char[] _text = [];
    private int _textLength;

    /// <summary>The laid-out characters (a reused buffer: copy if you keep them).</summary>
    public ReadOnlySpan<char> Text => _text.AsSpan(0, _textLength);
    /// <summary>The font, size and wrapping it was laid out with.</summary>
    public TextStyle Style { get; private set; }
    /// <summary>The width its lines were wrapped to, logical px.</summary>
    public float WrapWidth { get; private set; }
    /// <summary>How many glyphs it has, in all its lines.</summary>
    public int GlyphCount { get; private set; }
    /// <summary>How many lines it has.</summary>
    public int LineCount { get; private set; }
    /// <summary>Widest line at the current wrap width.</summary>
    public float Width { get; private set; }
    /// <summary>Widest paragraph without wrapping (the intrinsic, max-content width).</summary>
    public float MaxContentWidth { get; private set; }
    /// <summary>All its lines together, logical px.</summary>
    public float Height { get; private set; }
    /// <summary>
    /// Height of a line drawn only in the requested font (or the explicit line height). Lines that use a
    /// taller fallback font are taller: see <see cref="TextLine.Height"/>.
    /// </summary>
    public float LineHeight { get; private set; }

    /// <summary>
    /// Every line's glyphs, placed: laid out from the shaped glyphs when read, as <see cref="LineGlyphs"/> lays out
    /// the lines read. Reading a long document's whole length lays it all out; read the lines needed instead.
    /// </summary>
    public ReadOnlySpan<LayoutGlyph> Glyphs => LineGlyphs(0, LineCount);

    /// <summary>
    /// The glyphs of lines <paramref name="firstLine"/> up to <paramref name="endLine"/>, placed, the first line's
    /// first glyph at 0 (a line's <see cref="TextLine.Start"/> less the first line's). They're laid out from the
    /// shaped glyphs as they're read, and kept until other lines are: a long document holds the placed glyphs of
    /// what's drawn, not of its whole length. The span lasts until other lines are read or the text laid out again.
    /// </summary>
    public ReadOnlySpan<LayoutGlyph> LineGlyphs(int firstLine, int endLine)
    {
        if (endLine <= firstLine || LineCount == 0)
        {
            return default;
        }

        CoverLines(firstLine, endLine);
        int start = _lines[firstLine].Start;
        int end = _lines[endLine - 1].Start + _lines[endLine - 1].Count;
        return _window.AsSpan(start - _windowBase, end - start);
    }

    /// <summary>The lines, top to bottom. The span lasts until the text is laid out again.</summary>
    public ReadOnlySpan<TextLine> Lines => _lines.AsSpan(0, LineCount);

    private static int s_fontsGeneration;
    private int _fontsGeneration;

    /// <summary>
    /// Fonts were added that may have characters laid out before without one (a font installed while the app runs):
    /// every layout shapes again the next time it's laid out, and <see cref="NeedsLayout(ReadOnlySpan{char}, in
    /// TextStyle, float)"/> says so.
    /// </summary>
    public static void FontsChanged() => Interlocked.Increment(ref s_fontsGeneration);

    /// <summary>True when the inputs differ from the last <see cref="Layout"/> (no allocation either way).</summary>
    public bool NeedsLayout(ReadOnlySpan<char> text, in TextStyle style, float wrapWidth) =>
        NeedsLayout(text, style, wrapWidth, default);

    /// <inheritdoc cref="NeedsLayout(ReadOnlySpan{char}, in TextStyle, float)"/>
    public bool NeedsLayout(ReadOnlySpan<char> text, in TextStyle style, float wrapWidth, ReadOnlySpan<TextRun> runs) =>
        !Text.SequenceEqual(text)
            || _fontsGeneration != Volatile.Read(ref s_fontsGeneration)
            || Style != style
            || Effective(wrapWidth) != Effective(WrapWidth)
            || !Runs.SequenceEqual(runs);

    /// <summary>
    /// The style runs of the last layout (empty: the whole text in <see cref="Style"/>'s font and size).
    /// </summary>
    public ReadOnlySpan<TextRun> Runs => _runs.AsSpan(0, _runCount);

    /// <summary>The style run character <paramref name="index"/> belongs to (0 without runs).</summary>
    public int RunOf(int index)
    {
        if (_runCount == 0)
        {
            return 0;
        }

        return (uint)index >= (uint)_textLength ? _runCount - 1 : _charRun[index];
    }

    private FontId RunFont(int run) => _runCount == 0 ? Style.Font : _runs[run].Font;

    // How far a run lifts its glyphs off the baseline (a superscript), down when negative.
    private float RunRise(int run) => _runCount == 0 ? 0 : _runs[run].Rise;

    // How far the glyph of character cluster is lifted: its run's rise.
    private float RiseAt(int cluster) => _runCount == 0 ? 0 : _runs[RunOf(cluster)].Rise;
    private float RunSize(int run) => _runCount == 0 ? Style.Size : _runs[run].Size;

    // Any width at or beyond the widest paragraph breaks exactly like "no wrapping".
    private float Effective(float wrap) => !Style.Wrap || wrap <= 0 || wrap >= MaxContentWidth - 0.01f ? 0 : wrap;

    /// <summary>The longest text (in UTF-16 units) this layout takes without growing a buffer.</summary>
    internal int Capacity =>
        _lazy || _packed != null ? _text.Length : Math.Min(_text.Length, _shaped.Length);

    /// <summary>
    /// Whether it holds its whole text shaped: not kept unshaped, nor a long one shaped as it's read.
    /// </summary>
    internal bool IsShaped => _paragraphCount > 0 && !_lazy && _packed == null;

    /// <summary>Records the text without shaping it (a tree with no shaper still reports its text).</summary>
    public void KeepText(ReadOnlySpan<char> text)
    {
        if (Text.SequenceEqual(text))
        {
            return;
        }

        if (_text.Length < text.Length)
        {
            _text = new char[GrowTo(_text.Length, text.Length)];
        }

        text.CopyTo(_text);
        _textLength = text.Length;
        _paragraphCount = 0; // not shaped for this text
        _runCount = 0;
        _lazy = false;
        _packed = null;
    }

    /// <summary>
    /// Shapes (if the text or style changed) and breaks lines. Allocates only to grow its buffers past their high-water
    /// mark.
    /// </summary>
    public void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth) =>
        Layout(shaper, text, style, wrapWidth, default);

    /// <summary>
    /// Lays out rich text: <paramref name="runs"/> give each stretch of <paramref name="text"/> its font and size
    /// (in order, the last ending at the text's length). The paragraph is shaped, bidi-ordered and broken as
    /// one text; a line's height and baseline fit every run on it. Empty runs: as <see cref="Layout(ITextShaper,
    /// ReadOnlySpan{char}, in TextStyle, float)"/>.
    /// </summary>
    public void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth,
        ReadOnlySpan<TextRun> runs) =>
        Layout(shaper, text, style, wrapWidth, runs, inEditor: false);

    // A long text in an editor, which reads the lines it draws, is packed; elsewhere all of it is drawn, and packing it
    // would only shape it twice.
    private void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth,
        ReadOnlySpan<TextRun> runs, bool inEditor)
    {
        ForgetPlaced();
        bool runsChanged = !Runs.SequenceEqual(runs);
        if (runsChanged)
        {
            if (_runs.Length < runs.Length)
            {
                _runs = new TextRun[Math.Max(runs.Length, _runs.Length * 2)];
            }

            runs.CopyTo(_runs);
            _runCount = runs.Length;
        }

        bool textChanged = !Text.SequenceEqual(text);
        int fonts = Volatile.Read(ref s_fontsGeneration);
        bool lazy = LaysOutLazily(text, style);
        bool wasLazy = _lazy;
        bool packs = (inEditor || _packed != null) && PacksText(text, style);
        // A text is packed, or no longer, by being shaped afresh; one that couldn't be when it got long stays as it is.
        bool heldAlike = packs ? _packed != null || _textLength >= LazyFrom : _packed == null;
        // An edit to text shaped as it is now (a field typed in): only the paragraphs it touched are shaped again.
        // A label is all one paragraph, shaped again whole either way, without looking for what changed in it.
        bool edit = textChanged && !runsChanged && _runCount == 0 && Style == style && fonts == _fontsGeneration;
        bool editLazily = edit && lazy && wasLazy;
        bool inPlace = edit && heldAlike && !lazy && !wasLazy && (_paragraphCount > 1 || _packed != null);
        int oldLength = _textLength;
        int same = inPlace || editLazily ? Text.CommonPrefixLength(text) : 0;
        int sameAtEnd = 0;
        if (inPlace || editLazily)
        {
            int most = Math.Min(oldLength, text.Length) - same;
            ReadOnlySpan<char> before = Text;
            while (sameAtEnd < most && before[oldLength - 1 - sameAtEnd] == text[text.Length - 1 - sameAtEnd])
            {
                sameAtEnd++;
            }

            // A text replaced for the most part (a file loaded into a field) is shaped afresh, not as an edit.
            inPlace &= text.Length - same - sameAtEnd <= text.Length / 2;
        }

        if (textChanged)
        {
            if (_text.Length < text.Length)
            {
                _text = new char[GrowTo(_text.Length, lazy || packs ? WithRoom(text.Length) : text.Length)];
            }

            text.CopyTo(_text);
            _textLength = text.Length;
        }

        if (lazy)
        {
            if (editLazily)
            {
                EditLazily(same, oldLength - sameAtEnd, text.Length - oldLength);
            }
            else if (textChanged || runsChanged || Style != style || !wasLazy || fonts != _fontsGeneration)
            {
                StartLazily(shaper, style, fonts);
            }

            _lazyLayout!.Shaper = shaper;
            _lazyLayout.Editor = null; // a text of no editor's, unless it's said to be

            WrapWidth = wrapWidth;
            return;
        }

        _lazy = false;
        _lazyLayout = packs ? _lazyLayout ?? new LazyLayout() : null;
        if (_lazyLayout != null)
        {
            _lazyLayout.Shaper = shaper;
            _lazyLayout.Editor = null; // as above
        }

        float oldWrap = Effective(WrapWidth);
        if (inPlace && _packed != null)
        {
            inPlace = PackEdit(shaper, same, oldLength - sameAtEnd, text.Length - oldLength);
        }
        else if (inPlace)
        {
            ReshapeEdit(shaper, same, oldLength - sameAtEnd, text.Length - oldLength);
        }

        bool shapes = textChanged || runsChanged || Style != style || _paragraphCount == 0 || wasLazy
            || fonts != _fontsGeneration;
        if (shapes && !inPlace)
        {
            if (Style.Font != style.Font || Style.Size != style.Size || fonts != _fontsGeneration)
            {
                _hasEllipsis = false;
            }

            _fontsGeneration = fonts;
            Style = style;
            if (!packs || !Pack(shaper))
            {
                Shape(shaper, sameFont: edit && !wasLazy && _slotCount > 0);
            }
        }

        BreakAgain(inPlace, oldWrap, wrapWidth);
    }

    // An edit at the same wrap breaks again only its own paragraphs; else every line is broken again.
    private void BreakAgain(bool edited, float oldWrap, float wrapWidth)
    {
        bool sameWrap = Effective(wrapWidth) == oldWrap && wrapWidth == WrapWidth;
        WrapWidth = wrapWidth;
        if (edited && sameWrap)
        {
            BreakEdit();
        }
        else
        {
            Break();
        }
    }

    /// <summary>
    /// Re-breaks the shaped text for a new wrap width without re-shaping. Returns true if the line
    /// breaks changed (glyph positions then changed too).
    /// </summary>
    public bool Rebreak(float wrapWidth)
    {
        if (Effective(wrapWidth) == Effective(WrapWidth))
        {
            WrapWidth = wrapWidth;
            return false;
        }

        WrapWidth = wrapWidth;
        return !BreaksAlikeAt(wrapWidth) && Break();
    }

    /// <summary>Whether the last break showed the lines would be the same at <paramref name="wrapWidth"/>.</summary>
    internal bool BreaksAlikeAt(float wrapWidth)
    {
        float wrap = Effective(wrapWidth);
        return wrap > 0 && wrap >= _breaksFrom && wrap < _breaksTo; // 0 is no wrapping
    }

    // The wrap widths the lines there are would be broken alike at, as the last break measured them: from the widest
    // line up to the narrowest that a line would take its next word at. None after a break that didn't measure (an
    // edit's, a long text's).
    private float _breaksFrom = float.PositiveInfinity;
    private float _breaksTo;

    private void Shape(ITextShaper shaper, bool sameFont)
    {
        _packed = null;
        _shapedCount = _paragraphCount = 0;
        _shapedAfter = _shapedShift = 0;
        ShapedLast = 0;
        if (_breaks.Length < _textLength)
        {
            _breaks = new byte[_text.Length];
        }

        // A glyph a character and a paragraph a line break, as most text shapes: a long document's buffers are made
        // once at about their size, not grown to it a step at a time, each step leaving the last behind.
        if (_shaped.Length < _textLength)
        {
            _shaped = new ShapedGlyph[GrowTo(_shaped.Length, WithRoom(_textLength))];
        }

        int paragraphs = Text.Count('\n') + 1;
        if (_paragraphs.Length < paragraphs)
        {
            _paragraphs = new Paragraph[paragraphs];
        }

        if (sameFont)
        {
            // New words in the style there was: its metrics are known.
            MaxContentWidth = 0;
            _slotCount = 1;
            _shaper = shaper;
        }
        else
        {
            SetLineHeight(StartShaping(shaper));
        }

        ReadOnlySpan<char> all = Text;
        int paraStart = 0;
        while (true)
        {
            int newline = all[paraStart..].IndexOf('\n');
            int paraEnd = newline < 0 ? all.Length : paraStart + newline;
            ShapeParagraph(shaper, all, paraStart, paraEnd);
            if (newline < 0)
            {
                break;
            }

            paraStart = paraEnd + 1;
        }

        _shaper = null; // only needed while shaping
    }

    // The style's and runs' fonts measured, ready for paragraphs to be shaped.
    private FontMetrics StartShaping(ITextShaper shaper)
    {
        FontMetrics metrics = shaper.GetMetrics(Style.Font, Style.Size);
        MaxContentWidth = 0;
        _tabFont = -1;
        _slots[0] = new FontSlot
        {
            Font = Style.Font.Value,
            Size = Style.Size,
            Ascent = metrics.Ascent,
            Descent = metrics.Descent
        };
        _slotCount = 1;
        _lineGap = metrics.LineGap;
        _shaper = shaper;

        if (_runAscent.Length < _runCount)
        {
            _runAscent = new float[Math.Max(_runCount, _runAscent.Length * 2)];
            _runDescent = new float[_runAscent.Length];
            _runGap = new float[_runAscent.Length];
        }

        for (int run = 0; run < _runCount; run++)
        {
            FontMetrics runMetrics = shaper.GetMetrics(_runs[run].Font, _runs[run].Size);
            _runAscent[run] = runMetrics.Ascent;
            _runDescent[run] = runMetrics.Descent;
            _runGap[run] = runMetrics.LineGap;
            Slot(_runs[run].Font.Value, _runs[run].Size);
        }

        if (_runCount > 0)
        {
            if (_charRun.Length < _textLength)
            {
                _charRun = new ushort[GrowTo(_charRun.Length, _textLength)];
            }

            int at = 0;
            for (int run = 0; run < _runCount; run++)
            {
                int end = Math.Min(_runs[run].End, _textLength);
                for (; at < end; at++)
                {
                    _charRun[at] = (ushort)run;
                }
            }

            for (; at < _textLength; at++)
            {
                _charRun[at] = (ushort)(_runCount - 1);
            }
        }

        return metrics;
    }

    private void SetLineHeight(FontMetrics metrics)
    {
        // A natural line height is per line: each fits the tallest font it uses, so characters drawn with
        // a fallback font (CJK, Arabic, Thai) don't overlap the next line, while Latin lines keep the
        // requested font's height. An explicit line height is the same for every line.
        if (Style.LineHeight > 0)
        {
            LineHeight = Style.Size * Style.LineHeight;
            _baseline = metrics.Ascent + (LineHeight - (metrics.Ascent + metrics.Descent)) * 0.5f;
        }
        else
        {
            LineHeight = metrics.Ascent + metrics.Descent + metrics.LineGap;
        }
    }

    private ITextShaper? _shaper;

    // A long document typed in keeps a gap in its shaped glyphs where it was last edited, so a key moves only the
    // glyphs between that edit and this one: those after the gap sit at the array's end (_shapedAfter of them) and
    // are behind by the characters the edits since added or took away. ShapedUpTo brings them in front, up to date.
    private int _shapedAfter, _shapedShift;

    // An edit's paragraphs are shaped here, then put in place of those they replace: one each for the thread, as
    // a list's recycled rows each lay out another row's text as an edit of their own.
    [ThreadStatic] private static ShapedGlyph[]? s_editGlyphs;
    [ThreadStatic] private static Paragraph[]? s_editParagraphs;
    private const int KeptEditGlyphs = 1 << 16;

    // What the last edit reshaped, for its lines to be broken again alone: its first paragraph, the first after it as
    // they are now, and how far it moved those after it in characters.
    private int _editFirst, _editTail, _editCharShift;

    /// <summary>
    /// Shapes again only the paragraphs an edit touched: the old text from <paramref name="from"/> to
    /// <paramref name="to"/> was replaced, the text growing by <paramref name="delta"/>. The paragraphs before keep
    /// their glyphs; those after keep theirs, moved along in place by the characters and glyphs the edit added or took
    /// away, so a long document's are neither copied out nor back.
    /// </summary>
    private void ReshapeEdit(ITextShaper shaper, int from, int to, int delta)
    {
        int first = ParagraphHolding(from);
        int last = ParagraphHolding(to);
        int regionStart = _paragraphs[first].Start;
        int tailStart = last + 1 < _paragraphCount ? _paragraphs[last + 1].Start : _shapedCount;
        int tailGlyphs = _shapedCount - tailStart;
        int tailParagraphs = _paragraphCount - last - 1;
        // The edit's region runs to the next paragraph's line break, or the text's end: a paragraph's CharEnd leaves
        // out the CR of a CRLF, which an edit may have taken away or put back.
        int oldEnd = tailParagraphs > 0 ? _paragraphs[last + 1].CharStart - 1 : _textLength - delta;
        int tailChars = tailParagraphs > 0 ? _textLength - (_paragraphs[last + 1].CharStart + delta) : 0;
        if (_breaks.Length < _textLength)
        {
            Array.Resize(ref _breaks, _text.Length); // what's kept of the text keeps its breaks
        }

        if (tailChars > 0)
        {
            int tailFrom = _paragraphs[last + 1].CharStart;
            Array.Copy(_breaks, tailFrom, _breaks, tailFrom + delta, tailChars);
        }

        // The region's paragraphs are shaped into buffers of their own, as if they were the layout's.
        ShapedGlyph[] shaped = _shaped;
        Paragraph[] paragraphs = _paragraphs;
        int shapedCount = _shapedCount;
        int paragraphCount = _paragraphCount;
        int shapedAfter = _shapedAfter;
        ShapedGlyph[] editGlyphs = s_editGlyphs ??= new ShapedGlyph[16];
        Paragraph[] editParagraphs = s_editParagraphs ??= new Paragraph[1];
        (_shaped, _shapedCount, _paragraphs, _paragraphCount) = (editGlyphs, 0, editParagraphs, 0);
        _shapedAfter = 0;
        ShapedLast = 0;
        _shaper = shaper;
        ReadOnlySpan<char> all = Text;
        int paraStart = paragraphs[first].CharStart;
        int regionEnd = oldEnd + delta;
        while (true)
        {
            int newline = all[paraStart..regionEnd].IndexOf('\n');
            int paraEnd = newline < 0 ? regionEnd : paraStart + newline;
            ShapeParagraph(shaper, all, paraStart, paraEnd);
            if (newline < 0)
            {
                break;
            }

            paraStart = paraEnd + 1;
        }

        _shaper = null;
        int regionGlyphs = _shapedCount;
        int regionParagraphs = _paragraphCount;
        // A key's or a paste's buffers are kept for the next edit; a document's worth isn't kept for good.
        bool keep = _shaped.Length <= KeptEditGlyphs;
        (s_editGlyphs, s_editParagraphs) = keep ? (_shaped, _paragraphs) : (null, null);
        (editGlyphs, editParagraphs) = (_shaped, _paragraphs);
        (_shaped, _shapedCount, _paragraphs, _paragraphCount) = (shaped, shapedCount, paragraphs, paragraphCount);
        _shapedAfter = shapedAfter;

        // The gap goes to the edit's end, those after it behind by its characters too, and the region before it.
        int glyphShift = regionStart + regionGlyphs - tailStart;
        ShapedGapAt(tailStart);
        if (regionStart + regionGlyphs > _shaped.Length - _shapedAfter)
        {
            GrowShaped(regionStart, regionStart + regionGlyphs);
        }

        Array.Copy(editGlyphs, 0, _shaped, regionStart, regionGlyphs);
        _shapedCount = regionStart + regionGlyphs + tailGlyphs;
        _shapedShift += delta;

        Span<Paragraph> edited = editParagraphs.AsSpan(0, regionParagraphs);
        for (int i = 0; i < edited.Length; i++)
        {
            edited[i].Start += regionStart;
        }

        ReplaceParagraphs(first, last, edited, glyphShift, delta);
    }

    // The edit's paragraphs take the place of first to last, those after moving along by its glyphs and characters.
    private void ReplaceParagraphs(int first, int last, ReadOnlySpan<Paragraph> edited, int glyphShift, int delta)
    {
        int tailParagraphs = _paragraphCount - last - 1;
        int tailParagraph = first + edited.Length;
        if (tailParagraph + tailParagraphs > _paragraphs.Length)
        {
            Array.Resize(ref _paragraphs, Math.Max(tailParagraph + tailParagraphs, _paragraphs.Length * 2));
        }

        Array.Copy(_paragraphs, last + 1, _paragraphs, tailParagraph, tailParagraphs);
        edited.CopyTo(_paragraphs.AsSpan(first));
        _paragraphCount = tailParagraph + tailParagraphs;
        for (int i = tailParagraph; i < _paragraphCount; i++)
        {
            ref Paragraph paragraph = ref _paragraphs[i];
            paragraph.Start += glyphShift;
            paragraph.CharStart += delta;
            paragraph.CharEnd += delta;
        }

        MaxContentWidth = 0;
        for (int i = 0; i < _paragraphCount; i++)
        {
            MaxContentWidth = MathF.Max(MaxContentWidth, _paragraphs[i].Width);
        }

        (_editFirst, _editTail, _editCharShift) = (first, tailParagraph, delta);
    }

    // The paragraph a character index falls in, its line break counted as its own.
    private int ParagraphHolding(int index)
    {
        int low = 0;
        int high = _paragraphCount - 1;
        while (low < high)
        {
            int middle = (low + high + 1) >>> 1;
            if (_paragraphs[middle].CharStart <= index)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    // The metrics slot of a glyph's font and size, added on first use (shaping time only).
    private int Slot(int font, float size)
    {
        for (int slot = 0; slot < _slotCount; slot++)
        {
            if (_slots[slot].Font == font && _slots[slot].Size == size)
            {
                return slot;
            }
        }

        if (_slotCount == _slots.Length)
        {
            Array.Resize(ref _slots, _slotCount * 2);
        }

        FontMetrics metrics = _shaper!.GetMetrics(new FontId(font), size);
        _slots[_slotCount] = new FontSlot
        {
            Font = font,
            Size = size,
            Ascent = metrics.Ascent,
            Descent = metrics.Descent
        };
        return _slotCount++;
    }

    /// <summary>How many paragraphs the last layout shaped (tests: an edit shapes those it touched).</summary>
    internal int ShapedLast { get; private set; }

    private void ShapeParagraph(ITextShaper shaper, ReadOnlySpan<char> all, int start, int end)
    {
        // A CRLF is one line break, as a file saved on Windows has: the paragraph ends before its CR, which isn't drawn
        // and isn't a place the caret stops, so End goes before it and Shift+End doesn't take it.
        if (end > start && end < all.Length && all[end] == '\n' && all[end - 1] == '\r')
        {
            end--;
        }

        ShapedLast++;
        // Break opportunities only matter when wrapping (Wrap is part of Style, so toggling it reshapes).
        if (Style.Wrap && start < end)
        {
            shaper.LineBreaks(all[start..end], BreaksOf(start, end));
        }

        int first = _shapedCount;
        bool rtl = ShapeCharacters(shaper, all, start, end);
        AddParagraph(first, _shapedCount - first, start, end, rtl);
    }

    // Adds the glyphs of a paragraph's characters to the shaped ones. True when it runs right to left.
    private bool ShapeCharacters(ITextShaper shaper, ReadOnlySpan<char> all, int start, int end)
    {
        ref ShapedGlyph[]? scratch = ref s_scratch;
        scratch ??= new ShapedGlyph[64];
        int count = start == end ? 0 : ShapeGlyphs(shaper, all[start..end], start, end, ref scratch);
        // A blank line runs as the text does, so the caret is where the first letter comes.
        bool rtl = count > 0 ? shaper.LastParagraphRtl : Style.Direction == TextDirection.RightToLeft;
        if (Style.LineHeight <= 0)
        {
            SlotFonts(scratch, start, count);
        }

        AppendGlyphs(shaper, all, start, end, scratch, count, rtl);
        return rtl;
    }

    // The paragraph's glyphs, shaped in its style or its runs.
    private int ShapeGlyphs(ITextShaper shaper, ReadOnlySpan<char> paragraph, int start, int end,
        ref ShapedGlyph[] scratch)
    {
        if (_runCount == 0 && Style.Direction == TextDirection.Auto && Style.Language == 0)
        {
            return shaper.Shape(paragraph, Style.Font, Style.Size, ref scratch);
        }

        if (_runCount == 0)
        {
            var one = new TextRun(end - start, Style.Font, Style.Size, Language: Style.Language);
            return shaper.Shape(paragraph, new ReadOnlySpan<TextRun>(ref one), Style.Direction, ref scratch);
        }

        // This paragraph's runs, relative to its start.
        int runCount = 0;
        for (int run = _charRun[start]; run < _runCount; run++)
        {
            if (runCount == _paraRuns.Length)
            {
                Array.Resize(ref _paraRuns, Math.Max(1, runCount * 2));
            }

            uint language = _runs[run].Language != 0 ? _runs[run].Language : Style.Language;
            int runEnd = Math.Min(_runs[run].End, end) - start;
            _paraRuns[runCount++] = _runs[run] with { End = runEnd, Language = language };
            if (_runs[run].End >= end)
            {
                break;
            }
        }

        _paraRuns[runCount - 1] = _paraRuns[runCount - 1] with { End = end - start };
        ReadOnlySpan<TextRun> runs = _paraRuns.AsSpan(0, runCount);
        return shaper.Shape(paragraph, runs, Style.Direction, ref scratch);
    }

    // Each font and size the glyphs are in, for the line height when the style gives none.
    private void SlotFonts(ShapedGlyph[] scratch, int start, int count)
    {
        if (_runCount == 0 && InOneFont(scratch.AsSpan(0, count)))
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            int run = _runCount == 0 ? 0 : _charRun[start + scratch[i].Cluster];
            int font = GlyphIds.Font(scratch[i].Glyph, RunFont(run)).Value;
            float size = RunSize(run);
            if (font != _slots[0].Font || size != _slots[0].Size)
            {
                Slot(font, size);
            }
        }
    }

    // Whether every glyph is the style's own font's, none a fallback's.
    private static bool InOneFont(ReadOnlySpan<ShapedGlyph> glyphs)
    {
        uint all = 0;
        foreach (ref readonly ShapedGlyph glyph in glyphs)
        {
            all |= glyph.Glyph;
        }

        return !GlyphIds.HasFont(all);
    }

    // The glyphs added to the layout's, each moved by the letter spacing, the runs' padding and tab stops before it.
    private void AppendGlyphs(
        ITextShaper shaper, ReadOnlySpan<char> all, int start, int end, ShapedGlyph[] scratch, int count, bool rtl)
    {
        if (_shapedCount + count > _shaped.Length)
        {
            Array.Resize(ref _shaped, GrowTo(_shaped.Length, _shapedCount + count));
        }

        bool tabs = !rtl && all[start..end].Contains('\t');
        if (_runCount == 0 && Style.LetterSpacing == 0 && !tabs)
        {
            Span<ShapedGlyph> added = _shaped.AsSpan(_shapedCount, count);
            scratch.AsSpan(0, count).CopyTo(added);
            for (int i = 0; start > 0 && i < added.Length; i++)
            {
                added[i].Cluster += start;
            }

            _shapedCount += count;
            return;
        }

        // Letter spacing goes after a character's last glyph, so a base and its marks stay together; each glyph's
        // pen moves by the spacing of the characters before it.
        // A run's padding goes before its first glyph and after its last, in the same way.
        float spacingBefore = 0;
        for (int i = 0; i < count; i++)
        {
            ShapedGlyph glyph = scratch[i];
            int run = _runCount == 0 ? -1 : _charRun[start + glyph.Cluster];
            float padStart = run >= 0 && (i == 0 || _charRun[start + scratch[i - 1].Cluster] != run)
                ? _runs[run].PadStart
                : 0;
            glyph.X += spacingBefore + padStart;
            // Lines are placed by advances: the first glyph's advance holds the padding and its offset moves it past.
            glyph.OffsetX += padStart;
            glyph.Advance += padStart;
            spacingBefore += padStart;
            if (tabs && all[start + glyph.Cluster] == '\t')
            {
                float stretch = TabStop(shaper, Math.Max(run, 0), ref glyph);
                spacingBefore += stretch;
            }

            bool endsCharacter = i + 1 == count || scratch[i + 1].Cluster != glyph.Cluster;
            if (endsCharacter)
            {
                glyph.Advance += Style.LetterSpacing;
                spacingBefore += Style.LetterSpacing;
            }

            if (run >= 0 && (i + 1 == count || _charRun[start + scratch[i + 1].Cluster] != run))
            {
                glyph.Advance += _runs[run].PadEnd;
                spacingBefore += _runs[run].PadEnd;
            }

            glyph.Cluster += start;
            _shaped[_shapedCount++] = glyph;
        }
    }

    // The paragraph as laid out, from its first glyph, and how wide its widest line could be.
    private void AddParagraph(int first, int count, int start, int end, bool rtl)
    {
        float width = VisibleWidth(first, _shapedCount);
        MaxContentWidth = MathF.Max(MaxContentWidth, width);
        if (_paragraphCount == _paragraphs.Length)
        {
            Array.Resize(ref _paragraphs, _paragraphs.Length * 2); // not GrowTo: few paragraphs per label
        }

        _paragraphs[_paragraphCount++] = new Paragraph
        {
            Start = first,
            Count = count,
            Width = width,
            CharStart = start,
            CharEnd = end,
            Rtl = rtl
        };
    }

    // A tab reaches the next stop, a multiple of TabSize spaces of its run's font from the paragraph's start, as CSS's
    // tab-size (a stop closer than half a space is skipped), and is drawn as a space rather than the font's missing
    // glyph. Returns how much further it reaches than the shaper placed it.
    private float TabStop(ITextShaper shaper, int run, ref ShapedGlyph glyph)
    {
        FontId font = RunFont(run);
        float size = RunSize(run);
        if (_tabFont != font.Value || _tabSize != size)
        {
            ref ShapedGlyph[]? space = ref s_space; // the paragraph's own glyphs are in the other scratch
            space ??= new ShapedGlyph[4];
            shaper.Shape(" ", font, size, ref space);
            _tabFont = font.Value;
            _tabSize = size;
            _tabSpace = space[0];
        }

        float pen = glyph.X - glyph.OffsetX;
        float next = NextTabStop(pen);
        float stretch = next - pen - glyph.Advance;
        glyph.Glyph = _tabSpace.Glyph;
        glyph.OffsetX = 0;
        glyph.X = pen;
        glyph.Advance = next - pen;
        return stretch;
    }

    private float NextTabStop(float pen)
    {
        int spaces = Style.TabSize > 0 ? Style.TabSize : DefaultTabSize;
        float stop = spaces * _tabSpace.Advance;
        return (MathF.Floor((pen + (_tabSpace.Advance * 0.5f)) / stop) + 1) * stop;
    }

    private const int DefaultTabSize = 8;
    [ThreadStatic] private static ShapedGlyph[]? s_space;
    private ShapedGlyph _tabSpace;
    private int _tabFont = -1;
    private float _tabSize;

    private const char ZeroWidthSpace = '\u200B';

    private float Pen(int glyph) => _shaped[glyph].X - _shaped[glyph].OffsetX;

    private int VisibleEnd(int start, int end)
    {
        ReadOnlySpan<char> text = Text;
        int visibleEnd = end;
        while (visibleEnd > start && text[_shaped[visibleEnd - 1].Cluster] == ' ')
        {
            visibleEnd--;
        }

        return visibleEnd;
    }

    // Width of glyphs [start, end) ignoring trailing spaces.
    private float VisibleWidth(int start, int end)
    {
        int visibleEnd = VisibleEnd(start, end);
        return visibleEnd > start ? Pen(visibleEnd - 1) + _shaped[visibleEnd - 1].Advance - Pen(start) : 0;
    }

    /// <summary>Greedy line breaking over the shaped glyphs. Returns true if any line's range changed.</summary>
    private bool Break()
    {
        int oldLineCount = LineCount;
        bool changed = false;
        ShapedUpTo(_shapedCount);
        _windowFirst = _windowEnd = 0;
        if (_lines.Length < _paragraphCount)
        {
            _lines = new TextLine[_paragraphCount];
        }

        GlyphCount = LineCount = 0;
        Width = 0;
        _nextTop = 0;
        float wrap = Effective(WrapWidth);
        (_breaksFrom, _breaksTo) = wrap > 0 ? (0f, float.PositiveInfinity) : (float.PositiveInfinity, 0f);
        if (_packed != null && CoresToShare is > 1 and int cores)
        {
            changed = BreakShared(cores, wrap);
        }
        else
        {
            for (int paragraph = 0; paragraph < _paragraphCount; paragraph++)
            {
                changed |= BreakParagraph(paragraph, wrap);
            }
        }

        Height = _nextTop;
        _linesKept = Math.Min(_linesKept, Math.Min(oldLineCount, LineCount));
        return changed || LineCount != oldLineCount;
    }

    // Breaks one paragraph into lines, added after the lines and glyphs there are. True if a line's range changed.
    private bool BreakParagraph(int paragraph, float wrap)
    {
        if (_packed != null)
        {
            return BreakPacked(in _paragraphs[paragraph], wrap);
        }

        bool changed = false;
        ReadOnlySpan<char> text = Text;
        ref Paragraph para = ref _paragraphs[paragraph];
        int start = para.Start, end = start + para.Count, lineStart = start, lastBreak = -1;
        ReadOnlySpan<ShapedGlyph> shaped = _shaped.AsSpan(0, end);
        float lineLeft = start < end ? Pen(start) : 0;
        for (int i = start; wrap > 0 && i < end; i++)
        {
            ref readonly ShapedGlyph glyph = ref shaped[i];
            float reach = Reach(in glyph) - lineLeft;
            if (reach > wrap && i > lineStart && text[glyph.Cluster] != ' ') // a space hangs past the line's end
            {
                bool atBreak = lastBreak > lineStart;
                if (atBreak)
                {
                    LineFits(LastWordReach(shaped[lineStart..lastBreak], text) - lineLeft, wrap);
                    _breaksTo = MathF.Min(_breaksTo, FirstWordReach(shaped[lastBreak..], text) - lineLeft);
                }
                else
                {
                    // Inside a word: at a wider wrap it breaks later, at a narrower one sooner.
                    _breaksFrom = wrap;
                    _breaksTo = MathF.Min(_breaksTo, reach);
                }

                int lineEnd = atBreak ? lastBreak : i;
                // A forced mid-word break still keeps a cluster (base + marks, a ligature) together.
                while (lastBreak <= lineStart
                    && lineEnd > lineStart + 1
                    && _shaped[lineEnd].Cluster == _shaped[lineEnd - 1].Cluster)
                {
                    lineEnd--;
                }

                changed |= EmitLine(lineStart, lineEnd, para.CharStart, para.Rtl);
                // A wrapped line's caret end sits before the space or zero-width space it wrapped at, so a
                // click past its end or End leaves the caret on it; else where the next line starts (a break
                // inside a word, which has one index for both).
                int lastChar = _shaped[lineEnd - 1].Cluster;
                bool wrappedAtSpace = text[lastChar] is ' ' or ZeroWidthSpace;
                _lines[LineCount - 1].CharEnd = wrappedAtSpace ? lastChar : _shaped[lineEnd].Cluster;
                lineStart = lineEnd;
                lineLeft = Pen(lineStart);
                lastBreak = -1;
            }

            // A line may end after this glyph: a cluster boundary the shaper marked as a break opportunity.
            int next = i + 1 < end ? shaped[i + 1].Cluster : para.CharEnd;
            if (next > glyph.Cluster && _breaks[next - 1] == LineBreak.Allow)
            {
                lastBreak = i + 1;
            }
        }

        if (wrap > 0)
        {
            LineFits(LastWordReach(shaped[lineStart..end], text) - lineLeft, wrap);
        }

        changed |= EmitLine(lineStart, end, para.CharStart, para.Rtl);
        _lines[LineCount - 1].CharEnd = para.CharEnd;
        return changed;
    }

    // A line this wide fits: at a narrower wrap it might not.
    private void LineFits(float width, float wrap) => _breaksFrom = MathF.Max(_breaksFrom, MathF.Min(width, wrap));

    private static float Reach(in ShapedGlyph glyph) => glyph.X - glyph.OffsetX + glyph.Advance;

    // How far a line's last word reaches, without the spaces after it, which may hang past the line's end.
    private float LastWordReach(ReadOnlySpan<ShapedGlyph> line, ReadOnlySpan<char> text)
    {
        float farthest = float.NegativeInfinity;
        for (int i = line.Length - 1; i >= 0; i--)
        {
            bool wordStarted = i + 1 < line.Length && MayBreakBefore(line[i + 1].Cluster, line[i].Cluster);
            if (wordStarted && farthest > float.NegativeInfinity)
            {
                break;
            }

            if (text[line[i].Cluster] != ' ')
            {
                farthest = MathF.Max(farthest, Reach(in line[i]));
            }
        }

        return farthest;
    }

    // How far the first word of what follows a line reaches: the line would take it, were it that wide.
    private float FirstWordReach(ReadOnlySpan<ShapedGlyph> rest, ReadOnlySpan<char> text)
    {
        float farthest = float.NegativeInfinity;
        for (int i = 0; i < rest.Length; i++)
        {
            bool wordEnded = i > 0 && MayBreakBefore(rest[i].Cluster, rest[i - 1].Cluster);
            if (wordEnded && farthest > float.NegativeInfinity)
            {
                break;
            }

            if (text[rest[i].Cluster] != ' ')
            {
                farthest = MathF.Max(farthest, Reach(in rest[i]));
            }
        }

        return farthest;
    }

    private bool MayBreakBefore(int cluster, int clusterBefore) =>
        cluster > clusterBefore && _breaks[cluster - 1] == LineBreak.Allow;

    [ThreadStatic] private static TextLine[]? s_tailLines;

    /// <summary>
    /// After <see cref="ReshapeEdit"/>, at the same wrap width: breaks again only the paragraphs the edit shaped. The
    /// lines before keep theirs; those after keep theirs, and their glyphs, moved along in place by the glyphs,
    /// characters and height the edit added or took away. A long document typed in isn't broken whole each key.
    /// </summary>
    private void BreakEdit()
    {
        (_breaksFrom, _breaksTo) = (float.PositiveInfinity, 0);
        _windowFirst = _windowEnd = 0;
        float wrap = Effective(WrapWidth);
        int firstLine = FirstLineFrom(_paragraphs[_editFirst].CharStart);
        bool hasTail = _editTail < _paragraphCount;
        int oldTailLine = hasTail ? FirstLineFrom(_paragraphs[_editTail].CharStart - _editCharShift) : LineCount;
        int tailLines = LineCount - oldTailLine;
        int oldTailGlyph = hasTail ? _lines[oldTailLine].Start : GlyphCount;
        int tailGlyphs = GlyphCount - oldTailGlyph;
        TextLine[] kept = s_tailLines ??= new TextLine[16];
        if (kept.Length < tailLines)
        {
            kept = s_tailLines = new TextLine[GrowTo(kept.Length, tailLines)];
        }

        Array.Copy(_lines, oldTailLine, kept, 0, tailLines);

        _nextTop = firstLine < LineCount ? _lines[firstLine].Top : Height;
        LineCount = firstLine;
        GlyphCount = _paragraphs[_editFirst].Start;
        for (int paragraph = _editFirst; paragraph < _editTail; paragraph++)
        {
            BreakParagraph(paragraph, wrap);
        }

        int newTailGlyph = GlyphCount;
        int newTailLine = LineCount;
        if (LineCount + tailLines > _lines.Length)
        {
            Array.Resize(ref _lines, Math.Max(LineCount + tailLines, _lines.Length * 2));
        }

        int glyphShift = newTailGlyph - oldTailGlyph;
        for (int i = 0; i < tailLines; i++)
        {
            TextLine line = kept[i];
            line.Start += glyphShift;
            line.CharStart += _editCharShift;
            line.CharEnd += _editCharShift;
            _lines[LineCount++] = line;
        }

        GlyphCount = newTailGlyph + tailGlyphs;
        Height = hasTail ? Restack(newTailLine) : _nextTop;
        Width = 0;
        for (int i = 0; i < LineCount; i++)
        {
            Width = MathF.Max(Width, _lines[i].Width);
        }
    }

    // Brings the shaped glyphs up to glyph end in front of the gap, up to date.
    private void ShapedUpTo(int end)
    {
        int before = _shapedCount - _shapedAfter;
        int count = Math.Min(end, _shapedCount) - before;
        if (count <= 0)
        {
            return;
        }

        Array.Copy(_shaped, _shaped.Length - _shapedAfter, _shaped, before, count);
        if (_shapedShift != 0)
        {
            Span<ShapedGlyph> moved = _shaped.AsSpan(before, count);
            for (int i = 0; i < moved.Length; i++)
            {
                moved[i].Cluster += _shapedShift;
            }
        }

        _shapedAfter -= count;
        if (_shapedAfter == 0)
        {
            _shapedShift = 0;
        }
    }

    // Puts the shaped glyphs' gap at glyph at: those from it on go behind it, as far behind as those there are.
    private void ShapedGapAt(int at)
    {
        int before = _shapedCount - _shapedAfter;
        if (at >= before)
        {
            ShapedUpTo(at);
            return;
        }

        int count = before - at;
        int to = _shaped.Length - _shapedAfter - count;
        Array.Copy(_shaped, at, _shaped, to, count);
        if (_shapedShift != 0)
        {
            Span<ShapedGlyph> moved = _shaped.AsSpan(to, count);
            for (int i = 0; i < moved.Length; i++)
            {
                moved[i].Cluster -= _shapedShift;
            }
        }

        _shapedAfter += count;
    }

    // Room for needed glyphs before the gap, keeping the first keep of them and those after it.
    private void GrowShaped(int keep, int needed)
    {
        var grown = new ShapedGlyph[GrowTo(_shaped.Length, needed + _shapedAfter)];
        Array.Copy(_shaped, 0, grown, 0, keep);
        Array.Copy(_shaped, _shaped.Length - _shapedAfter, grown, grown.Length - _shapedAfter, _shapedAfter);
        _shaped = grown;
    }

    // Reads of up to this many lines join the window when they're no further from it.
    private const int NearLines = 64;

    // Lays out the glyphs of lines first up to end, unless the window has them: the window grows to take a few near it
    // (a caret's line beside the lines drawn), and is made again of just them when they're far from it or many. It
    // never grows by more than that few past the most read at once: each read as a long text scrolls is near the last,
    // and all of them joined would be everything scrolled past, laid out again at each.
    private void CoverLines(int first, int end)
    {
        if (first >= _windowFirst && end <= _windowEnd)
        {
            return;
        }

        int read = end - first;
        int joined = Math.Max(end, _windowEnd) - Math.Min(first, _windowFirst);
        bool joins = _windowEnd > _windowFirst
            && read <= NearLines
            && joined <= Math.Max(read, _windowRead) + NearLines;
        if (joins)
        {
            (first, end) = (Math.Min(first, _windowFirst), Math.Max(end, _windowEnd));
        }

        _windowRead = joins ? Math.Max(read, _windowRead) : read;

        // A lazily laid out text shapes the lines first, which settles where their glyphs start.
        if (_lazy)
        {
            ShapeLines(first, end);
        }

        int start = _lines[first].Start;
        int count = _lines[end - 1].Start + _lines[end - 1].Count - start;
        if (_window.Length < count)
        {
            _window = new LayoutGlyph[GrowTo(_window.Length, count)];
        }

        if (_packed != null)
        {
            LayOutPacked(first, end);
            (_windowFirst, _windowEnd, _windowBase) = (first, end, start);
            return;
        }

        if (!_lazy)
        {
            ShapedUpTo(start + count);
        }

        for (int line = first; line < end; line++)
        {
            // Lazily, line first + k's glyphs are the shaped glyphs of paragraph k.
            TextLine shaped = _lines[line];
            if (_lazy)
            {
                shaped.Start = _paragraphs[line - first].Start;
            }

            LayOutLine(in shaped, _window.AsSpan(_lines[line].Start - start, _lines[line].Count));
        }

        (_windowFirst, _windowEnd, _windowBase) = (first, end, start);
    }

    // The window's glyph of the layout's glyph index glyph, in the lines it has.
    private ref LayoutGlyph Laid(int glyph) => ref _window[glyph - _windowBase];

    /// <summary>
    /// The first line of paragraph <paramref name="paragraph"/>, a line of the text between line breaks however many
    /// lines it wraps onto (clamped to the paragraphs there are): an editor's line, as its gutter numbers it from 0.
    /// </summary>
    public int FirstLineOf(int paragraph)
    {
        if (_lazy)
        {
            return Math.Clamp(paragraph, 0, Math.Max(0, LineCount - 1)); // a line each, unwrapped
        }

        return _paragraphCount == 0
            ? 0
            : FirstLineFrom(_paragraphs[Math.Clamp(paragraph, 0, _paragraphCount - 1)].CharStart);
    }

    // The first line starting at or after a character: a paragraph's first line, given where the paragraph starts.
    private int FirstLineFrom(int index)
    {
        int low = 0;
        int high = LineCount;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (_lines[middle].CharStart < index)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // Adds line [start, end) of the logical-order glyphs: where it goes and how wide it is, its glyphs placed only as
    // they're read (LayOutLine). Returns true if the line's glyph range differs from the line stored at this index.
    private bool EmitLine(int start, int end, int paragraphCharStart, bool rtl)
    {
        (float height, float baseline) = LineMetrics(start, end, paragraphCharStart, _nextTop);
        int visibleEnd = VisibleEnd(start, end);
        float width = 0;
        foreach (ref readonly ShapedGlyph glyph in _shaped.AsSpan(start, visibleEnd - start))
        {
            width += glyph.Advance;
        }

        int charStart = start < end ? _shaped[start].Cluster : paragraphCharStart;
        return AddLine(end - start, width, charStart, rtl, height, baseline);
    }

    // Adds a line of the next count glyphs under the last one.
    private bool AddLine(int count, float width, int charStart, bool rtl, float height, float baseline)
    {
        float top = _nextTop;
        _nextTop = _isPart ? 0 : top + height;
        int first = GlyphCount;
        GlyphCount += count;
        if (LineCount == _lines.Length)
        {
            Array.Resize(ref _lines, _lines.Length * 2);
        }

        ref TextLine line = ref _lines[LineCount++];
        bool changed = line.Start != first || line.Count != count;
        if (changed)
        {
            _linesKept = Math.Min(_linesKept, LineCount - 1);
        }

        line = new TextLine
        {
            Start = first,
            Count = count,
            Width = width,
            CharStart = charStart,
            Rtl = rtl,
            Top = top,
            Height = height,
            Baseline = baseline
        };
        Width = MathF.Max(Width, width);
        return changed;
    }

    // Places a line's glyphs in display order into into: its shaped glyphs are the same stretch of the shaped ones.
    private void LayOutLine(in TextLine line, Span<LayoutGlyph> into)
    {
        int start = line.Start;
        int end = start + line.Count;
        int visibleEnd = VisibleEnd(start, end);
        int visible = visibleEnd - start;
        float y = line.Baseline;
        int at = 0;

        // Trailing spaces sit past the line's end: right of it, or left of it in a right-to-left paragraph.
        // They come first in a right-to-left line so glyphs stay sorted by x.
        byte paraLevel = line.Rtl ? (byte)1 : (byte)0;
        if (line.Rtl)
        {
            float x = 0;
            for (int i = end - 1; i >= visibleEnd; i--)
            {
                x -= _shaped[i].Advance;
            }

            for (int i = end - 1; i >= visibleEnd; i--)
            {
                LayOut(ref into[at++], in _shaped[i], x, y, paraLevel);
                x += _shaped[i].Advance;
            }
        }

        float pen = 0;
        bool leftToRight = RunsLeftToRight(start, visible);
        if (leftToRight && _runCount == 0)
        {
            pen = LayOutPlain(_shaped.AsSpan(start, visible), into.Slice(at, visible), y);
            at += visible;
        }
        else if (leftToRight)
        {
            foreach (ref readonly ShapedGlyph glyph in _shaped.AsSpan(start, visible))
            {
                LayOut(ref into[at++], in glyph, pen + glyph.OffsetX, y, glyph.Level);
                pen += glyph.Advance;
            }
        }
        else
        {
            foreach (int index in VisualOrder(start, visible))
            {
                ref ShapedGlyph glyph = ref _shaped[index];
                LayOut(ref into[at++], in glyph, pen + glyph.OffsetX, y, glyph.Level);
                pen += glyph.Advance;
            }
        }

        if (!line.Rtl)
        {
            for (int i = visibleEnd; i < end; i++)
            {
                LayOut(ref into[at++], in _shaped[i], pen, y, paraLevel);
                pen += _shaped[i].Advance;
            }
        }
    }

    // Text in one style running left to right, as most is: each glyph after the one before, none lifted. Gives the pen
    // where they end.
    private static float LayOutPlain(ReadOnlySpan<ShapedGlyph> glyphs, Span<LayoutGlyph> into, float y)
    {
        float pen = 0;
        into = into[..glyphs.Length];
        for (int i = 0; i < glyphs.Length; i++)
        {
            ref readonly ShapedGlyph glyph = ref glyphs[i];
            ref LayoutGlyph placed = ref into[i];
            placed.Glyph = glyph.Glyph;
            placed.X = pen + glyph.OffsetX;
            placed.Y = y + glyph.Y;
            placed.Advance = glyph.Advance;
            placed.Cluster = glyph.Cluster;
            placed.Level = glyph.Level;
            pen += glyph.Advance;
        }

        return pen;
    }

    // A line's height and its baseline's y: from its runs' fonts in rich text, the style's line height when it gives
    // one, or else the fonts its glyphs are drawn from, a fallback's ascent and descent counting where it is used.
    private (float Height, float Baseline) LineMetrics(int start, int end, int paragraphCharStart, float top)
    {
        if (_runCount > 0)
        {
            return RichLineMetrics(start, end, paragraphCharStart, top);
        }

        if (Style.LineHeight > 0)
        {
            return (LineHeight, top + _baseline);
        }

        float ascent = _slots[0].Ascent, descent = _slots[0].Descent;
        if (_slotCount > 1)
        {
            for (int i = start; i < end; i++)
            {
                int font = GlyphIds.Font(_shaped[i].Glyph, Style.Font).Value;
                if (font == _slots[0].Font)
                {
                    continue;
                }

                for (int slot = 1; slot < _slotCount; slot++)
                {
                    if (_slots[slot].Font == font)
                    {
                        ascent = MathF.Max(ascent, _slots[slot].Ascent);
                        descent = MathF.Max(descent, _slots[slot].Descent);
                        break;
                    }
                }
            }
        }

        return (ascent + descent + _lineGap, top + (ascent + (_lineGap * 0.5f)));
    }

    // How far below its top a line in the style's font has its baseline.
    private float UsualBaseline => Style.LineHeight > 0 ? _baseline : _slots[0].Ascent + (_lineGap * 0.5f);

    // Lines from `line` on stacked again under the one before it: each top the sum of the heights above it, added up
    // in order as a fresh layout adds them (moved by a difference instead, an edit at a time, they'd drift from it),
    // each baseline as far below its top as it was. Returns the text's height.
    private float Restack(int line)
    {
        float top = line > 0 ? _lines[line - 1].Top + _lines[line - 1].Height : 0;
        float usual = UsualBaseline;
        for (; line < LineCount; line++)
        {
            ref TextLine moved = ref _lines[line];
            float below = moved.Baseline - moved.Top;
            if (_runCount == 0 && MathF.Abs(below - usual) < 0.01f)
            {
                below = usual;
            }

            moved.Top = top;
            moved.Baseline = top + below;
            top += moved.Height;
        }

        return top;
    }

    // Whether glyphs all stand in the order they're drawn in, as most text's do.
    private bool RunsLeftToRight(int start, int count)
    {
        int levels = 0;
        foreach (ref readonly ShapedGlyph glyph in _shaped.AsSpan(start, count))
        {
            levels |= glyph.Level;
        }

        return levels == 0;
    }

    [ThreadStatic] private static int[]? s_order;

    // The line's visible glyphs in the order they are drawn, left to right. Rule L2: from the highest
    // level down to the lowest odd level, reverse every run at that level or higher. Trailing spaces take the
    // paragraph's level (rule L1) and are placed by EmitLine.
    private ReadOnlySpan<int> VisualOrder(int start, int visible)
    {
        int[] scratch = s_order ??= new int[HighWaterCap];
        if (scratch.Length < visible)
        {
            scratch = s_order = new int[GrowTo(scratch.Length, visible)];
        }

        Span<int> order = scratch.AsSpan(0, visible);

        byte max = 0, min = byte.MaxValue;
        for (int j = 0; j < visible; j++)
        {
            order[j] = start + j;
            byte level = _shaped[start + j].Level;
            if (level > max)
            {
                max = level;
            }

            if (level < min)
            {
                min = level;
            }
        }

        for (int level = max; level >= (min | 1) && level > 0; level--)
        {
            for (int j = 0; j < visible;)
            {
                if (_shaped[order[j]].Level < level)
                {
                    j++;
                    continue;
                }

                int runEnd = j;
                while (runEnd < visible && _shaped[order[runEnd]].Level >= level)
                {
                    runEnd++;
                }

                order[j..runEnd].Reverse();
                j = runEnd;
            }
        }

        return order;
    }

    // Lays a shaped glyph out at x on the line whose baseline is at y, raised as its text's rise says. Written a field
    // at a time where it goes: making one and then copying it there took three times as long, over a long text.
    private void LayOut(ref LayoutGlyph into, in ShapedGlyph glyph, float x, float y, byte level)
    {
        into.Glyph = glyph.Glyph;
        into.X = x;
        into.Y = y + glyph.Y - RiseAt(glyph.Cluster);
        into.Advance = glyph.Advance;
        into.Cluster = glyph.Cluster;
        into.Level = level;
    }

    // The run whose font a line with no glyphs is as tall as: a text with no characters has its first.
    private int RunOfEmptyLine(int charStart) =>
        _textLength == 0 ? 0 : _charRun[Math.Min(charStart, _textLength - 1)];

    // Height and baseline of a line of rich text: every run on it shares one baseline, and the line is as tall as
    // the tallest run above it plus the deepest below. With a natural line height each run brings its glyphs'
    // fonts' ascent and descent (fallbacks included) and its own font's line gap, split evenly above and below;
    // with an explicit one each run is an inline box of Size × LineHeight centred on its font (as CSS does).
    private (float Height, float Baseline) RichLineMetrics(int start, int end, int paragraphCharStart, float top)
    {
        float above = 0, below = 0;
        int lastRun = -1;
        int emptyRun = start < end ? -1 : RunOfEmptyLine(paragraphCharStart);
        for (int i = start; i < end || emptyRun >= 0; i++)
        {
            int run = emptyRun >= 0 ? emptyRun : _charRun[_shaped[i].Cluster];
            if (Style.LineHeight > 0)
            {
                if (run != lastRun)
                {
                    float lineHeight = _runs[run].Size * Style.LineHeight;
                    float ascent = _runAscent[run];
                    float descent = _runDescent[run];
                    float aboveBaseline = ascent + (lineHeight - (ascent + descent)) * 0.5f;
                    float rise = RunRise(run);
                    above = MathF.Max(above, aboveBaseline + rise);
                    below = MathF.Max(below, lineHeight - aboveBaseline - rise);
                }
            }
            else
            {
                float half = _runGap[run] * 0.5f, ascent = _runAscent[run], descent = _runDescent[run];
                if (emptyRun < 0)
                {
                    int font = GlyphIds.Font(_shaped[i].Glyph, _runs[run].Font).Value;
                    float size = _runs[run].Size;
                    for (int slot = 0; slot < _slotCount; slot++)
                    {
                        if (_slots[slot].Font == font && _slots[slot].Size == size)
                        {
                            ascent = _slots[slot].Ascent;
                            descent = _slots[slot].Descent;
                            break;
                        }
                    }
                }

                above = MathF.Max(above, ascent + half + RunRise(run));
                below = MathF.Max(below, descent + half - RunRise(run));
            }

            lastRun = run;
            if (emptyRun >= 0)
            {
                break;
            }
        }

        return (above + below, top + above);
    }

    // Caret geometry (layout coordinates: before Place's alignment and vertical centring) ---------

    /// <summary>
    /// The visual line holding a caret at character <paramref name="index"/> (a caret at a wrap point goes to the later
    /// line).
    /// </summary>
    public int LineOf(int index)
    {
        // The last line starting at or before index: searched, as LineAt searches by height.
        int low = 0;
        int high = Math.Max(0, LineCount - 1);
        while (low < high)
        {
            int middle = (low + high + 1) >>> 1;
            if (_lines[middle].CharStart <= index)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    /// <summary>
    /// Caret x for character <paramref name="index"/> on <paramref name="line"/> (see <see cref="LineOf"/>),
    /// before alignment (add <see cref="AlignOffset"/>). In right-to-left text the caret before a
    /// character is at that character's right edge.
    /// </summary>
    public float CaretX(int index, int line)
    {
        if (LineCount == 0)
        {
            return 0;
        }

        ref TextLine textLine = ref _lines[line];
        CoverLines(line, line + 1);
        int at = -1, before = -1;
        for (int i = textLine.Start; i < textLine.Start + textLine.Count; i++)
        {
            int cluster = Laid(i).Cluster;
            if (cluster >= index)
            {
                // The first character at or after the caret; of a ligature's glyphs, the one nearest its start.
                if (at < 0
                    || cluster < Laid(at).Cluster
                    || (cluster == Laid(at).Cluster
                        && ((Laid(i).Level & 1) == 0 ? Laid(i).X < Laid(at).X : Laid(i).X > Laid(at).X)))
                {
                    at = i;
                }
            }
            else if (before < 0
                || cluster > Laid(before).Cluster
                || (cluster == Laid(before).Cluster
                    && ((Laid(i).Level & 1) == 0
                        ? Laid(i).X > Laid(before).X
                        : Laid(i).X < Laid(before).X)))
            {
                before = i;
            }
        }

        if (at >= 0)
        {
            ref LayoutGlyph glyph = ref Laid(at);
            return (glyph.Level & 1) == 0 ? glyph.X : glyph.X + glyph.Advance;
        }

        if (before >= 0)
        {
            ref LayoutGlyph glyph = ref Laid(before);
            return (glyph.Level & 1) == 0 ? glyph.X + glyph.Advance : glyph.X;
        }

        return 0;
    }

    /// <summary>
    /// Horizontal offset <see cref="Place"/> gives <paramref name="line"/> in a content box this wide:
    /// the alignment, mirrored for right-to-left paragraphs (Start is then the right edge, never pushed
    /// past the left edge).
    /// </summary>
    public float AlignOffset(int line, float contentWidth)
    {
        if (LineCount == 0)
        {
            return 0;
        }

        ref readonly TextLine textLine = ref _lines[Math.Clamp(line, 0, LineCount - 1)];
        return AlignOffset(textLine, textLine.Width, contentWidth);
    }

    private float AlignOffset(in TextLine line, float width, float contentWidth)
    {
        TextAlign align = Style.Align;
        if (line.Rtl)
        {
            align = align switch { TextAlign.Start => TextAlign.End, TextAlign.End => TextAlign.Start, _ => align };
        }

        return align switch
        {
            TextAlign.Center => (contentWidth - width) * 0.5f,
            TextAlign.End =>
                line.Rtl && Style.Align == TextAlign.Start ? MathF.Max(0, contentWidth - width) : contentWidth - width,
            _ => 0,
        };
    }

    // The character boundary after glyph i's cluster on line l.
    private int NextBoundary(in TextLine textLine, int glyph)
    {
        int cluster = Laid(glyph).Cluster, next = textLine.CharEnd;
        for (int j = textLine.Start; j < textLine.Start + textLine.Count; j++)
        {
            if (Laid(j).Cluster > cluster && Laid(j).Cluster < next)
            {
                next = Laid(j).Cluster;
            }
        }

        return next;
    }

    /// <summary>
    /// Character index nearest to (<paramref name="x"/>, <paramref name="y"/>): the caret position a click there gives.
    /// </summary>
    public int HitTest(float x, float y)
    {
        if (LineCount == 0)
        {
            return 0;
        }

        return HitTestLine(LineAt(y), x);
    }

    /// <summary>The line at height <paramref name="y"/> (layout coordinates), clamped to the first and last.</summary>
    public int LineAt(float y)
    {
        // The last line whose top is at or above y: a document's lines are searched, not walked.
        int low = 0;
        int high = Math.Max(0, LineCount - 1);
        while (low < high)
        {
            int middle = (low + high + 1) >>> 1;
            if (_lines[middle].Top <= y)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    /// <summary>
    /// Character index nearest to <paramref name="x"/> on <paramref name="line"/> (Up/Down keep the caret's x).
    /// </summary>
    public int HitTestLine(int line, float x)
    {
        ref TextLine textLine = ref _lines[Math.Clamp(line, 0, Math.Max(0, LineCount - 1))];
        if (textLine.Count == 0)
        {
            return textLine.CharEnd;
        }

        int lineIndex = Math.Clamp(line, 0, LineCount - 1);
        CoverLines(lineIndex, lineIndex + 1);
        for (int i = textLine.Start; i < textLine.Start + textLine.Count; i++)
        {
            ref LayoutGlyph glyph = ref Laid(i);
            if (x >= glyph.X + glyph.Advance)
            {
                continue;
            }

            bool firstHalf = x < glyph.X + glyph.Advance * 0.5f;
            bool rtl = (glyph.Level & 1) != 0;
            int index = firstHalf != rtl ? glyph.Cluster : NextBoundary(textLine, i);
            return Math.Clamp(index, textLine.CharStart, textLine.CharEnd);
        }
        // Past the right end: after the last glyph, which in right-to-left text is before its character.
        int lastIndex = textLine.Start + textLine.Count - 1;
        bool rightToLeft = (Laid(lastIndex).Level & 1) != 0;
        int after = rightToLeft ? Laid(lastIndex).Cluster : NextBoundary(textLine, lastIndex);
        return Math.Clamp(after, textLine.CharStart, textLine.CharEnd);
    }

    /// <summary>Vertical offset <see cref="Place"/> applies in a content box this tall (text is centred unless
    /// <see cref="TextStyle.Top"/>).</summary>
    public float PlaceOffsetY(float contentHeight) => Style.Top ? 0 : MathF.Max(0, (contentHeight - Height) * 0.5f);

    /// <summary>
    /// Whether <see cref="Place"/> puts every glyph at the same spot in content boxes of two sizes, its lines broken
    /// as they are: text at the start of a box that only got wider.
    /// </summary>
    internal bool PlacesAlike(Vector2 box, Vector2 other)
    {
        bool cut = Style.Ellipsis && Width > MathF.Min(box.X, other.X) + 0.5f;
        if (PlaceOffsetY(box.Y) != PlaceOffsetY(other.Y) || (cut && box.X != other.X))
        {
            return false;
        }

        for (int i = 0; i < LineCount; i++)
        {
            ref readonly TextLine line = ref _lines[i];
            if (AlignOffset(line, line.Width, box.X) != AlignOffset(line, line.Width, other.X))
            {
                return false;
            }
        }

        return true;
    }

    private int _linesKept; // how many lines, from the first, have the glyphs they had when last placed for good
    private float _keptWidth; // and the box they were placed in then: its width, and how far down it put them
    private float _keptOffsetY;

    /// <summary>
    /// How many lines, from the first, have their glyphs where <see cref="NotePlaced"/> was told they are, were they
    /// placed in a content box of this size: when a paragraph's width changes a little, those above the first line to
    /// lose or gain a word.
    /// </summary>
    internal int LinesAsPlaced(Vector2 box)
    {
        if (Style.Ellipsis || _lazy || _packed != null || PlaceOffsetY(box.Y) != _keptOffsetY)
        {
            return 0;
        }

        int kept = 0;
        while (kept < _linesKept
            && AlignOffset(_lines[kept], _lines[kept].Width, box.X)
                == AlignOffset(_lines[kept], _lines[kept].Width, _keptWidth))
        {
            kept++;
        }

        return kept;
    }

    /// <summary>The lines there are have their glyphs where a content box of this size has them.</summary>
    internal void NotePlaced(Vector2 box)
    {
        _linesKept = LineCount;
        _keptWidth = box.X;
        _keptOffsetY = PlaceOffsetY(box.Y);
    }

    /// <summary>No line's glyphs are where they're wanted now: the text is another's, or is drawn otherwise.</summary>
    internal void ForgetPlaced() => _linesKept = 0;

    /// <summary>
    /// Final placement in a content box of the given size: horizontal alignment, vertical centring
    /// and ellipsis truncation. Writes into <paramref name="output"/> (grown if needed); returns the count.
    /// </summary>
    public int Place(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output)
    {
        int[]? none = null;
        return Place(shaper, contentWidth, contentHeight, ref output, ref none);
    }

    /// <summary>
    /// <see cref="Place(ITextShaper, float, float, ref LayoutGlyph[])"/> that also writes, for each line, the end of
    /// its glyphs in <paramref name="output"/> into <paramref name="lineEnds"/> (grown if needed; not written when
    /// null).
    /// </summary>
    public int Place(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output,
        ref int[]? lineEnds) =>
        Place(shaper, contentWidth, contentHeight, ref output, ref lineEnds, 0, LineCount);

    /// <summary>
    /// <see cref="Place(ITextShaper, float, float, ref LayoutGlyph[], ref int[])"/> for lines
    /// <paramref name="firstLine"/> up to <paramref name="endLine"/> alone, as a long document sends the lines near
    /// what's shown: <paramref name="lineEnds"/> has each one's end from its start, the first line's at 0.
    /// </summary>
    public int Place(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output,
        ref int[]? lineEnds, int firstLine, int endLine)
    {
        if (firstLine >= endLine || _lazy || _packed != null || (firstLine >= _windowFirst && endLine <= _windowEnd))
        {
            return PlaceLines(shaper, contentWidth, contentHeight, ref output, ref lineEnds, firstLine, endLine);
        }

        bool cut = Style.Ellipsis && Width > contentWidth + 0.5f;
        if (!cut)
        {
            return PlaceWhole(contentWidth, contentHeight, ref output, ref lineEnds, firstLine, endLine);
        }

        return GlyphsOf(firstLine, endLine) > HighWaterCap
            ? PlaceLines(shaper, contentWidth, contentHeight, ref output, ref lineEnds, firstLine, endLine)
            : PlaceInPassing(shaper, contentWidth, contentHeight, ref output, ref lineEnds, firstLine, endLine);
    }

    // Lines with none to cut are laid out where they're wanted, not in the window first and copied from it: a long
    // text placed again at each width of a window being resized would keep all its glyphs there, for nobody to read.
    private int PlaceWhole(float contentWidth, float contentHeight, ref LayoutGlyph[] output, ref int[]? lineEnds,
        int firstLine, int endLine)
    {
        int glyphs = GlyphsOf(firstLine, endLine);
        MakeRoom(ref output, ref lineEnds, glyphs, endLine - firstLine);
        ShapedUpTo(_lines[firstLine].Start + glyphs);
        float dy = PlaceOffsetY(contentHeight);
        int written = 0;
        for (int lineIndex = firstLine; lineIndex < endLine; lineIndex++)
        {
            ref readonly TextLine line = ref _lines[lineIndex];
            Span<LayoutGlyph> placed = output.AsSpan(written, line.Count);
            LayOutLine(in line, placed);
            float dx = AlignOffset(in line, line.Width, contentWidth);
            if (dx != 0 || dy != 0)
            {
                foreach (ref LayoutGlyph glyph in placed)
                {
                    glyph.X += dx;
                    glyph.Y += dy;
                }
            }

            written += line.Count;
            if (lineEnds != null)
            {
                lineEnds[lineIndex - firstLine] = written;
            }
        }

        return written;
    }

    // Room for the glyphs of some lines, an ellipsis on each, and for where each line ends.
    private static void MakeRoom(ref LayoutGlyph[] output, ref int[]? lineEnds, int glyphs, int lines)
    {
        if (output.Length < glyphs + lines)
        {
            Array.Resize(ref output, Math.Max(output.Length * 2, glyphs + lines));
        }

        if (lineEnds != null && lineEnds.Length < lines)
        {
            Array.Resize(ref lineEnds, Math.Max(lineEnds.Length * 2, lines));
        }
    }

    private int GlyphsOf(int firstLine, int endLine) =>
        _lines[endLine - 1].Start + _lines[endLine - 1].Count - _lines[firstLine].Start;

    [ThreadStatic] private static LayoutGlyph[]? s_window;

    // A cut label is placed once for each change to it and its laid out glyphs not read again, so they go in a window
    // every label shares, not one kept for each. What it has laid out for a caret or a selection stays as it is.
    private int PlaceInPassing(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output,
        ref int[]? lineEnds, int firstLine, int endLine)
    {
        (LayoutGlyph[] window, int first, int end, int start) = (_window, _windowFirst, _windowEnd, _windowBase);
        int read = _windowRead;
        _window = s_window ??= new LayoutGlyph[HighWaterCap];
        _windowFirst = _windowEnd = 0;
        int written = PlaceLines(shaper, contentWidth, contentHeight, ref output, ref lineEnds, firstLine, endLine);
        (_window, _windowFirst, _windowEnd, _windowBase) = (window, first, end, start);
        _windowRead = read;
        return written;
    }

    private int PlaceLines(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output,
        ref int[]? lineEnds, int firstLine, int endLine)
    {
        int lines = endLine - firstLine;
        if (lines > 0)
        {
            CoverLines(firstLine, endLine);
        }

        MakeRoom(ref output, ref lineEnds, lines > 0 ? GlyphsOf(firstLine, endLine) : 0, lines);
        float dy = PlaceOffsetY(contentHeight);
        int written = 0;
        for (int lineIndex = firstLine; lineIndex < endLine; lineIndex++)
        {
            TextLine line = _lines[lineIndex];
            int count = line.Count;
            float width = line.Width;
            bool ellipsisOnLeft = false;
            bool ellipsis = false;
            int skip = 0;
            float shift = 0;
            if (Style.Ellipsis && width > contentWidth + 0.5f)
            {
                EnsureEllipsis(shaper);
                float limit = contentWidth - _ellipsisAdvance;
                if (Style.EllipsisAt == EllipsisAt.Middle)
                {
                    written = PlaceCutInTheMiddle(line, limit, contentWidth, dy, output, written);
                    if (lineEnds != null)
                    {
                        lineEnds[lineIndex - firstLine] = written;
                    }

                    continue;
                }

                // The end of words read left to right is on the right, so cutting it keeps the left; cutting the
                // start, or the end of words read right to left, keeps the right.
                bool keepsLeft = ReadsRightToLeft(line) == (Style.EllipsisAt == EllipsisAt.Start);
                if (keepsLeft)
                {
                    count = KeptFromLeft(line, limit, out float keptWidth);
                    width = keptWidth + _ellipsisAdvance;
                }
                else
                {
                    skip = SkippedFromLeft(line, width - limit, out float keptFrom);
                    count = line.Count - skip;
                    shift = _ellipsisAdvance - keptFrom;
                    width = width - keptFrom + _ellipsisAdvance;
                }

                ellipsis = true;
                ellipsisOnLeft = !keepsLeft;
            }

            float dx = AlignOffset(line, width, contentWidth);
            for (int i = 0; i < count; i++)
            {
                LayoutGlyph glyph = Laid(line.Start + skip + i);
                glyph.X += dx + shift;
                glyph.Y += dy;
                output[written++] = glyph;
            }

            if (ellipsis && _ellipsisGlyph != 0)
            {
                float x = ellipsisOnLeft ? dx : dx + width - _ellipsisAdvance;
                output[written++] = EllipsisGlyph(line, x, dy);
            }

            if (lineEnds != null)
            {
                lineEnds[lineIndex - firstLine] = written;
            }
        }

        return written;
    }

    // Which way a line's words are read: the paragraph's, but for a line wholly in letters of the other, a Hebrew name
    // on an English page, whose end is then where the paragraph's start is.
    private bool ReadsRightToLeft(TextLine line)
    {
        bool runsAgainst = false;
        for (int i = line.Start; i < line.Start + line.Count; i++)
        {
            LayoutGlyph glyph = Laid(i);
            if (((glyph.Level & 1) != 0) != line.Rtl)
            {
                runsAgainst = true;
            }
            else if ((uint)glyph.Cluster < (uint)_textLength && char.IsLetterOrDigit(_text[glyph.Cluster]))
            {
                return line.Rtl;
            }
        }

        return line.Rtl != runsAgainst;
    }

    // How many glyphs from the line's left end fit in limit, and how wide they are.
    private int KeptFromLeft(TextLine line, float limit, out float keptWidth)
    {
        int count = 0;
        while (count < line.Count && Laid(line.Start + count).X + Laid(line.Start + count).Advance <= limit)
        {
            count++;
        }

        keptWidth = count > 0 ? Laid(line.Start + count - 1).X + Laid(line.Start + count - 1).Advance : 0;
        return count;
    }

    // How many glyphs from the line's left end start before cut, and where the first kept one starts.
    private int SkippedFromLeft(TextLine line, float cut, out float keptFrom)
    {
        int skip = 0;
        while (skip < line.Count && Laid(line.Start + skip).X < cut)
        {
            skip++;
        }

        keptFrom = skip < line.Count ? Laid(line.Start + skip).X : line.Width;
        return skip;
    }

    // Keeps the line's two ends, half the room each, with "…" between them: the left end's glyphs, the ellipsis, then
    // the right end's moved up against it.
    private int PlaceCutInTheMiddle(TextLine line, float limit, float contentWidth, float dy, LayoutGlyph[] output,
        int written)
    {
        int left = KeptFromLeft(line, limit * 0.5f, out float leftWidth);
        int skip = SkippedFromLeft(line, line.Width - (limit - leftWidth), out float keptFrom);
        skip = Math.Max(skip, left);
        float width = leftWidth + _ellipsisAdvance + line.Width - keptFrom;
        float dx = AlignOffset(line, width, contentWidth);
        for (int i = 0; i < left; i++)
        {
            LayoutGlyph glyph = Laid(line.Start + i);
            glyph.X += dx;
            glyph.Y += dy;
            output[written++] = glyph;
        }

        if (_ellipsisGlyph != 0)
        {
            output[written++] = EllipsisGlyph(line, dx + leftWidth, dy);
        }

        float shift = leftWidth + _ellipsisAdvance - keptFrom;
        for (int i = skip; i < line.Count; i++)
        {
            LayoutGlyph glyph = Laid(line.Start + i);
            glyph.X += dx + shift;
            glyph.Y += dy;
            output[written++] = glyph;
        }

        return written;
    }

    private LayoutGlyph EllipsisGlyph(TextLine line, float x, float dy) => new()
    {
        Glyph = _ellipsisGlyph,
        Cluster = -1,
        X = x,
        Y = (line.Count > 0 ? Laid(line.Start).Y : 0) + dy,
        Advance = _ellipsisAdvance,
        Level = line.Rtl ? (byte)1 : (byte)0,
    };

    private void EnsureEllipsis(ITextShaper shaper)
    {
        if (_hasEllipsis)
        {
            return;
        }

        ref ShapedGlyph[]? scratch = ref s_scratch;
        scratch ??= new ShapedGlyph[64];
        int count = shaper.Shape("…", Style.Font, Style.Size, ref scratch);
        _ellipsisGlyph = count > 0 ? scratch[0].Glyph : 0;
        _ellipsisAdvance = count > 0 ? scratch[0].Advance : 0;
        _hasEllipsis = true;
    }
}
