using System.Runtime.InteropServices;

namespace GpuCs.Text;

/// <summary>A glyph positioned relative to its text box: <see cref="Y"/> is the baseline.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct LayoutGlyph
{
    public uint Glyph;
    public float X;
    public float Y;
    public float Advance;
    /// <summary>UTF-16 index of the first character this glyph came from.</summary>
    public int Cluster;
    /// <summary>Bidi embedding level: odd = right-to-left.</summary>
    public byte Level;
}

public struct TextLine
{
    /// <summary>Glyph range.</summary>
    public int Start;
    public int Count;
    public float Width;
    /// <summary>Character index where the line starts, and where a caret at its end goes (before a wrapping space or the line break).</summary>
    public int CharStart, CharEnd;
    /// <summary>The line's paragraph runs right to left: Start alignment means the right edge.</summary>
    public bool Rtl;
    /// <summary>
    /// Top edge and height in layout coordinates. With a natural line height each line fits the fonts it
    /// uses (a line with CJK or Thai from a taller fallback font is taller than a Latin one); with an
    /// explicit <see cref="TextStyle.LineHeight"/> every line has that height.
    /// </summary>
    public float Top, Height;
    /// <summary>Baseline in layout coordinates (glyphs' <see cref="LayoutGlyph.Y"/> is relative to the layout too).</summary>
    public float Baseline;
}

/// <summary>
/// Shaped, line-broken text for one element (application thread). Owns reusable buffers, so
/// re-laying out text of similar length allocates nothing. Shaping and line breaking are separate:
/// a new wrap width (the element was arranged narrower or wider) only re-breaks the already shaped
/// glyphs. Lines break where the shaper reports a break opportunity (UAX #14 with libunibreak: after
/// spaces, between ideographs, after hyphens...), mid-word when a single word is too long, and at '\n'.
/// Glyphs are kept in logical order until a line is emitted; each line is then reordered for display
/// with the bidi algorithm's rule L2, and right-to-left paragraphs align to the right.
/// </summary>
public sealed class TextLayout
{
    [ThreadStatic] private static ShapedGlyph[]? t_scratch;

    // Largest label laid out so far (app thread). Buffers that must grow jump straight to it, so a
    // layout that is recycled for different labels (a virtualised list's rows) grows at most once
    // instead of once per new length record. Racy reads are harmless: it is only a size hint.
    // Capped: one long text (a document in a text field) must not make every small label's buffers
    // that big; past the cap, buffers just double.
    private static int s_highWater = 16;
    private const int HighWaterCap = 512;

    private static int GrowTo(int current, int needed)
    {
        if (needed > s_highWater) s_highWater = Math.Min(needed, HighWaterCap);
        return Math.Max(Math.Max(current * 2, needed), s_highWater);
    }

    private ShapedGlyph[] _shaped = new ShapedGlyph[16];   // all paragraphs; Cluster indexes Text
    private int _shapedCount;
    private struct Paragraph
    {
        public int Start, Count;        // shaped glyphs
        public float Width;
        public int CharStart, CharEnd;  // characters, excluding the '\n'
        public bool Rtl;
    }
    private byte[] _breaks = new byte[16];  // per character: LineBreak class of the position after it
    private int[] _order = new int[16];     // line reordering scratch
    private Paragraph[] _paragraphs = new Paragraph[1];
    private int _paragraphCount;
    private float _baseline;   // explicit line height: baseline within each line

    // Vertical metrics of each (font, size) the shaped text uses; slot 0 is the requested font. Few per layout.
    private int[] _slotFont = new int[2];
    private float[] _slotSize = new float[2];
    private float[] _slotAscent = new float[2], _slotDescent = new float[2];
    private int _slotCount;
    private float _lineGap, _nextTop;

    // Style runs (rich text). _runCount 0: one run in Style's font and size. Per run: its own font's metrics
    // (line gap, explicit line height), and per character the run it belongs to.
    private TextRun[] _runs = new TextRun[1];
    private int _runCount;
    private float[] _runAscent = new float[1], _runDescent = new float[1], _runGap = new float[1];
    private ushort[] _charRun = new ushort[16];
    private TextRun[] _paraRuns = new TextRun[1];

    private LayoutGlyph[] _glyphs = new LayoutGlyph[16];
    private TextLine[] _lines = new TextLine[2];
    private uint _ellipsisGlyph;
    private float _ellipsisAdvance;
    private bool _hasEllipsis;

    private char[] _text = new char[16];
    private int _textLength;

    /// <summary>The laid-out characters (a reused buffer: copy if you keep them).</summary>
    public ReadOnlySpan<char> Text => _text.AsSpan(0, _textLength);
    public TextStyle Style { get; private set; }
    public float WrapWidth { get; private set; }
    public int GlyphCount { get; private set; }
    public int LineCount { get; private set; }
    /// <summary>Widest line at the current wrap width.</summary>
    public float Width { get; private set; }
    /// <summary>Widest paragraph without wrapping (the intrinsic, max-content width).</summary>
    public float MaxContentWidth { get; private set; }
    public float Height { get; private set; }
    /// <summary>
    /// Height of a line drawn only in the requested font (or the explicit line height). Lines that use a
    /// taller fallback font are taller: see <see cref="TextLine.Height"/>.
    /// </summary>
    public float LineHeight { get; private set; }

    public ReadOnlySpan<LayoutGlyph> Glyphs => _glyphs.AsSpan(0, GlyphCount);
    public ReadOnlySpan<TextLine> Lines => _lines.AsSpan(0, LineCount);

    /// <summary>True when the inputs differ from the last <see cref="Layout"/> (no allocation either way).</summary>
    public bool NeedsLayout(ReadOnlySpan<char> text, in TextStyle style, float wrapWidth) =>
        NeedsLayout(text, style, wrapWidth, default);

    /// <inheritdoc cref="NeedsLayout(ReadOnlySpan{char}, in TextStyle, float)"/>
    public bool NeedsLayout(ReadOnlySpan<char> text, in TextStyle style, float wrapWidth, ReadOnlySpan<TextRun> runs) =>
        !Text.SequenceEqual(text) || Style != style || Effective(wrapWidth) != Effective(WrapWidth) || !Runs.SequenceEqual(runs);

    /// <summary>The style runs of the last layout (empty: the whole text in <see cref="Style"/>'s font and size).</summary>
    public ReadOnlySpan<TextRun> Runs => _runs.AsSpan(0, _runCount);

    /// <summary>The style run character <paramref name="index"/> belongs to (0 without runs).</summary>
    public int RunOf(int index) => _runCount == 0 || (uint)index >= (uint)_textLength ? (_runCount == 0 ? 0 : _runCount - 1) : _charRun[index];

    private FontId RunFont(int run) => _runCount == 0 ? Style.Font : _runs[run].Font;
    private float RunSize(int run) => _runCount == 0 ? Style.Size : _runs[run].Size;

    // Any width at or beyond the widest paragraph breaks exactly like "no wrapping".
    private float Effective(float wrap) => !Style.Wrap || wrap <= 0 || wrap >= MaxContentWidth - 0.01f ? 0 : wrap;

    /// <summary>The longest text (in UTF-16 units) this layout takes without growing a buffer.</summary>
    internal int Capacity => Math.Min(_text.Length, _shaped.Length);

    /// <summary>Records the text without shaping it (a tree with no shaper still reports its text).</summary>
    public void KeepText(ReadOnlySpan<char> text)
    {
        if (Text.SequenceEqual(text)) return;
        if (_text.Length < text.Length) _text = new char[GrowTo(_text.Length, text.Length)];
        text.CopyTo(_text);
        _textLength = text.Length;
        _paragraphCount = 0; // not shaped for this text
        _runCount = 0;
    }

    /// <summary>Shapes (if the text or style changed) and breaks lines. Allocates only to grow its buffers past their high-water mark.</summary>
    public void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth) =>
        Layout(shaper, text, style, wrapWidth, default);

    /// <summary>
    /// Lays out rich text: <paramref name="runs"/> give each stretch of <paramref name="text"/> its font and size
    /// (in order, the last ending at the text's length). The paragraph is shaped, bidi-ordered and broken as
    /// one text; a line's height and baseline fit every run on it. Empty runs: as <see cref="Layout(ITextShaper, ReadOnlySpan{char}, in TextStyle, float)"/>.
    /// </summary>
    public void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth, ReadOnlySpan<TextRun> runs)
    {
        bool runsChanged = !Runs.SequenceEqual(runs);
        if (runsChanged)
        {
            if (_runs.Length < runs.Length) _runs = new TextRun[Math.Max(runs.Length, _runs.Length * 2)];
            runs.CopyTo(_runs);
            _runCount = runs.Length;
        }
        bool textChanged = !Text.SequenceEqual(text);
        if (textChanged)
        {
            if (_text.Length < text.Length) _text = new char[GrowTo(_text.Length, text.Length)];
            text.CopyTo(_text);
            _textLength = text.Length;
            if (_breaks.Length < text.Length) _breaks = new byte[_text.Length];
        }
        if (textChanged || runsChanged || Style != style || _paragraphCount == 0)
        {
            if (Style.Font != style.Font || Style.Size != style.Size) _hasEllipsis = false;
            Style = style;
            Shape(shaper);
        }
        WrapWidth = wrapWidth;
        Break();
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
        return Break();
    }

    private void Shape(ITextShaper shaper)
    {
        FontMetrics m = shaper.GetMetrics(Style.Font, Style.Size);
        _shapedCount = _paragraphCount = 0;
        MaxContentWidth = 0;
        _slotFont[0] = Style.Font.Value;
        _slotSize[0] = Style.Size;
        _slotAscent[0] = m.Ascent;
        _slotDescent[0] = m.Descent;
        _slotCount = 1;
        _lineGap = m.LineGap;
        _shaper = shaper;

        int runs = Math.Max(1, _runCount);
        if (_runAscent.Length < runs)
        {
            _runAscent = new float[Math.Max(runs, _runAscent.Length * 2)];
            _runDescent = new float[_runAscent.Length];
            _runGap = new float[_runAscent.Length];
        }
        for (int r = 0; r < runs; r++)
        {
            FontMetrics rm = _runCount == 0 ? m : shaper.GetMetrics(_runs[r].Font, _runs[r].Size);
            _runAscent[r] = rm.Ascent;
            _runDescent[r] = rm.Descent;
            _runGap[r] = rm.LineGap;
            if (_runCount > 0) Slot(_runs[r].Font.Value, _runs[r].Size);
        }
        if (_runCount > 0)
        {
            if (_charRun.Length < _textLength) _charRun = new ushort[GrowTo(_charRun.Length, _textLength)];
            int at = 0;
            for (int r = 0; r < _runCount; r++)
            {
                int end = Math.Min(_runs[r].End, _textLength);
                for (; at < end; at++) _charRun[at] = (ushort)r;
            }
            for (; at < _textLength; at++) _charRun[at] = (ushort)(_runCount - 1);
        }

        ReadOnlySpan<char> all = Text;
        int paraStart = 0;
        while (true)
        {
            int nl = all[paraStart..].IndexOf('\n');
            int paraEnd = nl < 0 ? all.Length : paraStart + nl;
            ShapeParagraph(shaper, all, paraStart, paraEnd);
            if (nl < 0) break;
            paraStart = paraEnd + 1;
        }

        // A natural line height is per line: each fits the tallest font it uses, so characters drawn with
        // a fallback font (CJK, Arabic, Thai) don't overlap the next line, while Latin lines keep the
        // requested font's height. An explicit line height is the same for every line.
        if (Style.LineHeight > 0)
        {
            LineHeight = Style.Size * Style.LineHeight;
            _baseline = m.Ascent + (LineHeight - (m.Ascent + m.Descent)) * 0.5f;
        }
        else
        {
            LineHeight = m.Ascent + m.Descent + m.LineGap;
        }
        _shaper = null; // only needed while shaping
    }

    private ITextShaper? _shaper;

    // The metrics slot of a glyph's font and size, added on first use (shaping time only).
    private int Slot(int font, float size)
    {
        for (int s = 0; s < _slotCount; s++) if (_slotFont[s] == font && _slotSize[s] == size) return s;
        if (_slotCount == _slotFont.Length)
        {
            Array.Resize(ref _slotFont, _slotCount * 2);
            Array.Resize(ref _slotSize, _slotCount * 2);
            Array.Resize(ref _slotAscent, _slotCount * 2);
            Array.Resize(ref _slotDescent, _slotCount * 2);
        }
        FontMetrics m = _shaper!.GetMetrics(new FontId(font), size);
        _slotFont[_slotCount] = font;
        _slotSize[_slotCount] = size;
        _slotAscent[_slotCount] = m.Ascent;
        _slotDescent[_slotCount] = m.Descent;
        return _slotCount++;
    }

    private void ShapeParagraph(ITextShaper shaper, ReadOnlySpan<char> all, int start, int end)
    {
        ref ShapedGlyph[]? scratch = ref t_scratch;
        scratch ??= new ShapedGlyph[64];
        int count;
        if (start == end) count = 0;
        else if (_runCount == 0) count = shaper.Shape(all[start..end], Style.Font, Style.Size, ref scratch!);
        else
        {
            // This paragraph's runs, relative to its start.
            int n = 0;
            for (int r = _charRun[start]; r < _runCount; r++)
            {
                if (n == _paraRuns.Length) Array.Resize(ref _paraRuns, n * 2);
                _paraRuns[n++] = _runs[r] with { End = Math.Min(_runs[r].End, end) - start };
                if (_runs[r].End >= end) break;
            }
            _paraRuns[n - 1] = _paraRuns[n - 1] with { End = end - start };
            count = shaper.Shape(all[start..end], _paraRuns.AsSpan(0, n), ref scratch!);
        }
        bool rtl = count > 0 && shaper.LastParagraphRtl;
        if (Style.LineHeight <= 0)
            for (int i = 0; i < count; i++)
            {
                int run = _runCount == 0 ? 0 : _charRun[start + scratch[i].Cluster];
                int font = GlyphIds.Font(scratch[i].Glyph, RunFont(run)).Value;
                float size = RunSize(run);
                if (font != _slotFont[0] || size != _slotSize[0]) Slot(font, size);
            }
        // Break opportunities only matter when wrapping (Wrap is part of Style, so toggling it reshapes).
        if (Style.Wrap && start < end) shaper.LineBreaks(all[start..end], _breaks.AsSpan(start, end - start));
        if (_shapedCount + count > _shaped.Length) Array.Resize(ref _shaped, GrowTo(_shaped.Length, _shapedCount + count));
        int first = _shapedCount;
        // Letter spacing goes after a character's last glyph, so a base and its marks stay together; each glyph's
        // pen moves by the spacing of the characters before it.
        // A run's padding goes before its first glyph and after its last, in the same way.
        float spacingBefore = 0;
        for (int i = 0; i < count; i++)
        {
            ShapedGlyph g = scratch[i];
            int run = _runCount == 0 ? -1 : _charRun[start + g.Cluster];
            float padStart = run >= 0 && (i == 0 || _charRun[start + scratch[i - 1].Cluster] != run)
                ? _runs[run].PadStart
                : 0;
            g.X += spacingBefore + padStart;
            // Lines are placed by advances: the first glyph's advance holds the padding and its offset moves it past.
            g.OffsetX += padStart;
            g.Advance += padStart;
            spacingBefore += padStart;
            bool endsCharacter = i + 1 == count || scratch[i + 1].Cluster != g.Cluster;
            if (endsCharacter)
            {
                g.Advance += Style.LetterSpacing;
                spacingBefore += Style.LetterSpacing;
            }
            if (run >= 0 && (i + 1 == count || _charRun[start + scratch[i + 1].Cluster] != run))
            {
                g.Advance += _runs[run].PadEnd;
                spacingBefore += _runs[run].PadEnd;
            }
            g.Cluster += start;
            _shaped[_shapedCount++] = g;
        }
        float width = VisibleWidth(first, _shapedCount);
        MaxContentWidth = MathF.Max(MaxContentWidth, width);
        if (_paragraphCount == _paragraphs.Length) Array.Resize(ref _paragraphs, _paragraphs.Length * 2); // not GrowTo: few paragraphs per label
        _paragraphs[_paragraphCount++] = new Paragraph { Start = first, Count = count, Width = width, CharStart = start, CharEnd = end, Rtl = rtl };
    }

    private float Pen(int i) => _shaped[i].X - _shaped[i].OffsetX;

    private int VisibleEnd(int start, int end)
    {
        ReadOnlySpan<char> text = Text;
        int visibleEnd = end;
        while (visibleEnd > start && text[_shaped[visibleEnd - 1].Cluster] == ' ') visibleEnd--;
        return visibleEnd;
    }

    // Width of glyphs [start, end) ignoring trailing spaces.
    private float VisibleWidth(int start, int end)
    {
        int visibleEnd = VisibleEnd(start, end);
        return visibleEnd > start ? Pen(visibleEnd - 1) + _shaped[visibleEnd - 1].Advance - Pen(start) : 0;
    }

    // Whether a line may end after glyph i: at a cluster boundary the shaper marked as a break opportunity.
    private bool BreakAfter(int i, int end, int paragraphCharEnd)
    {
        int cluster = _shaped[i].Cluster;
        int next = i + 1 < end ? _shaped[i + 1].Cluster : paragraphCharEnd;
        return next > cluster && _breaks[next - 1] == LineBreak.Allow;
    }

    /// <summary>Greedy line breaking over the shaped glyphs. Returns true if any line's range changed.</summary>
    private bool Break()
    {
        int oldLineCount = LineCount;
        bool changed = false;
        GlyphCount = LineCount = 0;
        Width = 0;
        _nextTop = 0;
        float wrap = Effective(WrapWidth);
        ReadOnlySpan<char> text = Text;
        for (int p = 0; p < _paragraphCount; p++)
        {
            ref Paragraph para = ref _paragraphs[p];
            int start = para.Start, end = start + para.Count, lineStart = start, lastBreak = -1;
            for (int i = start; i < end; i++)
            {
                if (wrap > 0 && i > lineStart && Pen(i) + _shaped[i].Advance - Pen(lineStart) > wrap)
                {
                    int lineEnd = lastBreak > lineStart ? lastBreak : i;
                    // A forced mid-word break still keeps a cluster (base + marks, a ligature) together.
                    while (lastBreak <= lineStart && lineEnd > lineStart + 1 && _shaped[lineEnd].Cluster == _shaped[lineEnd - 1].Cluster) lineEnd--;
                    changed |= EmitLine(lineStart, lineEnd, para.CharStart, para.Rtl);
                    // A wrapped line's caret end sits before its trailing space, else where the next line starts.
                    int lastChar = _shaped[lineEnd - 1].Cluster;
                    _lines[LineCount - 1].CharEnd = text[lastChar] == ' ' ? lastChar : _shaped[lineEnd].Cluster;
                    lineStart = lineEnd;
                    lastBreak = -1;
                }
                if (BreakAfter(i, end, para.CharEnd)) lastBreak = i + 1;
            }
            changed |= EmitLine(lineStart, end, para.CharStart, para.Rtl);
            _lines[LineCount - 1].CharEnd = para.CharEnd;
        }
        Height = _nextTop;
        return changed || LineCount != oldLineCount;
    }

    // Emits line [start, end) of logical-order glyphs in display order. Returns true if the line's
    // glyph range differs from the line previously stored at this index.
    private bool EmitLine(int start, int end, int paragraphCharStart, bool rtl)
    {
        float top = _nextTop, height, y;
        if (_runCount > 0)
            (height, y) = RichLineMetrics(start, end, paragraphCharStart, top);
        else if (Style.LineHeight > 0)
        {
            height = LineHeight;
            y = top + _baseline;
        }
        else
        {
            float ascent = _slotAscent[0], descent = _slotDescent[0];
            if (_slotCount > 1)
                for (int i = start; i < end; i++)
                {
                    int font = GlyphIds.Font(_shaped[i].Glyph, Style.Font).Value;
                    if (font == _slotFont[0]) continue;
                    for (int s = 1; s < _slotCount; s++)
                        if (_slotFont[s] == font)
                        {
                            ascent = MathF.Max(ascent, _slotAscent[s]);
                            descent = MathF.Max(descent, _slotDescent[s]);
                            break;
                        }
                }
            height = ascent + descent + _lineGap;
            y = top + ascent + _lineGap * 0.5f;
        }
        _nextTop = top + height;
        int visibleEnd = VisibleEnd(start, end);
        int visible = visibleEnd - start;

        if (GlyphCount + (end - start) > _glyphs.Length)
            Array.Resize(ref _glyphs, GrowTo(_glyphs.Length, GlyphCount + end - start));
        if (_order.Length < visible) _order = new int[GrowTo(_order.Length, visible)];
        int first = GlyphCount;

        // Rule L2: from the highest level down to the lowest odd level, reverse every run at that level
        // or higher. Trailing spaces take the paragraph's level (rule L1) and are handled below.
        byte max = 0, min = byte.MaxValue;
        for (int j = 0; j < visible; j++)
        {
            _order[j] = start + j;
            byte level = _shaped[start + j].Level;
            if (level > max) max = level;
            if (level < min) min = level;
        }
        for (int level = max; level >= (min | 1) && level > 0; level--)
            for (int j = 0; j < visible;)
            {
                if (_shaped[_order[j]].Level < level) { j++; continue; }
                int k = j;
                while (k < visible && _shaped[_order[k]].Level >= level) k++;
                _order.AsSpan(j, k - j).Reverse();
                j = k;
            }

        // Trailing spaces sit past the line's end: right of it, or left of it in a right-to-left paragraph.
        // They come first in a right-to-left line so glyphs stay sorted by x.
        byte paraLevel = rtl ? (byte)1 : (byte)0;
        if (rtl)
        {
            float x = 0;
            for (int i = end - 1; i >= visibleEnd; i--) x -= _shaped[i].Advance;
            for (int i = end - 1; i >= visibleEnd; i--)
            {
                ref ShapedGlyph g = ref _shaped[i];
                _glyphs[GlyphCount++] = new LayoutGlyph { Glyph = g.Glyph, X = x, Y = y + g.Y, Advance = g.Advance, Cluster = g.Cluster, Level = paraLevel };
                x += g.Advance;
            }
        }
        float pen = 0;
        for (int j = 0; j < visible; j++)
        {
            ref ShapedGlyph g = ref _shaped[_order[j]];
            _glyphs[GlyphCount++] = new LayoutGlyph { Glyph = g.Glyph, X = pen + g.OffsetX, Y = y + g.Y, Advance = g.Advance, Cluster = g.Cluster, Level = g.Level };
            pen += g.Advance;
        }
        float width = pen;
        if (!rtl)
            for (int i = visibleEnd; i < end; i++)
            {
                ref ShapedGlyph g = ref _shaped[i];
                _glyphs[GlyphCount++] = new LayoutGlyph { Glyph = g.Glyph, X = pen, Y = y + g.Y, Advance = g.Advance, Cluster = g.Cluster, Level = paraLevel };
                pen += g.Advance;
            }

        if (LineCount == _lines.Length) Array.Resize(ref _lines, _lines.Length * 2);
        ref TextLine line = ref _lines[LineCount++];
        bool changed = line.Start != first || line.Count != end - start;
        line = new TextLine { Start = first, Count = end - start, Width = width, CharStart = start < end ? _shaped[start].Cluster : paragraphCharStart, Rtl = rtl, Top = top, Height = height, Baseline = y };
        Width = MathF.Max(Width, width);
        return changed;
    }

    // Height and baseline of a line of rich text: every run on it shares one baseline, and the line is as tall as
    // the tallest run above it plus the deepest below. With a natural line height each run brings its glyphs'
    // fonts' ascent and descent (fallbacks included) and its own font's line gap, split evenly above and below;
    // with an explicit one each run is an inline box of Size × LineHeight centred on its font (as CSS does).
    private (float Height, float Baseline) RichLineMetrics(int start, int end, int paragraphCharStart, float top)
    {
        float above = 0, below = 0;
        int lastRun = -1;
        int emptyRun = start < end ? -1 : _charRun[Math.Min(paragraphCharStart, Math.Max(0, _textLength - 1))];
        for (int i = start; i < end || emptyRun >= 0; i++)
        {
            int run = emptyRun >= 0 ? emptyRun : _charRun[_shaped[i].Cluster];
            if (Style.LineHeight > 0)
            {
                if (run != lastRun)
                {
                    float lh = _runs[run].Size * Style.LineHeight, a = _runAscent[run], d = _runDescent[run];
                    float up = a + (lh - (a + d)) * 0.5f;
                    above = MathF.Max(above, up);
                    below = MathF.Max(below, lh - up);
                }
            }
            else
            {
                float half = _runGap[run] * 0.5f, a = _runAscent[run], d = _runDescent[run];
                if (emptyRun < 0)
                {
                    int font = GlyphIds.Font(_shaped[i].Glyph, _runs[run].Font).Value;
                    float size = _runs[run].Size;
                    for (int s = 0; s < _slotCount; s++)
                        if (_slotFont[s] == font && _slotSize[s] == size)
                        {
                            a = _slotAscent[s];
                            d = _slotDescent[s];
                            break;
                        }
                }
                above = MathF.Max(above, a + half);
                below = MathF.Max(below, d + half);
            }
            lastRun = run;
            if (emptyRun >= 0) break;
        }
        return (above + below, top + above);
    }

    // Caret geometry (layout coordinates: before Place's alignment and vertical centring) ---------

    /// <summary>The visual line holding a caret at character <paramref name="index"/> (a caret at a wrap point goes to the later line).</summary>
    public int LineOf(int index)
    {
        int line = 0;
        for (int l = 1; l < LineCount; l++)
        {
            if (_lines[l].CharStart > index) break;
            line = l;
        }
        return line;
    }

    /// <summary>
    /// Caret x for character <paramref name="index"/> on <paramref name="line"/> (see <see cref="LineOf"/>),
    /// before alignment (add <see cref="AlignOffset"/>). In right-to-left text the caret before a
    /// character is at that character's right edge.
    /// </summary>
    public float CaretX(int index, int line)
    {
        if (LineCount == 0) return 0;
        ref TextLine l = ref _lines[line];
        int at = -1, before = -1;
        for (int i = l.Start; i < l.Start + l.Count; i++)
        {
            int c = _glyphs[i].Cluster;
            if (c >= index)
            {
                // The first character at or after the caret; of a ligature's glyphs, the one nearest its start.
                if (at < 0 || c < _glyphs[at].Cluster || (c == _glyphs[at].Cluster && ((_glyphs[i].Level & 1) == 0 ? _glyphs[i].X < _glyphs[at].X : _glyphs[i].X > _glyphs[at].X))) at = i;
            }
            else if (before < 0 || c > _glyphs[before].Cluster || (c == _glyphs[before].Cluster && ((_glyphs[i].Level & 1) == 0 ? _glyphs[i].X > _glyphs[before].X : _glyphs[i].X < _glyphs[before].X))) before = i;
        }
        if (at >= 0)
        {
            ref LayoutGlyph g = ref _glyphs[at];
            return (g.Level & 1) == 0 ? g.X : g.X + g.Advance;
        }
        if (before >= 0)
        {
            ref LayoutGlyph g = ref _glyphs[before];
            return (g.Level & 1) == 0 ? g.X + g.Advance : g.X;
        }
        return 0;
    }

    /// <summary>
    /// Horizontal offset <see cref="Place"/> gives <paramref name="line"/> in a content box this wide:
    /// the alignment, mirrored for right-to-left paragraphs (Start is then the right edge, never pushed
    /// past the left edge).
    /// </summary>
    public float AlignOffset(int line, float contentWidth) =>
        LineCount == 0 ? 0 : AlignOffset(_lines[Math.Clamp(line, 0, LineCount - 1)], _lines[Math.Clamp(line, 0, LineCount - 1)].Width, contentWidth);

    private float AlignOffset(in TextLine line, float width, float contentWidth)
    {
        TextAlign align = Style.Align;
        if (line.Rtl) align = align switch { TextAlign.Start => TextAlign.End, TextAlign.End => TextAlign.Start, _ => align };
        return align switch
        {
            TextAlign.Center => (contentWidth - width) * 0.5f,
            TextAlign.End => line.Rtl && Style.Align == TextAlign.Start ? MathF.Max(0, contentWidth - width) : contentWidth - width,
            _ => 0,
        };
    }

    // The character boundary after glyph i's cluster on line l.
    private int NextBoundary(in TextLine l, int i)
    {
        int c = _glyphs[i].Cluster, next = l.CharEnd;
        for (int j = l.Start; j < l.Start + l.Count; j++)
            if (_glyphs[j].Cluster > c && _glyphs[j].Cluster < next) next = _glyphs[j].Cluster;
        return next;
    }

    /// <summary>Character index nearest to (<paramref name="x"/>, <paramref name="y"/>): the caret position a click there gives.</summary>
    public int HitTest(float x, float y)
    {
        if (LineCount == 0) return 0;
        return HitTestLine(LineAt(y), x);
    }

    /// <summary>The line at height <paramref name="y"/> (layout coordinates), clamped to the first and last.</summary>
    public int LineAt(float y)
    {
        int line = 0;
        for (int l = 1; l < LineCount; l++)
        {
            if (_lines[l].Top > y) break;
            line = l;
        }
        return line;
    }

    /// <summary>Character index nearest to <paramref name="x"/> on <paramref name="line"/> (Up/Down keep the caret's x).</summary>
    public int HitTestLine(int line, float x)
    {
        ref TextLine l = ref _lines[Math.Clamp(line, 0, Math.Max(0, LineCount - 1))];
        if (l.Count == 0) return l.CharEnd;
        for (int i = l.Start; i < l.Start + l.Count; i++)
        {
            ref LayoutGlyph g = ref _glyphs[i];
            if (x >= g.X + g.Advance) continue;
            bool firstHalf = x < g.X + g.Advance * 0.5f;
            bool rtl = (g.Level & 1) != 0;
            int index = firstHalf != rtl ? g.Cluster : NextBoundary(l, i);
            return Math.Clamp(index, l.CharStart, l.CharEnd);
        }
        // Past the right end: after the last glyph, which in right-to-left text is before its character.
        int lastIndex = l.Start + l.Count - 1;
        return Math.Clamp((_glyphs[lastIndex].Level & 1) != 0 ? _glyphs[lastIndex].Cluster : NextBoundary(l, lastIndex), l.CharStart, l.CharEnd);
    }

    /// <summary>Vertical offset <see cref="Place"/> applies in a content box this tall (text is centred unless
    /// <see cref="TextStyle.Top"/>).</summary>
    public float PlaceOffsetY(float contentHeight) => Style.Top ? 0 : MathF.Max(0, (contentHeight - Height) * 0.5f);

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
    /// its glyphs in <paramref name="output"/> into <paramref name="lineEnds"/> (grown if needed; not written when null).
    /// </summary>
    public int Place(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output, ref int[]? lineEnds)
    {
        if (output.Length < GlyphCount + LineCount) Array.Resize(ref output, Math.Max(output.Length * 2, GlyphCount + LineCount));
        if (lineEnds != null && lineEnds.Length < LineCount) Array.Resize(ref lineEnds, Math.Max(lineEnds.Length * 2, LineCount));
        float dy = PlaceOffsetY(contentHeight);
        int n = 0;
        for (int l = 0; l < LineCount; l++)
        {
            TextLine line = _lines[l];
            int count = line.Count;
            float width = line.Width;
            bool ellipsis = false;
            int skip = 0;
            float shift = 0;
            if (Style.Ellipsis && width > contentWidth + 0.5f)
            {
                EnsureEllipsis(shaper);
                float limit = contentWidth - _ellipsisAdvance;
                if (!line.Rtl)
                {
                    count = 0;
                    while (count < line.Count && _glyphs[line.Start + count].X + _glyphs[line.Start + count].Advance <= limit) count++;
                    width = (count > 0 ? _glyphs[line.Start + count - 1].X + _glyphs[line.Start + count - 1].Advance : 0) + _ellipsisAdvance;
                }
                else
                {
                    // Right to left: keep the right end (where the text starts) and put "…" on the left.
                    float cut = width - limit;
                    while (skip < line.Count && _glyphs[line.Start + skip].X < cut) skip++;
                    count = line.Count - skip;
                    float keptFrom = count > 0 ? _glyphs[line.Start + skip].X : width;
                    shift = _ellipsisAdvance - keptFrom;
                    width = width - keptFrom + _ellipsisAdvance;
                }
                ellipsis = true;
            }
            float dx = AlignOffset(line, width, contentWidth);
            for (int i = 0; i < count; i++)
            {
                LayoutGlyph g = _glyphs[line.Start + skip + i];
                g.X += dx + shift;
                g.Y += dy;
                output[n++] = g;
            }
            if (ellipsis && _ellipsisGlyph != 0)
            {
                float y = line.Count > 0 ? _glyphs[line.Start].Y : 0;
                output[n++] = new LayoutGlyph { Glyph = _ellipsisGlyph, Cluster = -1, X = line.Rtl ? dx : dx + width - _ellipsisAdvance, Y = y + dy, Advance = _ellipsisAdvance, Level = line.Rtl ? (byte)1 : (byte)0 };
            }
            if (lineEnds != null) lineEnds[l] = n;
        }
        return n;
    }

    private void EnsureEllipsis(ITextShaper shaper)
    {
        if (_hasEllipsis) return;
        ref ShapedGlyph[]? scratch = ref t_scratch;
        scratch ??= new ShapedGlyph[64];
        int count = shaper.Shape("…", Style.Font, Style.Size, ref scratch!);
        _ellipsisGlyph = count > 0 ? scratch[0].Glyph : 0;
        _ellipsisAdvance = count > 0 ? scratch[0].Advance : 0;
        _hasEllipsis = true;
    }
}
