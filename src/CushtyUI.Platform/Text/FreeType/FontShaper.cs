using System.Globalization;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.FreeType;

/// <summary>
/// Text shaped in C# (<see cref="TextShaper"/>, as HarfBuzz shapes with its own OpenType font functions), plus the
/// steps around it: the bidi algorithm (<see cref="BidiResolver"/>), splitting a paragraph into runs of one
/// direction, script and font (falling back to other fonts for characters the requested one lacks), and line-break
/// opportunities (<see cref="LineBreaker"/>). One instance per thread; allocates nothing once its buffers have grown.
/// </summary>
internal sealed unsafe partial class FontShaper : ITextShaper, IDisposable
{
    private readonly FontLibrary _library;
    private MappedFontFile?[] _files = [];
    private ShapingFont?[] _fonts = [];
    private int[] _scales = [];
    private bool[] _unreadable = [];
    private byte[] _likeUiFont = []; // UiFontLike's answer for each font, and one: 0 until it's asked
    private readonly ShapingBuffer _buffer = new();
    private readonly BidiResolver _bidi = new();
    private readonly LineBreaker _lineBreaker = new();
    private nint _wordIterator;        // ICU, opened on the first Thai, Lao, Khmer or Myanmar run
    private bool _wordIteratorFailed;

    // Per-paragraph scratch, indexed by codepoint.
    private uint[] _codePoints = new uint[64];
    private int[] _codePointOffset = new int[64];
    private sbyte[] _levels = new sbyte[64];

    // Where the characters the font being shaped lacks are looked for: the library's fallbacks alone, or a window's
    // own list for that font first.
    private FallbackFonts _libraryFallbacks = new([]);
    private FallbackFonts _fallbacks;

    // Every list a window asked for, so that changing back to one finds what it found before.
    private readonly List<WindowFallbacks> _windowFallbacks = [];

    internal FontShaper(FontLibrary library)
    {
        _library = library;
        _fallbacks = _libraryFallbacks;
        _ownFallbacks = library.OwnFallbacks is { } listed ? Listing(listed) : null;
        UseOwnFaces();
        WordBoundaries.Breaker ??= new UnicodeWordBreaker();
    }

    /// <summary>False when ICU could not be loaded: Thai then breaks only at spaces.</summary>
    public bool SupportsThaiBreaking => Icu.Available;
    /// <summary>False when ICU could not be loaded: Thai, Lao, Khmer and Myanmar then break only at spaces.</summary>
    public static bool SupportsDictionaryBreaking => Icu.Available;

    public bool LastParagraphRtl { get; private set; }

    // A font of the library's, opened for this shaper on first use: a face of its own at the font's weight, read
    // from the mapped file, which this shaper keeps a reference to until it is disposed. Null for a file that isn't
    // a font, which covers nothing and shapes each character to glyph 0 with no advance.
    private ShapingFont? ShapingFont(int index)
    {
        if (index >= _fonts.Length)
        {
            int length = Math.Max(_library.Count, index + 1);
            Array.Resize(ref _files, length);
            Array.Resize(ref _fonts, length);
            Array.Resize(ref _scales, length);
            Array.Resize(ref _unreadable, length);
            Array.Resize(ref _likeUiFont, length);
        }

        if (_fonts[index] is { } font || _unreadable[index])
        {
            return _fonts[index];
        }

        FontLibrary.FontData data = _library[index];
        FontFace? face = FontFace.Open(data.File.Memory, data.FaceIndex, out _);
        if (face is null)
        {
            _unreadable[index] = true;
            return null;
        }

        _files[index] = data.File.Reference();
        FontLibrary.Vary(face, data.Weight);
        font = new ShapingFont(face);
        _fonts[index] = font;
        _scales[index] = font.UnitsPerEm;
        return font;
    }

    /// <summary>
    /// The library's fonts the UI's ids stand for in the window being laid out, where its theme chooses them
    /// (<see cref="ThemeShaper"/>); the app's own otherwise, null where each is the font of its number.
    /// </summary>
    internal int[]? Faces { get; set; }

    /// <summary>
    /// The fallbacks of the window being laid out, where its theme or the app lists any; null for the library's alone.
    /// </summary>
    internal WindowFallbacks? Fallbacks { get; set; }

    private readonly WindowFallbacks? _ownFallbacks;

    /// <summary>Has the UI's ids stand for the app's own fonts again, with the app's own fallbacks.</summary>
    internal void UseOwnFaces()
    {
        Faces = _library.OwnFaces;
        Fallbacks = _ownFallbacks;
    }

    private void UseFallbacksOf(FontId font) => _fallbacks = Fallbacks?.Of(UiFontLike(font)) ?? _libraryFallbacks;

    // The UI's font (0 to 7) that a text's font falls back as. One the app added, or asked for by name, falls back as
    // the UI's of its style, monospace if it is: a terminal's font takes the fonts listed for code.
    private int UiFontLike(FontId font)
    {
        const int Styles = 4;
        int id = font.Value;
        if (id < FontLibrary.UiFaces)
        {
            return id;
        }

        int index = Index(font);
        if (ShapingFont(index) is not { } face)
        {
            return 0;
        }

        if (_likeUiFont[index] == 0)
        {
            _likeUiFont[index] = (byte)(1 + Likeness(face, _library[index]));
        }

        int like = _likeUiFont[index] - 1;
        // A named family's id says which style was asked for, which it may have no face of.
        return id >= FontId.FirstNamed ? like - (like % Styles) + ((id - FontId.FirstNamed) % Styles) : like;
    }

    private static int Likeness(ShapingFont font, in FontLibrary.FontData data)
    {
        const float SemiBold = 600;
        FontStyleFlags style = font.Face.StyleFlags;
        bool bold = data.Weight > 0 ? data.Weight >= SemiBold : (style & FontStyleFlags.Bold) != 0;
        bool italic = data.Oblique || (style & FontStyleFlags.Italic) != 0;
        int like = font.IsMonospace ? FontId.Monospace.Value : FontId.Regular.Value;
        like += bold ? FontId.Bold.Value : 0;
        return like + (italic ? FontId.Italic.Value : 0);
    }

    private WindowFallbacks Listing(int[][] listed)
    {
        foreach (WindowFallbacks known in _windowFallbacks)
        {
            if (known.Lists(listed))
            {
                return known;
            }
        }

        var added = new WindowFallbacks(
            _windowFallbacks.Count + 1, Array.ConvertAll(listed, fonts => new FallbackFonts(fonts)));
        _windowFallbacks.Add(added);
        return added;
    }

    private int Index(FontId id)
    {
        int index = id.Value;
        if (index >= FontId.FirstNamed)
        {
            return _library.Named.FaceOf(id);
        }

        if (Faces is { } faces && (uint)index < (uint)faces.Length)
        {
            index = faces[index];
        }

        return (uint)index < (uint)_library.Count ? index : 0;
    }

    FontId? ITextShaper.FindFont(string name) => _library.Named.Find(name);

    /// <inheritdoc/>
    public ITextShaper WithFonts(UiFontFiles? theme, UiFontFiles? app = null)
    {
        if (theme is null && app is null)
        {
            return this;
        }

        int[] own = _library.StartFaces();
        int[] faces = Over(Over(own, app), theme);
        WindowFallbacks? fallbacks = _library.FallbacksOf(theme, app) is { } listed ? Listing(listed) : null;
        bool changed = !faces.AsSpan().SequenceEqual(own) || fallbacks != _ownFallbacks;
        return changed ? new ThemeShaper(this, faces, fallbacks) : this;
    }

    // The fonts chosen in place of those under them.
    private int[] Over(int[] under, UiFontFiles? chosen)
    {
        if (chosen is null)
        {
            return under;
        }

        int[] faces = _library.FacesOf(chosen, under);
        for (int id = 0; id < faces.Length; id++)
        {
            // A file that isn't a font would draw nothing: the face under it stays.
            if (faces[id] != under[id] && ShapingFont(faces[id]) is null)
            {
                faces[id] = under[id];
            }
        }

        return faces;
    }

    // A font at a size: its scale is the size in 64ths of a pixel, as positions come back in.
    private ShapingFont? Font(int index, float size)
    {
        ShapingFont? font = ShapingFont(index);
        int scale = (int)MathF.Round(size * 64);
        if (font is not null && _scales[index] != scale)
        {
            _scales[index] = scale;
            font.SetScale(scale, scale);
        }

        return font;
    }

    // Per-font coverage caches for U+0000–U+2FFF (alphabets, Indic, Thai, general punctuation, arrows,
    // dingbats). Most UI text lives here; each replaces a native call per character with an array read.
    // 0 unknown, 1 yes, 2 no.
    private const int CoverageCacheSize = 0x3000;

    private byte[][] _coverage = [];

    private bool Covers(int font, uint codepoint)
    {
        if (codepoint < CoverageCacheSize)
        {
            if (font >= _coverage.Length)
            {
                Array.Resize(ref _coverage, Math.Max(font + 1, _coverage.Length * 2));
            }

            byte[] cache = _coverage[font] ??= new byte[CoverageCacheSize];
            if (cache[codepoint] != 0)
            {
                return cache[codepoint] == 1;
            }

            bool has = CoversNative(font, codepoint);
            cache[codepoint] = has ? (byte)1 : (byte)2;
            return has;
        }

        return CoversNative(font, codepoint);
    }

    private bool CoversNative(int font, uint codepoint) => ShapingFont(font)?.HasNominalGlyph(codepoint) == true;

    /// <summary>
    /// Whether a registered font has a glyph for <paramref name="codepoint"/> (directly or by fallback).
    /// </summary>
    public bool CanRender(uint codepoint, FontId font)
    {
        UseFallbacksOf(font);
        return Covers(Index(font), codepoint) || FallbackFor(codepoint) >= 0;
    }

    // The fallback font for a codepoint the requested font lacks, or -1.
    private int FallbackFor(uint codepoint)
    {
        if (_fallbacks.Generation != _library.Generation)
        {
            ForgetMisses();
        }

        if (_fallbacks.Found.TryGetValue(codepoint, out int font))
        {
            return font;
        }

        // Emoji prefer an emoji font (one that joins sequences) over any other fallback that covers them.
        if (FontLibrary.IsEmoji(codepoint))
        {
            font = ScanFallbacks(codepoint, emojiFonts: true);
            if (font < 0 && _library.TryDiscover(codepoint))
            {
                font = ScanFallbacks(codepoint, emojiFonts: true);
            }

            if (font >= 0)
            {
                _fallbacks.Found[codepoint] = font;
                return font;
            }
        }

        // Everything else prefers a text font: emoji fonts also cover symbols such as ✔ and ❤, but draw
        // them emoji-sized (and in colour). They are the last resort.
        font = ScanFallbacks(codepoint, emojiFonts: false);
        if (font < 0 && _library.TryDiscover(codepoint))
        {
            font = ScanFallbacks(codepoint, emojiFonts: false);
        }

        if (font < 0)
        {
            font = ScanFallbacks(codepoint, emojiFonts: true);
        }

        _fallbacks.Found[codepoint] = font;
        return font;
    }

    void ITextShaper.FindFonts(ReadOnlySpan<char> text, FontId font)
    {
        int primary = Index(font);
        UseFallbacksOf(font);
        var seen = new bool[char.MaxValue + 1];
        for (int i = 0; i < text.Length; i++)
        {
            if (seen[text[i]])
            {
                continue;
            }

            uint codepoint = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                codepoint = (uint)char.ConvertToUtf32(text[i], text[++i]);
            }
            else
            {
                seen[codepoint] = true;
            }

            if (codepoint is 0xFE0F or 0x20E3)
            {
                EmojiPresentationFont(codepoint);
            }
            else if (codepoint >= 0x20 && !Attaches(codepoint) && !Covers(primary, codepoint))
            {
                FallbackFor(codepoint);
            }
        }
    }

    // It has this one's answers for the characters a font was looked for: asked again, once more fonts have been
    // found, the library could give another.
    ITextShaper ITextShaper.ForAnotherThread()
    {
        var other = new FontShaper(_library)
        {
            _emojiDiscovered = _emojiDiscovered,
            _libraryFallbacks = _libraryFallbacks.Copy(),
            Faces = Faces,
            Fallbacks = Fallbacks?.Copy(),
        };
        return other;
    }

    // Drawn in the font of the character before it: a mark, a joiner or a formatting character.
    private static bool Attaches(uint codepoint) =>
        IsJoiner(codepoint) || UnicodeCharacter.Category(codepoint)
            is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.Format;

    // A character asked for in emoji presentation (followed by U+FE0F, or a keycap's U+20E3): an emoji
    // font that has it, or -1. Rare, so not cached.
    private int EmojiPresentationFont(uint codepoint)
    {
        int font = ScanFallbacks(codepoint, emojiFonts: true);
        // No emoji font registered yet: discovering any emoji brings one in.
        if (font < 0 && !_emojiDiscovered)
        {
            _emojiDiscovered = true;
            FallbackFor(0x1F600);
            font = ScanFallbacks(codepoint, emojiFonts: true);
        }

        return font;
    }

    private bool _emojiDiscovered;

    // The system's fonts changed (RefreshFallbacks): the characters no font had are looked for again.
    private void ForgetMisses()
    {
        _fallbacks.Generation = _library.Generation;
        foreach ((uint codepoint, int font) in _fallbacks.Found)
        {
            if (font < 0)
            {
                _fallbacks.Found.Remove(codepoint);
            }
        }

        _emojiDiscovered = false;
    }

    /// <summary>See <see cref="FontLibrary.RefreshFallbacks"/>.</summary>
    public bool RefreshFonts()
    {
        ForgetLetters();
        return _library.RefreshFallbacks();
    }

    // emojiFonts: true = only emoji fonts, false = only other fonts, null = any.
    private int ScanFallbacks(uint codepoint, bool? emojiFonts)
    {
        foreach (int font in _fallbacks.Listed)
        {
            bool isOfKind = emojiFonts is not bool wanted || _library[font].Emoji == wanted;
            if (isOfKind && Covers(font, codepoint))
            {
                return font;
            }
        }

        for (int i = 0; i < _library.Count; i++)
        {
            bool kindMatches = emojiFonts is not bool emoji || _library[i].Emoji == emoji;
            if (_library[i].Fallback && kindMatches && Covers(i, codepoint))
            {
                return i;
            }
        }

        return -1;
    }

    // hb_font_get_h_extents: the face's line metrics scaled to 64ths of a pixel, or, where it has none, an ascender
    // of 0.8 em and a descender of the rest.
    public FontMetrics GetMetrics(FontId font, float size)
    {
        ShapingFont? shaping = Font(Index(font), size);
        int scale = (int)MathF.Round(size * 64);
        int ascender, descender, lineGap;
        if (shaping is not null
            && shaping.Face.TryGetLineMetrics(out float faceAscender, out float faceDescender, out float faceLineGap))
        {
            float multiplier = scale / (float)shaping.UnitsPerEm;
            ascender = Scale(faceAscender, multiplier);
            descender = Scale(faceDescender, multiplier);
            lineGap = Scale(faceLineGap, multiplier);
        }
        else
        {
            ascender = (int)(scale * 0.8f);
            descender = ascender - scale;
            lineGap = 0;
        }

        return new FontMetrics(ascender / 64f, -descender / 64f, lineGap / 64f);
    }

    // A metric in font units to 64ths of a pixel, as HarfBuzz scales a position: roundf(value * (scale / units)).
    private static int Scale(float value, float multiplier) =>
        (int)MathF.Round(value * multiplier, MidpointRounding.AwayFromZero);

    private static bool IsJoiner(uint codepoint)
        => codepoint is 0x200C or 0x200D or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF)
            or (>= 0x1F3FB and <= 0x1F3FF);

    private readonly TextRun[] _oneRun = new TextRun[1];

    // The OpenType language the run being shaped is in: its own, or the app's.
    private uint _language;

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        _oneRun[0] = new TextRun(text.Length, font, size);
        return Shape(text, _oneRun, ref glyphs);
    }

    public DecorationMetrics GetDecorationMetrics(FontId font, float size)
    {
        var metrics = DecorationMetrics.Approximate(size);
        if (Font(Index(font), size) is not { } shaping)
        {
            return metrics;
        }

        float multiplier = shaping.YScale / (float)shaping.UnitsPerEm;

        // hb_ot_metrics_get_position: font units scaled to 1/64 px, y up.
        bool hasUnderline = shaping.Face.TryGetUnderline(out float faceUnderlineOffset, out float faceUnderlineSize);
        bool hasStrikeout = shaping.Face.TryGetStrikeout(out float faceStrikeoutOffset, out float faceStrikeoutSize);
        int underlineOffset = Scale(faceUnderlineOffset, multiplier);
        int underlineSize = Scale(faceUnderlineSize, multiplier);
        int strikeoutOffset = Scale(faceStrikeoutOffset, multiplier);
        int strikeoutSize = Scale(faceStrikeoutSize, multiplier);
        bool fontUnderline = hasUnderline && underlineSize > 0;
        bool fontStrikeout = hasStrikeout && strikeoutSize > 0;
        return new DecorationMetrics(
            fontUnderline ? -underlineOffset / 64f : metrics.UnderlineOffset,
            fontUnderline ? underlineSize / 64f : metrics.UnderlineThickness,
            fontStrikeout ? -strikeoutOffset / 64f : metrics.StrikeOffset,
            fontStrikeout ? strikeoutSize / 64f : metrics.StrikeThickness);
    }

    public int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, ref ShapedGlyph[] glyphs) =>
        Shape(text, runs, TextDirection.Auto, ref glyphs);

    // Short texts of one font and size shaped before; emptied when the fonts there are change, as what a text shapes
    // to depends on them (a font for characters that had none).
    private readonly ShapeCache _cache = new();
    private ShapeCache? _lines; // texts longer than a label, made at the first
    private int _cacheGeneration, _cacheFonts;

    /// <summary>Texts given back from the cache of short texts shaped before, and texts added to it (tests).</summary>
    internal ShapeCache Cache => _cache;

    /// <summary>The same for lines longer than a label.</summary>
    internal ShapeCache Lines => _lines ??= new ShapeCache();

    public int Shape(
        ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs)
    {
        if (runs.Length != 1 || text.IsEmpty)
        {
            return ShapeText(text, runs, direction, ref glyphs);
        }

        if (_cacheGeneration != _library.Generation || _cacheFonts != _library.Count)
        {
            _cache.Clear();
            _lines?.Clear();
            ForgetLetters();
            _cacheGeneration = _library.Generation;
            _cacheFonts = _library.Count;
        }

        int letterStyle = -1;
        if (direction != TextDirection.RightToLeft && TryPlace(text, in runs[0], ref glyphs, out letterStyle))
        {
            return text.Length;
        }

        if (text.Length > ShapeCache.MaxText)
        {
            int length = ShapeText(text, runs, direction, ref glyphs);
            if (letterStyle >= 0)
            {
                LearnLetters(text, letterStyle);
            }

            return length;
        }

        TextRun run = Faces is null ? runs[0] : WithFace(runs[0]);
        int fallbacks = Fallbacks?.Number ?? 0;
        ShapeCache cache = text.Length > ShapeCache.MaxLabel ? Lines : _cache;
        if (cache.TryGet(text, run, fallbacks, direction, ref glyphs, out int kept, out bool rightToLeft))
        {
            LastParagraphRtl = rightToLeft;
            return kept;
        }

        int count = ShapeText(text, runs, direction, ref glyphs);
        cache.Add(text, run, fallbacks, direction, glyphs.AsSpan(0, count), LastParagraphRtl);
        if (letterStyle >= 0)
        {
            LearnLetters(text, letterStyle);
        }

        return count;
    }

    // What a run is kept under in a window with fonts of its own: its id and the face that stands for, as another
    // window's text of the same id may be in another face.
    private TextRun WithFace(TextRun run)
    {
        int face = Index(run.Font);
        return face == run.Font.Value ? run : run with { Font = new FontId(run.Font.Value | (face + 1) << 16) };
    }

    private int ShapeText(
        ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs)
    {
        LastParagraphRtl = false;
        if (text.IsEmpty || runs.IsEmpty)
        {
            return 0;
        }

        // A printable ASCII line covered by one face has one level and at most one non-neutral script.
        // Skip the code point, level and run arrays. The usual shaper still applies the font's features,
        // guesses the script and positions every glyph, including ligatures and kerning.
        if (runs.Length == 1 && direction != TextDirection.RightToLeft && text.Length >= 16
            && !text.ContainsAnyExceptInRange(' ', '~'))
        {
            TextRun run = runs[0];
            int face = Index(run.Font);
            if (CoversLine(face, text))
            {
                UseFallbacksOf(run.Font);
                _language = run.Language != 0 ? run.Language : TextLanguage.App;
                float advance = 0;
                return ShapeRun(text, 0, text.Length, 0, face, UnicodeCharacter.ScriptCommon,
                    run.Font, run.Size, ref glyphs, 0, ref advance);
            }
        }

        int count = ReadCodePoints(text, out bool maybeRtl);

        // Bidi levels (skipped for text that can't contain right-to-left characters).
        // The text is one paragraph: its direction comes from the first strong character (left to right if
        // none). The resolver ends a paragraph at a paragraph separator (bidi class B: line feed, U+2029); the
        // paragraphs after one keep the first one's direction.
        if (maybeRtl || direction == TextDirection.RightToLeft)
        {
            BidiLevels(count, direction);
        }
        else
        {
            _levels.AsSpan(0, count).Clear();
        }

        // Runs of one level, script, font and style run, shaped one at a time and appended in logical order.
        int total = 0;
        float pen = 0;
        int position = 0, style = 0;
        while (position < count)
        {
            while (style < runs.Length - 1 && _codePointOffset[position] >= runs[style].End)
            {
                style++;
            }

            int primary = Index(runs[style].Font);
            UseFallbacksOf(runs[style].Font);
            float size = runs[style].Size;
            _language = runs[style].Language != 0 ? runs[style].Language : TextLanguage.App;
            int styleEnd = style < runs.Length - 1 ? runs[style].End : int.MaxValue;
            int runStart = position;
            sbyte level = _levels[position];
            (position, int runFont, uint runScript) = NextRun(position, count, styleEnd, primary);
            int end = position < count ? _codePointOffset[position] : text.Length;
            total = ShapeRun(
                text, _codePointOffset[runStart], end, level, runFont, runScript, runs[style].Font, size,
                ref glyphs, total, ref pen);
        }

        return total;
    }

    private bool CoversLine(int face, ReadOnlySpan<char> text)
    {
        foreach (char character in text)
        {
            if (!Covers(face, character))
            {
                return false;
            }
        }

        return true;
    }

    // The text's code points, where each starts in the UTF-16 text, and whether any could be right to left.
    private int ReadCodePoints(ReadOnlySpan<char> text, out bool maybeRtl)
    {
        if (_codePoints.Length < text.Length)
        {
            int capacity = Math.Max(text.Length, _codePoints.Length * 2);
            _codePoints = new uint[capacity];
            _codePointOffset = new int[capacity];
            _levels = new sbyte[capacity];
        }

        int count = 0;
        maybeRtl = false;
        for (int i = 0; i < text.Length; i++)
        {
            uint codepoint = text[i];
            int at = i;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                codepoint = (uint)char.ConvertToUtf32(text[i], text[++i]);
            }

            maybeRtl |= codepoint >= 0x0590;
            _codePoints[count] = codepoint;
            _codePointOffset[count++] = at;
        }

        return count;
    }

    // Where the run from position ends, at a change of level, style run, font or script, and its font and script.
    // Each character's font is chosen in the loop itself: a function of its own would be a call a character.
    private (int End, int Font, uint Script) NextRun(int position, int count, int styleEnd, int primary)
    {
        sbyte level = _levels[position];
        int runFont = -1;
        uint runScript = UnicodeCharacter.ScriptCommon;
        for (; position < count; position++)
        {
            uint codepoint = _codePoints[position];
            if (_levels[position] != level || _codePointOffset[position] >= styleEnd)
            {
                break;
            }

            uint script = UnicodeCharacter.Script(codepoint);
            bool neutral = script == UnicodeCharacter.ScriptCommon
                || script == UnicodeCharacter.ScriptInherited
                || script == UnicodeCharacter.ScriptUnknown;
            UnicodeCategory category = UnicodeCharacter.Category(codepoint);
            bool attaches = category
                is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
                    or UnicodeCategory.SpacingCombiningMark
                || IsJoiner(codepoint);
            int chosen;
            if (runFont >= 0 && (attaches || category == UnicodeCategory.Format))
            {
                chosen = runFont;            // marks stay with their base
            }
            else if (position + 1 < count
                && _codePoints[position + 1] is 0xFE0F or 0x20E3
                && EmojiPresentationFont(codepoint) is int emojiFont and >= 0)
            {
                chosen = emojiFont;
            }
            // Spaces and punctuation inside a fallback run stay in it, except in an emoji font, whose
            // spaces and symbols are emoji-sized.
            // Emoji are neutral too, but a text font that happens to cover them (Segoe UI Symbol does) draws them
            // as outlines.
            else if (runFont >= 0 && runFont != primary && neutral
                && !_library[runFont].Emoji && !FontLibrary.IsEmoji(codepoint) && Covers(runFont, codepoint))
            {
                chosen = runFont;
            }
            else if (codepoint < 0x20 || Covers(primary, codepoint))
            {
                chosen = primary;
            }
            else
            {
                chosen = FallbackFor(codepoint) is int fallbackFont and >= 0 ? fallbackFont : primary;
            }

            if (runFont < 0)
            {
                runFont = chosen;
            }
            else if (chosen != runFont)
            {
                break;
            }

            if (!neutral)
            {
                if (runScript == UnicodeCharacter.ScriptCommon)
                {
                    runScript = script;
                }
                else if (script != runScript)
                {
                    break;
                }
            }
        }


        return (position, runFont, runScript);
    }

    // Standard, contextual and discretionary ligatures and contextual alternates off over the whole run.
    private static readonly FontFeature[] NoLigatures =
    [
        new(Tag('l', 'i', 'g', 'a'), 0),
        new(Tag('c', 'l', 'i', 'g'), 0),
        new(Tag('c', 'a', 'l', 't'), 0),
        new(Tag('d', 'l', 'i', 'g'), 0),
    ];

    // An OpenType tag: four characters packed big-endian into a uint.
    private static uint Tag(char first, char second, char third, char fourth)
        => ((uint)first << 24) | ((uint)second << 16) | ((uint)third << 8) | fourth;

    private int ShapeRun(
        ReadOnlySpan<char> text, int start, int end, sbyte level, int font, uint script,
        FontId styleFont, float size, ref ShapedGlyph[] glyphs, int total, ref float pen)
    {
        bool rightToLeft = (level & 1) != 0;
        _buffer.Clear();
        _buffer.AddUtf16(text, start, end - start);
        _buffer.Direction = rightToLeft ? ShapingDirection.RightToLeft : ShapingDirection.LeftToRight;
        _buffer.Language = _language;
        if (script != UnicodeCharacter.ScriptCommon)
        {
            _buffer.Script = script;
        }

        _buffer.GuessSegmentProperties();

        // What an emoji font leaves of a sequence it doesn't join, a selector it has no variant for (Apple Color
        // Emoji's ❤ U+FE0F) or a joiner, is taken out: drawn, it is the font's space, a glyph of its own.
        _buffer.RemoveJoinedIgnorables = _library[font].Emoji;
        ReadOnlySpan<FontFeature> features = _library[font].NoLigatures ? NoLigatures : default;
        ShapingFont? shaping = Font(font, size);
        if (shaping is not null)
        {
            TextShaper.Shape(shaping, _buffer, features);
        }

        int glyphCount = _buffer.Count;
        if (glyphs.Length < total + glyphCount)
        {
            Array.Resize(ref glyphs, Math.Max(total + glyphCount, glyphs.Length * 2));
        }

        var runFont = new FontId(font);
        for (int j = 0; j < glyphCount; j++)
        {
            // Right-to-left runs come back in visual order
            int source = rightToLeft ? glyphCount - 1 - j : j;
            ref ShapedGlyph glyph = ref glyphs[total++];
            uint id = shaping is null ? 0 : _buffer.Glyph(source); // a file that isn't a font: glyph 0, no advance
            glyph.Glyph = GlyphIds.Pack(id, runFont, styleFont);
            glyph.Cluster = _buffer.Cluster(source);
            glyph.Advance = _buffer.XAdvance(source) / 64f;
            glyph.OffsetX = _buffer.XOffset(source) / 64f;
            glyph.X = pen + glyph.OffsetX;
            glyph.Y = -_buffer.YOffset(source) / 64f;
            glyph.Level = (byte)level;
            pen += glyph.Advance;
        }

        return total;
    }

    private void BidiLevels(int count, TextDirection direction)
    {
        BidiDirection paragraphDirection = direction switch
        {
            TextDirection.LeftToRight => BidiDirection.LeftToRight,
            TextDirection.RightToLeft => BidiDirection.RightToLeft,
            _ => BidiDirection.FirstStrong,
        };
        ReadOnlySpan<uint> codePoints = _codePoints.AsSpan(0, count);
        Span<sbyte> levels = _levels.AsSpan(0, count);
        int at = 0;
        while (at < count)
        {
            int length = _bidi.ResolveParagraph(
                codePoints[at..], paragraphDirection, levels[at..], out sbyte baseLevel);
            if (at == 0)
            {
                bool rightToLeft = (baseLevel & 1) != 0;
                LastParagraphRtl = rightToLeft;
                paragraphDirection = rightToLeft ? BidiDirection.RightToLeft : BidiDirection.LeftToRight;
            }

            at += length;
        }
    }

    public void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        // The breaker's answers are LineBreak's: must, allowed, not allowed, and inside a surrogate pair.
        _lineBreaker.FindBreaks(text, breaks);
        DictionaryBreaks(text, breaks);
    }

    // UAX #14 gives these scripts no breaks between letters; words come from ICU's dictionaries. Each run
    // of one script (all BMP, so UTF-16 index = codepoint index) is given to the iterator on its own.
    private void DictionaryBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        if (_wordIteratorFailed)
        {
            return;
        }

        for (int i = 0; i < text.Length;)
        {
            int script = UnicodeWordBreaker.DictionaryScript(text[i]);
            if (script == 0)
            {
                i++;
                continue;
            }

            int start = i;
            while (i < text.Length && UnicodeWordBreaker.DictionaryScript(text[i]) == script)
            {
                i++;
            }

            int length = i - start;
            if (length < 2)
            {
                continue;
            }

            if (_wordIterator == 0)
            {
                _wordIterator = Icu.OpenWordIterator();
                if (_wordIterator == 0)
                {
                    _wordIteratorFailed = true;
                    return;
                }
            }

            fixed (char* chars = text)
            {
                if (!Icu.SetText(_wordIterator, chars + start, length))
                {
                    continue;
                }

                Icu.First(_wordIterator);
                for (int at = Icu.Next(_wordIterator); at != Icu.UbrkDone && at < length; at = Icu.Next(_wordIterator))
                {
                    if (at > 0)
                    {
                        breaks[start + at - 1] = LineBreak.Allow;
                    }
                }

                Icu.SetText(_wordIterator, null, 0); // don't keep a pointer into unpinned memory
            }
        }
    }

    public void Dispose()
    {
        foreach (MappedFontFile? file in _files)
        {
            file?.Release();
        }

        _files = [];
        _fonts = [];
        Icu.Close(_wordIterator);
        _wordIterator = 0;
    }
}
