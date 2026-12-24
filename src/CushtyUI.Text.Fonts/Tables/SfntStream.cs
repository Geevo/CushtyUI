namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// FreeType's FT_Stream over a font in memory (ftstream.c, FreeType License), for the variation tables, which
/// FreeType reads through one and whose bounds are then the file's, not the table's: a seek may go to the file's
/// end and no further, a read needs its bytes before the end, and a frame needs to start before the end even when
/// it is empty. A position is a whole-file offset.
/// </summary>
internal ref struct SfntStream(ReadOnlySpan<byte> file, long position)
{
    private readonly ReadOnlySpan<byte> _file = file;

    /// <summary>Where the next read starts.</summary>
    public long Position = position;

    /// <summary>Whether a frame of <paramref name="count"/> bytes may start at <paramref name="at"/>.</summary>
    public static bool FrameFits(long length, long at, long count)
    {
        return at >= 0 && count >= 0 && at < length && length - at >= count;
    }

    /// <summary>FT_Stream_Seek: any position up to the file's end.</summary>
    public bool Seek(long at)
    {
        if (at < 0 || at > _file.Length)
        {
            return false;
        }

        Position = at;
        return true;
    }

    /// <summary>FT_Stream_Skip.</summary>
    public bool Skip(long distance) => distance >= 0 && Seek(Position + distance);

    /// <summary>FT_READ_BYTE.</summary>
    public bool ReadByte(out byte value)
    {
        value = 0;
        if (Position < 0 || Position >= _file.Length)
        {
            return false;
        }

        value = _file[(int)Position];
        Position++;
        return true;
    }

    /// <summary>FT_READ_USHORT.</summary>
    public bool ReadUInt16(out ushort value)
    {
        value = 0;
        if (Position < 0 || Position + 1 >= _file.Length)
        {
            return false;
        }

        value = BigEndian.UInt16(_file, (int)Position);
        Position += 2;
        return true;
    }

    /// <summary>FT_READ_ULONG.</summary>
    public bool ReadUInt32(out uint value)
    {
        value = 0;
        if (Position < 0 || Position + 3 >= _file.Length)
        {
            return false;
        }

        value = BigEndian.UInt32(_file, (int)Position);
        Position += 4;
        return true;
    }

    /// <summary>FT_Stream_EnterFrame: the next <paramref name="count"/> bytes, read by the frame's reads.</summary>
    public bool EnterFrame(long count, out SfntFrame frame)
    {
        frame = default;
        if (!FrameFits(_file.Length, Position, count))
        {
            return false;
        }

        frame = new SfntFrame(_file, Position, Position + count);
        Position += count;
        return true;
    }
}

/// <summary>
/// A frame FreeType has entered, read as its FT_GET_ macros read one: a value that runs past the frame's end reads
/// as 0 and leaves the cursor where it is. <see cref="Seek"/> is ttgxvar.c's own FT_Stream_SeekSet, which puts a
/// cursor asked past the end at the end.
/// </summary>
internal ref struct SfntFrame(ReadOnlySpan<byte> file, long cursor, long limit)
{
    private readonly ReadOnlySpan<byte> _file = file;

    /// <summary>The whole-file offset of the next byte.</summary>
    public long Cursor = cursor;

    /// <summary>The whole-file offset just past the frame.</summary>
    public readonly long Limit = limit;

    /// <summary>How many bytes are left from the cursor to the frame's end.</summary>
    public readonly long Left => Limit - Cursor;

    public void Seek(long at)
    {
        Cursor = at < Limit ? at : Limit;
    }

    public byte GetByte()
    {
        if (Cursor >= Limit)
        {
            return 0;
        }

        return _file[(int)Cursor++];
    }

    public ushort GetUInt16()
    {
        if (Cursor + 1 >= Limit)
        {
            return 0;
        }

        ushort value = BigEndian.UInt16(_file, (int)Cursor);
        Cursor += 2;
        return value;
    }

    public short GetInt16() => unchecked((short)GetUInt16());

    public uint GetUInt32()
    {
        if (Cursor + 3 >= Limit)
        {
            return 0;
        }

        uint value = BigEndian.UInt32(_file, (int)Cursor);
        Cursor += 4;
        return value;
    }

    public int GetInt32() => unchecked((int)GetUInt32());

    /// <summary>FT_NEXT_BYTE, for bytes the caller has checked are in the frame.</summary>
    public byte NextByte() => _file[(int)Cursor++];

    /// <summary>FT_NEXT_USHORT, likewise.</summary>
    public ushort NextUInt16()
    {
        ushort value = BigEndian.UInt16(_file, (int)Cursor);
        Cursor += 2;
        return value;
    }

    /// <summary>FT_NEXT_SHORT, likewise.</summary>
    public short NextInt16() => unchecked((short)NextUInt16());
}
