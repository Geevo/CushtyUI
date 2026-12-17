using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace GpuCs.Imaging.Codecs;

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
        public PrefixCode[] Codes = new PrefixCode[64];
        public ushort[] Fast = new ushort[64 * TableSize];
        public ushort[] Counts = new ushort[64 * (MaxCodeLength + 1)];
        public ushort[] Ordered = new ushort[64 * 256];
        public int CodeCount;
        public int FastUsed;
        public int CountsUsed;
        public int OrderedUsed;

        public void Reset()
        {
            CodeCount = 0;
            FastUsed = 0;
            CountsUsed = 0;
            OrderedUsed = 0;
        }

        public void EnsureCodes(int needed)
        {
            if (Codes.Length < needed)
            {
                Array.Resize(ref Codes, Math.Max(needed, Codes.Length * 2));
            }
        }

        public int AllocFast()
        {
            int offset = FastUsed;
            int needed = offset + TableSize;
            if (Fast.Length < needed)
            {
                Array.Resize(ref Fast, Math.Max(needed, Fast.Length * 2));
            }

            Fast.AsSpan(offset, TableSize).Clear();
            FastUsed = needed;
            return offset;
        }

        public int AllocCounts()
        {
            int offset = CountsUsed;
            int needed = offset + MaxCodeLength + 1;
            if (Counts.Length < needed)
            {
                Array.Resize(ref Counts, Math.Max(needed, Counts.Length * 2));
            }

            Counts.AsSpan(offset, MaxCodeLength + 1).Clear();
            CountsUsed = needed;
            return offset;
        }

        public int AllocOrdered(int count)
        {
            int offset = OrderedUsed;
            int needed = offset + count;
            if (Ordered.Length < needed)
            {
                Array.Resize(ref Ordered, Math.Max(needed, Ordered.Length * 2));
            }

            OrderedUsed = needed;
            return offset;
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

    /// <summary>
    /// Decodes a VP8L chunk into a rented <see cref="uint"/> array of ARGB pixels (caller must return it to
    /// <see cref="ArrayPool{T}.Shared"/>).
    /// </summary>
    public static uint[] DecodeRented(
        ReadOnlySpan<byte> data, long maxPixels, out int width, out int height, out bool hasAlpha)
    {
        if (!TryReadHeader(data, out width, out height, out hasAlpha))
        {
            throw new InvalidDataException("Not a lossless WebP image.");
        }

        ImageCodec.CheckSize(width, height, maxPixels);
        CodeArena arena = s_arena ??= new CodeArena();
        arena.Reset();
        var decoder = new WebpLosslessDecoder(data[HeaderLength..], arena);
        return decoder.ReadImage(width, height, mainImage: true);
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

            pixels = ReadPixels(
                codedWidth, height, codeStart, groupMap, groupMapLength, groupBits, groupMapWidth, cacheBits);
            for (int index = transformCount - 1; index >= 0; index--)
            {
                pixels = Undo(transforms[index], pixels, height);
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
            int cacheSize = cacheBits > 0 ? 1 << cacheBits : 0;
            Span<uint> cache = cacheBits > 0 ? stackalloc uint[cacheSize] : default;
            cache.Clear();
            int cacheShift = 32 - cacheBits;
            PrefixCode[] codes = _arena.Codes;
            ushort[] fastTables = _arena.Fast;
            ushort[] countsTables = _arena.Counts;
            ushort[] orderedTables = _arena.Ordered;
            ReadOnlySpan<byte> data = _data;
            int fastLimit = _data.Length - 8;
            int group = codeStart;
            int groupMask = groupMapLength > 0 ? (1 << groupBits) - 1 : 0;
            int nextGroupChange = groupMapLength > 0 ? Math.Min(width, 1 << groupBits) : int.MaxValue;
            int position = 0;
            int x = 0;
            int y = 0;
            if (groupMapLength > 0)
            {
                group = codeStart + ((int)groupMap![0] * CodesInAGroup);
            }

            // Fast path: keep bit state in locals while at least 8 input bytes remain ahead.
            if (_padding == 0 && _position <= fastLimit)
            {
                ulong bits = _bits;
                int bitCount = _bitCount;
                int dataPos = _position;

                while (position < total && dataPos <= fastLimit)
                {
                    if (x >= nextGroupChange)
                    {
                        group = codeStart
                            + ((int)groupMap![((y >> groupBits) * groupMapWidth) + (x >> groupBits)] * CodesInAGroup);
                        nextGroupChange = (x | groupMask) + 1;
                    }

                    if (bitCount < 48)
                    {
                        ulong next = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(dataPos, sizeof(ulong)));
                        bits |= next << bitCount;
                        int read = (63 - bitCount) >> 3;
                        dataPos += read;
                        bitCount += read << 3;
                    }

                    ref PrefixCode greenCode = ref codes[group + Green];
                    int symbol;
                    if (greenCode.OnlySymbol >= 0)
                    {
                        symbol = greenCode.OnlySymbol;
                    }
                    else
                    {
                        int entry = fastTables[greenCode.FastOffset + ((int)bits & TableMask)];
                        if (entry != 0)
                        {
                            int len = entry & 0xF;
                            bits >>= len;
                            bitCount -= len;
                            symbol = entry >> 4;
                        }
                        else
                        {
                            symbol = greenCode.DecodeSlow((uint)bits, countsTables, orderedTables, out int len);
                            bits >>= len;
                            bitCount -= len;
                        }
                    }

                    if (symbol < LiteralCodes)
                    {
                        if (bitCount < 45 && dataPos <= fastLimit)
                        {
                            ulong next = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(dataPos, sizeof(ulong)));
                            bits |= next << bitCount;
                            int read = (63 - bitCount) >> 3;
                            dataPos += read;
                            bitCount += read << 3;
                        }

                        if (bitCount < 45)
                        {
                            // Sync back and finish this literal on the tail path.
                            _bits = bits;
                            _bitCount = bitCount;
                            _position = dataPos;
                            uint rTail = (uint)codes[group + Red].Decode(
                                ref this, fastTables, countsTables, orderedTables);
                            uint bTail = (uint)codes[group + Blue].Decode(
                                ref this, fastTables, countsTables, orderedTables);
                            uint aTail = (uint)codes[group + Alpha].Decode(
                                ref this, fastTables, countsTables, orderedTables);
                            uint pxTail = (aTail << 24) | (rTail << 16) | ((uint)symbol << 8) | bTail;
                            pixels[position++] = pxTail;
                            if (cacheBits > 0)
                            {
                                cache[(int)((pxTail * 0x1E35A7BD) >> cacheShift)] = pxTail;
                            }

                            x++;
                            bits = _bits;
                            bitCount = _bitCount;
                            dataPos = _position;
                            if (x >= width)
                            {
                                while (x >= width)
                                {
                                    x -= width;
                                    y++;
                                }

                                if (groupMapLength > 0 && position < total)
                                {
                                    group = codeStart
                                        + ((int)groupMap![((y >> groupBits) * groupMapWidth) + (x >> groupBits)]
                                            * CodesInAGroup);
                                    nextGroupChange = (x | groupMask) + 1;
                                }
                            }

                            break;
                        }

                        ref PrefixCode redCode = ref codes[group + Red];
                        uint red;
                        if (redCode.OnlySymbol >= 0)
                        {
                            red = (uint)redCode.OnlySymbol;
                        }
                        else
                        {
                            int entry = fastTables[redCode.FastOffset + ((int)bits & TableMask)];
                            if (entry != 0)
                            {
                                int len = entry & 0xF;
                                bits >>= len;
                                bitCount -= len;
                                red = (uint)(entry >> 4);
                            }
                            else
                            {
                                red = (uint)redCode.DecodeSlow((uint)bits, countsTables, orderedTables, out int len);
                                bits >>= len;
                                bitCount -= len;
                            }
                        }

                        ref PrefixCode blueCode = ref codes[group + Blue];
                        uint blue;
                        if (blueCode.OnlySymbol >= 0)
                        {
                            blue = (uint)blueCode.OnlySymbol;
                        }
                        else
                        {
                            int entry = fastTables[blueCode.FastOffset + ((int)bits & TableMask)];
                            if (entry != 0)
                            {
                                int len = entry & 0xF;
                                bits >>= len;
                                bitCount -= len;
                                blue = (uint)(entry >> 4);
                            }
                            else
                            {
                                blue = (uint)blueCode.DecodeSlow((uint)bits, countsTables, orderedTables, out int len);
                                bits >>= len;
                                bitCount -= len;
                            }
                        }

                        ref PrefixCode alphaCode = ref codes[group + Alpha];
                        uint alpha;
                        if (alphaCode.OnlySymbol >= 0)
                        {
                            alpha = (uint)alphaCode.OnlySymbol;
                        }
                        else
                        {
                            int entry = fastTables[alphaCode.FastOffset + ((int)bits & TableMask)];
                            if (entry != 0)
                            {
                                int len = entry & 0xF;
                                bits >>= len;
                                bitCount -= len;
                                alpha = (uint)(entry >> 4);
                            }
                            else
                            {
                                alpha = (uint)alphaCode.DecodeSlow(
                                    (uint)bits, countsTables, orderedTables, out int len);
                                bits >>= len;
                                bitCount -= len;
                            }
                        }

                        uint pixel = (alpha << 24) | (red << 16) | ((uint)symbol << 8) | blue;
                        pixels[position++] = pixel;
                        if (cacheBits > 0)
                        {
                            cache[(int)((pixel * 0x1E35A7BD) >> cacheShift)] = pixel;
                        }

                        x++;
                    }
                    else if (symbol < LiteralCodes + LengthCodes)
                    {
                        int lenCode = symbol - LiteralCodes;
                        int length;
                        if (lenCode < 4)
                        {
                            length = lenCode + 1;
                        }
                        else
                        {
                            int extraBits = (lenCode - 2) >> 1;
                            int offset = (2 + (lenCode & 1)) << extraBits;
                            length = offset + (int)(bits & ((1UL << extraBits) - 1)) + 1;
                            bits >>= extraBits;
                            bitCount -= extraBits;
                        }

                        if (bitCount < 35 && dataPos <= fastLimit)
                        {
                            ulong next = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(dataPos, sizeof(ulong)));
                            bits |= next << bitCount;
                            int read = (63 - bitCount) >> 3;
                            dataPos += read;
                            bitCount += read << 3;
                        }

                        int distCode;
                        if (bitCount < 35)
                        {
                            _bits = bits;
                            _bitCount = bitCount;
                            _position = dataPos;
                            distCode = codes[group + Distance].Decode(
                                ref this, fastTables, countsTables, orderedTables);
                            int distTail = PlaneDistance(ReadExtended(distCode), width);
                            bits = _bits;
                            bitCount = _bitCount;
                            dataPos = _position;
                            if (distTail > position || length > total - position)
                            {
                                throw new InvalidDataException("The WebP image copies from outside itself.");
                            }

                            CopyLosslessMatch(pixels, position, distTail, length, cache, cacheBits, cacheShift);
                            position += length;
                            x += length;
                            if (x >= width)
                            {
                                while (x >= width)
                                {
                                    x -= width;
                                    y++;
                                }

                                if (groupMapLength > 0 && position < total)
                                {
                                    group = codeStart
                                        + ((int)groupMap![((y >> groupBits) * groupMapWidth) + (x >> groupBits)]
                                            * CodesInAGroup);
                                    nextGroupChange = (x | groupMask) + 1;
                                }
                            }

                            break;
                        }

                        ref PrefixCode distPrefix = ref codes[group + Distance];
                        if (distPrefix.OnlySymbol >= 0)
                        {
                            distCode = distPrefix.OnlySymbol;
                        }
                        else
                        {
                            int entry = fastTables[distPrefix.FastOffset + ((int)bits & TableMask)];
                            if (entry != 0)
                            {
                                int len = entry & 0xF;
                                bits >>= len;
                                bitCount -= len;
                                distCode = entry >> 4;
                            }
                            else
                            {
                                distCode = distPrefix.DecodeSlow((uint)bits, countsTables, orderedTables, out int len);
                                bits >>= len;
                                bitCount -= len;
                            }
                        }

                        int rawDist;
                        if (distCode < 4)
                        {
                            rawDist = distCode + 1;
                        }
                        else
                        {
                            int extraBits = (distCode - 2) >> 1;
                            int offset = (2 + (distCode & 1)) << extraBits;
                            rawDist = offset + (int)(bits & ((1UL << extraBits) - 1)) + 1;
                            bits >>= extraBits;
                            bitCount -= extraBits;
                        }

                        int distance = PlaneDistance(rawDist, width);
                        if (distance > position || length > total - position)
                        {
                            throw new InvalidDataException("The WebP image copies from outside itself.");
                        }

                        CopyLosslessMatch(pixels, position, distance, length, cache, cacheBits, cacheShift);
                        position += length;
                        x += length;
                    }
                    else
                    {
                        int index = symbol - LiteralCodes - LengthCodes;
                        if (index >= cacheSize)
                        {
                            throw new InvalidDataException("The WebP image uses a colour cache it hasn't.");
                        }

                        pixels[position++] = cache[index];
                        x++;
                    }

                    if (x >= width)
                    {
                        while (x >= width)
                        {
                            x -= width;
                            y++;
                        }

                        if (groupMapLength > 0 && position < total)
                        {
                            group = codeStart
                                + ((int)groupMap![((y >> groupBits) * groupMapWidth) + (x >> groupBits)]
                                    * CodesInAGroup);
                            nextGroupChange = (x | groupMask) + 1;
                        }
                    }
                }

                _bits = bits;
                _bitCount = bitCount;
                _position = dataPos;
            }

            while (position < total)
            {
                if (x >= nextGroupChange)
                {
                    group = codeStart
                        + ((int)groupMap![((y >> groupBits) * groupMapWidth) + (x >> groupBits)] * CodesInAGroup);
                    nextGroupChange = (x | groupMask) + 1;
                }

                int symbol = codes[group + Green].Decode(ref this, fastTables, countsTables, orderedTables);
                if (symbol < LiteralCodes)
                {
                    uint red = (uint)codes[group + Red].Decode(ref this, fastTables, countsTables, orderedTables);
                    uint blue = (uint)codes[group + Blue].Decode(ref this, fastTables, countsTables, orderedTables);
                    uint alpha = (uint)codes[group + Alpha].Decode(ref this, fastTables, countsTables, orderedTables);
                    uint pixel = (alpha << 24) | (red << 16) | ((uint)symbol << 8) | blue;
                    pixels[position++] = pixel;
                    if (cacheBits > 0)
                    {
                        cache[(int)((pixel * 0x1E35A7BD) >> cacheShift)] = pixel;
                    }

                    x++;
                }
                else if (symbol < LiteralCodes + LengthCodes)
                {
                    int length = ReadExtended(symbol - LiteralCodes);
                    int distCode = codes[group + Distance].Decode(ref this, fastTables, countsTables, orderedTables);
                    int distance = PlaneDistance(ReadExtended(distCode), width);
                    if (distance > position || length > total - position)
                    {
                        throw new InvalidDataException("The WebP image copies from outside itself.");
                    }

                    CopyLosslessMatch(pixels, position, distance, length, cache, cacheBits, cacheShift);
                    position += length;
                    x += length;
                }
                else
                {
                    int index = symbol - LiteralCodes - LengthCodes;
                    if (index >= cacheSize)
                    {
                        throw new InvalidDataException("The WebP image uses a colour cache it hasn't.");
                    }

                    pixels[position++] = cache[index];
                    x++;
                }

                if (x >= width)
                {
                    while (x >= width)
                    {
                        x -= width;
                        y++;
                    }

                    if (groupMapLength > 0 && position < total)
                    {
                        group = codeStart
                            + ((int)groupMap![((y >> groupBits) * groupMapWidth) + (x >> groupBits)] * CodesInAGroup);
                        nextGroupChange = (x | groupMask) + 1;
                    }
                }
            }

            return pixels;
        }
        catch
        {
            ArrayPool<uint>.Shared.Return(pixels);
            throw;
        }
    }

    private static void CopyLosslessMatch(
        uint[] pixels, int position, int distance, int length, Span<uint> cache, int cacheBits, int cacheShift)
    {
        if (cacheBits == 0)
        {
            if (distance == 1)
            {
                pixels.AsSpan(position, length).Fill(pixels[position - 1]);
            }
            else if (distance >= length)
            {
                pixels.AsSpan(position - distance, length).CopyTo(pixels.AsSpan(position, length));
            }
            else
            {
                for (int index = 0; index < length; index++)
                {
                    pixels[position + index] = pixels[position + index - distance];
                }
            }

            return;
        }

        if (distance == 1)
        {
            uint pixel = pixels[position - 1];
            pixels.AsSpan(position, length).Fill(pixel);
            cache[(int)((pixel * 0x1E35A7BD) >> cacheShift)] = pixel;
            return;
        }

        for (int index = 0; index < length; index++)
        {
            uint pixel = pixels[position + index - distance];
            pixels[position + index] = pixel;
            cache[(int)((pixel * 0x1E35A7BD) >> cacheShift)] = pixel;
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

    private PrefixCode ReadPrefixCode(scoped Span<byte> lengths)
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

        PrefixCode lengthCode = BuildPrefixCode(lengthCodeLengths);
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
            int code = lengthCode.Decode(ref this, _arena.Fast, _arena.Counts, _arena.Ordered);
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

    private readonly PrefixCode BuildPrefixCode(ReadOnlySpan<byte> lengths)
    {
        Span<ushort> localCounts = stackalloc ushort[MaxCodeLength + 1];
        localCounts.Clear();
        int used = 0;
        int last = 0;
        for (int symbol = 0; symbol < lengths.Length; symbol++)
        {
            byte len = lengths[symbol];
            if (len > MaxCodeLength)
            {
                throw new InvalidDataException("The WebP image has a code longer than there can be.");
            }

            if (len != 0)
            {
                localCounts[len]++;
                used++;
                last = symbol;
            }
        }

        if (used == 1)
        {
            return new PrefixCode(last, 0, 0, 0);
        }

        // The lengths must use up the code space exactly.
        Span<ushort> offsets = stackalloc ushort[MaxCodeLength + 2];
        Span<int> nextCode = stackalloc int[MaxCodeLength + 2];
        int space = 1;
        int code = 0;
        for (int length = 1; length <= MaxCodeLength; length++)
        {
            space = (space << 1) - localCounts[length];
            offsets[length + 1] = (ushort)(offsets[length] + localCounts[length]);
            code = (code + localCounts[length - 1]) << 1;
            nextCode[length] = code;
        }

        if (used == 0 || space != 0)
        {
            throw new InvalidDataException("The WebP image has a prefix code that isn't whole.");
        }

        int fastOffset = _arena.AllocFast();
        int countsOffset = _arena.AllocCounts();
        int orderedOffset = _arena.AllocOrdered(used);
        localCounts.CopyTo(_arena.Counts.AsSpan(countsOffset));

        Span<ushort> fast = _arena.Fast.AsSpan(fastOffset, TableSize);
        Span<ushort> ordered = _arena.Ordered.AsSpan(orderedOffset, used);
        for (int symbol = 0; symbol < lengths.Length; symbol++)
        {
            int length = lengths[symbol];
            if (length == 0)
            {
                continue;
            }

            ordered[offsets[length]++] = (ushort)symbol;
            int assigned = nextCode[length]++;
            if (length > TableBits || symbol >= 1 << 12)
            {
                continue;
            }

            int reversed = 0;
            for (int bit = 0; bit < length; bit++)
            {
                reversed |= ((assigned >> bit) & 1) << (length - 1 - bit);
            }

            ushort entry = (ushort)((symbol << 4) | length);
            int step = 1 << length;
            for (int index = reversed; index < TableSize; index += step)
            {
                fast[index] = entry;
            }
        }

        return new PrefixCode(-1, fastOffset, countsOffset, orderedOffset);
    }

    // A canonical prefix code, its bits least significant first. A code of one symbol takes no bits at all.
    private readonly struct PrefixCode(int onlySymbol, int fastOffset, int countsOffset, int orderedOffset)
    {
        public readonly int OnlySymbol = onlySymbol;
        public readonly int FastOffset = fastOffset;
        public readonly int CountsOffset = countsOffset;
        public readonly int OrderedOffset = orderedOffset;

        public int DecodeSlow(uint peeked, ushort[] countsTables, ushort[] orderedTables, out int codeLength)
        {
            ReadOnlySpan<ushort> counts = countsTables.AsSpan(CountsOffset);
            ReadOnlySpan<ushort> ordered = orderedTables.AsSpan(OrderedOffset);
            int code = 0;
            int first = 0;
            int index = 0;
            for (int length = 1; length <= MaxCodeLength; length++)
            {
                code |= (int)(peeked & 1);
                peeked >>= 1;
                int count = counts[length];
                if (code - count < first)
                {
                    codeLength = length;
                    return ordered[index + (code - first)];
                }

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException("The WebP image has a code that stands for nothing.");
        }

        public int Decode(
            ref WebpLosslessDecoder reader, ushort[] fastTables, ushort[] countsTables, ushort[] orderedTables)
        {
            if (OnlySymbol >= 0)
            {
                return OnlySymbol;
            }

            uint peeked = reader.PeekBits(MaxCodeLength);
            int entry = fastTables[FastOffset + (int)(peeked & TableMask)];
            if (entry != 0)
            {
                reader.SkipBits(entry & 0xF);
                return entry >> 4;
            }

            int symbol = DecodeSlow(peeked, countsTables, orderedTables, out int length);
            reader.SkipBits(length);
            return symbol;
        }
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
        int total = transform.Width * height;
        switch (transform.Kind)
        {
            case PredictorTransform:
                UndoPredictor(transform, pixels, height);
                return pixels;

            case ColourTransform:
                UndoColourTransform(transform, pixels, height);
                return pixels;

            case SubtractGreenTransform:
                UndoSubtractGreen(pixels, total);
                return pixels;

            default:
                uint[] expanded = UndoPalette(transform, pixels, height);
                ArrayPool<uint>.Shared.Return(pixels);
                return expanded;
        }
    }

    private static void UndoSubtractGreen(uint[] pixels, int total)
    {
        Span<uint> px = pixels.AsSpan(0, total);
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
    private static void UndoPredictor(Transform transform, uint[] pixels, int height)
    {
        const uint OpaqueBlack = 0xFF000000;
        int width = transform.Width;
        int bits = transform.Bits;
        int blockSize = 1 << bits;
        int blocksAcross = Subsampled(width, bits);
        uint[] data = transform.Data!;
        Span<uint> px = pixels.AsSpan(0, width * height);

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
            int x = 1;
            while (x < width)
            {
                int blockEnd = Math.Min(width, ((x >> bits) + 1) * blockSize);
                int mode = (int)(data[blockRow + (x >> bits)] >> 8) & 0xF;
                UndoPredictorSpan(px, row, width, x, blockEnd, mode);
                x = blockEnd;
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
                for (int i = 0; i < current.Length; i++)
                {
                    left = AddPixels(current[i], left);
                    current[i] = left;
                }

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

            case 11:
                for (int i = 0; i < current.Length; i++)
                {
                    uint top = above[i + 1];
                    left = AddPixels(current[i], Select(top, left, topLeft));
                    current[i] = left;
                    topLeft = top;
                }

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
            Vector128<short> l = Sse2.UnpackLow(Vector128.CreateScalar(left).AsByte(), zero).AsInt16();
            Vector128<short> t = Sse2.UnpackLow(Vector128.CreateScalar(top).AsByte(), zero).AsInt16();
            Vector128<short> c = Sse2.UnpackLow(Vector128.CreateScalar(topLeft).AsByte(), zero).AsInt16();
            Vector128<short> sum = Sse2.Subtract(Sse2.Add(l, t), c);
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
            Vector128<short> a = Sse2.UnpackLow(Vector128.CreateScalar(average).AsByte(), zero).AsInt16();
            Vector128<short> c = Sse2.UnpackLow(Vector128.CreateScalar(topLeft).AsByte(), zero).AsInt16();
            Vector128<short> diff = Sse2.Subtract(a, c);
            Vector128<short> half = Sse2.ShiftRightArithmetic(
                Sse2.Add(diff, Sse2.ShiftRightLogical(diff.AsUInt16(), 15).AsInt16()), 1);
            return Sse2.PackUnsignedSaturate(Sse2.Add(a, half), Vector128<short>.Zero).AsUInt32().ToScalar();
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
    private static void UndoColourTransform(Transform transform, uint[] pixels, int height)
    {
        int width = transform.Width;
        int bits = transform.Bits;
        int blockSize = 1 << bits;
        int blocksAcross = Subsampled(width, bits);
        Span<uint> px = pixels.AsSpan(0, width * height);
        uint[] data = transform.Data!;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            int blockRow = (y >> bits) * blocksAcross;
            int x = 0;
            while (x < width)
            {
                int blockEnd = Math.Min(width, x + blockSize);
                uint multipliers = data[blockRow + (x >> bits)];
                if ((multipliers & 0x00FFFFFFu) == 0)
                {
                    x = blockEnd;
                    continue;
                }

                sbyte greenToRed = (sbyte)multipliers;
                sbyte greenToBlue = (sbyte)(multipliers >> 8);
                sbyte redToBlue = (sbyte)(multipliers >> 16);
                if (Sse2.IsSupported && blockEnd - x >= 4)
                {
                    Vector128<short> kG2R = Vector128.Create((short)greenToRed);
                    Vector128<short> kG2B = Vector128.Create((short)greenToBlue);
                    Vector128<short> kR2B = Vector128.Create((short)redToBlue);
                    Vector128<uint> maskLowByte = Vector128.Create(0x000000FFu);
                    Vector128<uint> maskAlphaGreen = Vector128.Create(0xFF00FF00u);
                    int limit = blockEnd - 3;
                    for (; x < limit; x += 4)
                    {
                        Span<uint> four = px.Slice(row + x, Vector128<uint>.Count);
                        Vector128<uint> cur = Vector128.Create<uint>(four);

                        // Pack 4 green bytes (bits 8..15) into low 4 lanes of Vector128<short>, sign-extended.
                        Vector128<int> g32 = Sse2.ShiftRightArithmetic(Sse2.ShiftLeftLogical(cur.AsInt32(), 16), 24);
                        Vector128<short> g16 = Sse2.PackSignedSaturate(g32, g32);

                        Vector128<int> rOrig32 = Sse2.And(Sse2.ShiftRightLogical(cur, 16), maskLowByte).AsInt32();
                        Vector128<short> rOrig16 = Sse2.PackSignedSaturate(rOrig32, rOrig32);

                        Vector128<short> deltaR = Sse2.ShiftRightArithmetic(Sse2.MultiplyLow(g16, kG2R), 5);
                        Vector128<short> newR16 = Sse2.ShiftRightArithmetic(
                            Sse2.ShiftLeftLogical(Sse2.Add(rOrig16, deltaR), 8), 8);

                        Vector128<short> deltaB = Sse2.Add(
                            Sse2.ShiftRightArithmetic(Sse2.MultiplyLow(g16, kG2B), 5),
                            Sse2.ShiftRightArithmetic(Sse2.MultiplyLow(newR16, kR2B), 5));

                        Vector128<int> bOrig32 = Sse2.And(cur, maskLowByte).AsInt32();
                        Vector128<short> bOrig16 = Sse2.PackSignedSaturate(bOrig32, bOrig32);
                        Vector128<short> newB16 = Sse2.Add(bOrig16, deltaB);

                        Vector128<uint> rOut = Sse2.ShiftLeftLogical(
                            Sse2.And(Sse2.UnpackLow(newR16, Vector128<short>.Zero).AsUInt32(), maskLowByte), 16);
                        Vector128<uint> bOut = Sse2.And(
                            Sse2.UnpackLow(newB16, Vector128<short>.Zero).AsUInt32(), maskLowByte);
                        Vector128<uint> result = Sse2.Or(Sse2.And(cur, maskAlphaGreen), Sse2.Or(rOut, bOut));
                        result.CopyTo(four);
                    }
                }

                for (; x < blockEnd; x++)
                {
                    uint pixel = px[row + x];
                    sbyte green = (sbyte)(pixel >> 8);
                    int red = (int)(pixel >> 16) & 0xFF;
                    int blue = (int)pixel & 0xFF;
                    red = (red + ((greenToRed * green) >> 5)) & 0xFF;
                    blue = (blue + ((greenToBlue * green) >> 5) + ((redToBlue * (sbyte)red) >> 5)) & 0xFF;
                    px[row + x] = (pixel & 0xFF00FF00) | ((uint)red << 16) | (uint)blue;
                }
            }
        }
    }

    // Each pixel's green is an index into the palette; with few colours several indices share a pixel.
    private static uint[] UndoPalette(Transform transform, uint[] pixels, int height)
    {
        int width = transform.Width;
        int packedWidth = Subsampled(width, transform.Bits);
        int bitsAnIndex = 8 >> transform.Bits;
        int perPixel = 1 << transform.Bits;
        uint mask = (1u << bitsAnIndex) - 1;
        uint[] expanded = ArrayPool<uint>.Shared.Rent(checked(width * height));
        uint[] palette = transform.Data!;
        int shift = transform.Bits;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> source = pixels.AsSpan(y * packedWidth, packedWidth);
            Span<uint> destination = expanded.AsSpan(y * width, width);
            for (int x = 0; x < destination.Length; x++)
            {
                uint packed = (source[x >> shift] >> 8) & 0xFF;
                uint index = (packed >> ((x & (perPixel - 1)) * bitsAnIndex)) & mask;
                destination[x] = palette[(int)index];
            }
        }

        return expanded;
    }
}
