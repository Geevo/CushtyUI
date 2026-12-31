using System.Globalization;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.FreeType;

// Text put together from letters shaped before (LetterTable), where the font joins none of them.
internal sealed partial class FontShaper
{
    // A font, size, script and language text is shown in, and what is known of its letters. A page's few texts are
    // only shaped: a table is made for a style whose texts keep changing.
    private struct LetterStyle
    {
        public int Font;
        public int StyleFont;
        public float Size;
        public uint Script;
        public uint Language;
        public int Misses;
        public LetterTable? Table;
    }

    private const int MaxLetterStyles = 16;
    private const int MissesBeforeTable = 64;
    private const float MaxLetterSize = 128;
    private const char FractionSlash = '\u2044';

    private LetterStyle[] _letterStyles = [];
    private int _letterStyleCount, _lastLetterStyle, _oldestLetterStyle;

    /// <summary>Texts put together from their letters (tests).</summary>
    internal int Placed { get; private set; }

    /// <summary>The fonts and sizes whose letters are known (tests).</summary>
    internal int LetterTables => _letterStyles.Count(style => style.Table is not null);

    // Fonts changed, or a window came to rest: a page whose texts change again soon knows its letters again.
    private void ForgetLetters()
    {
        _letterStyles = [];
        _letterStyleCount = _lastLetterStyle = _oldestLetterStyle = 0;
    }

    // Puts a text of one font and size together from its letters: false where it has to be shaped, and `style` then
    // says which letters to learn from it, or is -1.
    private bool TryPlace(ReadOnlySpan<char> text, in TextRun run, ref ShapedGlyph[] glyphs, out int style)
    {
        style = run.Size is > 0 and <= MaxLetterSize ? LetterStyleOf(text, run) : -1;
        if (style < 0 || _letterStyles[style].Table is not { } table)
        {
            return false;
        }

        if (glyphs.Length < text.Length)
        {
            Array.Resize(ref glyphs, Math.Max(text.Length, glyphs.Length * 2));
        }

        if (table.TryPlace(text, glyphs, out bool needsShaper))
        {
            LastParagraphRtl = false;
            Placed++;
            return true;
        }

        style = needsShaper ? -1 : style;
        return false;
    }

    private int LetterStyleOf(ReadOnlySpan<char> text, in TextRun run)
    {
        int font = Index(run.Font);
        uint script = ScriptOf(text);
        uint language = run.Language != 0 ? run.Language : TextLanguage.App;
        for (int i = 0; i < _letterStyleCount; i++)
        {
            int at = _lastLetterStyle + i;
            at = at >= _letterStyleCount ? at - _letterStyleCount : at;
            ref LetterStyle style = ref _letterStyles[at];
            if (style.Font == font && style.StyleFont == run.Font.Value && style.Size == run.Size
                && style.Script == script && style.Language == language)
            {
                _lastLetterStyle = at;
                return at;
            }
        }

        return AddLetterStyle(new LetterStyle
        {
            Font = font,
            StyleFont = run.Font.Value,
            Size = run.Size,
            Script = script,
            Language = language,
        });
    }

    private int AddLetterStyle(LetterStyle style)
    {
        if (_letterStyles.Length == 0)
        {
            _letterStyles = new LetterStyle[MaxLetterStyles];
        }

        int at = _letterStyleCount;
        if (at < MaxLetterStyles)
        {
            _letterStyleCount++;
        }
        else
        {
            at = _oldestLetterStyle;
            _oldestLetterStyle = (at + 1) % MaxLetterStyles;
        }

        _letterStyles[at] = style;
        _lastLetterStyle = at;
        return at;
    }

    // The script the shaper would take a text's first run to be in: its first letter's.
    private static uint ScriptOf(ReadOnlySpan<char> text)
    {
        foreach (char character in text)
        {
            if (char.IsAsciiLetter(character))
            {
                return Latin;
            }

            if (character >= 0x80 && UnicodeCharacter.Script(character) is uint script && !IsOfAnyScript(script))
            {
                return script;
            }
        }

        return UnicodeCharacter.ScriptCommon;
    }

    private const uint Latin = 0x4C61746E;

    private static bool IsOfAnyScript(uint script) => script is UnicodeCharacter.ScriptCommon
        or UnicodeCharacter.ScriptInherited or UnicodeCharacter.ScriptUnknown;

    // Shapes what a text that wasn't known has of new letters and pairs, each on its own.
    private void LearnLetters(ReadOnlySpan<char> text, int at)
    {
        ref LetterStyle style = ref _letterStyles[at];
        bool needsShaper = style.Table is null && !AllStandAlone(text, style);
        if (needsShaper || (style.Table is null && ++style.Misses < MissesBeforeTable))
        {
            return;
        }

        FontLibrary.FontData data = _library[style.Font];
        if (data.Emoji || Font(style.Font, style.Size) is not { } shaping)
        {
            return;
        }

        LetterTable table = style.Table ??= new LetterTable();
        ReadOnlySpan<FontFeature> features = data.NoLigatures ? NoLigatures : default;
        foreach (char character in text)
        {
            if (!table.Knows(character))
            {
                LearnLetter(table, style, shaping, features, character);
            }
        }

        for (int i = 1; i < text.Length; i++)
        {
            if (!table.Knows(text[i - 1], text[i]))
            {
                LearnPair(table, style, shaping, features, text.Slice(i - 1, 2));
            }
        }
    }

    // Whether no letter of a text has it shaped whole: a sentence in two scripts, shaped again and again, has no use
    // for a table.
    private bool AllStandAlone(ReadOnlySpan<char> text, in LetterStyle style)
    {
        foreach (char character in text)
        {
            if (!StandsAlone(character, style.Script) || !Covers(style.Font, character))
            {
                return false;
            }
        }

        return true;
    }

    private void LearnLetter(LetterTable table, in LetterStyle style, ShapingFont shaping,
        ReadOnlySpan<FontFeature> features, char character)
    {
        bool alone = StandsAlone(character, style.Script) && Covers(style.Font, character);
        if (alone)
        {
            ShapeAlone(style, shaping, features, new ReadOnlySpan<char>(in character));
            alone = _buffer.Count == 1 && !TextShaper.MayJoin(shaping, _buffer, features, character, '\0');
        }

        if (!alone)
        {
            table.AddShaped(character);
            return;
        }

        uint glyph = GlyphIds.Pack(_buffer.Glyph(0), new FontId(style.Font), new FontId(style.StyleFont));
        table.Add(character, glyph, _buffer.XAdvance(0), _buffer.XOffset(0), _buffer.YOffset(0));
    }

    private void LearnPair(LetterTable table, in LetterStyle style, ShapingFont shaping,
        ReadOnlySpan<FontFeature> features, ReadOnlySpan<char> pair)
    {
        ShapeAlone(style, shaping, features, pair);
        bool joins = _buffer.Count != 2 || TextShaper.MayJoin(shaping, _buffer, features, pair[0], pair[1]);
        int second = Math.Max(_buffer.Count - 1, 0);
        table.AddPair(
            pair[0], pair[1], joins, _buffer.XAdvance(0), _buffer.XAdvance(second), _buffer.XOffset(second));
    }

    private void ShapeAlone(in LetterStyle style, ShapingFont shaping, ReadOnlySpan<FontFeature> features,
        ReadOnlySpan<char> text)
    {
        _buffer.Clear();
        _buffer.AddUtf16(text, 0, text.Length);
        _buffer.Direction = ShapingDirection.LeftToRight;
        _buffer.Language = style.Language;
        if (style.Script != UnicodeCharacter.ScriptCommon)
        {
            _buffer.Script = style.Script;
        }

        _buffer.RemoveJoinedIgnorables = false;
        TextShaper.Shape(shaping, _buffer, features);
    }

    // Whether a character is a letter, digit or sign of its own, in this script or any: not a mark on the one before,
    // a joiner, a control, or of a script written from right to left.
    private static bool StandsAlone(char character, uint script)
    {
        if (character < ' ' || character == FractionSlash)
        {
            return false;
        }

        uint ownScript = UnicodeCharacter.Script(character);
        return (IsOfAnyScript(ownScript) || ownScript == script)
            && UnicodeCharacter.Category(character) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned);
    }
}
