using System.Numerics;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// The text layouts removed elements gave back, for new texts to take. A text longer than a label takes the one that
/// held it last, already shaped, so a page come back to isn't shaped again. Any other takes the smallest that holds it,
/// so a date isn't handed one that held "Folder" and grown while a larger one sits unused. They are found by a hash of
/// their text and by how long a text they hold, so finding one costs the same however many there are: a page of
/// thousands of texts takes the place of another with thousands of spares to look among.
/// </summary>
internal sealed class SpareTexts
{
    // Texts this short have a list for each length held, longer ones for each doubling of it.
    private const int ExactSizes = 128;
    private const int Doublings = 24;
    private const int BitsAWord = 64;

    // How many of the newest of a doubling are looked at for one that fits closely.
    private const int Looked = 32;

    // A text takes a spare that holds up to this many times what it needs, or what a usual label may be. A longer one
    // is left for a long text, most of all the one it held, which costs the most to shape again.
    private const int CloseTimes = 4;

    // Texts up to this long aren't found by what they held: the shaper keeps their glyphs, so shaping one again costs
    // little, and a short label would keep a layout with the room that a longer one needs.
    private const int UsualLabel = 32;

    private const int None = -1;

    private struct Spare
    {
        public TextLayout Layout;
        public uint Language;      // the app's as it was shaped: some fonts draw a language's own letters
        public int Hash;           // of its text
        public bool ByText;        // linked in _byText
        public int Size;           // the list of its size it is in
        public int Newer, Older;   // in that list
        public int Before, After;  // among those sharing a place in _byText; After also links the free ones
    }

    private Spare[] _spares = [];
    private int _used;
    private int _free = None;

    // The newest of each size, and a bit for each size with a spare in it.
    private readonly int[] _newest = new int[ExactSizes + Doublings];
    private readonly ulong[] _filled = new ulong[(ExactSizes + Doublings + BitsAWord - 1) / BitsAWord];

    // The first spare of each hash of a text; as many places as _spares has, a power of two.
    private int[] _byText = [];

    public SpareTexts() => _newest.AsSpan().Fill(None);

    public int Count { get; private set; }

    public void Add(TextLayout layout)
    {
        layout.ForgetPlaced();
        int index = _free;
        if (index != None)
        {
            _free = _spares[index].After;
        }
        else
        {
            if (_used == _spares.Length)
            {
                Resize(Math.Max(16, _spares.Length * 2));
            }

            index = _used++;
        }

        int size = SizeOf(layout.Capacity);
        int older = _newest[size];
        ref Spare spare = ref _spares[index];
        spare.Layout = layout;
        spare.Language = TextLanguage.App;
        spare.Size = size;
        spare.Newer = None;
        spare.Older = older;
        if (older != None)
        {
            _spares[older].Newer = index;
        }

        _newest[size] = index;
        _filled[size / BitsAWord] |= 1UL << (size % BitsAWord);
        spare.ByText = layout.IsShaped && layout.Text.Length > UsualLabel;
        if (spare.ByText)
        {
            spare.Hash = string.GetHashCode(layout.Text);
            LinkByText(index);
        }

        Count++;
    }

    /// <summary>
    /// The one that last held <paramref name="text"/> in <paramref name="style"/>, still shaped, or null when there is
    /// none or it's as short as a label.
    /// </summary>
    public TextLayout? TakeSame(ReadOnlySpan<char> text, in TextStyle style)
    {
        if (Count == 0 || text.Length <= UsualLabel)
        {
            return null;
        }

        int hash = string.GetHashCode(text);
        for (int index = _byText[hash & (_byText.Length - 1)]; index != None; index = _spares[index].After)
        {
            ref Spare spare = ref _spares[index];
            if (spare.Hash == hash
                && spare.Language == TextLanguage.App
                && spare.Layout.Style == style
                && spare.Layout.Text.SequenceEqual(text))
            {
                return Take(index);
            }
        }

        return null;
    }

    /// <summary>
    /// The smallest that holds a text of <paramref name="length"/>, or null when none does or those that do are far
    /// longer.
    /// </summary>
    public TextLayout? TakeFitting(int length)
    {
        int size = SizeOf(length);
        if (size >= ExactSizes)
        {
            // One doubling holds some that fit and some that don't.
            if (TakeClosest(size, length) is { } closest)
            {
                return closest;
            }

            size++;
        }

        int filled = FirstFilled(size);
        if (filled == None)
        {
            return null;
        }

        int newest = _newest[filled];
        bool close = _spares[newest].Layout.Capacity <= Math.Max(length, UsualLabel) * CloseTimes;
        return close ? Take(newest) : null;
    }

    /// <summary>
    /// One of the largest, for a text of <paramref name="length"/> that none of them holds to grow, or null when there
    /// are none.
    /// </summary>
    public TextLayout? TakeLargest(int length)
    {
        for (int word = _filled.Length - 1; word >= 0; word--)
        {
            if (_filled[word] != 0)
            {
                int largest = _newest[(word * BitsAWord) + BitOperations.Log2(_filled[word])];
                return _spares[largest].Layout.Capacity < length ? Take(largest) : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Lets go of all but <paramref name="kept"/>: the shortest, which cost the least to keep, and no more than
    /// <paramref name="ofEach"/> of a size, so that several sizes are left.
    /// </summary>
    public void Trim(int kept, int ofEach)
    {
        if (Count <= kept)
        {
            return;
        }

        var keep = new List<TextLayout>(kept);
        for (int size = FirstFilled(0); size != None && keep.Count < kept; size = FirstFilled(size + 1))
        {
            int index = _newest[size];
            for (int i = 0; i < ofEach && index != None && keep.Count < kept; i++)
            {
                keep.Add(_spares[index].Layout);
                index = _spares[index].Older;
            }
        }

        _spares = [];
        _byText = [];
        _used = Count = 0;
        _free = None;
        _newest.AsSpan().Fill(None);
        _filled.AsSpan().Clear();
        foreach (TextLayout layout in keep)
        {
            Add(layout);
        }
    }

    private static int SizeOf(int length)
    {
        if (length < ExactSizes)
        {
            return length;
        }

        int doubling = BitOperations.Log2((uint)length) - BitOperations.Log2(ExactSizes);
        return ExactSizes + Math.Min(doubling, Doublings - 1);
    }

    // The first size at or above this one with a spare in it, or None.
    private int FirstFilled(int size)
    {
        int word = size / BitsAWord;
        if (word >= _filled.Length)
        {
            return None;
        }

        ulong filled = _filled[word] & (ulong.MaxValue << (size % BitsAWord));
        while (filled == 0)
        {
            if (++word == _filled.Length)
            {
                return None;
            }

            filled = _filled[word];
        }

        return (word * BitsAWord) + BitOperations.TrailingZeroCount(filled);
    }

    private TextLayout? TakeClosest(int size, int length)
    {
        int best = None;
        int index = _newest[size];
        for (int looked = 0; looked < Looked && index != None; looked++)
        {
            int capacity = _spares[index].Layout.Capacity;
            if (capacity >= length && (best == None || capacity < _spares[best].Layout.Capacity))
            {
                best = index;
            }

            index = _spares[index].Older;
        }

        return best == None ? null : Take(best);
    }

    private TextLayout Take(int index)
    {
        ref Spare spare = ref _spares[index];
        if (spare.Newer != None)
        {
            _spares[spare.Newer].Older = spare.Older;
        }
        else
        {
            _newest[spare.Size] = spare.Older;
            if (spare.Older == None)
            {
                _filled[spare.Size / BitsAWord] &= ~(1UL << (spare.Size % BitsAWord));
            }
        }

        if (spare.Older != None)
        {
            _spares[spare.Older].Newer = spare.Newer;
        }

        if (spare.ByText)
        {
            UnlinkByText(ref spare);
        }

        TextLayout layout = spare.Layout;
        spare = default;
        spare.After = _free;
        _free = index;
        Count--;
        return layout;
    }

    private void LinkByText(int index)
    {
        ref Spare spare = ref _spares[index];
        ref int first = ref _byText[spare.Hash & (_byText.Length - 1)];
        spare.Before = None;
        spare.After = first;
        if (first != None)
        {
            _spares[first].Before = index;
        }

        first = index;
    }

    private void UnlinkByText(ref Spare spare)
    {
        if (spare.Before != None)
        {
            _spares[spare.Before].After = spare.After;
        }
        else
        {
            _byText[spare.Hash & (_byText.Length - 1)] = spare.After;
        }

        if (spare.After != None)
        {
            _spares[spare.After].Before = spare.Before;
        }
    }

    // Called with every place in _spares used, so those found by text are all linked again.
    private void Resize(int size)
    {
        Array.Resize(ref _spares, size);
        _byText = new int[size];
        _byText.AsSpan().Fill(None);
        for (int index = 0; index < _used; index++)
        {
            if (_spares[index].ByText)
            {
                LinkByText(index);
            }
        }
    }
}
