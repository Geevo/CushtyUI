namespace GpuCs.Imaging.Codecs;

/// <summary>
/// Decompresses a zlib stream (RFC 1950 round DEFLATE, RFC 1951), written from the two documents: what PNG keeps
/// its pixels in. The data is from a file, so anything it says is checked and a stream that isn't one throws
/// <see cref="InvalidDataException"/>.
/// </summary>
internal static class Inflate
{
    private const int MaxCodeLength = 15;

    // Codes this short are decoded by one table lookup; longer ones bit by bit.
    private const int TableBits = 10;
    private const int LiteralCodes = 288;
    private const int DistanceCodes = 30;
    private const int EndOfBlock = 256;
    private const int LongestMatch = 258;

    // RFC 1951, 3.2.5: what each length and distance code starts at, and how many more bits it takes.
    private static ReadOnlySpan<ushort> LengthBase =>
    [
        3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227,
        258,
    ];

    private static ReadOnlySpan<byte> LengthExtra =>
        [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];

    private static ReadOnlySpan<ushort> DistanceBase =>
    [
        1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097,
        6145, 8193, 12289, 16385, 24577,
    ];

    private static ReadOnlySpan<byte> DistanceExtra =>
        [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    // The order a dynamic block sends its code length code's lengths in.
    private static ReadOnlySpan<byte> CodeLengthOrder =>
        [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>
    /// Decompresses into <paramref name="output"/> and returns how much was written. Stops, without complaint,
    /// once the output is full: PNG knows how many bytes its rows take, and a file may carry more.
    /// </summary>
    public static int Decompress(ReadOnlySpan<byte> zlib, Span<byte> output)
    {
        if (zlib.Length < 2)
        {
            throw new InvalidDataException("The compressed data is cut short.");
        }

        int method = zlib[0] & 0x0F;
        bool headerChecks = ((zlib[0] << 8) | zlib[1]) % 31 == 0;
        bool presetDictionary = (zlib[1] & 0x20) != 0;
        if (method != 8 || !headerChecks || presetDictionary)
        {
            throw new InvalidDataException("The compressed data is not a zlib stream.");
        }

        var reader = new BitReader(zlib[2..]);
        var literals = new HuffmanTable(LiteralCodes);
        var distances = new HuffmanTable(DistanceCodes);
        Span<byte> lengths = stackalloc byte[LiteralCodes + DistanceCodes + 2];
        int written = 0;
        bool last = false;

        // Whether every block so far was read to its end: not when the output filled first.
        bool whole = true;
        while (!last && whole)
        {
            last = reader.Take(1) == 1;
            switch (reader.Take(2))
            {
                case 0:
                    written = Stored(ref reader, output, written, ref whole);
                    continue;

                case 1:
                    FixedCodes(lengths, literals, distances);
                    break;

                case 2:
                    DynamicCodes(ref reader, lengths, literals, distances);
                    break;

                default:
                    throw new InvalidDataException("The compressed data has a block of no known kind.");
            }

            written = Compressed(ref reader, literals, distances, output, written, ref whole);
        }

        if (whole && reader.TryReadTrailer(out uint stated) && stated != Adler32(output[..written]))
        {
            throw new InvalidDataException("The compressed data's checksum is wrong.");
        }

        return written;
    }

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        const uint Modulus = 65521;

        // The most bytes whose sums stay inside a uint before the modulus has to be taken.
        const int Batch = 5552;
        uint low = 1;
        uint high = 0;
        while (!data.IsEmpty)
        {
            ReadOnlySpan<byte> batch = data[..Math.Min(Batch, data.Length)];
            foreach (byte value in batch)
            {
                low += value;
                high += low;
            }

            low %= Modulus;
            high %= Modulus;
            data = data[batch.Length..];
        }

        return (high << 16) | low;
    }

    private static int Stored(ref BitReader reader, Span<byte> output, int written, ref bool whole)
    {
        reader.AlignToByte();
        int length = reader.Take(16);
        int check = reader.Take(16);
        if ((length ^ check) != 0xFFFF)
        {
            throw new InvalidDataException("The compressed data has a stored block whose length is wrong.");
        }

        int copied = Math.Min(length, output.Length - written);
        whole = copied == length;
        reader.CopyBytes(output.Slice(written, copied), copied);
        return written + copied;
    }

    // RFC 1951, 3.2.6.
    private static void FixedCodes(Span<byte> lengths, HuffmanTable literals, HuffmanTable distances)
    {
        lengths[..144].Fill(8);
        lengths[144..256].Fill(9);
        lengths[256..280].Fill(7);
        lengths[280..LiteralCodes].Fill(8);
        literals.Build(lengths[..LiteralCodes]);
        lengths[..DistanceCodes].Fill(5);
        distances.Build(lengths[..DistanceCodes]);
    }

    // RFC 1951, 3.2.7: the block's own codes, their lengths sent with a third code.
    private static void DynamicCodes(
        ref BitReader reader, scoped Span<byte> lengths, HuffmanTable literals, HuffmanTable distances)
    {
        int literalCount = reader.Take(5) + 257;
        int distanceCount = reader.Take(5) + 1;
        int lengthCodeCount = reader.Take(4) + 4;
        if (literalCount > LiteralCodes - 2 || distanceCount > DistanceCodes)
        {
            throw new InvalidDataException("The compressed data states more codes than there are.");
        }

        Span<byte> lengthCodeLengths = stackalloc byte[CodeLengthOrder.Length];
        for (int index = 0; index < lengthCodeCount; index++)
        {
            lengthCodeLengths[CodeLengthOrder[index]] = (byte)reader.Take(3);
        }

        var lengthCodes = new HuffmanTable(CodeLengthOrder.Length);
        lengthCodes.Build(lengthCodeLengths);

        const int RepeatPrevious = 16;
        const int RepeatZeroShort = 17;
        int total = literalCount + distanceCount;
        int filled = 0;
        while (filled < total)
        {
            int symbol = lengthCodes.Decode(ref reader);
            if (symbol < RepeatPrevious)
            {
                lengths[filled++] = (byte)symbol;
                continue;
            }

            byte repeated = 0;
            int times;
            if (symbol == RepeatPrevious)
            {
                if (filled == 0)
                {
                    throw new InvalidDataException("The compressed data repeats a length before giving one.");
                }

                repeated = lengths[filled - 1];
                times = 3 + reader.Take(2);
            }
            else
            {
                times = symbol == RepeatZeroShort ? 3 + reader.Take(3) : 11 + reader.Take(7);
            }

            if (filled + times > total)
            {
                throw new InvalidDataException("The compressed data gives more code lengths than it stated.");
            }

            lengths.Slice(filled, times).Fill(repeated);
            filled += times;
        }

        if (lengths[EndOfBlock] == 0)
        {
            throw new InvalidDataException("The compressed data has a block that could not end.");
        }

        literals.Build(lengths[..literalCount]);
        distances.Build(lengths.Slice(literalCount, distanceCount));
    }

    private static int Compressed(
        ref BitReader reader, HuffmanTable literals, HuffmanTable distances, Span<byte> output, int written,
        ref bool whole)
    {
        while (true)
        {
            int symbol = literals.Decode(ref reader);
            if (symbol < EndOfBlock)
            {
                if (written == output.Length)
                {
                    whole = false;
                    return written;
                }

                output[written++] = (byte)symbol;
                continue;
            }

            if (symbol == EndOfBlock)
            {
                return written;
            }

            int lengthCode = symbol - EndOfBlock - 1;
            if (lengthCode >= LengthBase.Length)
            {
                throw new InvalidDataException("The compressed data has a length code that doesn't exist.");
            }

            int length = LengthBase[lengthCode] + reader.Take(LengthExtra[lengthCode]);
            int distanceCode = distances.Decode(ref reader);
            if (distanceCode >= DistanceBase.Length || length > LongestMatch)
            {
                throw new InvalidDataException("The compressed data has a distance code that doesn't exist.");
            }

            int distance = DistanceBase[distanceCode] + reader.Take(DistanceExtra[distanceCode]);
            if (distance > written)
            {
                throw new InvalidDataException("The compressed data copies from before its start.");
            }

            // A match may run over itself (distance 1 repeats one byte), so it is copied a byte at a time.
            int copied = Math.Min(length, output.Length - written);
            for (int index = 0; index < copied; index++)
            {
                output[written] = output[written - distance];
                written++;
            }

            if (copied < length)
            {
                whole = false;
                return written;
            }
        }
    }

    // DEFLATE's bits, least significant first, with zeros past the end of the data that may be looked at but
    // not taken.
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;
        private ulong _bits;
        private int _count;

        // How many of the bits held are zeros from past the data's end.
        private int _padding;

        /// <summary>The next bits without taking them: 16 or fewer.</summary>
        public int Peek(int count)
        {
            while (_count < count)
            {
                if (_position < _data.Length)
                {
                    _bits |= (ulong)_data[_position++] << _count;
                }
                else
                {
                    _padding += 8;
                }

                _count += 8;
            }

            return (int)(_bits & ((1UL << count) - 1));
        }

        public void Skip(int count)
        {
            if (count > _count - _padding)
            {
                throw new InvalidDataException("The compressed data is cut short.");
            }

            _bits >>= count;
            _count -= count;
        }

        public int Take(int count)
        {
            if (count == 0)
            {
                return 0;
            }

            int value = Peek(count);
            Skip(count);
            return value;
        }

        public void AlignToByte()
        {
            Skip(_count & 7);
        }

        /// <summary>Copies a stored block's bytes.</summary>
        public void CopyBytes(Span<byte> bytes, int length)
        {
            for (int index = 0; index < length; index++)
            {
                bytes[index] = (byte)Take(8);
            }
        }

        /// <summary>The four bytes after the last block, most significant first, if they are there.</summary>
        public bool TryReadTrailer(out uint checksum)
        {
            checksum = 0;
            int partial = _count & 7;
            if (partial > _count - _padding)
            {
                return false;
            }

            Skip(partial);
            int held = Math.Max(0, (_count - _padding) / 8);
            if (_data.Length - _position + held < 4)
            {
                return false;
            }

            for (int index = 0; index < 4; index++)
            {
                checksum = (checksum << 8) | (uint)Take(8);
            }

            return true;
        }
    }

    // A canonical Huffman code (RFC 1951, 3.2.2) from its symbols' lengths.
    private sealed class HuffmanTable(int symbols)
    {
        // For the next TableBits bits: (symbol << 4) | length, or 0 where the code is longer.
        private readonly ushort[] _fast = new ushort[1 << TableBits];

        // How many codes there are of each length, and the symbols in order of code.
        private readonly ushort[] _counts = new ushort[MaxCodeLength + 1];
        private readonly ushort[] _ordered = new ushort[symbols];

        public void Build(ReadOnlySpan<byte> lengths)
        {
            Array.Clear(_counts);
            Array.Clear(_fast);
            foreach (byte length in lengths)
            {
                _counts[length]++;
            }

            _counts[0] = 0;
            int unused = 1;
            Span<ushort> offsets = stackalloc ushort[MaxCodeLength + 2];
            Span<int> nextCode = stackalloc int[MaxCodeLength + 2];
            int code = 0;
            for (int length = 1; length <= MaxCodeLength; length++)
            {
                unused = (unused << 1) - _counts[length];
                if (unused < 0)
                {
                    throw new InvalidDataException("The compressed data has more codes of a length than fit.");
                }

                offsets[length + 1] = (ushort)(offsets[length] + _counts[length]);
                code = (code + _counts[length - 1]) << 1;
                nextCode[length] = code;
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
                if (length > TableBits)
                {
                    continue;
                }

                // The stream gives a code's first bit first, which the reader holds lowest: the code reversed.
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

        public int Decode(ref BitReader reader)
        {
            int entry = _fast[reader.Peek(TableBits)];
            if (entry != 0)
            {
                reader.Skip(entry & 0xF);
                return entry >> 4;
            }

            // A longer code, or none: a bit at a time against each length's first code.
            int bits = reader.Peek(MaxCodeLength);
            int code = 0;
            int first = 0;
            int index = 0;
            for (int length = 1; length <= MaxCodeLength; length++)
            {
                code |= bits & 1;
                bits >>= 1;
                int count = _counts[length];
                if (code - count < first)
                {
                    reader.Skip(length);
                    return _ordered[index + (code - first)];
                }

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException("The compressed data has a code that stands for nothing.");
        }
    }
}
