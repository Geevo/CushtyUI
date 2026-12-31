
namespace CushtyUI.Text.FreeType;

/// <summary>
/// The glyph of each letter of one font, size, script and language, and how each two are kerned: a text of letters
/// the font joins in no way is put together from them, as the shaper would place it, for a small part of what shaping
/// takes. What a value shapes to is worked out once a letter and once a pair, not once a value.
/// </summary>
internal sealed class LetterTable
{
    // More letters than a page in one script shows; a text with one past them is shaped.
    private const int MaxLetters = 128;
    private const int FirstRoom = 16;
    private const int LettersEnd = 0x590; // where right-to-left and joining scripts begin
    private const int MoreStart = 0x1E00; // more Latin and Greek, then punctuation, currency and other signs
    private const int MoreEnd = 0x2C00;
    private const float Pixel = 1 / 64f; // what glyphs are placed by

    // A pair not looked at, and one the font may join. Other values are the pair's kerning, doubled, and one more
    // where half of it is the second letter's, as a kern table has it.
    private const short Unknown = short.MinValue;
    private const short Joins = short.MinValue + 1;

    /// <summary>The most a pair may be kerned by, in 64ths of a pixel.</summary>
    public const int MaxKerning = short.MaxValue / 2;

    private struct Letter
    {
        public char Character;
        public bool Shaped; // only by the shaper: a mark, or a letter the font does something to
        public int Advance;
        public int OffsetX;
        public uint Glyph;
        public float Y;
    }

    private readonly byte[] _places = new byte[LettersEnd + MoreEnd - MoreStart]; // a letter's index and one, or 0
    private Letter[] _letters = new Letter[FirstRoom];
    private short[] _pairs = NewPairs(FirstRoom);
    private int _count;

    /// <summary>
    /// Puts <paramref name="text"/> together in <paramref name="glyphs"/>, which has room for it: false where a letter
    /// or a pair isn't known, or needs the shaper.
    /// </summary>
    public bool TryPlace(ReadOnlySpan<char> text, Span<ShapedGlyph> glyphs, out bool needsShaper)
    {
        needsShaper = false;
        int current = IndexOf(text[0]);
        if (current < 0)
        {
            return false;
        }

        ReadOnlySpan<Letter> letters = _letters;
        ReadOnlySpan<short> pairs = _pairs;
        glyphs = glyphs[..text.Length];
        float pen = 0;
        int ofPairBefore = 0;
        for (int i = 0; i < glyphs.Length; i++)
        {
            ref readonly Letter letter = ref letters[current];
            if (letter.Shaped)
            {
                needsShaper = true;
                return false;
            }

            int advance = letter.Advance + ofPairBefore;
            int offsetX = letter.OffsetX + ofPairBefore;
            if (i + 1 < text.Length)
            {
                int next = IndexOf(text[i + 1]);
                if (next < 0)
                {
                    return false;
                }

                short pair = pairs[(current * letters.Length) + next];
                if (pair <= Joins)
                {
                    needsShaper = pair == Joins;
                    return false;
                }

                int kerning = pair >> 1;
                int ofFirst = (pair & 1) == 0 ? kerning : kerning >> 1;
                advance += ofFirst;
                ofPairBefore = kerning - ofFirst;
                current = next;
            }

            ref ShapedGlyph glyph = ref glyphs[i];
            float offset = offsetX * Pixel;
            float across = advance * Pixel;
            glyph.Glyph = letter.Glyph;
            glyph.X = pen + offset;
            glyph.Y = letter.Y;
            glyph.Advance = across;
            glyph.Cluster = i;
            glyph.OffsetX = offset;
            glyph.Level = 0;
            pen += across;
        }

        return true;
    }

    /// <summary>Whether a letter is known, or there's no room to know it.</summary>
    public bool Knows(char character) =>
        IndexOf(character) >= 0 || _count == MaxLetters || PlaceOf(character) == uint.MaxValue;

    /// <summary>Whether a pair of letters is known, both of which are.</summary>
    public bool Knows(char first, char second)
    {
        int firstIndex = IndexOf(first);
        int secondIndex = IndexOf(second);
        return firstIndex < 0 || secondIndex < 0 || _letters[firstIndex].Shaped || _letters[secondIndex].Shaped
            || _pairs[(firstIndex * _letters.Length) + secondIndex] != Unknown;
    }

    /// <summary>
    /// Adds a letter with the glyph it has alone, packed as a shaped one's, and its advance and offsets in 64ths of a
    /// pixel.
    /// </summary>
    public void Add(char character, uint glyph, int advance, int offsetX, int offsetY) => Add(new Letter
    {
        Character = character,
        Advance = advance,
        OffsetX = offsetX,
        Glyph = glyph,
        Y = -offsetY / 64f,
    });

    /// <summary>Adds a letter whose texts are left to the shaper.</summary>
    public void AddShaped(char character) => Add(new Letter { Character = character, Shaped = true });

    private void Add(Letter letter)
    {
        if (_count == _letters.Length)
        {
            Grow();
        }

        _letters[_count++] = letter;
        _places[PlaceOf(letter.Character)] = (byte)_count;
    }

    /// <summary>
    /// Adds a pair from the two shaped together: the first's advance, then the second's glyph, advance and offset.
    /// One that isn't its letters kerned, which <paramref name="joins"/> also says, is left to the shaper.
    /// </summary>
    public void AddPair(char first, char second, bool joins, int firstAdvance, int secondAdvance, int secondOffsetX)
    {
        int firstIndex = IndexOf(first);
        int secondIndex = IndexOf(second);
        int ofFirst = firstAdvance - _letters[firstIndex].Advance;
        int ofSecond = secondOffsetX - _letters[secondIndex].OffsetX;
        int kerning = ofFirst + ofSecond;
        bool split = ofSecond != 0;
        bool kerned = secondAdvance - _letters[secondIndex].Advance == ofSecond
            && ofFirst == (split ? kerning >> 1 : kerning)
            && Math.Abs(kerning) < MaxKerning;
        short pair = joins || !kerned ? Joins : (short)((kerning * 2) + (split ? 1 : 0));
        _pairs[(firstIndex * _letters.Length) + secondIndex] = pair;
    }

    // Where a letter's index is kept, past the end for one of a script left to the shaper.
    private static uint PlaceOf(char character)
    {
        if (character < LettersEnd)
        {
            return character;
        }

        uint more = (uint)character - MoreStart;
        return more < MoreEnd - MoreStart ? LettersEnd + more : uint.MaxValue;
    }

    // -1 for a letter not known.
    private int IndexOf(char character)
    {
        byte[] places = _places;
        uint place = PlaceOf(character);
        return place < (uint)places.Length ? places[place] - 1 : -1;
    }

    private void Grow()
    {
        int room = _letters.Length;
        short[] pairs = NewPairs(room * 2);
        for (int first = 0; first < room; first++)
        {
            _pairs.AsSpan(first * room, room).CopyTo(pairs.AsSpan(first * room * 2));
        }

        _pairs = pairs;
        Array.Resize(ref _letters, room * 2);
    }

    private static short[] NewPairs(int room)
    {
        var pairs = new short[room * room];
        Array.Fill(pairs, Unknown);
        return pairs;
    }
}
