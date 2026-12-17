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

    private readonly ReadOnlySpan<byte> _data;
    private int _position;
    private ulong _bits;
    private int _bitCount;

    // How many of the bits held are zeros from past the data's end.
    private int _padding;

    private WebpLosslessDecoder(ReadOnlySpan<byte> data)
    {
        _data = data;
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

    /// <summary>A VP8L chunk's image as ARGB pixels, alpha in the top byte.</summary>
    public static uint[] Decode(
        ReadOnlySpan<byte> data, long maxPixels, out int width, out int height, out bool hasAlpha)
    {
        if (!TryReadHeader(data, out width, out height, out hasAlpha))
        {
            throw new InvalidDataException("Not a lossless WebP image.");
        }

        ImageCodec.CheckSize(width, height, maxPixels);
        var decoder = new WebpLosslessDecoder(data[HeaderLength..]);
        return decoder.ReadImage(width, height, mainImage: true);
    }

    /// <summary>An image with no header of its own, its size known from outside: a lossy WebP's alpha plane.</summary>
    public static uint[] DecodeHeaderless(ReadOnlySpan<byte> data, int width, int height)
    {
        var decoder = new WebpLosslessDecoder(data);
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

        return (uint)(_bits & ((1UL << count) - 1));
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
        public uint[] Data;
    }

    private static int Subsampled(int size, int bits)
    {
        return (size + (1 << bits) - 1) >> bits;
    }

    // An image stream: the main one has transforms and may give each block of pixels its own group of codes; a
    // transform's or a group map's image has neither.
    private uint[] ReadImage(int width, int height, bool mainImage)
    {
        Span<Transform> transforms = [default, default, default, default];
        int transformCount = 0;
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
            var transform = new Transform { Kind = kind, Width = codedWidth, Data = [] };
            switch (kind)
            {
                case PredictorTransform:
                case ColourTransform:
                    transform.Bits = (int)ReadBits(3) + 2;
                    transform.Data = ReadImage(
                        Subsampled(codedWidth, transform.Bits), Subsampled(height, transform.Bits), mainImage: false);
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
                        transform.Data = ExpandPalette(ReadImage(colours, 1, mainImage: false), transform.Bits);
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
        uint[] groupMap = [];
        int groupBits = 0;
        int groupMapWidth = 0;
        int groupCount = 1;
        if (mainImage && ReadBits(1) == 1)
        {
            groupBits = (int)ReadBits(3) + 2;
            groupMapWidth = Subsampled(codedWidth, groupBits);
            groupMap = ReadImage(groupMapWidth, Subsampled(height, groupBits), mainImage: false);
            for (int index = 0; index < groupMap.Length; index++)
            {
                groupMap[index] = (groupMap[index] >> 8) & 0xFFFF;
                groupCount = Math.Max(groupCount, (int)groupMap[index] + 1);
            }
        }

        var codes = new PrefixCode[groupCount * CodesInAGroup];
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
                codes[(group * CodesInAGroup) + code] = ReadPrefixCode(lengths[..alphabet]);
            }
        }

        uint[] pixels = ReadPixels(codedWidth, height, codes, groupMap, groupBits, groupMapWidth, cacheBits);
        for (int index = transformCount - 1; index >= 0; index--)
        {
            pixels = Undo(transforms[index], pixels, height);
        }

        return pixels;
    }

    private uint[] ReadPixels(
        int width, int height, PrefixCode[] codes, uint[] groupMap, int groupBits, int groupMapWidth, int cacheBits)
    {
        long total = (long)width * height;
        uint[] pixels = new uint[total];
        uint[] cache = cacheBits > 0 ? new uint[1 << cacheBits] : [];
        int cacheShift = 32 - cacheBits;
        int group = 0;
        int position = 0;
        int x = 0;
        int y = 0;
        while (position < pixels.Length)
        {
            if (groupMap.Length > 0)
            {
                group = (int)groupMap[((y >> groupBits) * groupMapWidth) + (x >> groupBits)] * CodesInAGroup;
            }

            int symbol = codes[group + Green].Decode(ref this);
            if (symbol < LiteralCodes)
            {
                uint red = (uint)codes[group + Red].Decode(ref this);
                uint blue = (uint)codes[group + Blue].Decode(ref this);
                uint alpha = (uint)codes[group + Alpha].Decode(ref this);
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
                int distance = PlaneDistance(ReadExtended(codes[group + Distance].Decode(ref this)), width);
                if (distance > position || length > pixels.Length - position)
                {
                    throw new InvalidDataException("The WebP image copies from outside itself.");
                }

                for (int index = 0; index < length; index++)
                {
                    uint pixel = pixels[position - distance];
                    pixels[position++] = pixel;
                    if (cacheBits > 0)
                    {
                        cache[(int)((pixel * 0x1E35A7BD) >> cacheShift)] = pixel;
                    }
                }

                x += length;
            }
            else
            {
                int index = symbol - LiteralCodes - LengthCodes;
                if (index >= cache.Length)
                {
                    throw new InvalidDataException("The WebP image uses a colour cache it hasn't.");
                }

                pixels[position++] = cache[index];
                x++;
            }

            while (x >= width)
            {
                x -= width;
                y++;
            }
        }

        return pixels;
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

            return new PrefixCode(lengths);
        }

        Span<byte> lengthCodeLengths = stackalloc byte[CodeLengthOrder.Length];
        lengthCodeLengths.Clear();
        int sent = (int)ReadBits(4) + 4;
        for (int index = 0; index < sent; index++)
        {
            lengthCodeLengths[CodeLengthOrder[index]] = (byte)ReadBits(3);
        }

        var lengthCode = new PrefixCode(lengthCodeLengths);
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
            int code = lengthCode.Decode(ref this);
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

        return new PrefixCode(lengths);
    }

    // A canonical prefix code, its bits least significant first. A code of one symbol takes no bits at all.
    private sealed class PrefixCode
    {
        private const int MaxLength = 15;
        private const int TableBits = 8;

        // For the next TableBits bits: (symbol << 4) | length, or 0 where the code is longer.
        private readonly ushort[] _fast = new ushort[1 << TableBits];
        private readonly ushort[] _counts = new ushort[MaxLength + 1];
        private readonly ushort[] _ordered;
        private readonly int _onlySymbol = -1;

        public PrefixCode(ReadOnlySpan<byte> lengths)
        {
            int used = 0;
            int last = 0;
            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                if (lengths[symbol] > MaxLength)
                {
                    throw new InvalidDataException("The WebP image has a code longer than there can be.");
                }

                if (lengths[symbol] != 0)
                {
                    _counts[lengths[symbol]]++;
                    used++;
                    last = symbol;
                }
            }

            _ordered = new ushort[used];
            if (used == 1)
            {
                _onlySymbol = last;
                return;
            }

            // The lengths must use up the code space exactly.
            Span<ushort> offsets = stackalloc ushort[MaxLength + 2];
            Span<int> nextCode = stackalloc int[MaxLength + 2];
            int space = 1;
            int code = 0;
            for (int length = 1; length <= MaxLength; length++)
            {
                space = (space << 1) - _counts[length];
                offsets[length + 1] = (ushort)(offsets[length] + _counts[length]);
                code = (code + _counts[length - 1]) << 1;
                nextCode[length] = code;
            }

            if (used == 0 || space != 0)
            {
                throw new InvalidDataException("The WebP image has a prefix code that isn't whole.");
            }

            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                int length = lengths[symbol];
                if (length == 0)
                {
                    continue;
                }

                _ordered[offsets[length]++] = (ushort)symbol;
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
                for (int index = reversed; index < _fast.Length; index += 1 << length)
                {
                    _fast[index] = entry;
                }
            }
        }

        public int Decode(ref WebpLosslessDecoder reader)
        {
            if (_onlySymbol >= 0)
            {
                return _onlySymbol;
            }

            uint peeked = reader.PeekBits(MaxLength);
            int entry = _fast[(int)(peeked & ((1 << TableBits) - 1))];
            if (entry != 0)
            {
                reader.SkipBits(entry & 0xF);
                return entry >> 4;
            }

            // A longer code: a bit at a time against each length's first code.
            int code = 0;
            int first = 0;
            int index = 0;
            for (int length = 1; length <= MaxLength; length++)
            {
                code |= (int)(peeked & 1);
                peeked >>= 1;
                int count = _counts[length];
                if (code - count < first)
                {
                    reader.SkipBits(length);
                    return _ordered[index + (code - first)];
                }

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException("The WebP image has a code that stands for nothing.");
        }
    }

    // Transforms -----------------------------------------------------------------------------------

    // A palette's colours are sent each as its difference from the one before. Indices past its end, in the
    // space its bit width leaves, are transparent black.
    private static uint[] ExpandPalette(uint[] sent, int bits)
    {
        uint[] palette = new uint[1 << (8 >> bits)];
        uint colour = 0;
        for (int index = 0; index < sent.Length && index < palette.Length; index++)
        {
            colour = AddPixels(sent[index], colour);
            palette[index] = colour;
        }

        return palette;
    }

    private static uint[] Undo(Transform transform, uint[] pixels, int height)
    {
        switch (transform.Kind)
        {
            case PredictorTransform:
                UndoPredictor(transform, pixels, height);
                return pixels;

            case ColourTransform:
                UndoColourTransform(transform, pixels, height);
                return pixels;

            case SubtractGreenTransform:
                for (int index = 0; index < pixels.Length; index++)
                {
                    uint pixel = pixels[index];
                    uint green = (pixel >> 8) & 0xFF;
                    uint redAndBlue = ((pixel & 0x00FF00FF) + ((green << 16) | green)) & 0x00FF00FF;
                    pixels[index] = (pixel & 0xFF00FF00) | redAndBlue;
                }

                return pixels;

            default:
                return UndoPalette(transform, pixels, height);
        }
    }

    // Each pixel was sent as its difference from a prediction made from the pixels to its left and above, by
    // one of fourteen rules chosen block by block.
    private static void UndoPredictor(Transform transform, uint[] pixels, int height)
    {
        const uint OpaqueBlack = 0xFF000000;
        int width = transform.Width;
        int blocksAcross = Subsampled(width, transform.Bits);

        // The first row: the first pixel from opaque black, the rest from the pixel to the left.
        pixels[0] = AddPixels(pixels[0], OpaqueBlack);
        for (int x = 1; x < width; x++)
        {
            pixels[x] = AddPixels(pixels[x], pixels[x - 1]);
        }

        for (int y = 1; y < height; y++)
        {
            int row = y * width;
            pixels[row] = AddPixels(pixels[row], pixels[row - width]);
            for (int x = 1; x < width; x++)
            {
                uint block = transform.Data[((y >> transform.Bits) * blocksAcross) + (x >> transform.Bits)];
                int mode = (int)(block >> 8) & 0xF;
                int at = row + x;
                uint left = pixels[at - 1];
                uint top = pixels[at - width];
                uint topLeft = pixels[at - width - 1];

                // Past the row's end this is the first pixel of the row being decoded, as memory has it.
                uint topRight = pixels[at - width + 1];
                uint predicted = mode switch
                {
                    1 => left,
                    2 => top,
                    3 => topRight,
                    4 => topLeft,
                    5 => Average(Average(left, topRight), top),
                    6 => Average(left, topLeft),
                    7 => Average(left, top),
                    8 => Average(topLeft, top),
                    9 => Average(top, topRight),
                    10 => Average(Average(left, topLeft), Average(top, topRight)),
                    11 => Select(top, left, topLeft),
                    12 => ClampedAddSubtract(left, top, topLeft),
                    13 => ClampedAddSubtractHalf(Average(left, top), topLeft),
                    _ => OpaqueBlack,
                };
                pixels[at] = AddPixels(pixels[at], predicted);
            }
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
        int blocksAcross = Subsampled(width, transform.Bits);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                uint multipliers = transform.Data[((y >> transform.Bits) * blocksAcross) + (x >> transform.Bits)];
                sbyte greenToRed = (sbyte)multipliers;
                sbyte greenToBlue = (sbyte)(multipliers >> 8);
                sbyte redToBlue = (sbyte)(multipliers >> 16);
                uint pixel = pixels[(y * width) + x];
                sbyte green = (sbyte)(pixel >> 8);
                int red = (int)(pixel >> 16) & 0xFF;
                int blue = (int)pixel & 0xFF;
                red = (red + ((greenToRed * green) >> 5)) & 0xFF;
                blue = (blue + ((greenToBlue * green) >> 5) + ((redToBlue * (sbyte)red) >> 5)) & 0xFF;
                pixels[(y * width) + x] = (pixel & 0xFF00FF00) | ((uint)red << 16) | (uint)blue;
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
        uint[] expanded = new uint[(long)width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                uint packed = (pixels[(y * packedWidth) + (x >> transform.Bits)] >> 8) & 0xFF;
                uint index = (packed >> ((x & (perPixel - 1)) * bitsAnIndex)) & mask;
                expanded[(y * width) + x] = transform.Data[index];
            }
        }

        return expanded;
    }
}
