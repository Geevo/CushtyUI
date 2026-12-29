namespace CushtyUI.Text;

// A long wrapped text in an editor (a book, a log) is laid out whole, as where its lines break depends on every width
// in it, but it doesn't keep its shaped glyphs: a glyph takes 28 bytes and a field draws a few dozen lines. Each
// paragraph is shaped once and two bytes a character are kept of it: how wide the character's glyphs are, as an index
// into the widths the text has (a font has a few hundred), and whether a line may break after it. Its lines are broken
// from those, again at each new width without shaping, and a paragraph is shaped again when a line of it is read.
public sealed partial class TextLayout
{
    // A text with a paragraph longer than this keeps its glyphs: each read of a line shapes its whole paragraph.
    private const int LongestPackedParagraph = 1 << 16;

    private const ushort MayBreak = 0x8000;   // a line may break after this character
    private const int WidthOf = 0x7FFF;       // the rest: its glyphs' index in Glyphs, 0 when it has none of its own
    private const int TabWidth = 1;           // a tab, as wide as takes it to its stop

    private PackedText? _packed;

    // The glyphs drawn for one character (or the few drawn as one), as far as breaking lines needs them. The ascent
    // and descent are a fallback font's, for its line's height, or 0.
    private readonly struct PackedGlyphs(float advance, int count, float ascent, float descent)
    {
        public readonly float Advance = advance;
        public readonly int Count = count;
        public readonly float Ascent = ascent, Descent = descent;

        public bool Same(in PackedGlyphs other) =>
            Advance == other.Advance && Count == other.Count && Ascent == other.Ascent && Descent == other.Descent;
    }

    private sealed class PackedText
    {
        public ushort[] Characters = [];
        public byte[] Breaks = [];                    // of the paragraph being packed
        public PackedGlyphs[] Glyphs = new PackedGlyphs[256];
        public int GlyphsCount = TabWidth + 1;
        private ushort[] _places = new ushort[1024];  // where Glyphs has each, by its hash; 0 where none is
        private readonly ushort[] _lastOf = new ushort[256]; // the index a character had last: most have it again

        // The index of a character's glyphs, added when they're new; 0 once there are too many to fit.
        public int IndexOf(char character, in PackedGlyphs glyphs)
        {
            ref ushort last = ref _lastOf[(byte)character];
            if (!Glyphs[last].Same(in glyphs))
            {
                last = (ushort)Find(in glyphs);
            }

            return last;
        }

        private int Find(in PackedGlyphs glyphs)
        {
            int place = PlaceOf(in glyphs);
            if (_places[place] != 0)
            {
                return _places[place];
            }

            if (GlyphsCount > WidthOf)
            {
                return 0;
            }

            if (GlyphsCount == Glyphs.Length)
            {
                Array.Resize(ref Glyphs, Glyphs.Length * 2);
                _places = new ushort[_places.Length * 2];
                for (int index = TabWidth + 1; index < GlyphsCount; index++)
                {
                    _places[PlaceOf(in Glyphs[index])] = (ushort)index;
                }

                place = PlaceOf(in glyphs);
            }

            Glyphs[GlyphsCount] = glyphs;
            _places[place] = (ushort)GlyphsCount;
            return GlyphsCount++;
        }

        private int PlaceOf(in PackedGlyphs glyphs)
        {
            uint hash = (BitConverter.SingleToUInt32Bits(glyphs.Advance) * 0x9E3779B1) + (uint)glyphs.Count;
            int last = _places.Length - 1;
            int place = (int)((hash ^ (hash >> 15)) & (uint)last);
            while (_places[place] != 0 && !Glyphs[_places[place]].Same(in glyphs))
            {
                place = (place + 1) & last;
            }

            return place;
        }
    }

    /// <summary>Whether it keeps two bytes a character of a long wrapped text in place of its shaped glyphs.</summary>
    internal bool IsPacked => _packed != null;

    private bool PacksText(ReadOnlySpan<char> text, in TextStyle style) =>
        style.Wrap && _runCount == 0 && text.Length >= LazyFrom;

    // Shapes the whole text a paragraph at a time, keeping what its lines are broken from. False, with nothing packed,
    // when it can't be: the text is then laid out as a short one is.
    private bool Pack(ITextShaper shaper)
    {
        _packed = null;
        if (LongestParagraph() > LongestPackedParagraph)
        {
            return false;
        }

        _shapedAfter = _shapedShift = 0;
        _paragraphCount = 0;
        ShapedLast = 0;
        _breaks = [];
        if (_shaped.Length > KeptEditGlyphs)
        {
            _shaped = new ShapedGlyph[64];
        }

        int paragraphs = Text.Count('\n') + 1;
        if (_paragraphs.Length < paragraphs)
        {
            _paragraphs = new Paragraph[paragraphs];
        }

        _packed = new PackedText { Characters = new ushort[WithRoom(_textLength)] };
        SetLineHeight(StartShaping(shaper));
        bool packed = PackParagraphs(shaper, 0, _textLength, 0);
        _shaper = null;
        _packed = packed ? _packed : null;
        return packed;
    }

    private int LongestParagraph()
    {
        int longest = 0;
        ReadOnlySpan<char> rest = Text;
        while (true)
        {
            int newline = rest.IndexOf('\n');
            if (newline < 0)
            {
                return Math.Max(longest, rest.Length);
            }

            longest = Math.Max(longest, newline);
            rest = rest[(newline + 1)..];
        }
    }

    // Shapes and packs the paragraphs of the text from start to end, the first one's glyphs starting at firstGlyph.
    private bool PackParagraphs(ITextShaper shaper, int start, int end, int firstGlyph)
    {
        ReadOnlySpan<char> all = Text;
        while (true)
        {
            int newline = all[start..end].IndexOf('\n');
            int paragraphEnd = newline < 0 ? end : start + newline;
            _shapedCount = 0;
            ShapeParagraph(shaper, all, start, paragraphEnd);
            ref Paragraph paragraph = ref _paragraphs[_paragraphCount - 1];
            if (paragraphEnd - start > LongestPackedParagraph || !PackShaped(in paragraph))
            {
                return false;
            }

            paragraph.Start = firstGlyph;
            firstGlyph += paragraph.Count;
            if (newline < 0)
            {
                return true;
            }

            start = paragraphEnd + 1;
        }
    }

    // Packs the paragraph just shaped, its glyphs the only shaped ones. False when they don't run in the text's order
    // or are of more widths than fit.
    private bool PackShaped(in Paragraph paragraph)
    {
        PackedText packed = _packed!;
        ReadOnlySpan<ShapedGlyph> shaped = _shaped.AsSpan(0, paragraph.Count);
        int start = paragraph.CharStart;
        int length = paragraph.CharEnd - start;
        Span<ushort> characters = packed.Characters.AsSpan(start, length);
        characters.Clear();
        bool fallbacks = _slotCount > 1 && Style.LineHeight <= 0;
        int at = 0;
        while (at < shaped.Length)
        {
            int character = shaped[at].Cluster - start;
            int first = at;
            float advance = 0;
            float ascent = 0;
            float descent = 0;
            for (; at < shaped.Length && shaped[at].Cluster - start == character; at++)
            {
                advance += shaped[at].Advance;
                if (fallbacks)
                {
                    FontSlot fallback = FallbackOf(shaped[at].Glyph);
                    ascent = MathF.Max(ascent, fallback.Ascent);
                    descent = MathF.Max(descent, fallback.Descent);
                }
            }

            int next = at < shaped.Length ? shaped[at].Cluster - start : length;
            char drawn = _text[start + character];
            bool tab = !paragraph.Rtl && at - first == 1 && drawn == '\t';
            int width = tab ? TabWidth : packed.IndexOf(drawn, new PackedGlyphs(advance, at - first, ascent, descent));
            if (next <= character || width == 0)
            {
                return false;
            }

            characters[character] |= (ushort)width;
            if (packed.Breaks[next - 1] == LineBreak.Allow)
            {
                characters[next - 1] |= MayBreak;
            }
        }

        return true;
    }

    // The fallback font a glyph is drawn from; none for one in the style's own.
    private FontSlot FallbackOf(uint glyph)
    {
        int font = GlyphIds.Font(glyph, Style.Font).Value;
        for (int slot = 1; slot < _slotCount; slot++)
        {
            if (_slots[slot].Font == font)
            {
                return _slots[slot];
            }
        }

        return default;
    }

    // Where the classes of the breaks in the paragraph from start to end go, as it's shaped.
    private Span<byte> BreaksOf(int start, int end)
    {
        if (_packed is not { } packed)
        {
            return _breaks.AsSpan(start, end - start);
        }

        if (packed.Breaks.Length < end - start)
        {
            packed.Breaks = new byte[GrowTo(packed.Breaks.Length, end - start)];
        }

        return packed.Breaks.AsSpan(0, end - start);
    }

    /// <summary>
    /// As <see cref="ReshapeEdit"/>, of a packed text: the paragraphs the edit touched are packed again and what's
    /// kept of the text after them moves along. False when what it made can't be packed: the text is then laid out
    /// afresh.
    /// </summary>
    private bool PackEdit(ITextShaper shaper, int from, int to, int delta)
    {
        PackedText packed = _packed!;
        int first = ParagraphHolding(from);
        int last = ParagraphHolding(to);
        bool hasTail = last + 1 < _paragraphCount;
        int tailFrom = hasTail ? _paragraphs[last + 1].CharStart : _textLength - delta;
        if (packed.Characters.Length < _textLength)
        {
            Array.Resize(ref packed.Characters, GrowTo(packed.Characters.Length, WithRoom(_textLength)));
        }

        Array.Copy(packed.Characters, tailFrom, packed.Characters, tailFrom + delta, _textLength - (tailFrom + delta));

        int regionGlyph = _paragraphs[first].Start;
        int oldTailGlyph = hasTail ? _paragraphs[last + 1].Start : GlyphCount;
        int regionStart = _paragraphs[first].CharStart;
        int regionEnd = hasTail ? tailFrom + delta - 1 : _textLength;
        (Paragraph[] paragraphs, int paragraphCount) = (_paragraphs, _paragraphCount);
        (_paragraphs, _paragraphCount) = (s_editParagraphs ??= new Paragraph[1], 0);
        ShapedLast = 0;
        _shaper = shaper;
        bool fits = PackParagraphs(shaper, regionStart, regionEnd, regionGlyph);
        _shaper = null;
        (Paragraph[] edited, int editedCount) = (_paragraphs, _paragraphCount);
        s_editParagraphs = edited.Length <= KeptEditGlyphs ? edited : null;
        (_paragraphs, _paragraphCount) = (paragraphs, paragraphCount);
        if (!fits)
        {
            return false;
        }

        int newTailGlyph = edited[editedCount - 1].Start + edited[editedCount - 1].Count;
        ReplaceParagraphs(first, last, edited.AsSpan(0, editedCount), newTailGlyph - oldTailGlyph, delta);
        return true;
    }

    // A packed text with what an editor changed in it put in, its lines broken again. False when it can't be packed.
    private bool TakePackedChange(ITextShaper shaper, ReadOnlySpan<char> text, TextChange change, float wrapWidth)
    {
        if (ChangesNothing(change))
        {
            Rebreak(wrapWidth);
            return true;
        }

        float oldWrap = Effective(WrapWidth);
        CopyChange(text, change);
        if (!PackEdit(shaper, change.Start, change.OldEnd, change.Moved))
        {
            return false;
        }

        BreakAgain(edited: true, oldWrap, wrapWidth);
        return true;
    }

    // How far a tab moves the pen, from pen (the paragraph's start is at 0).
    private float TabAdvance(float pen) => NextTabStop(pen) - pen + Style.LetterSpacing;

    // BreakParagraph, from what's packed of the text: the same lines, over characters in place of glyphs.
    private bool BreakPacked(in Paragraph paragraph, float wrap)
    {
        bool changed = false;
        ReadOnlySpan<char> text = Text;
        ReadOnlySpan<ushort> characters = _packed!.Characters;
        ReadOnlySpan<PackedGlyphs> glyphs = _packed.Glyphs;
        int end = paragraph.CharEnd;
        int lineStart = paragraph.CharStart;
        while (lineStart < end && (characters[lineStart] & WidthOf) == 0)
        {
            lineStart++; // characters the font draws nothing for, at the paragraph's start
        }

        int lastBreak = -1;
        float pen = 0;
        float lineStartPen = 0;
        float lastBreakPen = 0;
        for (int at = lineStart; wrap > 0 && at < end; at++)
        {
            int width = characters[at] & WidthOf;
            if (width != 0)
            {
                float before = pen;
                pen += width == TabWidth ? TabAdvance(pen) : glyphs[width].Advance;
                float reach = pen - lineStartPen;
                if (at > lineStart && reach <= wrap)
                {
                    _breaksFrom = MathF.Max(_breaksFrom, reach);
                }
                else if (at > lineStart && text[at] != ' ') // a space hangs past the line's end
                {
                    _breaksTo = MathF.Min(_breaksTo, reach);
                    bool atBreak = lastBreak > lineStart;
                    int lineEnd = atBreak ? lastBreak : at;
                    changed |= EmitPacked(lineStart, lineEnd, lineStartPen, in paragraph);
                    int lastChar = lineEnd - 1;
                    while ((characters[lastChar] & WidthOf) == 0)
                    {
                        lastChar--;
                    }

                    bool wrappedAtSpace = text[lastChar] is ' ' or ZeroWidthSpace;
                    _lines[LineCount - 1].CharEnd = wrappedAtSpace ? lastChar : lineEnd;
                    lineStart = lineEnd;
                    lineStartPen = atBreak ? lastBreakPen : before;
                    lastBreak = -1;
                }
            }

            if ((characters[at] & MayBreak) != 0)
            {
                lastBreak = at + 1;
                lastBreakPen = pen;
            }
        }

        changed |= EmitPacked(lineStart, end, lineStartPen, in paragraph);
        _lines[LineCount - 1].CharEnd = end;
        return changed;
    }

    // EmitLine, of the packed characters from start to end, the pen at start as it is along the whole paragraph.
    private bool EmitPacked(int start, int end, float pen, in Paragraph paragraph)
    {
        ReadOnlySpan<char> text = Text;
        ReadOnlySpan<ushort> characters = _packed!.Characters;
        ReadOnlySpan<PackedGlyphs> glyphs = _packed.Glyphs;
        int count = 0;
        float width = 0;
        float visibleWidth = 0;
        float ascent = _slots[0].Ascent;
        float descent = _slots[0].Descent;
        for (int at = start; at < end; at++)
        {
            int index = characters[at] & WidthOf;
            if (index == 0)
            {
                continue;
            }

            ref readonly PackedGlyphs drawn = ref glyphs[index];
            float advance = index == TabWidth ? TabAdvance(pen) : drawn.Advance;
            pen += advance;
            width += advance;
            count += index == TabWidth ? 1 : drawn.Count;
            if (drawn.Ascent > 0)
            {
                ascent = MathF.Max(ascent, drawn.Ascent);
                descent = MathF.Max(descent, drawn.Descent);
            }

            if (text[at] != ' ')
            {
                visibleWidth = width;
            }
        }

        (float height, float baseline) = Style.LineHeight > 0
            ? (LineHeight, _baseline)
            : (ascent + descent + _lineGap, ascent + (_lineGap * 0.5f));
        int charStart = count > 0 ? start : paragraph.CharStart;
        return AddLine(count, visibleWidth, charStart, paragraph.Rtl, height, _nextTop + baseline);
    }

    // Lays out lines first up to end of a packed text into the window, its first glyph the first line's: each
    // paragraph with a line among them is shaped, and its glyphs let go of again.
    private void LayOutPacked(int first, int end)
    {
        ITextShaper shaper = _lazyLayout!.Shaper!;
        ReadOnlySpan<char> all = Text;
        int windowStart = _lines[first].Start;
        int line = first;
        _shaper = shaper;
        for (int index = ParagraphHolding(_lines[first].CharStart); line < end; index++)
        {
            Paragraph paragraph = _paragraphs[index];
            int next = index + 1 < _paragraphCount ? _paragraphs[index + 1].CharStart : int.MaxValue;
            _shapedCount = 0;
            ShapeCharacters(shaper, all, paragraph.CharStart, paragraph.CharEnd);
            KeepGlyphCount(in paragraph);
            for (; line < end && _lines[line].CharStart < next; line++)
            {
                TextLine shaped = _lines[line];
                Span<LayoutGlyph> into = _window.AsSpan(shaped.Start - windowStart, shaped.Count);
                shaped.Start -= paragraph.Start;
                LayOutLine(in shaped, into);
            }
        }

        _shaper = null;
    }

    // A font added since the text was laid out may draw its characters with other glyphs than were counted. Until it's
    // laid out again, a frame later, there are as many as its lines have.
    private void KeepGlyphCount(in Paragraph paragraph)
    {
        if (_shaped.Length < paragraph.Count)
        {
            Array.Resize(ref _shaped, GrowTo(_shaped.Length, paragraph.Count));
        }

        for (; _shapedCount < paragraph.Count; _shapedCount++)
        {
            _shaped[_shapedCount] = new ShapedGlyph { Cluster = paragraph.CharStart };
        }
    }
}
