namespace CushtyUI.Text.Fonts;

/// <summary>
/// The checks HarfBuzz's sanitizer makes of an AAT table before it reads it, hb_sanitize_context_t (Follows HarfBuzz
/// 14.1.0's src/hb-sanitize.hh, Old MIT License): every range in the part of the table being checked, and the
/// operations it may spend, 64 a byte, so that a table built to loop runs out. Positions are offsets into the table,
/// kept wide so that an offset added past the end is still past it.
/// </summary>
internal ref struct AatSanitizer
{
    private const long MaxOperationsFactor = 64;
    private const int MaxOperationsMinimum = 16384;
    private const int MaxOperationsMaximum = 0x3FFFFFFF;

    /// <summary>Starts checking all of <paramref name="table"/>, start_processing.</summary>
    public AatSanitizer(ReadOnlySpan<byte> table, int glyphCount)
    {
        Data = table;
        GlyphCount = glyphCount;
        Start = 0;
        End = table.Length;
        long operations = table.Length * MaxOperationsFactor;
        MaxOperations = (int)Math.Clamp(operations, MaxOperationsMinimum, MaxOperationsMaximum);
    }

    public ReadOnlySpan<byte> Data { get; }

    public int GlyphCount { get; }

    /// <summary>Where the part being checked starts, which set_object narrows to one subtable.</summary>
    public long Start { get; set; }

    /// <summary>Where the part being checked ends.</summary>
    public long End { get; set; }

    public int MaxOperations { get; private set; }

    /// <summary>check_point: the position is in the part, its end included.</summary>
    public readonly bool CheckPoint(long position)
    {
        return position >= Start && position - Start <= End - Start;
    }

    /// <summary>check_struct on a 64-bit build: the struct's end is in the part, at no cost in operations.</summary>
    public readonly bool CheckStruct(long position, int size) => CheckPoint(position) && CheckPoint(position + size);

    /// <summary>check_range: <paramref name="length"/> bytes from the position fit, and the operations last.</summary>
    public bool CheckRange(long position, long length)
    {
        if (!CheckPoint(position) || length < 0 || End - position < length)
        {
            return false;
        }

        MaxOperations -= (int)length;
        return MaxOperations > 0;
    }

    /// <summary>check_array: <paramref name="count"/> records of <paramref name="size"/> bytes.</summary>
    public bool CheckArray(long position, uint count, uint size)
    {
        ulong length = (ulong)count * size;
        return length <= uint.MaxValue && CheckRange(position, (long)length);
    }

    /// <summary>check_array with two counts, each product kept to 32 bits.</summary>
    public bool CheckArray(long position, uint size, uint first, uint second)
    {
        ulong part = (ulong)size * first;
        if (part > uint.MaxValue)
        {
            return false;
        }

        ulong length = part * second;
        return length <= uint.MaxValue && CheckRange(position, (long)length);
    }

    /// <summary>Spends operations as a state table's sweep does, false once they run out.</summary>
    public bool Spend(long count)
    {
        MaxOperations -= (int)count;
        return MaxOperations > 0;
    }

    /// <summary>set_object: the part narrows to a subtable of <paramref name="length"/> bytes, or empties.</summary>
    public void SetObject(long position, long length, long tableEnd)
    {
        Start = 0;
        End = tableEnd;
        if (position < Start || End <= position)
        {
            Start = 0;
            End = -1;
            return;
        }

        Start = position;
        End = position + Math.Min(End - position, length);
    }

    /// <summary>reset_object: the whole table again.</summary>
    public void ResetObject(long tableEnd)
    {
        Start = 0;
        End = tableEnd;
    }

    public readonly uint U16(long position) => position is >= 0 and <= int.MaxValue
        ? OpenType.U16(Data, (int)position)
        : 0u;

    public readonly uint U32(long position) => position is >= 0 and <= int.MaxValue
        ? OpenType.U32(Data, (int)position)
        : 0u;
}

/// <summary>
/// The range checks HarfBuzz makes while applying an AAT table, of the data its offsets reach that sanitizing left
/// to run time: the whole table, or one kerx subtable.
/// </summary>
internal readonly struct AatRange(long start, long end)
{
    public long Start { get; } = start;

    public long End { get; } = end;

    /// <summary>Whether <paramref name="length"/> bytes at the position lie in the range.</summary>
    public bool Contains(long position, long length)
    {
        return position >= Start && position <= End && End - position >= length;
    }
}
