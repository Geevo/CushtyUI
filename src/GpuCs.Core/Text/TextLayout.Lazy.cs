namespace GpuCs.Text;

// A long text that isn't wrapped (a source file in an editor) is laid out lazily: each line between line breaks is one
// line, so its lines are known from the text alone. They're estimated from their characters (a glyph each, a space's
// advance each, tabs to their stops) and shaped only when read, as a field reads what it draws; a line shaped takes
// its real glyph count, width and height, and the lines after it move by the difference. The text's shaped glyphs are
// then those of the lines last read, not of the whole of it.
public sealed partial class TextLayout
{
    // Laid out lazily from this many characters.
    private const int LazyFrom = 1 << 16;

    private bool _lazy;
    private ITextShaper? _lazyShaper;
    private float _estimateHeight, _estimateBaseline, _estimateAdvance;

    private bool LaysOutLazily(ReadOnlySpan<char> text, in TextStyle style) =>
        !style.Wrap && _runCount == 0 && text.Length >= LazyFrom;

    // Estimates every line of the text, newly given or in a new style.
    private void StartLazily(ITextShaper shaper, in TextStyle style, int fonts)
    {
        _fontsGeneration = fonts;
        if (Style.Font != style.Font || Style.Size != style.Size)
        {
            _hasEllipsis = false;
        }

        Style = style;
        _lazy = true;
        _lazyShaper = shaper;
        _shapedCount = _paragraphCount = 0;
        _shapedAfter = _shapedShift = 0;
        ShapedLast = 0;
        // A whole text's shaped glyphs, kept from laying it out whole before, aren't needed now.
        if (_shaped.Length > KeptEditGlyphs)
        {
            _shaped = new ShapedGlyph[64];
            _paragraphs = new Paragraph[1];
        }

        FontMetrics metrics = StartShaping(shaper);
        SetLineHeight(metrics);
        _shaper = null;
        (_estimateHeight, _estimateBaseline) = Style.LineHeight > 0
            ? (LineHeight, _baseline)
            : (metrics.Ascent + metrics.Descent + metrics.LineGap, metrics.Ascent + (metrics.LineGap * 0.5f));
        ref ShapedGlyph[]? scratch = ref s_scratch;
        scratch ??= new ShapedGlyph[64];
        int spaces = shaper.Shape(" ", Style.Font, Style.Size, ref scratch);
        _estimateAdvance = (spaces > 0 ? scratch[0].Advance : Style.Size * 0.5f) + Style.LetterSpacing;
        LineCount = GlyphCount = 0;
        Height = 0;
        EstimateLines(0, 0, 0, _textLength, 0);
    }

    // An edit to a lazily laid out text: the lines holding the old text from `from` to `to` are estimated again from
    // the new, and those after move along by the characters the edit added or took away.
    private void EditLazily(int from, int to, int delta)
    {
        int firstLine = Math.Max(0, FirstLineFrom(from + 1) - 1);
        int lastLine = Math.Max(firstLine, FirstLineFrom(to + 1) - 1);
        int regionEnd = lastLine + 1 < LineCount ? _lines[lastLine + 1].CharStart - 1 + delta : _textLength;
        EstimateLines(firstLine, lastLine + 1, _lines[firstLine].CharStart, regionEnd, delta);
    }

    // Lines firstLine up to oldEnd give way to the estimated lines of the text from regionStart to regionEnd (a line
    // break or the text's end); the lines after them move by charDelta characters and by the glyphs and height the
    // new lines have more or less than the old.
    private void EstimateLines(int firstLine, int oldEnd, int regionStart, int regionEnd, int charDelta)
    {
        _windowFirst = _windowEnd = 0;
        ReadOnlySpan<char> all = Text;
        int newLines = all[regionStart..regionEnd].Count('\n') + 1;
        int tail = LineCount - oldEnd;
        int oldGlyphs = 0;
        if (oldEnd > firstLine)
        {
            oldGlyphs = _lines[oldEnd - 1].Start + _lines[oldEnd - 1].Count - _lines[firstLine].Start;
        }

        int needed = firstLine + newLines + tail;
        if (_lines.Length < needed)
        {
            var grown = new TextLine[GrowTo(_lines.Length, needed)];
            Array.Copy(_lines, grown, firstLine);
            Array.Copy(_lines, oldEnd, grown, firstLine + newLines, tail);
            _lines = grown;
        }
        else
        {
            Array.Copy(_lines, oldEnd, _lines, firstLine + newLines, tail);
        }

        int glyph = firstLine > 0 ? _lines[firstLine - 1].Start + _lines[firstLine - 1].Count : 0;
        float top = firstLine > 0 ? _lines[firstLine - 1].Top + _lines[firstLine - 1].Height : 0;
        int firstGlyph = glyph;
        int at = regionStart;
        for (int line = firstLine; line < firstLine + newLines; line++)
        {
            int newline = all[at..regionEnd].IndexOf('\n');
            int end = newline < 0 ? regionEnd : at + newline;
            // A CRLF is one line break, its CR no part of the line, as ShapeParagraph has it.
            int charEnd = end > at && end < all.Length && all[end] == '\n' && all[end - 1] == '\r' ? end - 1 : end;
            (int count, float width) = Estimate(all, at, charEnd);
            _lines[line] = new TextLine
            {
                Start = glyph,
                Count = count,
                Width = width,
                CharStart = at,
                CharEnd = charEnd,
                Top = top,
                Height = _estimateHeight,
                Baseline = top + _estimateBaseline
            };
            glyph += count;
            top += _estimateHeight;
            at = end + 1;
        }

        int glyphShift = glyph - firstGlyph - oldGlyphs;
        for (int line = firstLine + newLines; line < needed; line++)
        {
            ref TextLine moved = ref _lines[line];
            moved.Start += glyphShift;
            moved.CharStart += charDelta;
            moved.CharEnd += charDelta;
        }

        LineCount = needed;
        GlyphCount += glyphShift;
        Height = Restack(firstLine + newLines);
        WidestLine();
    }

    // A line's glyphs and width as most text shapes: a glyph a character, a space's advance each, a tab to its stop.
    private (int Count, float Width) Estimate(ReadOnlySpan<char> all, int start, int end)
    {
        int count = 0;
        int visibleEnd = end;
        while (visibleEnd > start && all[visibleEnd - 1] == ' ')
        {
            visibleEnd--;
        }

        float stop = (Style.TabSize > 0 ? Style.TabSize : DefaultTabSize) * _estimateAdvance;
        float pen = 0;
        float width = 0;
        for (int i = start; i < end; i++)
        {
            char character = all[i];
            if (char.IsLowSurrogate(character) && i > start && char.IsHighSurrogate(all[i - 1]))
            {
                continue;
            }

            count++;
            pen = character == '\t'
                ? (MathF.Floor((pen + (_estimateAdvance * 0.5f)) / stop) + 1) * stop
                : pen + _estimateAdvance;
            if (i < visibleEnd)
            {
                width = pen;
            }
        }

        return (count, width);
    }

    // Shapes lines first up to end into the shaped glyphs (paragraph k of them line first + k) and gives each its real
    // glyph count, width, height and direction, the lines after moving by the difference.
    private void ShapeLines(int first, int end)
    {
        _shaper = _lazyShaper;
        _shapedCount = _paragraphCount = 0;
        ReadOnlySpan<char> all = Text;
        int glyphShift = 0;
        bool heightChanged = false;
        bool widthChanged = false;
        for (int line = first; line < end; line++)
        {
            ref TextLine textLine = ref _lines[line];
            textLine.Start += glyphShift;
            if (line > first)
            {
                textLine.Top = _lines[line - 1].Top + _lines[line - 1].Height;
            }

            int paragraphEnd = line + 1 < LineCount ? _lines[line + 1].CharStart - 1 : _textLength;
            ShapeParagraph(_lazyShaper!, all, textLine.CharStart, paragraphEnd);
            ref Paragraph paragraph = ref _paragraphs[_paragraphCount - 1];
            int glyphEnd = paragraph.Start + paragraph.Count;
            (float height, float baseline) = LineMetrics(paragraph.Start, glyphEnd, paragraph.CharStart, textLine.Top);
            float width = 0;
            for (int glyph = paragraph.Start; glyph < VisibleEnd(paragraph.Start, glyphEnd); glyph++)
            {
                width += _shaped[glyph].Advance;
            }

            glyphShift += paragraph.Count - textLine.Count;
            heightChanged |= height != textLine.Height;
            widthChanged |= width != textLine.Width;
            textLine.Count = paragraph.Count;
            textLine.Width = width;
            textLine.Height = height;
            textLine.Baseline = baseline;
            textLine.Rtl = paragraph.Rtl;
        }

        _shaper = null;
        if (glyphShift != 0)
        {
            for (int line = end; line < LineCount; line++)
            {
                _lines[line].Start += glyphShift;
            }

            GlyphCount += glyphShift;
        }

        if (heightChanged)
        {
            Height = Restack(end);
        }

        if (widthChanged)
        {
            WidestLine();
        }
    }

    // The text's width, its widest line's: a line shaped may be narrower than estimated, or wider.
    private void WidestLine()
    {
        float widest = 0;
        for (int line = 0; line < LineCount; line++)
        {
            widest = MathF.Max(widest, _lines[line].Width);
        }

        Width = MaxContentWidth = widest;
    }
}
