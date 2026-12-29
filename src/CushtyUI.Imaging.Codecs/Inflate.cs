using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CushtyUI.Imaging.Codecs;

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
    private const int TableSize = 1 << TableBits;
    private const int TableMask = TableSize - 1;
    private const int LiteralCodes = 288;
    private const int DistanceCodes = 30;
    private const int EndOfBlock = 256;
    private const int LongestMatch = 258;

    // The farthest back a match may copy from.
    private const int LongestDistance = 32768;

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
        return Decompress(zlib, output, []);
    }

    /// <summary>
    /// Decompresses into <paramref name="output"/> and, once that is full, on into <paramref name="overflow"/>;
    /// returns how much was written to the two. Stops, without complaint, once both are full.
    /// </summary>
    public static int Decompress(ReadOnlySpan<byte> zlib, Span<byte> output, Span<byte> overflow)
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
        var literals = new HuffmanTable(
            stackalloc ushort[TableSize],
            stackalloc ushort[MaxCodeLength + 1],
            stackalloc ushort[LiteralCodes]);
        var distances = new HuffmanTable(
            stackalloc ushort[TableSize],
            stackalloc ushort[MaxCodeLength + 1],
            stackalloc ushort[DistanceCodes]);
        Span<byte> lengths = stackalloc byte[LiteralCodes + DistanceCodes + 2];
        Span<byte> target = output;
        int written = 0;
        bool last = false;

        // Whether every block so far was read to its end: not when the output filled first. When it did, what
        // was decoded and not yet written, and whether a compressed block is part read.
        bool whole = true;
        var pending = default(Pending);
        bool inBlock = false;

        // Once the output is full: the window going on from it, holding its end for matches to copy from.
        byte[]? window = null;
        int windowStart = 0;
        while (inBlock || !last)
        {
            if (!inBlock)
            {
                last = reader.Take(1) == 1;
                switch (reader.Take(2))
                {
                    case 0:
                        written = Stored(ref reader, target, written, ref whole, ref pending);
                        break;

                    case 1:
                        FixedCodes(lengths, literals, distances);
                        inBlock = true;
                        break;

                    case 2:
                        DynamicCodes(ref reader, lengths, literals, distances);
                        inBlock = true;
                        break;

                    default:
                        throw new InvalidDataException("The compressed data has a block of no known kind.");
                }
            }

            if (inBlock && whole)
            {
                written = Compressed(ref reader, literals, distances, target, written, ref whole, ref pending);
                inBlock = !whole;
            }

            if (whole)
            {
                continue;
            }

            if (window != null || overflow.IsEmpty)
            {
                break;
            }

            int history = Math.Min(written, LongestDistance);
            window = new byte[history + overflow.Length];
            output.Slice(written - history, history).CopyTo(window);
            target = window;
            windowStart = history;
            whole = true;
            written = Resume(ref reader, window, history, pending, ref whole);
            if (!whole)
            {
                break;
            }
        }

        int overflowed = 0;
        if (window != null)
        {
            overflowed = written - windowStart;
            window.AsSpan(windowStart, overflowed).CopyTo(overflow);
            written = output.Length;
        }

        if (whole && reader.TryReadTrailer(out uint stated))
        {
            uint checksum = Adler32(output[..written], 1);
            checksum = Adler32(overflow[..overflowed], checksum);
            if (stated != checksum)
            {
                throw new InvalidDataException("The compressed data's checksum is wrong.");
            }
        }

        return written + overflowed;
    }

    // What was decoded when the output filled, written into the window that goes on from it.
    private static int Resume(ref BitReader reader, Span<byte> window, int written, Pending pending, ref bool whole)
    {
        if (pending.HasLiteral)
        {
            window[written++] = pending.Literal;
        }

        if (pending.Length > 0)
        {
            int copied = Math.Min(pending.Length, window.Length - written);
            CopyMatch(window, written, pending.Distance, copied);
            written += copied;
            whole = copied == pending.Length;
        }

        if (pending.Stored > 0)
        {
            int copied = Math.Min(pending.Stored, window.Length - written);
            reader.CopyBytes(window.Slice(written, copied), copied);
            written += copied;
            whole = copied == pending.Stored;
        }

        return written;
    }

    // What a block had decoded and not written when the output filled: a literal, the rest of a match, or the
    // rest of a stored block, still to be read.
    private struct Pending
    {
        public bool HasLiteral;
        public byte Literal;
        public int Length;
        public int Distance;
        public int Stored;
    }

    internal static uint Adler32(ReadOnlySpan<byte> data, uint start)
    {
        const uint Modulus = 65521;
        uint low = start & 0xFFFF;
        uint high = start >> 16;

        if (Sse2.IsSupported && data.Length >= 32)
        {
            // 240 * 16 = 3840 bytes per batch keeps the 16x-scaled running sum well under uint.MaxValue.
            const int SimdBatch = 3840;
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<sbyte> weightsByte = Vector128.Create(
                16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1);
            Vector128<short> onesShort = Vector128.Create((short)1);
            Vector128<short> weightsLo = Vector128.Create(16, 15, 14, 13, 12, 11, 10, 9);
            Vector128<short> weightsHi = Vector128.Create(8, 7, 6, 5, 4, 3, 2, 1);

            ReadOnlySpan<Vector128<byte>> vectors = MemoryMarshal.Cast<byte, Vector128<byte>>(data);
            int offset = 0;
            int remaining = data.Length;
            while (remaining >= 16)
            {
                int batchBytes = Math.Min(SimdBatch, remaining & ~15);
                Vector128<uint> vecLow = Vector128.Create(low, 0u, 0u, 0u);
                Vector128<uint> vecHighPrev = Vector128<uint>.Zero;
                Vector128<int> vecWeighted = Vector128<int>.Zero;

                ReadOnlySpan<Vector128<byte>> batch = vectors.Slice(offset / 16, batchBytes / 16);
                offset += batchBytes;
                if (Ssse3.IsSupported)
                {
                    foreach (Vector128<byte> bytes in batch)
                    {
                        vecHighPrev = Sse2.Add(vecHighPrev, vecLow);
                        vecLow = Sse2.Add(vecLow, Sse2.SumAbsoluteDifferences(bytes, zero).AsUInt32());
                        Vector128<short> paired = Ssse3.MultiplyAddAdjacent(bytes, weightsByte);
                        vecWeighted = Sse2.Add(vecWeighted, Sse2.MultiplyAddAdjacent(paired, onesShort));
                    }
                }
                else
                {
                    foreach (Vector128<byte> bytes in batch)
                    {
                        vecHighPrev = Sse2.Add(vecHighPrev, vecLow);
                        vecLow = Sse2.Add(vecLow, Sse2.SumAbsoluteDifferences(bytes, zero).AsUInt32());
                        Vector128<short> lo = Sse2.UnpackLow(bytes, zero).AsInt16();
                        Vector128<short> hi = Sse2.UnpackHigh(bytes, zero).AsInt16();
                        vecWeighted = Sse2.Add(vecWeighted, Sse2.MultiplyAddAdjacent(lo, weightsLo));
                        vecWeighted = Sse2.Add(vecWeighted, Sse2.MultiplyAddAdjacent(hi, weightsHi));
                    }
                }

                low = vecLow.GetElement(0) + vecLow.GetElement(2);
                uint prevSum = vecHighPrev.GetElement(0) + vecHighPrev.GetElement(2);
                uint weightedSum = (uint)(vecWeighted.GetElement(0) + vecWeighted.GetElement(1)
                    + vecWeighted.GetElement(2) + vecWeighted.GetElement(3));
                high = (high + (prevSum * 16) + weightedSum) % Modulus;
                low %= Modulus;
                remaining -= batchBytes;
            }

            data = data[offset..];
        }

        // The most bytes whose sums stay inside a uint before the modulus has to be taken.
        const int Batch = 5552;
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

    private static int Stored(
        ref BitReader reader, Span<byte> output, int written, ref bool whole, ref Pending pending)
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
        pending.Stored = length - copied;
        reader.CopyBytes(output.Slice(written, copied), copied);
        return written + copied;
    }

    // RFC 1951, 3.2.6.
    private static void FixedCodes(
        scoped Span<byte> lengths, scoped HuffmanTable literals, scoped HuffmanTable distances)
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
        ref BitReader reader, scoped Span<byte> lengths, scoped HuffmanTable literals, scoped HuffmanTable distances)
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

        var lengthCodes = new HuffmanTable(
            stackalloc ushort[TableSize],
            stackalloc ushort[MaxCodeLength + 1],
            stackalloc ushort[CodeLengthOrder.Length]);
        lengthCodes.Build(lengthCodeLengths);

        const int RepeatPrevious = 16;
        const int RepeatZeroShort = 17;
        int total = literalCount + distanceCount;
        int filled = 0;
        while (filled < total)
        {
            int symbol = HuffmanTable.Decode(lengthCodes, ref reader);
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
        ref BitReader reader, scoped HuffmanTable literals, scoped HuffmanTable distances, Span<byte> output,
        int written, ref bool whole, ref Pending pending)
    {
        // Fast path: keep bit state in locals while at least 8 input bytes remain ahead (no padding possible).
        ReadOnlySpan<byte> data = reader.Data;
        int fastLimit = data.Length - 8;
        int position = reader.Position;
        if (position <= fastLimit && reader.Padding == 0)
        {
            ulong bits = reader.Bits;
            int bitCount = reader.Count;
            int outLen = output.Length;
            ReadOnlySpan<ushort> litFast = literals.Fast;
            ReadOnlySpan<ushort> distFast = distances.Fast;
            ReadOnlySpan<ushort> lengthBase = LengthBase;
            ReadOnlySpan<byte> lengthExtra = LengthExtra;
            ReadOnlySpan<ushort> distanceBase = DistanceBase;
            ReadOnlySpan<byte> distanceExtra = DistanceExtra;

            while (position <= fastLimit)
            {
                // Refill up to 56-63 bits in one unaligned load.
                if (bitCount < 48)
                {
                    bits |= BinaryPrimitives.ReadUInt64LittleEndian(data[position..]) << bitCount;
                    int bytesRead = (63 - bitCount) >> 3;
                    position += bytesRead;
                    bitCount += bytesRead << 3;
                }

                int entry = litFast[(int)bits & TableMask];
                int symbol;
                if (entry != 0)
                {
                    int codeLen = entry & 0xF;
                    bits >>= codeLen;
                    bitCount -= codeLen;
                    symbol = entry >> 4;
                }
                else
                {
                    symbol = literals.DecodeSlow((int)bits, out int codeLen);
                    bits >>= codeLen;
                    bitCount -= codeLen;
                }

                if (symbol < EndOfBlock)
                {
                    if ((uint)written >= (uint)output.Length)
                    {
                        reader.SetState(position, bits, bitCount);
                        whole = false;
                        pending.HasLiteral = true;
                        pending.Literal = (byte)symbol;
                        return written;
                    }

                    output[written++] = (byte)symbol;
                    continue;
                }

                if (symbol == EndOfBlock)
                {
                    reader.SetState(position, bits, bitCount);
                    return written;
                }

                int lengthCode = symbol - EndOfBlock - 1;
                if ((uint)lengthCode >= (uint)lengthBase.Length)
                {
                    throw new InvalidDataException("The compressed data has a length code that doesn't exist.");
                }

                int extraLenBits = lengthExtra[lengthCode];
                int length = lengthBase[lengthCode] + (int)(bits & ((1UL << extraLenBits) - 1));
                bits >>= extraLenBits;
                bitCount -= extraLenBits;

                int distEntry = distFast[(int)bits & TableMask];
                int distanceCode;
                if (distEntry != 0)
                {
                    int codeLen = distEntry & 0xF;
                    bits >>= codeLen;
                    bitCount -= codeLen;
                    distanceCode = distEntry >> 4;
                }
                else
                {
                    distanceCode = distances.DecodeSlow((int)bits, out int codeLen);
                    bits >>= codeLen;
                    bitCount -= codeLen;
                }

                if ((uint)distanceCode >= (uint)distanceBase.Length || length > LongestMatch)
                {
                    throw new InvalidDataException("The compressed data has a distance code that doesn't exist.");
                }

                int extraDistBits = distanceExtra[distanceCode];
                int distance = distanceBase[distanceCode] + (int)(bits & ((1UL << extraDistBits) - 1));
                bits >>= extraDistBits;
                bitCount -= extraDistBits;

                if (distance > written)
                {
                    throw new InvalidDataException("The compressed data copies from before its start.");
                }

                int copied = Math.Min(length, outLen - written);
                CopyMatch(output, written, distance, copied);
                written += copied;
                if (copied < length)
                {
                    reader.SetState(position, bits, bitCount);
                    whole = false;
                    pending.Length = length - copied;
                    pending.Distance = distance;
                    return written;
                }
            }

            reader.SetState(position, bits, bitCount);
        }

        // Tail path: near the end of the input stream, with full padding checks.
        while (true)
        {
            int symbol = HuffmanTable.Decode(literals, ref reader);
            if (symbol < EndOfBlock)
            {
                if (written == output.Length)
                {
                    whole = false;
                    pending.HasLiteral = true;
                    pending.Literal = (byte)symbol;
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
            int distanceCode = HuffmanTable.Decode(distances, ref reader);
            if (distanceCode >= DistanceBase.Length || length > LongestMatch)
            {
                throw new InvalidDataException("The compressed data has a distance code that doesn't exist.");
            }

            int distance = DistanceBase[distanceCode] + reader.Take(DistanceExtra[distanceCode]);
            if (distance > written)
            {
                throw new InvalidDataException("The compressed data copies from before its start.");
            }

            int copied = Math.Min(length, output.Length - written);
            CopyMatch(output, written, distance, copied);
            written += copied;
            if (copied < length)
            {
                whole = false;
                pending.Length = length - copied;
                pending.Distance = distance;
                return written;
            }
        }
    }

    private static void CopyMatch(Span<byte> output, int written, int distance, int copied)
    {
        if (distance == 1)
        {
            output.Slice(written, copied).Fill(output[written - 1]);
            return;
        }

        if (distance >= copied)
        {
            output.Slice(written - distance, copied).CopyTo(output.Slice(written, copied));
            return;
        }

        int src = written - distance;
        int dst = written;
        int end = written + copied;
        if (distance >= 8)
        {
            // Eight bytes at a time, each eight already written: the match is at least that far back.
            while (dst + 8 <= end)
            {
                ulong chunk = BinaryPrimitives.ReadUInt64LittleEndian(output[src..]);
                BinaryPrimitives.WriteUInt64LittleEndian(output[dst..], chunk);
                src += 8;
                dst += 8;
            }
        }

        while (dst < end)
        {
            output[dst++] = output[src++];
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

        public readonly ReadOnlySpan<byte> Data => _data;

        public readonly int Position => _position;

        public readonly ulong Bits => _bits;

        public readonly int Count => _count;

        public readonly int Padding => _padding;

        public void SetState(int position, ulong bits, int count)
        {
            _position = position;
            _bits = bits;
            _count = count;
        }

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
            int index = 0;
            while (index < length && _count >= 8)
            {
                bytes[index++] = (byte)Take(8);
            }

            int remaining = length - index;
            if (remaining <= 0)
            {
                return;
            }

            if (remaining > _data.Length - _position)
            {
                throw new InvalidDataException("The compressed data is cut short.");
            }

            _data.Slice(_position, remaining).CopyTo(bytes[index..]);
            _position += remaining;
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

    // A canonical Huffman code (RFC 1951, 3.2.2) from its symbols' lengths, backed by caller-owned stack spans.
    private readonly ref struct HuffmanTable(Span<ushort> fast, Span<ushort> counts, Span<ushort> ordered)
    {
        // For the next TableBits bits: (symbol << 4) | length, or 0 where the code is longer.
        public readonly Span<ushort> Fast = fast;

        // How many codes there are of each length, and the symbols in order of code.
        private readonly Span<ushort> _counts = counts;
        private readonly Span<ushort> _ordered = ordered;

        public void Build(ReadOnlySpan<byte> lengths)
        {
            _counts.Clear();
            Fast.Clear();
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
                int step = 1 << length;
                for (int index = reversed; index < Fast.Length; index += step)
                {
                    Fast[index] = entry;
                }
            }
        }

        public int DecodeSlow(int bits, out int codeLength)
        {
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
                    codeLength = length;
                    return _ordered[index + (code - first)];
                }

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException("The compressed data has a code that stands for nothing.");
        }

        public static int Decode(scoped HuffmanTable table, ref BitReader reader)
        {
            int entry = table.Fast[reader.Peek(TableBits)];
            if (entry != 0)
            {
                reader.Skip(entry & 0xF);
                return entry >> 4;
            }

            // A longer code, or none: a bit at a time against each length's first code.
            int bits = reader.Peek(MaxCodeLength);
            int symbol = table.DecodeSlow(bits, out int length);
            reader.Skip(length);
            return symbol;
        }
    }
}
