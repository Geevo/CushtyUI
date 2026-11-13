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
}

public struct TextLine
{
    /// <summary>Glyph range.</summary>
    public int Start;
    public int Count;
    public float Width;
    /// <summary>Character index where the line starts, and where a caret at its end goes (before a wrapping space or the line break).</summary>
    public int CharStart, CharEnd;
}

/// <summary>
/// Shaped, line-broken text for one element (application thread). Owns reusable buffers, so
/// re-laying out text of similar length allocates nothing. Shaping and line breaking are separate:
/// a new wrap width (the element was arranged narrower or wider) only re-breaks the already shaped
/// glyphs. Lines break at spaces (or mid-word when a single word is too long) and at '\n'.
/// Left-to-right scripts only for now.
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
    }
    private Paragraph[] _paragraphs = new Paragraph[1];
    private int _paragraphCount;
    private float _baseline;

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
    public float LineHeight { get; private set; }

    public ReadOnlySpan<LayoutGlyph> Glyphs => _glyphs.AsSpan(0, GlyphCount);
    public ReadOnlySpan<TextLine> Lines => _lines.AsSpan(0, LineCount);

    /// <summary>True when the inputs differ from the last <see cref="Layout"/> (no allocation either way).</summary>
    public bool NeedsLayout(ReadOnlySpan<char> text, in TextStyle style, float wrapWidth) =>
        !Text.SequenceEqual(text) || Style != style || Effective(wrapWidth) != Effective(WrapWidth);

    // Any width at or beyond the widest paragraph breaks exactly like "no wrapping".
    private float Effective(float wrap) => !Style.Wrap || wrap <= 0 || wrap >= MaxContentWidth - 0.01f ? 0 : wrap;

    /// <summary>Shapes (if the text or style changed) and breaks lines. Allocates only to grow its buffers past their high-water mark.</summary>
    public void Layout(ITextShaper shaper, ReadOnlySpan<char> text, in TextStyle style, float wrapWidth)
    {
        bool textChanged = !Text.SequenceEqual(text);
        if (textChanged)
        {
            if (_text.Length < text.Length) _text = new char[GrowTo(_text.Length, text.Length)];
            text.CopyTo(_text);
            _textLength = text.Length;
        }
        if (textChanged || Style != style || _paragraphCount == 0)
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
        LineHeight = Style.LineHeight > 0 ? Style.Size * Style.LineHeight : m.LineHeight;
        _baseline = m.Ascent + (LineHeight - (m.Ascent + m.Descent)) * 0.5f;
        _shapedCount = _paragraphCount = 0;
        MaxContentWidth = 0;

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
    }

    private void ShapeParagraph(ITextShaper shaper, ReadOnlySpan<char> all, int start, int end)
    {
        ref ShapedGlyph[]? scratch = ref t_scratch;
        scratch ??= new ShapedGlyph[64];
        int count = start == end ? 0 : shaper.Shape(all[start..end], Style.Font, Style.Size, ref scratch!);
        if (_shapedCount + count > _shaped.Length) Array.Resize(ref _shaped, GrowTo(_shaped.Length, _shapedCount + count));
        int first = _shapedCount;
        for (int i = 0; i < count; i++)
        {
            ShapedGlyph g = scratch[i];
            g.Cluster += start;
            _shaped[_shapedCount++] = g;
        }
        float width = VisibleWidth(first, _shapedCount);
        MaxContentWidth = MathF.Max(MaxContentWidth, width);
        if (_paragraphCount == _paragraphs.Length) Array.Resize(ref _paragraphs, _paragraphs.Length * 2); // not GrowTo: few paragraphs per label
        _paragraphs[_paragraphCount++] = new Paragraph { Start = first, Count = count, Width = width, CharStart = start, CharEnd = end };
    }

    // Width of glyphs [start, end) ignoring trailing spaces.
    private float VisibleWidth(int start, int end)
    {
        ReadOnlySpan<char> text = Text;
        int visibleEnd = end;
        while (visibleEnd > start && text[_shaped[visibleEnd - 1].Cluster] == ' ') visibleEnd--;
        return visibleEnd > start ? _shaped[visibleEnd - 1].X + _shaped[visibleEnd - 1].Advance - _shaped[start].X : 0;
    }

    /// <summary>Greedy line breaking over the shaped glyphs. Returns true if any line's range changed.</summary>
    private bool Break()
    {
        int oldLineCount = LineCount;
        bool changed = false;
        GlyphCount = LineCount = 0;
        Width = 0;
        float wrap = Effective(WrapWidth);
        ReadOnlySpan<char> text = Text;
        for (int p = 0; p < _paragraphCount; p++)
        {
            ref Paragraph para = ref _paragraphs[p];
            int start = para.Start, end = start + para.Count, lineStart = start, lastBreak = -1;
            for (int i = start; i < end; i++)
            {
                if (wrap > 0 && i > lineStart && _shaped[i].X + _shaped[i].Advance - _shaped[lineStart].X > wrap)
                {
                    int lineEnd = lastBreak > lineStart ? lastBreak : i;
                    changed |= EmitLine(lineStart, lineEnd, para.CharStart);
                    // A wrapped line's caret end sits before its trailing space, else where the next line starts.
                    int lastChar = _shaped[lineEnd - 1].Cluster;
                    _lines[LineCount - 1].CharEnd = text[lastChar] == ' ' ? lastChar : _shaped[lineEnd].Cluster;
                    lineStart = lineEnd;
                    lastBreak = -1;
                }
                if (text[_shaped[i].Cluster] == ' ') lastBreak = i + 1;
            }
            changed |= EmitLine(lineStart, end, para.CharStart);
            _lines[LineCount - 1].CharEnd = para.CharEnd;
        }
        Height = LineCount * LineHeight;
        return changed || LineCount != oldLineCount;
    }

    // Returns true if line [start, end) differs from the line previously stored at this index.
    private bool EmitLine(int start, int end, int paragraphCharStart)
    {
        float originX = start < end ? _shaped[start].X : 0;
        float y = LineCount * LineHeight + _baseline;
        float width = VisibleWidth(start, end);

        if (GlyphCount + (end - start) > _glyphs.Length)
            Array.Resize(ref _glyphs, GrowTo(_glyphs.Length, GlyphCount + end - start));
        int first = GlyphCount;
        for (int i = start; i < end; i++)
        {
            ref ShapedGlyph g = ref _shaped[i];
            _glyphs[GlyphCount++] = new LayoutGlyph { Glyph = g.Glyph, X = g.X - originX, Y = y + g.Y, Advance = g.Advance, Cluster = g.Cluster };
        }

        if (LineCount == _lines.Length) Array.Resize(ref _lines, _lines.Length * 2);
        ref TextLine line = ref _lines[LineCount++];
        bool changed = line.Start != first || line.Count != end - start;
        line = new TextLine { Start = first, Count = end - start, Width = width, CharStart = start < end ? _shaped[start].Cluster : paragraphCharStart };
        Width = MathF.Max(Width, width);
        return changed;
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

    /// <summary>Caret x for character <paramref name="index"/> on <paramref name="line"/> (see <see cref="LineOf"/>).</summary>
    public float CaretX(int index, int line)
    {
        if (LineCount == 0) return 0;
        ref TextLine l = ref _lines[line];
        for (int i = l.Start; i < l.Start + l.Count; i++)
            if (_glyphs[i].Cluster >= index) return _glyphs[i].X;
        return l.Count > 0 ? _glyphs[l.Start + l.Count - 1].X + _glyphs[l.Start + l.Count - 1].Advance : 0;
    }

    /// <summary>Character index nearest to (<paramref name="x"/>, <paramref name="y"/>): the caret position a click there gives.</summary>
    public int HitTest(float x, float y)
    {
        if (LineCount == 0) return 0;
        int line = Math.Clamp((int)MathF.Floor(y / MathF.Max(1, LineHeight)), 0, LineCount - 1);
        return HitTestLine(line, x);
    }

    /// <summary>Character index nearest to <paramref name="x"/> on <paramref name="line"/> (Up/Down keep the caret's x).</summary>
    public int HitTestLine(int line, float x)
    {
        ref TextLine l = ref _lines[Math.Clamp(line, 0, Math.Max(0, LineCount - 1))];
        for (int i = l.Start; i < l.Start + l.Count; i++)
        {
            ref LayoutGlyph g = ref _glyphs[i];
            if (x < g.X + g.Advance * 0.5f) return Math.Max(g.Cluster, l.CharStart);
        }
        return l.CharEnd;
    }

    /// <summary>Vertical offset <see cref="Place"/> applies in a content box this tall (text is centred).</summary>
    public float PlaceOffsetY(float contentHeight) => MathF.Max(0, (contentHeight - Height) * 0.5f);

    /// <summary>
    /// Final placement in a content box of the given size: horizontal alignment, vertical centring
    /// and ellipsis truncation. Writes into <paramref name="output"/> (grown if needed); returns the count.
    /// </summary>
    public int Place(ITextShaper shaper, float contentWidth, float contentHeight, ref LayoutGlyph[] output)
    {
        if (output.Length < GlyphCount + LineCount) Array.Resize(ref output, Math.Max(output.Length * 2, GlyphCount + LineCount));
        float dy = MathF.Max(0, (contentHeight - Height) * 0.5f);
        int n = 0;
        for (int l = 0; l < LineCount; l++)
        {
            TextLine line = _lines[l];
            int count = line.Count;
            float width = line.Width;
            bool ellipsis = false;
            if (Style.Ellipsis && width > contentWidth + 0.5f)
            {
                EnsureEllipsis(shaper);
                float limit = contentWidth - _ellipsisAdvance;
                count = 0;
                while (count < line.Count && _glyphs[line.Start + count].X + _glyphs[line.Start + count].Advance <= limit) count++;
                width = (count > 0 ? _glyphs[line.Start + count - 1].X + _glyphs[line.Start + count - 1].Advance : 0) + _ellipsisAdvance;
                ellipsis = true;
            }
            float dx = Style.Align switch
            {
                TextAlign.Center => (contentWidth - width) * 0.5f,
                TextAlign.End => contentWidth - width,
                _ => 0,
            };
            for (int i = 0; i < count; i++)
            {
                LayoutGlyph g = _glyphs[line.Start + i];
                g.X += dx;
                g.Y += dy;
                output[n++] = g;
            }
            if (ellipsis && _ellipsisGlyph != 0)
            {
                float y = line.Count > 0 ? _glyphs[line.Start].Y : 0;
                output[n++] = new LayoutGlyph { Glyph = _ellipsisGlyph, X = dx + width - _ellipsisAdvance, Y = y + dy, Advance = _ellipsisAdvance };
            }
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
