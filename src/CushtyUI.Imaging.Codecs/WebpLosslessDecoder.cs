using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CushtyUI.Imaging.Codecs;

/// <summary>
/// WebP's lossless format (VP8L), from its specification: prefix-coded ARGB with backward references and a
/// colour cache, behind up to four transforms (a spatial predictor, a colour transform, subtract-green and a
/// palette). It is exact: every decoder gives the same pixels. A lossy WebP's alpha plane is one of these too.
/// </summary>
internal ref struct WebpLosslessDecoder
{
    private const byte Signature = 0x2F;
    private const int HeaderLength = 5;

    private const int LiteralCodes = 256;
    private const int LengthCodes = 24;
    private const int DistanceCodes = 40;
    private const int MaxCacheBits = 11;

    // The five prefix codes of a group: green with lengths and cache entries, red, blue, alpha, distance.
    private const int CodesInAGroup = 5;
    private const int Green = 0;
    private const int Red = 1;
    private const int Blue = 2;
    private const int Alpha = 3;
    private const int Distance = 4;

    private const int PredictorTransform = 0;
    private const int ColourTransform = 1;
    private const int SubtractGreenTransform = 2;
    private const int PaletteTransform = 3;

    private const int MaxCodeLength = 15;
    private const int TableBits = 8;
    private const int TableSize = 1 << TableBits;
    private const int TableMask = TableSize - 1;

    // The order a code's own lengths are sent in.
    private static ReadOnlySpan<byte> CodeLengthOrder =>
        [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    // The 120 shortest distances as places near the pixel: the row offset in the high four bits, eight less the
    // column offset in the low four.
    private static ReadOnlySpan<byte> NearbyPlaces =>
    [
        0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1a, 0x26, 0x2a, 0x38, 0x05, 0x37, 0x39, 0x15, 0x1b,
        0x36, 0x3a, 0x25, 0x2b, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1c, 0x35, 0x3b, 0x46, 0x4a, 0x24, 0x2c, 0x58, 0x45,
        0x4b, 0x34, 0x3c, 0x03, 0x57, 0x59, 0x13, 0x1d, 0x56, 0x5a, 0x23, 0x2d, 0x44, 0x4c, 0x55, 0x5b, 0x33, 0x3d,
        0x68, 0x02, 0x67, 0x69, 0x12, 0x1e, 0x66, 0x6a, 0x22, 0x2e, 0x54, 0x5c, 0x43, 0x4d, 0x65, 0x6b, 0x32, 0x3e,
        0x78, 0x01, 0x77, 0x79, 0x53, 0x5d, 0x11, 0x1f, 0x64, 0x6c, 0x42, 0x4e, 0x76, 0x7a, 0x21, 0x2f, 0x75, 0x7b,
        0x31, 0x3f, 0x63, 0x6d, 0x52, 0x5e, 0x00, 0x74, 0x7c, 0x41, 0x4f, 0x10, 0x20, 0x62, 0x6e, 0x30, 0x73, 0x7d,
        0x51, 0x5f, 0x40, 0x72, 0x7e, 0x61, 0x6f, 0x50, 0x71, 0x7f, 0x60, 0x70,
    ];

    // Pooled prefix code storage so decoding a lossless image allocates nothing on the managed heap once warm.
    private sealed class CodeArena
    {
        // Each code's place in the tables.
        public int[] Codes = new int[64];
        public ushort[] Tables = new ushort[64 * TableSize * 2];
        public uint[] Cache = new uint[1 << MaxCacheBits];
        public int CodeCount;
        public int TablesUsed;

        public void Reset()
        {
            CodeCount = 0;
            TablesUsed = 0;
        }

        public void EnsureCodes(int needed)
        {
            if (Codes.Length < needed)
            {
                Array.Resize(ref Codes, Math.Max(needed, Codes.Length * 2));
            }
        }

        public void EnsureTables(int needed)
        {
            if (Tables.Length < needed)
            {
                Array.Resize(ref Tables, Math.Max(needed, Tables.Length * 2));
            }
        }
    }

    [ThreadStatic]
    private static CodeArena? s_arena;

    private readonly ReadOnlySpan<byte> _data;
    private readonly CodeArena _arena;
    private int _position;
    private ulong _bits;
    private int _bitCount;

    // How many of the bits held are zeros from past the data's end.
    private int _padding;

    private WebpLosslessDecoder(ReadOnlySpan<byte> data, CodeArena arena)
    {
        _data = data;
        _arena = arena;
    }

    /// <summary>The size and whether alpha is used, from the five bytes a VP8L chunk starts with.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> data, out int width, out int height, out bool hasAlpha)
    {
        (width, height, hasAlpha) = (0, 0, false);
        if (data.Length < HeaderLength || data[0] != Signature)
        {
            return false;
        }

        uint packed = (uint)(data[1] | (data[2] << 8) | (data[3] << 16) | (data[4] << 24));
        width = (int)(packed & 0x3FFF) + 1;
        height = (int)((packed >> 14) & 0x3FFF) + 1;
        hasAlpha = ((packed >> 28) & 1) != 0;
        int version = (int)(packed >> 29);
        return version == 0;
    }

    /// <summary>Decodes a VP8L chunk into RGBA bytes, opaque when the header says alpha isn't used.</summary>
    public static byte[] DecodeRgba(ReadOnlySpan<byte> data, long maxPixels, out int width, out int height)
    {
        if (!TryReadHeader(data, out width, out height, out bool hasAlpha))
        {
            throw new InvalidDataException("Not a lossless WebP image.");
        }

        ImageCodec.CheckSize(width, height, maxPixels);
        CodeArena arena = s_arena ??= new CodeArena();
        arena.Reset();
        var decoder = new WebpLosslessDecoder(data[HeaderLength..], arena);
        byte[] rgba = new byte[width * height * 4];
        decoder.ReadImage(width, height, mainImage: true, rgba, opaque: !hasAlpha);
        return rgba;
    }

    /// <summary>
    /// Decodes a headerless VP8L image (a lossy WebP's alpha plane) into a rented <see cref="uint"/> array
    /// (caller must return it to <see cref="ArrayPool{T}.Shared"/>).
    /// </summary>
    public static uint[] DecodeHeaderlessRented(ReadOnlySpan<byte> data, int width, int height)
    {
        CodeArena arena = s_arena ??= new CodeArena();
        arena.Reset();
        var decoder = new WebpLosslessDecoder(data, arena);
        return decoder.ReadImage(width, height, mainImage: true);
    }

    // Bits, least significant first -----------------------------------------------------------------

    private uint ReadBits(int count)
    {
        if (count == 0)
        {
            return 0;
        }

        uint value = PeekBits(count);
        SkipBits(count);
        return value;
    }

    private uint PeekBits(int count)
    {
        if (_bitCount < count)
        {
            Refill(count);
        }

        return (uint)(_bits & ((1UL << count) - 1));
    }

    private void Refill(int count)
    {
        if (_padding == 0 && _position <= _data.Length - 8)
        {
            _bits |= BinaryPrimitives.ReadUInt64LittleEndian(_data.Slice(_position, sizeof(ulong))) << _bitCount;
            int bytes = (63 - _bitCount) >> 3;
            _position += bytes;
            _bitCount += bytes << 3;
            return;
        }

        while (_bitCount < count)
        {
            if (_position < _data.Length)
            {
                _bits |= (ulong)_data[_position++] << _bitCount;
            }
            else
            {
                _padding += 8;
            }

            _bitCount += 8;
        }
    }

    private void SkipBits(int count)
    {
        if (count > _bitCount - _padding)
        {
            throw new InvalidDataException("The WebP image is cut short.");
        }

        _bits >>= count;
        _bitCount -= count;
    }

    // Images ---------------------------------------------------------------------------------------

    private struct Transform
    {
        public int Kind;
        public int Bits;

        // The image's width as this transform leaves it.
        public int Width;
        public uint[]? Data;
        public int DataLength;
    }

    private static int Subsampled(int size, int bits)
    {
        return (size + (1 << bits) - 1) >> bits;
    }

    // An image stream: the main one has transforms and may give each block of pixels its own group of codes; a
    // transform's or a group map's image has neither. Returns a rented uint[] buffer.
    private uint[] ReadImage(int width, int height, bool mainImage)
    {
        return ReadImage(width, height, mainImage, default, opaque: false)!;
    }

    // With room for RGBA, the pixels go there as the last transform is undone, and nothing is returned.
    private uint[]? ReadImage(int width, int height, bool mainImage, Span<byte> rgba, bool opaque)
    {
        Span<Transform> transforms = [default, default, default, default];
        int transformCount = 0;
        uint[]? groupMap = null;
        int groupMapLength = 0;
        uint[]? pixels = null;
        bool returned = false;
        try
        {
            int seen = 0;
            int codedWidth = width;
            while (mainImage && ReadBits(1) == 1)
            {
                int kind = (int)ReadBits(2);
                if ((seen & (1 << kind)) != 0)
                {
                    throw new InvalidDataException("The WebP image uses a transform twice.");
                }

                seen |= 1 << kind;
                var transform = new Transform { Kind = kind, Width = codedWidth };
                switch (kind)
                {
                    case PredictorTransform:
                    case ColourTransform:
                        transform.Bits = (int)ReadBits(3) + 2;
                        int subWidth = Subsampled(codedWidth, transform.Bits);
                        int subHeight = Subsampled(height, transform.Bits);
                        transform.Data = ReadImage(subWidth, subHeight, mainImage: false);
                        transform.DataLength = subWidth * subHeight;
                        break;

                    case PaletteTransform:
                        {
                            int colours = (int)ReadBits(8) + 1;
                            transform.Bits = colours switch
                            {
                                > 16 => 0,
                                > 4 => 1,
                                > 2 => 2,
                                _ => 3,
                            };
                            uint[] sent = ReadImage(colours, 1, mainImage: false);
                            try
                            {
                                transform.Data = ExpandPalette(sent, colours, transform.Bits, out transform.DataLength);
                            }
                            finally
                            {
                                ArrayPool<uint>.Shared.Return(sent);
                            }

                            codedWidth = Subsampled(codedWidth, transform.Bits);
                            break;
                        }
                }

                transforms[transformCount++] = transform;
            }

            int cacheBits = 0;
            if (ReadBits(1) == 1)
            {
                cacheBits = (int)ReadBits(4);
                if (cacheBits is < 1 or > MaxCacheBits)
                {
                    throw new InvalidDataException("The WebP image's colour cache is of a size there isn't.");
                }
            }

            // The map of which group of codes each block of pixels uses.
            int groupBits = 0;
            int groupMapWidth = 0;
            int groupCount = 1;
            if (mainImage && ReadBits(1) == 1)
            {
                groupBits = (int)ReadBits(3) + 2;
                groupMapWidth = Subsampled(codedWidth, groupBits);
                int groupMapHeight = Subsampled(height, groupBits);
                groupMap = ReadImage(groupMapWidth, groupMapHeight, mainImage: false);
                groupMapLength = groupMapWidth * groupMapHeight;
                for (int index = 0; index < groupMapLength; index++)
                {
                    groupMap[index] = (groupMap[index] >> 8) & 0xFFFF;
                    groupCount = Math.Max(groupCount, (int)groupMap[index] + 1);
                }
            }

            int codeStart = _arena.CodeCount;
            int neededCodes = codeStart + (groupCount * CodesInAGroup);
            _arena.EnsureCodes(neededCodes);
            _arena.CodeCount = neededCodes;

            int cacheSize = cacheBits > 0 ? 1 << cacheBits : 0;
            Span<byte> lengths = stackalloc byte[LiteralCodes + LengthCodes + (1 << MaxCacheBits)];
            for (int group = 0; group < groupCount; group++)
            {
                for (int code = 0; code < CodesInAGroup; code++)
                {
                    int alphabet = code switch
                    {
                        Green => LiteralCodes + LengthCodes + cacheSize,
                        Distance => DistanceCodes,
                        _ => LiteralCodes,
                    };
                    _arena.Codes[codeStart + (group * CodesInAGroup) + code] = ReadPrefixCode(lengths[..alphabet]);
                }
            }

            if (!rgba.IsEmpty && (seen & (1 << PaletteTransform)) == 0)
            {
                // No palette: a pixel is as big coded as in RGBA, so the image is decoded in the RGBA bytes
                // themselves, its transforms undone there and its channels put in order in place.
                Span<uint> inPixels = MemoryMarshal.Cast<byte, uint>(rgba)[..(width * height)];
                ReadPixels(inPixels, width, codeStart, groupMap, groupMapLength, groupBits, groupMapWidth, cacheBits);
                for (int index = transformCount - 1; index >= 0; index--)
                {
                    UndoInPlace(transforms[index], inPixels, height);
                }

                BmpDecoder.ReadBgra32(
                    rgba, rgba, width, height, width * 4, topDown: true, forceOpaque: opaque, alphaIfUsed: false);
                return null;
            }

            pixels = ReadPixels(
                codedWidth, height, codeStart, groupMap, groupMapLength, groupBits, groupMapWidth, cacheBits);
            for (int index = transformCount - 1; index >= 0; index--)
            {
                if (index == 0 && !rgba.IsEmpty && transforms[0].Kind == PaletteTransform)
                {
                    ExpandPaletteToRgba(transforms[0], pixels, height, rgba, opaque);
                    return null;
                }

                pixels = Undo(transforms[index], pixels, height);
            }

            if (!rgba.IsEmpty)
            {
                BmpDecoder.ReadBgra32(
                    MemoryMarshal.AsBytes(pixels.AsSpan(0, width * height)), rgba, width, height, width * 4,
                    topDown: true, forceOpaque: opaque, alphaIfUsed: false);
                return null;
            }

            returned = true;
            return pixels;
        }
        finally
        {
            if (!returned && pixels != null)
            {
                ArrayPool<uint>.Shared.Return(pixels);
            }

            if (groupMap != null)
            {
                ArrayPool<uint>.Shared.Return(groupMap);
            }

            for (int index = 0; index < transformCount; index++)
            {
                if (transforms[index].Data != null)
                {
                    ArrayPool<uint>.Shared.Return(transforms[index].Data!);
                }
            }
        }
    }

    private uint[] ReadPixels(
        int width, int height, int codeStart, uint[]? groupMap, int groupMapLength, int groupBits,
        int groupMapWidth, int cacheBits)
    {
        int total = checked(width * height);
        uint[] pixels = ArrayPool<uint>.Shared.Rent(total);
        try
        {
            ReadPixels(
                pixels.AsSpan(0, total), width, codeStart, groupMap, groupMapLength, groupBits, groupMapWidth,
                cacheBits);
            return pixels;
        }
        catch
        {
            ArrayPool<uint>.Shared.Return(pixels);
            throw;
        }
    }

    private void ReadPixels(
        Span<uint> decoded, int width, int codeStart, uint[]? groupMap, int groupMapLength, int groupBits,
        int groupMapWidth, int cacheBits)
    {
        int total = decoded.Length;
        Span<uint> cache = _arena.Cache.AsSpan(0, cacheBits > 0 ? 1 << cacheBits : 0);
        cache.Clear();
        var colours = new ColourCache(cache, 32 - cacheBits);
        if (groupMapLength == 0)
        {
            ReadRun(decoded, 0, total, codeStart, width, ref colours);
            return;
        }

        // A run of pixels to each block's end in its row, with the block's group of codes. A copy can take a
        // run past its end, and the next run starts where it stopped.
        int groupMask = (1 << groupBits) - 1;
        int position = 0;
        int x = 0;
        int y = 0;
        while (position < total)
        {
            int group = codeStart
                + ((int)groupMap![((y >> groupBits) * groupMapWidth) + (x >> groupBits)] * CodesInAGroup);
            int end = Math.Min(total, position + Math.Min(width, (x | groupMask) + 1) - x);
            int next = ReadRun(decoded, position, end, group, width, ref colours);
            x += next - position;
            position = next;
            while (x >= width)
            {
                x -= width;
                y++;
            }
        }
    }

    // The colour cache takes in every pixel in order, but only needs those before one read from it: they go in
    // then, from the first not yet in.
    private ref struct ColourCache(Span<uint> colours, int shift)
    {
        public readonly Span<uint> Colours = colours;
        public readonly int Shift = shift;
        public int Filled;

        public void Fill(ReadOnlySpan<uint> pixels, int position)
        {
            Span<uint> colours = Colours;
            int shift = Shift;
            foreach (uint pixel in pixels[Filled..position])
            {
                colours[(int)((pixel * 0x1E35A7BD) >> shift)] = pixel;
            }

            Filled = position;
        }
    }

    // Pixels with one group's codes from position until end or past it, if a copy goes past; returns where it
    // stopped.
    private int ReadRun(Span<uint> pixels, int position, int end, int group, int width, ref ColourCache cache)
    {
        int[] codes = _arena.Codes;
        ushort[] tables = _arena.Tables;
        int greenCode = codes[group + Green];
        int redCode = codes[group + Red];
        int blueCode = codes[group + Blue];
        int alphaCode = codes[group + Alpha];
        int distanceCode = codes[group + Distance];

        // Bits kept in locals while 16 bytes are left ahead, enough for the two refills a pixel can take.
        ReadOnlySpan<byte> data = _data;
        int fastLimit = data.Length - (2 * sizeof(ulong));
        if (_padding == 0 && _position <= fastLimit)
        {
            ulong bits = _bits;
            int bitCount = _bitCount;
            int dataPos = _position;
            while (position < end && dataPos <= fastLimit)
            {
                // Enough for green and a length's extra bits.
                if (bitCount < 48)
                {
                    bits |= BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(dataPos, sizeof(ulong))) << bitCount;
                    int read = (63 - bitCount) >> 3;
                    dataPos += read;
                    bitCount += read << 3;
                }

                int entry = ReadEntry(tables, greenCode, bits);
                bits >>= entry & 0xF;
                bitCount -= entry & 0xF;
                int symbol = entry >> 4;
                if (symbol < LiteralCodes)
                {
                    // Enough for red, blue and alpha.
                    if (bitCount < 3 * MaxCodeLength)
                    {
                        bits |= BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(dataPos, sizeof(ulong)))
                            << bitCount;
                        int read = (63 - bitCount) >> 3;
                        dataPos += read;
                        bitCount += read << 3;
                    }

                    entry = ReadEntry(tables, redCode, bits);
                    bits >>= entry & 0xF;
                    bitCount -= entry & 0xF;
                    uint red = (uint)(entry >> 4);
                    entry = ReadEntry(tables, blueCode, bits);
                    bits >>= entry & 0xF;
                    bitCount -= entry & 0xF;
                    uint blue = (uint)(entry >> 4);
                    entry = ReadEntry(tables, alphaCode, bits);
                    bits >>= entry & 0xF;
                    bitCount -= entry & 0xF;
                    uint alpha = (uint)(entry >> 4);
                    pixels[position++] = (alpha << 24) | (red << 16) | ((uint)symbol << 8) | blue;
                }
                else if (symbol < LiteralCodes + LengthCodes)
                {
                    int lengthCode = symbol - LiteralCodes;
                    int length = lengthCode + 1;
                    if (lengthCode >= 4)
                    {
                        int extraBits = (lengthCode - 2) >> 1;
                        int offset = (2 + (lengthCode & 1)) << extraBits;
                        length = offset + (int)(bits & ((1UL << extraBits) - 1)) + 1;
                        bits >>= extraBits;
                        bitCount -= extraBits;
                    }

                    // Enough for the distance and its extra bits.
                    if (bitCount < 33)
                    {
                        bits |= BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(dataPos, sizeof(ulong)))
                            << bitCount;
                        int read = (63 - bitCount) >> 3;
                        dataPos += read;
                        bitCount += read << 3;
                    }

                    entry = ReadEntry(tables, distanceCode, bits);
                    bits >>= entry & 0xF;
                    bitCount -= entry & 0xF;
                    int distanceSymbol = entry >> 4;
                    int code = distanceSymbol + 1;
                    if (distanceSymbol >= 4)
                    {
                        int extraBits = (distanceSymbol - 2) >> 1;
                        int offset = (2 + (distanceSymbol & 1)) << extraBits;
                        code = offset + (int)(bits & ((1UL << extraBits) - 1)) + 1;
                        bits >>= extraBits;
                        bitCount -= extraBits;
                    }

                    CopyMatch(pixels, position, PlaneDistance(code, width), length);
                    position += length;
                }
                else
                {
                    ReadFromCache(pixels, position, symbol, ref cache);
                    position++;
                }
            }

            _bits = bits;
            _bitCount = bitCount;
            _position = dataPos;
        }

        // The last bytes, with their end checked at each read.
        while (position < end)
        {
            int symbol = DecodeSymbol(greenCode);
            if (symbol < LiteralCodes)
            {
                uint red = (uint)DecodeSymbol(redCode);
                uint blue = (uint)DecodeSymbol(blueCode);
                uint alpha = (uint)DecodeSymbol(alphaCode);
                pixels[position++] = (alpha << 24) | (red << 16) | ((uint)symbol << 8) | blue;
            }
            else if (symbol < LiteralCodes + LengthCodes)
            {
                int length = ReadExtended(symbol - LiteralCodes);
                int distance = PlaneDistance(ReadExtended(DecodeSymbol(distanceCode)), width);
                CopyMatch(pixels, position, distance, length);
                position += length;
            }
            else
            {
                ReadFromCache(pixels, position, symbol, ref cache);
                position++;
            }
        }

        return position;
    }

    private static void ReadFromCache(Span<uint> pixels, int position, int symbol, ref ColourCache cache)
    {
        int index = symbol - LiteralCodes - LengthCodes;
        if (index >= cache.Colours.Length)
        {
            throw new InvalidDataException("The WebP image uses a colour cache it hasn't.");
        }

        cache.Fill(pixels, position);
        pixels[position] = cache.Colours[index];
    }

    // Copies length pixels from distance back. Closer than its length, the copy repeats what it has copied.
    private static void CopyMatch(Span<uint> pixels, int position, int distance, int length)
    {
        if (distance > position || length > pixels.Length - position)
        {
            throw new InvalidDataException("The WebP image copies from outside itself.");
        }

        if (distance == 1)
        {
            pixels.Slice(position, length).Fill(pixels[position - 1]);
            return;
        }

        // Each step copies from what is already there to after it, the stretch doubling as it goes.
        int copied = 0;
        int start = position - distance;
        while (copied < length)
        {
            int step = Math.Min(copied + distance, length - copied);
            pixels.Slice(start, step).CopyTo(pixels.Slice(position + copied, step));
            copied += step;
        }
    }

    // A length or distance from its code: the first four as they are, the rest a base and some more bits.
    private int ReadExtended(int code)
    {
        if (code < 4)
        {
            return code + 1;
        }

        int extraBits = (code - 2) >> 1;
        int offset = (2 + (code & 1)) << extraBits;
        return offset + (int)ReadBits(extraBits) + 1;
    }

    // A distance code as a distance back in pixels: the first 120 stand for places near the pixel.
    private static int PlaneDistance(int code, int width)
    {
        if (code > NearbyPlaces.Length)
        {
            return code - NearbyPlaces.Length;
        }

        int place = NearbyPlaces[code - 1];
        int distance = ((place >> 4) * width) + 8 - (place & 0x0F);
        return Math.Max(1, distance);
    }

    // Prefix codes ---------------------------------------------------------------------------------

    private int ReadPrefixCode(scoped Span<byte> lengths)
    {
        lengths.Clear();
        if (ReadBits(1) == 1)
        {
            // A simple code: one or two symbols given outright.
            // A symbol past the alphabet's end, which eight bits can name in the smaller alphabets, is no symbol.
            bool two = ReadBits(1) == 1;
            int first = (int)ReadBits(ReadBits(1) == 0 ? 1 : 8);
            if (first < lengths.Length)
            {
                lengths[first] = 1;
            }

            int second = two ? (int)ReadBits(8) : first;
            if (second < lengths.Length)
            {
                lengths[second] = 1;
            }

            return BuildPrefixCode(lengths);
        }

        Span<byte> lengthCodeLengths = stackalloc byte[CodeLengthOrder.Length];
        lengthCodeLengths.Clear();
        int sent = (int)ReadBits(4) + 4;
        for (int index = 0; index < sent; index++)
        {
            lengthCodeLengths[CodeLengthOrder[index]] = (byte)ReadBits(3);
        }

        int lengthCode = BuildPrefixCode(lengthCodeLengths);
        int limit = lengths.Length;
        if (ReadBits(1) == 1)
        {
            int limitBits = 2 + (2 * (int)ReadBits(3));
            limit = 2 + (int)ReadBits(limitBits);
            if (limit > lengths.Length)
            {
                throw new InvalidDataException("The WebP image states more code lengths than there are symbols.");
            }
        }

        const int RepeatPrevious = 16;
        const int RepeatZeroShort = 17;
        byte previous = 8;
        int symbol = 0;
        while (symbol < lengths.Length && limit-- > 0)
        {
            int code = DecodeSymbol(lengthCode);
            if (code < RepeatPrevious)
            {
                lengths[symbol++] = (byte)code;
                if (code != 0)
                {
                    previous = (byte)code;
                }

                continue;
            }

            int repeat = code switch
            {
                RepeatPrevious => 3 + (int)ReadBits(2),
                RepeatZeroShort => 3 + (int)ReadBits(3),
                _ => 11 + (int)ReadBits(7),
            };
            if (symbol + repeat > lengths.Length)
            {
                throw new InvalidDataException("The WebP image gives more code lengths than there are symbols.");
            }

            lengths.Slice(symbol, repeat).Fill(code == RepeatPrevious ? previous : (byte)0);
            symbol += repeat;
        }

        return BuildPrefixCode(lengths);
    }

    // A canonical prefix code, its bits least significant first, as a table its next eight bits look up. An entry
    // holds the symbol above its length in the low four bits; a code longer than eight bits has an entry that
    // holds where its own table is, past the first, above eight more than the bits that table looks up. A code of
    // one symbol takes no bits at all. Returns where the table starts, or for one symbol, the symbol's complement.
    private readonly int BuildPrefixCode(ReadOnlySpan<byte> lengths)
    {
        Span<int> counts = stackalloc int[MaxCodeLength + 1];
        counts.Clear();
        int used = 0;
        int last = 0;
        int longest = 0;
        for (int symbol = 0; symbol < lengths.Length; symbol++)
        {
            byte length = lengths[symbol];
            if (length > MaxCodeLength)
            {
                throw new InvalidDataException("The WebP image has a code longer than there can be.");
            }

            if (length != 0)
            {
                counts[length]++;
                used++;
                last = symbol;
                longest = Math.Max(longest, length);
            }
        }

        if (used == 1)
        {
            return ~last;
        }

        // The lengths must use up the code space exactly. The codes in order of length, then of symbol, and the
        // first code of each length.
        Span<int> offsets = stackalloc int[MaxCodeLength + 2];
        Span<int> nextCode = stackalloc int[MaxCodeLength + 2];
        offsets.Clear();
        int space = 1;
        int code = 0;
        for (int length = 1; length <= MaxCodeLength; length++)
        {
            space = (space << 1) - counts[length];
            offsets[length + 1] = offsets[length] + counts[length];
            code = (code + counts[length - 1]) << 1;
            nextCode[length] = code;
        }

        if (used == 0 || space != 0)
        {
            throw new InvalidDataException("The WebP image has a prefix code that isn't whole.");
        }

        Span<ushort> sorted = stackalloc ushort[used];
        for (int symbol = 0; symbol < lengths.Length; symbol++)
        {
            if (lengths[symbol] != 0)
            {
                sorted[offsets[lengths[symbol]]++] = (ushort)symbol;
            }
        }

        int start = _arena.TablesUsed;
        _arena.EnsureTables(start + TableSize);
        ushort[] tables = _arena.Tables;
        int end = TableSize;
        int openRoot = -1;
        int subStart = 0;
        int subBits = 0;
        foreach (ushort symbol in sorted)
        {
            int length = lengths[symbol];
            int assigned = nextCode[length]++;
            int reversed = 0;
            for (int bit = 0; bit < length; bit++)
            {
                reversed |= ((assigned >> bit) & 1) << (length - 1 - bit);
            }

            var entry = (ushort)((symbol << 4) | length);
            if (length <= TableBits)
            {
                for (int index = reversed; index < TableSize; index += 1 << length)
                {
                    tables[start + index] = entry;
                }

                counts[length]--;
                continue;
            }

            // Codes that share their first eight bits come one after another, and share a table big enough for
            // all of them: as many more bits as the longest needs, worked out from how many of each length are
            // left.
            int root = reversed & TableMask;
            if (root != openRoot)
            {
                openRoot = root;
                subBits = length - TableBits;
                int left = 1 << subBits;
                while (subBits + TableBits < longest)
                {
                    left -= counts[subBits + TableBits];
                    if (left <= 0)
                    {
                        break;
                    }

                    subBits++;
                    left <<= 1;
                }

                subStart = end;
                end += 1 << subBits;
                if (subStart >= 1 << 12)
                {
                    throw new InvalidDataException("The WebP image has a prefix code too big to look up.");
                }

                _arena.EnsureTables(start + end);
                tables = _arena.Tables;
                tables[start + root] = (ushort)((subStart << 4) | (TableBits + subBits));
            }

            for (int index = reversed >> TableBits; index < 1 << subBits; index += 1 << (length - TableBits))
            {
                tables[start + subStart + index] = entry;
            }

            counts[length]--;
        }

        _arena.TablesUsed = start + end;
        return start;
    }

    // The table entry the next bits stand for in the code whose table starts at start.
    private static int ReadEntry(ushort[] tables, int start, ulong bits)
    {
        if (start < 0)
        {
            return ~start << 4;
        }

        int entry = tables[start + ((int)bits & TableMask)];
        int length = entry & 0xF;
        if (length > TableBits)
        {
            int index = (int)(bits >> TableBits) & ((1 << (length - TableBits)) - 1);
            entry = tables[start + (entry >> 4) + index];
        }

        return entry;
    }

    private int DecodeSymbol(int code)
    {
        int entry = ReadEntry(_arena.Tables, code, PeekBits(MaxCodeLength));
        SkipBits(entry & 0xF);
        return entry >> 4;
    }

    // Transforms -----------------------------------------------------------------------------------

    // A palette's colours are sent each as its difference from the one before. Indices past its end, in the
    // space its bit width leaves, are transparent black.
    private static uint[] ExpandPalette(uint[] sent, int sentLength, int bits, out int paletteLength)
    {
        paletteLength = 1 << (8 >> bits);
        uint[] palette = ArrayPool<uint>.Shared.Rent(paletteLength);
        palette.AsSpan(0, paletteLength).Clear();
        uint colour = 0;
        int limit = Math.Min(sentLength, paletteLength);
        for (int index = 0; index < limit; index++)
        {
            colour = AddPixels(sent[index], colour);
            palette[index] = colour;
        }

        return palette;
    }

    private static uint[] Undo(Transform transform, uint[] pixels, int height)
    {
        if (transform.Kind != PaletteTransform)
        {
            UndoInPlace(transform, pixels.AsSpan(0, transform.Width * height), height);
            return pixels;
        }

        uint[] expanded = UndoPalette(transform, pixels, height);
        ArrayPool<uint>.Shared.Return(pixels);
        return expanded;
    }

    // A transform other than the palette, which leaves each pixel where it is.
    private static void UndoInPlace(Transform transform, Span<uint> pixels, int height)
    {
        switch (transform.Kind)
        {
            case PredictorTransform:
                UndoPredictor(transform, pixels, height);
                break;

            case ColourTransform:
                UndoColourTransform(transform, pixels, height);
                break;

            default:
                UndoSubtractGreen(pixels);
                break;
        }
    }

    private static void UndoSubtractGreen(Span<uint> px)
    {
        int index = 0;
        if (Ssse3.IsSupported)
        {
            // In little-endian uint ARGB (B, G, R, A), byte 1 is green; add it to byte 0 (B) and byte 2 (R).
            Vector128<byte> shuffle = Vector128.Create(
                1, 0x80, 1, 0x80, 5, 0x80, 5, 0x80, 9, 0x80, 9, 0x80, 13, 0x80, 13, 0x80);
            Span<Vector128<byte>> vectors = MemoryMarshal.Cast<uint, Vector128<byte>>(px);
            for (int vector = 0; vector < vectors.Length; vector++)
            {
                Vector128<byte> cur = vectors[vector];
                vectors[vector] = Sse2.Add(cur, Ssse3.Shuffle(cur, shuffle));
            }

            index = vectors.Length * Vector128<uint>.Count;
        }

        for (; index < px.Length; index++)
        {
            uint pixel = px[index];
            uint green = (pixel >> 8) & 0xFF;
            uint redAndBlue = ((pixel & 0x00FF00FF) + ((green << 16) | green)) & 0x00FF00FF;
            px[index] = (pixel & 0xFF00FF00) | redAndBlue;
        }
    }

    // Each pixel was sent as its difference from a prediction made from the pixels to its left and above, by
    // one of fourteen rules chosen block by block.
    private static void UndoPredictor(Transform transform, Span<uint> pixels, int height)
    {
        const uint OpaqueBlack = 0xFF000000;
        int width = transform.Width;
        int bits = transform.Bits;
        int blockSize = 1 << bits;
        int blocksAcross = Subsampled(width, bits);
        uint[] data = transform.Data!;
        Span<uint> px = pixels[..(width * height)];

        // The first row: the first pixel from opaque black, the rest from the pixel to the left.
        px[0] = AddPixels(px[0], OpaqueBlack);
        for (int x = 1; x < width; x++)
        {
            px[x] = AddPixels(px[x], px[x - 1]);
        }

        for (int y = 1; y < height; y++)
        {
            int row = y * width;
            px[row] = AddPixels(px[row], px[row - width]);
            int blockRow = (y >> bits) * blocksAcross;
            // Blocks side by side with the same rule are undone as one.
            int x = 1;
            while (x < width)
            {
                int block = x >> bits;
                int mode = (int)(data[blockRow + block] >> 8) & 0xF;
                block++;
                while (block < blocksAcross && ((int)(data[blockRow + block] >> 8) & 0xF) == mode)
                {
                    block++;
                }

                int end = Math.Min(width, block * blockSize);
                UndoPredictorSpan(px, row, width, x, end, mode);
                x = end;
            }
        }
    }

    // One block's pixels of one row, from startX (at least 1) to endX. Each mode's loop carries the pixel to the
    // left and the one above that from step to step, so it reads only the pixel above and the one being undone.
    private static void UndoPredictorSpan(Span<uint> px, int row, int width, int startX, int endX, int mode)
    {
        const uint OpaqueBlack = 0xFF000000;
        int count = endX - startX;
        Span<uint> current = px.Slice(row + startX, count);

        // From the pixel above and to the left of the first to the one above and to the right of the last. The
        // last pixel of a row takes the first of its own row as its top right, which is where this ends then.
        ReadOnlySpan<uint> above = px.Slice(row - width + startX - 1, count + 2);
        uint left = px[row + startX - 1];
        uint topLeft = above[0];
        switch (mode)
        {
            case 1:
                AddLeft(current, left);
                break;

            case 2:
                AddPrediction(current, above.Slice(1, count));
                break;

            case 3:
                AddPrediction(current, above.Slice(2, count));
                break;

            case 4:
                AddPrediction(current, above[..count]);
                break;

            case 5:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    uint pred = Average(Average(left, above[i + 2]), top);
                    left = AddPixels(current[i], pred);
                    current[i] = left;
                }

                break;

            case 6:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    left = AddPixels(current[i], Average(left, topLeft));
                    current[i] = left;
                    topLeft = top;
                }

                break;

            case 7:
                for (int i = 0; i < current.Length; i++)
                {
                    left = AddPixels(current[i], Average(left, above[i + 1]));
                    current[i] = left;
                }

                break;

            case 8:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    current[i] = AddPixels(current[i], Average(topLeft, top));
                    topLeft = top;
                }

                break;

            case 9:
                for (int i = 0; i < current.Length; i++)
                {
                    current[i] = AddPixels(current[i], Average(above[i + 1], above[i + 2]));
                }

                break;

            case 10:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    uint pred = Average(Average(left, topLeft), Average(top, above[i + 2]));
                    left = AddPixels(current[i], pred);
                    current[i] = left;
                    topLeft = top;
                }

                break;

            case 11 when Sse2.IsSupported:
                AddSelected(current, above, left);
                break;

            case 11:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    left = AddPixels(current[i], Select(top, left, topLeft));
                    current[i] = left;
                    topLeft = top;
                }

                break;

            case 12 when Sse2.IsSupported:
                AddClamped(current, above, left);
                break;

            case 12:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    left = AddPixels(current[i], ClampedAddSubtract(left, top, topLeft));
                    current[i] = left;
                    topLeft = top;
                }

                break;

            case 13:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    left = AddPixels(current[i], ClampedAddSubtractHalf(Average(left, top), topLeft));
                    current[i] = left;
                    topLeft = top;
                }

                break;

            default:
                // Mode 0, and the two numbers past the last mode, which predict the same.
                for (int i = 0; i < current.Length; i++)
                {
                    current[i] = AddPixels(current[i], OpaqueBlack);
                }

                break;
        }
    }

    // Adds the pixel to the left to each, four a step: each vector's own sums across it, then the last pixel
    // before it added to all four.
    private static void AddLeft(Span<uint> current, uint left)
    {
        int start = 0;
        if (Sse2.IsSupported)
        {
            var carried = Vector128.Create(left).AsByte();
            Span<Vector128<byte>> vectors = MemoryMarshal.Cast<uint, Vector128<byte>>(current);
            for (int vector = 0; vector < vectors.Length; vector++)
            {
                Vector128<byte> sums = vectors[vector];
                sums += Sse2.ShiftLeftLogical128BitLane(sums, sizeof(uint));
                sums += Sse2.ShiftLeftLogical128BitLane(sums, 2 * sizeof(uint));
                sums += carried;
                vectors[vector] = sums;
                carried = Sse2.Shuffle(sums.AsUInt32(), 0xFF).AsByte();
            }

            start = vectors.Length * Vector128<uint>.Count;
            left = carried.AsUInt32().ToScalar();
        }

        for (int i = start; i < current.Length; i++)
        {
            left = AddPixels(current[i], left);
            current[i] = left;
        }
    }

    // Select (mode 11) with the pixel to the left kept in a vector from step to step, as each depends on the last.
    private static void AddSelected(Span<uint> current, ReadOnlySpan<uint> above, uint left)
    {
        var carried = Vector128.CreateScalar(left).AsByte();
        for (int i = 0; i < current.Length; i++)
        {
            var topLeft = Vector128.CreateScalar(above[i]).AsByte();
            var top = Vector128.CreateScalar(above[i + 1]).AsByte();
            Vector128<int> towardsLeft = Sse2.SumAbsoluteDifferences(top, topLeft).AsInt32();
            Vector128<int> towardsTop = Sse2.SumAbsoluteDifferences(carried, topLeft).AsInt32();
            Vector128<byte> pickLeft = Sse2.CompareGreaterThan(towardsTop, towardsLeft).AsByte();
            Vector128<byte> predicted = (carried & pickLeft) | Vector128.AndNot(top, pickLeft);
            carried = Vector128.CreateScalar(current[i]).AsByte() + predicted;
            current[i] = carried.AsUInt32().ToScalar();
        }
    }

    // Left + above - above left, clamped (mode 12), the pixel to the left kept in a vector from step to step.
    private static void AddClamped(Span<uint> current, ReadOnlySpan<uint> above, uint left)
    {
        Vector128<byte> zero = Vector128<byte>.Zero;
        var carried = Vector128.CreateScalar(left).AsByte();
        for (int i = 0; i < current.Length; i++)
        {
            Vector128<short> topLeft = Sse2.UnpackLow(Vector128.CreateScalar(above[i]).AsByte(), zero).AsInt16();
            Vector128<short> top = Sse2.UnpackLow(Vector128.CreateScalar(above[i + 1]).AsByte(), zero).AsInt16();
            Vector128<short> sum = Sse2.UnpackLow(carried, zero).AsInt16() + (top - topLeft);
            carried = Vector128.CreateScalar(current[i]).AsByte() + Sse2.PackUnsignedSaturate(sum, sum);
            current[i] = carried.AsUInt32().ToScalar();
        }
    }

    // Adds a prediction from the row above to each pixel, four a step through spans of vectors, then the rest.
    // The predictions are all from before these pixels, so no step reads what another writes.
    private static void AddPrediction(Span<uint> current, ReadOnlySpan<uint> prediction)
    {
        prediction = prediction[..current.Length];
        Span<Vector128<byte>> currentVectors = MemoryMarshal.Cast<uint, Vector128<byte>>(current);
        ReadOnlySpan<Vector128<byte>> predictionVectors = MemoryMarshal.Cast<uint, Vector128<byte>>(prediction);
        for (int vector = 0; vector < currentVectors.Length; vector++)
        {
            currentVectors[vector] += predictionVectors[vector];
        }

        for (int i = currentVectors.Length * Vector128<uint>.Count; i < current.Length; i++)
        {
            current[i] = AddPixels(current[i], prediction[i]);
        }
    }

    // Each channel added on its own, wrapping at 256.
    private static uint AddPixels(uint first, uint second)
    {
        uint alphaAndGreen = (first & 0xFF00FF00) + (second & 0xFF00FF00);
        uint redAndBlue = (first & 0x00FF00FF) + (second & 0x00FF00FF);
        return (alphaAndGreen & 0xFF00FF00) | (redAndBlue & 0x00FF00FF);
    }

    private static uint Average(uint first, uint second)
    {
        return (((first ^ second) & 0xFEFEFEFE) >> 1) + (first & second);
    }

    // Whichever of the pixel above and the one to the left is nearer to left + above - above-left.
    private static uint Select(uint top, uint left, uint topLeft)
    {
        if (Sse2.IsSupported)
        {
            Vector128<byte> corner = Vector128.CreateScalar(topLeft).AsByte();
            ulong sumLeft = Sse2.SumAbsoluteDifferences(Vector128.CreateScalar(left).AsByte(), corner).ToScalar();
            ulong sumTop = Sse2.SumAbsoluteDifferences(Vector128.CreateScalar(top).AsByte(), corner).ToScalar();
            return sumLeft <= sumTop ? top : left;
        }

        int towardsTop = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int topChannel = (int)(top >> shift) & 0xFF;
            int leftChannel = (int)(left >> shift) & 0xFF;
            int cornerChannel = (int)(topLeft >> shift) & 0xFF;
            towardsTop += Math.Abs(leftChannel - cornerChannel) - Math.Abs(topChannel - cornerChannel);
        }

        return towardsTop <= 0 ? top : left;
    }

    private static uint ClampedAddSubtract(uint left, uint top, uint topLeft)
    {
        if (Sse2.IsSupported)
        {
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<short> leftLanes = Sse2.UnpackLow(Vector128.CreateScalar(left).AsByte(), zero).AsInt16();
            Vector128<short> topLanes = Sse2.UnpackLow(Vector128.CreateScalar(top).AsByte(), zero).AsInt16();
            Vector128<short> cornerLanes = Sse2.UnpackLow(Vector128.CreateScalar(topLeft).AsByte(), zero).AsInt16();
            Vector128<short> sum = Sse2.Subtract(Sse2.Add(leftLanes, topLanes), cornerLanes);
            return Sse2.PackUnsignedSaturate(sum, Vector128<short>.Zero).AsUInt32().ToScalar();
        }

        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int value = ((int)(left >> shift) & 0xFF) + ((int)(top >> shift) & 0xFF) - ((int)(topLeft >> shift) & 0xFF);
            result |= (uint)Math.Clamp(value, 0, 255) << shift;
        }

        return result;
    }

    private static uint ClampedAddSubtractHalf(uint average, uint topLeft)
    {
        if (Sse2.IsSupported)
        {
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<short> averageLanes = Sse2.UnpackLow(Vector128.CreateScalar(average).AsByte(), zero).AsInt16();
            Vector128<short> cornerLanes = Sse2.UnpackLow(Vector128.CreateScalar(topLeft).AsByte(), zero).AsInt16();
            Vector128<short> diff = Sse2.Subtract(averageLanes, cornerLanes);
            Vector128<short> half = Sse2.ShiftRightArithmetic(
                Sse2.Add(diff, Sse2.ShiftRightLogical(diff.AsUInt16(), 15).AsInt16()), 1);
            return Sse2.PackUnsignedSaturate(Sse2.Add(averageLanes, half), Vector128<short>.Zero).AsUInt32().ToScalar();
        }

        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int channel = (int)(average >> shift) & 0xFF;
            int corner = (int)(topLeft >> shift) & 0xFF;
            result |= (uint)Math.Clamp(channel + ((channel - corner) / 2), 0, 255) << shift;
        }

        return result;
    }

    // Red had a multiple of green taken from it, and blue multiples of green and of red, block by block.
    private static void UndoColourTransform(Transform transform, Span<uint> pixels, int height)
    {
        int width = transform.Width;
        int bits = transform.Bits;
        int blockSize = 1 << bits;
        int blocksAcross = Subsampled(width, bits);
        Span<uint> px = pixels[..(width * height)];
        uint[] data = transform.Data!;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            int blockRow = (y >> bits) * blocksAcross;
            int x = 0;
            while (x < width)
            {
                // Blocks side by side with the same multipliers are undone as one.
                int block = x >> bits;
                uint multipliers = data[blockRow + block];
                block++;
                while (block < blocksAcross && data[blockRow + block] == multipliers)
                {
                    block++;
                }

                int end = Math.Min(width, block * blockSize);
                if ((multipliers & 0x00FFFFFFu) != 0)
                {
                    UndoColourTransformRun(px.Slice(row + x, end - x), multipliers);
                }

                x = end;
            }
        }
    }

    private static void UndoColourTransformRun(Span<uint> run, uint multipliers)
    {
        sbyte greenToRed = (sbyte)multipliers;
        sbyte greenToBlue = (sbyte)(multipliers >> 8);
        sbyte redToBlue = (sbyte)(multipliers >> 16);
        int index = 0;
        if (Sse2.IsSupported)
        {
            // In 16-bit halves of each pixel, (green << 8) times (multiplier << 3) keeps the high 16 bits of the
            // product: (green * multiplier) >> 5, signed. Green is in the high byte of both halves, the low one
            // with blue's multiplier and the high one with red's; then the new red in the high byte of the low half.
            var greenMultipliers = Vector128.Create(
                ((uint)(ushort)(greenToRed * 8) << 16) | (ushort)(greenToBlue * 8)).AsInt16();
            var redMultiplier = Vector128.Create((uint)(ushort)(redToBlue * 8)).AsInt16();
            Vector128<uint> greenByte = Vector128.Create(0x0000FF00u);
            Vector128<uint> redByte = Vector128.Create(0x00FF0000u);
            Vector128<uint> redAndBlueBytes = Vector128.Create(0x00FF00FFu);
            Vector128<uint> blueByte = Vector128.Create(0x000000FFu);
            for (; index <= run.Length - Vector128<uint>.Count; index += Vector128<uint>.Count)
            {
                Span<uint> four = run.Slice(index, Vector128<uint>.Count);
                var pixels = Vector128.Create<uint>(four);
                Vector128<uint> green = pixels & greenByte;
                Vector128<short> greens = (green | (green << 16)).AsInt16();
                Vector128<uint> greenTerms = Sse2.MultiplyHigh(greens, greenMultipliers).AsUInt32();
                pixels = (pixels.AsByte() + (greenTerms & redAndBlueBytes).AsByte()).AsUInt32();
                Vector128<short> reds = ((pixels & redByte) >> 8).AsInt16();
                Vector128<uint> redTerms = Sse2.MultiplyHigh(reds, redMultiplier).AsUInt32();
                pixels = (pixels.AsByte() + (redTerms & blueByte).AsByte()).AsUInt32();
                pixels.CopyTo(four);
            }
        }

        for (; index < run.Length; index++)
        {
            uint pixel = run[index];
            sbyte green = (sbyte)(pixel >> 8);
            int red = (int)(pixel >> 16) & 0xFF;
            int blue = (int)pixel & 0xFF;
            red = (red + ((greenToRed * green) >> 5)) & 0xFF;
            blue = (blue + ((greenToBlue * green) >> 5) + ((redToBlue * (sbyte)red) >> 5)) & 0xFF;
            run[index] = (pixel & 0xFF00FF00) | ((uint)red << 16) | (uint)blue;
        }
    }

    // The palette's colours as RGBA, then the indices expanded straight into the image's bytes.
    private static void ExpandPaletteToRgba(
        Transform transform, uint[] pixels, int height, Span<byte> rgba, bool opaque)
    {
        Span<uint> palette = stackalloc uint[256];
        ReadOnlySpan<uint> argb = transform.Data.AsSpan(0, transform.DataLength);
        uint alpha = opaque ? 0xFF000000u : 0;
        for (int index = 0; index < argb.Length; index++)
        {
            uint colour = argb[index];
            palette[index] = (colour & 0xFF00FF00u) | ((colour >> 16) & 0xFF) | ((colour & 0xFF) << 16) | alpha;
        }

        ExpandIndices(transform, pixels, height, palette[..argb.Length], MemoryMarshal.Cast<byte, uint>(rgba));
    }

    private static uint[] UndoPalette(Transform transform, uint[] pixels, int height)
    {
        int width = transform.Width;
        uint[] expanded = ArrayPool<uint>.Shared.Rent(checked(width * height));
        ExpandIndices(transform, pixels, height, transform.Data.AsSpan(0, transform.DataLength), expanded);
        return expanded;
    }

    // Each pixel's green is an index into the palette; with few colours several indices share a pixel, and a
    // table of what each of the 256 values of green stands for gives them all at once.
    private static void ExpandIndices(
        Transform transform, uint[] pixels, int height, ReadOnlySpan<uint> palette, Span<uint> expanded)
    {
        int width = transform.Width;
        int bits = transform.Bits;
        int packedWidth = Subsampled(width, bits);
        int bitsAnIndex = 8 >> bits;
        int perPixel = 1 << bits;
        uint mask = (1u << bitsAnIndex) - 1;
        Span<uint> table = stackalloc uint[256 * 8];
        bool tabled = bits > 0 && packedWidth * height > 256;
        if (tabled)
        {
            for (int packed = 0; packed < 256; packed++)
            {
                for (int index = 0; index < perPixel; index++)
                {
                    table[(packed * perPixel) + index] = palette[(int)((packed >> (index * bitsAnIndex)) & mask)];
                }
            }
        }

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> source = pixels.AsSpan(y * packedWidth, packedWidth);
            Span<uint> destination = expanded.Slice(y * width, width);
            int x = 0;
            if (tabled)
            {
                int whole = width >> bits;
                switch (bits)
                {
                    case 1:
                        ExpandTwo(source[..whole], table, destination);
                        break;

                    case 2:
                        ExpandFour(source[..whole], table, destination);
                        break;

                    default:
                        ExpandEight(source[..whole], table, destination);
                        break;
                }

                x = whole << bits;
            }

            for (; x < destination.Length; x++)
            {
                uint packed = (source[x >> bits] >> 8) & 0xFF;
                uint index = (packed >> ((x & (perPixel - 1)) * bitsAnIndex)) & mask;
                destination[x] = palette[(int)index];
            }
        }
    }

    private static void ExpandTwo(ReadOnlySpan<uint> source, ReadOnlySpan<uint> table, Span<uint> destination)
    {
        ReadOnlySpan<ulong> pairs = MemoryMarshal.Cast<uint, ulong>(table);
        Span<ulong> to = MemoryMarshal.Cast<uint, ulong>(destination)[..source.Length];
        for (int index = 0; index < to.Length; index++)
        {
            to[index] = pairs[(int)(source[index] >> 8) & 0xFF];
        }
    }

    private static void ExpandFour(ReadOnlySpan<uint> source, ReadOnlySpan<uint> table, Span<uint> destination)
    {
        ReadOnlySpan<Vector128<uint>> fours = MemoryMarshal.Cast<uint, Vector128<uint>>(table);
        Span<Vector128<uint>> to = MemoryMarshal.Cast<uint, Vector128<uint>>(destination)[..source.Length];
        for (int index = 0; index < to.Length; index++)
        {
            to[index] = fours[(int)(source[index] >> 8) & 0xFF];
        }
    }

    private static void ExpandEight(ReadOnlySpan<uint> source, ReadOnlySpan<uint> table, Span<uint> destination)
    {
        ReadOnlySpan<Vector128<uint>> fours = MemoryMarshal.Cast<uint, Vector128<uint>>(table);
        Span<Vector128<uint>> to = MemoryMarshal.Cast<uint, Vector128<uint>>(destination)[..(source.Length * 2)];
        for (int index = 0; index < source.Length; index++)
        {
            int packed = (int)(source[index] >> 8) & 0xFF;
            to[2 * index] = fours[2 * packed];
            to[(2 * index) + 1] = fours[(2 * packed) + 1];
        }
    }
}
