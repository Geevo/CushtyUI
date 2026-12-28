using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CushtyUI.Imaging.Codecs;

// A whole 4 by 4 block's indices fit in one vector, a byte per texel. Each shuffle looks up sixteen
// bytes at once. The range of every index comes from the width of its field in the block.
internal static class BlockPixels
{
    /// <summary>True when a byte shuffle and a paired multiply-add each take a single instruction.</summary>
    public static bool Supported => Ssse3.IsSupported;

    // Repeat the index for each channel of the four pixels in this row.
    private static Vector128<byte> Row(int row)
    {
        Vector128<byte> columns = Vector128.Create(0u, 0x01010101u, 0x02020202u, 0x03030303u).AsByte();
        return columns + Vector128.Create((byte)(4 * row));
    }

    // A colour index names four consecutive RGBA bytes in the palette.
    private static Vector128<byte> Channels(Vector128<byte> offsets, Vector128<byte> row)
    {
        return Ssse3.Shuffle(offsets, row) + Vector128.Create(0x03020100u).AsByte();
    }

    public static void DecodeDxt(Span<byte> tile, ReadOnlySpan<byte> palette, uint indices,
        ReadOnlySpan<byte> alpha, ulong alphaIndices)
    {
        var colours = Vector128.Create(palette);
        Vector128<byte> offsets = Unpack(indices, 2) << 2;
        Vector128<byte> opacity = default;
        if (!alpha.IsEmpty)
        {
            Vector128<byte> values = Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(alpha)).AsByte();
            opacity = Ssse3.Shuffle(values, Unpack(alphaIndices, 3));
        }

        for (int row = 0; row < 4; row++)
        {
            Vector128<byte> lanes = Row(row);
            Vector128<byte> pixels = Ssse3.Shuffle(colours, Channels(offsets, lanes));
            if (!alpha.IsEmpty)
            {
                // A high bit in a shuffle index gives zero, so only the alpha bytes survive.
                pixels |= Ssse3.Shuffle(opacity, lanes | Vector128.Create(0x00808080u).AsByte());
            }

            pixels.CopyTo(tile[(row * 16)..]);
        }
    }

    // One pair of RGBA endpoints per subset. The index streams select the weights of the second endpoint.
    public static void DecodeBc7(Span<byte> tile, ReadOnlySpan<byte> endpoints, uint groups, int anchors,
        int indexBits, ulong indices, int secondBits, ulong second, bool swapIndices, int rotation)
    {
        Vector128<byte> offsets = Unpack(groups, 2) << 2;
        Vector128<byte> colour = Weights(indices, indexBits, anchors);
        Vector128<byte> alpha = colour;
        if (secondBits != 0)
        {
            alpha = Weights(second, secondBits, anchors);
            if (swapIndices)
            {
                (colour, alpha) = (alpha, colour);
            }
        }

        ReadOnlySpan<uint> pairs = MemoryMarshal.Cast<byte, uint>(endpoints);
        Vector128<byte> first = Vector128.Create(pairs[0], pairs[2], pairs[4], 0u).AsByte();
        Vector128<byte> last = Vector128.Create(pairs[1], pairs[3], pairs[5], 0u).AsByte();
        for (int row = 0; row < 4; row++)
        {
            Vector128<byte> lanes = Row(row);
            Vector128<byte> channels = Channels(offsets, lanes);
            Vector128<byte> left = Ssse3.Shuffle(first, channels);
            Vector128<byte> right = Ssse3.Shuffle(last, channels);
            Vector128<byte> weight = Ssse3.Shuffle(colour, lanes);
            if (secondBits != 0)
            {
                weight = Vector128.ConditionalSelect(Vector128.Create(0xff000000u).AsByte(),
                    Ssse3.Shuffle(alpha, lanes), weight);
            }

            Vector128<byte> pixels = Interpolate(left, right, weight);
            if (rotation != 0)
            {
                // Swap alpha with red, green or blue in each pixel.
                uint order = rotation switch
                {
                    1 => 0x00020103u,
                    2 => 0x01020300u,
                    _ => 0x02030100u,
                };
                var starts = Vector128.Create(0u, 0x04040404u, 0x08080808u, 0x0c0c0c0cu);
                pixels = Ssse3.Shuffle(pixels, (starts + Vector128.Create(order)).AsByte());
            }

            pixels.CopyTo(tile[(row * 16)..]);
        }
    }

    private static Vector128<byte> Weights(ulong packed, int width, int anchors)
    {
        // Restore each omitted high bit, in pixel order, before unpacking the fixed-width indices.
        while (anchors != 0)
        {
            int pixel = BitOperations.TrailingZeroCount((uint)anchors);
            ulong upper = ulong.MaxValue << (((pixel + 1) * width) - 1);
            packed = (packed & ~upper) | ((packed & upper) << 1);
            anchors &= anchors - 1;
        }

        var weights = Vector128.Create(Bc7Decoder.Weights(width));
        return Ssse3.Shuffle(weights, Unpack(packed, width));
    }

    // Interleaving the endpoints and their complementary weights lets a single instruction take the
    // two products and add them. Each sum is at most 255 * 64 and fits a signed 16-bit lane.
    private static Vector128<byte> Interpolate(Vector128<byte> left, Vector128<byte> right, Vector128<byte> weight)
    {
        Vector128<byte> inverse = Vector128.Create((byte)64) - weight;
        Vector128<short> low = Ssse3.MultiplyAddAdjacent(
            Sse2.UnpackLow(left, right), Sse2.UnpackLow(inverse, weight).AsSByte());
        Vector128<short> high = Ssse3.MultiplyAddAdjacent(
            Sse2.UnpackHigh(left, right), Sse2.UnpackHigh(inverse, weight).AsSByte());
        var rounding = Vector128.Create((short)32);
        return Sse2.PackUnsignedSaturate((low + rounding) >> 6, (high + rounding) >> 6);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Unpack(ulong packed, int width)
    {
        Vector128<byte> bytes = Vector128.CreateScalar(packed).AsByte();
        if (width == 3)
        {
            // Eight 3-bit fields occupy three bytes. Gather a two-byte window per field, then shift
            // its three bits to the top of the word by multiplying by the corresponding power of two.
            Vector128<byte> windows = Vector128.Create(
                (ushort)0x0100, 0x0100, 0x0100, 0x0201, 0x0201, 0x0201, 0x0302, 0x0302).AsByte();
            var shifts = Vector128.Create((ushort)8192, 1024, 128, 4096, 512, 64, 2048, 256);
            Vector128<ushort> low = Ssse3.Shuffle(bytes, windows).AsUInt16() * shifts;
            Vector128<ushort> high = Ssse3.Shuffle(bytes, windows + Vector128.Create((byte)3)).AsUInt16() * shifts;
            return Sse2.PackUnsignedSaturate((low >> 13).AsInt16(), (high >> 13).AsInt16());
        }

        Vector128<byte> pairs = Sse2.UnpackLow(bytes, (bytes.AsUInt16() >> 4).AsByte());
        if (width == 4)
        {
            return pairs & Vector128.Create((byte)15);
        }

        return Sse2.UnpackLow(pairs, (pairs.AsUInt16() >> 2).AsByte()) & Vector128.Create((byte)3);
    }
}
