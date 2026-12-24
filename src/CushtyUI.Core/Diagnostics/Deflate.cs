using System.Buffers.Binary;

namespace CushtyUI.Diagnostics;

/// <summary>
/// Compresses into a zlib stream (RFC 1950 round DEFLATE, RFC 1951) for the PNGs the headless tools write: matches
/// found through a hash of their first three bytes, written with the fixed Huffman codes. A screenshot comes out a
/// little larger than zlib makes it, without the runtime's zlib in every executable (about 100 KB).
/// </summary>
internal static class Deflate
{
    private const int WindowSize = 32768;
    private const int WindowMask = WindowSize - 1;
    private const int ShortestMatch = 3;
    private const int LongestMatch = 258;
    private const int HashBits = 15;
    private const int HashMask = (1 << HashBits) - 1;

    // How many earlier places with the same three bytes are tried for each match: more finds longer ones, slower.
    private const int ChainTries = 32;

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

    // What one thread compresses at a time: a big photo is shared between the cores, a small picture isn't.
    private const int PieceSize = 1 << 20;

    /// <summary>The zlib stream of <paramref name="data"/>: header, a fixed-code block for each piece, and its
    /// Adler-32.</summary>
    public static byte[] Compress(byte[] data)
    {
        // 32 KB window, deflate (0x78); the check bits make the header a multiple of 31.
        const byte Method = 0x78;
        const byte Flags = 0x01;
        byte[][] pieces = Blocks(data);
        byte[] output = new byte[2 + pieces.Sum(piece => piece.Length) + 4];
        output[0] = Method;
        output[1] = Flags;
        int written = 2;
        foreach (byte[] piece in pieces)
        {
            piece.CopyTo(output, written);
            written += piece.Length;
        }

        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(written), Adler32(data));
        return output;
    }

    // Every piece's block, made by this thread and as many of the pool's as there are cores for. The pool is used by
    // hand because Parallel.For adds 188 KB to every app.
    private static byte[][] Blocks(byte[] data)
    {
        var pieces = new byte[Math.Max(1, (data.Length + PieceSize - 1) / PieceSize)][];
        var left = new CountdownEvent(pieces.Length);
        int taken = 0;
        int helpers = OperatingSystem.IsBrowser() ? 0 : Math.Min(pieces.Length, Environment.ProcessorCount) - 1;
        for (int helper = 0; helper < helpers; helper++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => Work(), null);
        }

        Work();
        left.Wait();
        return pieces;

        void Work()
        {
            while (Interlocked.Increment(ref taken) - 1 is int piece && piece < pieces.Length)
            {
                pieces[piece] = Block(data, piece);
                left.Signal();
            }
        }
    }

    // One piece as a block of its own, ended on a whole byte so the next can follow it.
    private static byte[] Block(byte[] whole, int piece)
    {
        int start = piece * PieceSize;
        ReadOnlySpan<byte> data = whole.AsSpan(start, Math.Min(PieceSize, whole.Length - start));
        bool last = start + data.Length == whole.Length;
        var output = new BitWriter(data.Length / 4);
        output.Bits(last ? 1 : 0, 1);
        output.Bits(1, 2); // fixed Huffman codes

        int[] head = new int[HashMask + 1];
        Array.Fill(head, -1);
        int[] previous = new int[WindowSize];
        int position = 0;
        while (position < data.Length)
        {
            int length = 0;
            int distance = 0;
            if (position + ShortestMatch <= data.Length)
            {
                (length, distance) = LongestEarlier(data, position, head, previous);
            }

            if (length >= ShortestMatch)
            {
                WriteMatch(ref output, length, distance);
                for (int end = position + length; position < end; position++)
                {
                    Remember(data, position, head, previous);
                }
            }
            else
            {
                WriteLiteral(ref output, data[position]);
                Remember(data, position, head, previous);
                position++;
            }
        }

        WriteLiteral(ref output, 256); // the end of the block
        if (!last)
        {
            output.Bits(0, 3); // an empty stored block, which starts on a whole byte: its length, then that inverted
            output.Flush();
            output.Bits(0, 16);
            output.Bits(0xFFFF, 16);
        }

        output.Flush();
        return output.ToArray();
    }

    private static int Hash(ReadOnlySpan<byte> data, int position) =>
        ((data[position] << 10) ^ (data[position + 1] << 5) ^ data[position + 2]) & HashMask;

    private static void Remember(ReadOnlySpan<byte> data, int position, int[] head, int[] previous)
    {
        if (position + ShortestMatch > data.Length)
        {
            return;
        }

        int hash = Hash(data, position);
        previous[position & WindowMask] = head[hash];
        head[hash] = position;
    }

    // The longest match for the bytes at position among the last ChainTries places their first three bytes were.
    private static (int Length, int Distance) LongestEarlier(
        ReadOnlySpan<byte> data, int position, int[] head, int[] previous)
    {
        int longest = Math.Min(LongestMatch, data.Length - position);
        ReadOnlySpan<byte> ahead = data.Slice(position, longest);
        int bestLength = 0;
        int bestDistance = 0;
        int candidate = head[Hash(data, position)];
        for (int tries = 0; tries < ChainTries && candidate >= 0 && position - candidate <= WindowSize; tries++)
        {
            int length = ahead.CommonPrefixLength(data.Slice(candidate, longest));
            if (length > bestLength)
            {
                bestLength = length;
                bestDistance = position - candidate;
                if (length == longest)
                {
                    break;
                }
            }

            candidate = previous[candidate & WindowMask];
        }

        return (bestLength, bestDistance);
    }

    // The fixed literal/length codes (RFC 1951, 3.2.6): 0-143 in 8 bits, 144-255 in 9, 256-279 in 7, 280-287 in 8.
    private static void WriteLiteral(ref BitWriter output, int symbol)
    {
        (int code, int bits) = symbol switch
        {
            < 144 => (0x30 + symbol, 8),
            < 256 => (0x190 + symbol - 144, 9),
            < 280 => (symbol - 256, 7),
            _ => (0xC0 + symbol - 280, 8),
        };
        output.Code(code, bits);
    }

    private static void WriteMatch(ref BitWriter output, int length, int distance)
    {
        int lengthCode = LastAtMost(LengthBase, length);
        WriteLiteral(ref output, 257 + lengthCode);
        output.Bits(length - LengthBase[lengthCode], LengthExtra[lengthCode]);
        int distanceCode = LastAtMost(DistanceBase, distance);
        output.Code(distanceCode, 5);
        output.Bits(distance - DistanceBase[distanceCode], DistanceExtra[distanceCode]);
    }

    // The index of the last entry no greater than value, in an ascending table.
    private static int LastAtMost(ReadOnlySpan<ushort> table, int value)
    {
        int index = table.Length - 1;
        while (table[index] > value)
        {
            index--;
        }

        return index;
    }

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        const uint Modulus = 65521;

        // The most bytes summed before the sums must be reduced, so they stay in 32 bits.
        const int Run = 5552;
        uint low = 1;
        uint high = 0;
        while (!data.IsEmpty)
        {
            int count = Math.Min(Run, data.Length);
            foreach (byte value in data[..count])
            {
                low += value;
                high += low;
            }

            low %= Modulus;
            high %= Modulus;
            data = data[count..];
        }

        return (high << 16) | low;
    }

    // DEFLATE's bit order: values from their low bit, Huffman codes from their high bit.
    private struct BitWriter(int capacity)
    {
        private byte[] _bytes = new byte[Math.Max(capacity, 64)];
        private int _length;
        private ulong _pending;
        private int _pendingBits;

        public void Bits(int value, int count)
        {
            _pending |= (ulong)(uint)value << _pendingBits;
            _pendingBits += count;
            while (_pendingBits >= 8)
            {
                Put((byte)_pending);
                _pending >>= 8;
                _pendingBits -= 8;
            }
        }

        public void Code(int code, int count)
        {
            int reversed = 0;
            for (int bit = 0; bit < count; bit++)
            {
                reversed = (reversed << 1) | ((code >> bit) & 1);
            }

            Bits(reversed, count);
        }

        // Pads to a whole byte.
        public void Flush()
        {
            if (_pendingBits > 0)
            {
                Bits(0, 8 - _pendingBits);
            }
        }

        public readonly byte[] ToArray() => _bytes.AsSpan(0, _length).ToArray();

        private void Put(byte value)
        {
            if (_length == _bytes.Length)
            {
                Array.Resize(ref _bytes, _bytes.Length * 2);
            }

            _bytes[_length++] = value;
        }
    }
}
