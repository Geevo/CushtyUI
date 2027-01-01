using CushtyUI.Text;

namespace CushtyUI.Text.FreeType;

/// <summary>
/// The glyphs a shaper made for short texts of one font and size, given back when the same text is shaped again: a
/// table's numbers changing among the same few, a list's statuses and names as its rows scroll in, a clock. Shaping a
/// short label costs about a microsecond and a lookup a few dozen nanoseconds, which over a page of 2,000 changing
/// cells was a millisecond of each frame.
/// <para>
/// Allocates only to grow, up to its limits; past them it empties and starts over, so a page that shows new text every
/// frame (a counter) keeps the last stretch of it and allocates nothing. What a text shapes to depends on the fonts
/// there are too: the shaper empties it when they change.
/// </para>
/// </summary>
internal sealed class ShapeCache
{
    /// <summary>
    /// The longest text kept, in UTF-16 units: a whole line of a table or console. Paragraphs aren't kept.
    /// </summary>
    public const int MaxText = 128;

    /// <summary>
    /// The longest label: a number, a name. The shaper keeps longer lines in a cache of their own, as a page of them
    /// fills one over and over, and every label in it would be forgotten each time.
    /// </summary>
    public const int MaxLabel = 32;

    // Limits: about 4,000 texts in all, half a megabyte of glyphs at most (each 28 bytes).
    private const int MaxEntries = 4096;
    private const int MaxGlyphs = 16384;
    private const int MaxChars = 16384;

    private struct Entry
    {
        public int Hash;
        public int Font;
        public int Fallbacks;
        public float Size;
        public TextDirection Direction;
        public uint Language;
        public bool RightToLeft;
        public int CharStart;
        public int CharLength;
        public int GlyphStart;
        public int GlyphCount;
    }

    private Entry[] _entries = new Entry[64];
    private int _entryCount;
    // Open addressing: an entry's index + 1, or 0 for none; twice as many slots as entries can be.
    private int[] _slots = new int[128];
    private char[] _chars = new char[256];
    private int _charCount;
    private ShapedGlyph[] _glyphs = new ShapedGlyph[256];
    private int _glyphCount;

    /// <summary>Texts given back from it, and texts added (tests).</summary>
    public int Hits { get; private set; }

    public int Added { get; private set; }

    /// <summary>
    /// Copies the glyphs kept for <paramref name="text"/> in <paramref name="run"/>'s font and size, with those
    /// fallbacks, into <paramref name="glyphs"/>, growing it if needed: false if there are none.
    /// </summary>
    public bool TryGet(
        ReadOnlySpan<char> text, TextRun run, int fallbacks, TextDirection direction, ref ShapedGlyph[] glyphs,
        out int count, out bool rightToLeft)
    {
        int hash = Hash(text, run, direction);
        int mask = _slots.Length - 1;
        for (int slot = hash & mask; _slots[slot] != 0; slot = (slot + 1) & mask)
        {
            ref Entry entry = ref _entries[_slots[slot] - 1];
            bool same = entry.Hash == hash && entry.Font == run.Font.Value && entry.Size == run.Size
                && entry.Fallbacks == fallbacks && entry.Direction == direction
                && entry.Language == LanguageOf(run)
                && _chars.AsSpan(entry.CharStart, entry.CharLength).SequenceEqual(text);
            if (!same)
            {
                continue;
            }

            if (glyphs.Length < entry.GlyphCount)
            {
                Array.Resize(ref glyphs, Math.Max(entry.GlyphCount, glyphs.Length * 2));
            }

            _glyphs.AsSpan(entry.GlyphStart, entry.GlyphCount).CopyTo(glyphs);
            count = entry.GlyphCount;
            rightToLeft = entry.RightToLeft;
            Hits++;
            return true;
        }

        count = 0;
        rightToLeft = false;
        return false;
    }

    /// <summary>
    /// Keeps the glyphs <paramref name="text"/> shaped to, unless it's longer than <see cref="MaxText"/>.
    /// </summary>
    public void Add(
        ReadOnlySpan<char> text, TextRun run, int fallbacks, TextDirection direction,
        ReadOnlySpan<ShapedGlyph> glyphs, bool rightToLeft)
    {
        if (text.Length > MaxText || glyphs.Length > MaxText * 2)
        {
            return;
        }

        if (!Room(text.Length, glyphs.Length))
        {
            Clear();
        }

        text.CopyTo(_chars.AsSpan(_charCount));
        glyphs.CopyTo(_glyphs.AsSpan(_glyphCount));
        int hash = Hash(text, run, direction);
        _entries[_entryCount] = new Entry
        {
            Hash = hash,
            Font = run.Font.Value,
            Fallbacks = fallbacks,
            Size = run.Size,
            Direction = direction,
            Language = LanguageOf(run),
            RightToLeft = rightToLeft,
            CharStart = _charCount,
            CharLength = text.Length,
            GlyphStart = _glyphCount,
            GlyphCount = glyphs.Length,
        };
        _charCount += text.Length;
        _glyphCount += glyphs.Length;
        _entryCount++;
        Place(_entryCount - 1, hash);
        Added++;
    }

    /// <summary>Forgets every text, keeping the room it had.</summary>
    public void Clear()
    {
        _entryCount = _charCount = _glyphCount = 0;
        Array.Clear(_slots);
    }

    // Grows what is too small for one more text, below the limits: false when a limit is reached.
    private bool Room(int chars, int glyphs)
    {
        if (_entryCount == _entries.Length)
        {
            if (_entries.Length == MaxEntries)
            {
                return false;
            }

            Array.Resize(ref _entries, _entries.Length * 2);
            _slots = new int[_entries.Length * 2];
            for (int entry = 0; entry < _entryCount; entry++)
            {
                Place(entry, _entries[entry].Hash);
            }
        }

        if (!Grow(ref _chars, _charCount + chars, MaxChars))
        {
            return false;
        }

        return Grow(ref _glyphs, _glyphCount + glyphs, MaxGlyphs);
    }

    private static bool Grow<T>(ref T[] array, int needed, int limit)
    {
        if (needed <= array.Length)
        {
            return true;
        }

        if (needed > limit)
        {
            return false;
        }

        Array.Resize(ref array, Math.Min(limit, Math.Max(needed, array.Length * 2)));
        return true;
    }

    private void Place(int entry, int hash)
    {
        int mask = _slots.Length - 1;
        int slot = hash & mask;
        while (_slots[slot] != 0)
        {
            slot = (slot + 1) & mask;
        }

        _slots[slot] = entry + 1;
    }

    private static int Hash(ReadOnlySpan<char> text, TextRun run, TextDirection direction) =>
        HashCode.Combine(string.GetHashCode(text), run.Font.Value, run.Size, direction, LanguageOf(run));

    // What a text is shaped in: its run's language, or the app's.
    private static uint LanguageOf(TextRun run) => run.Language != 0 ? run.Language : TextLanguage.App;
}
