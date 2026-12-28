using System.Buffers.Binary;
using System.Numerics;

namespace CushtyUI.Imaging.Codecs;

// BC7 (BPTC UNORM), including all eight modes. Field order, interpolation and partition data follow
// https://registry.khronos.org/OpenGL/extensions/ARB/ARB_texture_compression_bptc.txt (appendix, tables M, P and A).
internal static class Bc7Decoder
{
    public static void Decode(ReadOnlySpan<byte> block, Span<byte> tile)
    {
        if (block[0] == 0)
        {
            // The reserved mode reads as transparent black.
            tile.Clear();
            return;
        }

        int mode = BitOperations.TrailingZeroCount((uint)block[0]);
        UInt128 bits = BinaryPrimitives.ReadUInt128LittleEndian(block) >> (mode + 1);
        (int subsets, int partitionBits, int colourBits, int alphaBits, int indexBits, int secondBits) = mode switch
        {
            0 => (3, 4, 4, 0, 3, 0),
            1 => (2, 6, 6, 0, 3, 0),
            2 => (3, 6, 5, 0, 2, 0),
            3 => (2, 6, 7, 0, 2, 0),
            4 => (1, 0, 5, 6, 2, 3),
            5 => (1, 0, 7, 8, 2, 2),
            6 => (1, 0, 7, 7, 4, 0),
            _ => (2, 6, 5, 5, 2, 0),
        };
        int partition = Take(ref bits, partitionBits);
        int rotation = secondBits == 0 ? 0 : Take(ref bits, 2);
        bool swapIndices = mode == 4 && Take(ref bits, 1) != 0;
        Span<byte> endpoints = stackalloc byte[6 * 4];
        ReadEndpoints(ref bits, endpoints, mode, subsets * 2, colourBits, alphaBits);

        uint groups = 0;
        int anchors = 1;
        if (subsets == 2)
        {
            groups = TwoSubsets[partition];
            anchors = TwoAnchors[partition];
        }
        else if (subsets == 3)
        {
            groups = ThreeSubsets[partition];
            anchors = ThreeAnchors[partition];
        }

        // Modes 4 and 5 have two sets of indices and just one subset. Each subset's anchor omits its high bit.
        UInt128 second = bits >> ((16 * indexBits) - subsets);
        if (BlockPixels.Supported)
        {
            BlockPixels.DecodeBc7(tile, endpoints, groups, anchors, indexBits, (ulong)bits,
                secondBits, (ulong)second, swapIndices, rotation);
            return;
        }

        ReadOnlySpan<byte> primaryWeights = Weights(indexBits);
        ReadOnlySpan<byte> secondaryWeights = secondBits == 0 ? [] : Weights(secondBits);
        for (int pixel = 0; pixel < 16; pixel++)
        {
            int start = (int)(groups & 3) * 8;
            int anchor = anchors & 1;
            int colour = primaryWeights[Take(ref bits, indexBits - anchor)];
            int alpha = secondBits == 0 ? colour : secondaryWeights[Take(ref second, secondBits - anchor)];
            if (swapIndices)
            {
                (colour, alpha) = (alpha, colour);
            }

            Span<byte> result = tile.Slice(pixel * 4, 4);
            for (int channel = 0; channel < 4; channel++)
            {
                int weight = channel == 3 ? alpha : colour;
                int left = endpoints[start + channel], right = endpoints[start + 4 + channel];
                result[channel] = (byte)((((64 - weight) * left) + (weight * right) + 32) >> 6);
            }

            if (rotation != 0)
            {
                (result[3], result[rotation - 1]) = (result[rotation - 1], result[3]);
            }

            groups >>= 2;
            anchors >>= 1;
        }
    }

    private static int Take(ref UInt128 bits, int count)
    {
        int value = (int)bits & ((1 << count) - 1);
        bits >>= count;
        return value;
    }

    private static void ReadEndpoints(
        ref UInt128 bits, Span<byte> endpoints, int mode, int count, int colourBits, int alphaBits)
    {
        // All the values for one channel fit in a word. Read the following precision bits ahead of
        // time so each endpoint can be expanded as we read it. Mode 1 shares a bit per pair.
        int precisionBits = mode switch
        {
            1 => count / 2,
            0 or 3 or 6 or 7 => count,
            _ => 0,
        };
        int valueBits = ((3 * colourBits) + alphaBits) * count;
        int precision = (int)(bits >> valueBits);
        int channels = alphaBits == 0 ? 3 : 4;
        endpoints.Fill(255); // Missing alpha is opaque.
        for (int channel = 0; channel < channels; channel++)
        {
            int width = channel == 3 ? alphaBits : colourBits;
            int mask = (1 << width) - 1;
            int stored = precisionBits == 0 ? width : width + 1;
            ulong values = (ulong)bits;
            bits >>= width * count;
            for (int endpoint = 0; endpoint < count; endpoint++)
            {
                int value = (int)values & mask;
                values >>= width;
                if (precisionBits != 0)
                {
                    int position = mode == 1 ? endpoint / 2 : endpoint;
                    value = (value << 1) | ((precision >> position) & 1);
                }

                // Replicate the high bits into the low end of the byte.
                value <<= 8 - stored;
                endpoints[(endpoint * 4) + channel] = (byte)(value | (value >> stored));
            }
        }

        bits >>= precisionBits;
    }

    // A 2, 3 or 4 bit index selects one of 4, 8 or 16 weights. Always leave 16 bytes for a vector lookup.
    internal static ReadOnlySpan<byte> Weights(int width)
    {
        ReadOnlySpan<byte> weights =
        [
            0, 21, 43, 64,
            0, 9, 18, 27, 37, 46, 55, 64,
            0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64,
        ];
        return weights.Slice((1 << width) - 4, 16);
    }

    // Each partition packs 16 subset numbers (two bits per pixel) and a mask of its anchor pixels,
    // both in row order from the low bits. Pixel zero always anchors the first subset.
    private static ReadOnlySpan<uint> TwoSubsets =>
    [
        0x50505050, 0x40404040, 0x54545454, 0x54505040, 0x50404000, 0x55545450, 0x55545040, 0x54504000,
        0x50400000, 0x55555450, 0x55544000, 0x54400000, 0x55555440, 0x55550000, 0x55555500, 0x55000000,
        0x55150100, 0x00004054, 0x15010000, 0x00405054, 0x00004050, 0x15050100, 0x05010000, 0x40505054,
        0x00404050, 0x05010100, 0x14141414, 0x05141450, 0x01155440, 0x00555500, 0x15014054, 0x05414150,
        0x44444444, 0x55005500, 0x11441144, 0x05055050, 0x05500550, 0x11114444, 0x41144114, 0x44111144,
        0x15055054, 0x01055040, 0x05041050, 0x05455150, 0x14414114, 0x50050550, 0x41411414, 0x00141400,
        0x00041504, 0x00105410, 0x10541000, 0x04150400, 0x50410514, 0x41051450, 0x05415014, 0x14054150,
        0x41050514, 0x41505014, 0x40011554, 0x54150140, 0x50505500, 0x00555050, 0x15151010, 0x54540404,
    ];

    private static ReadOnlySpan<uint> ThreeSubsets =>
    [
        0xaa685050, 0x6a5a5040, 0x5a5a4200, 0x5450a0a8, 0xa5a50000, 0xa0a05050, 0x5555a0a0, 0x5a5a5050,
        0xaa550000, 0xaa555500, 0xaaaa5500, 0x90909090, 0x94949494, 0xa4a4a4a4, 0xa9a59450, 0x2a0a4250,
        0xa5945040, 0x0a425054, 0xa5a5a500, 0x55a0a0a0, 0xa8a85454, 0x6a6a4040, 0xa4a45000, 0x1a1a0500,
        0x0050a4a4, 0xaaa59090, 0x14696914, 0x69691400, 0xa08585a0, 0xaa821414, 0x50a4a450, 0x6a5a0200,
        0xa9a58000, 0x5090a0a8, 0xa8a09050, 0x24242424, 0x00aa5500, 0x24924924, 0x24499224, 0x50a50a50,
        0x500aa550, 0xaaaa4444, 0x66660000, 0xa5a0a5a0, 0x50a050a0, 0x69286928, 0x44aaaa44, 0x66666600,
        0xaa444444, 0x54a854a8, 0x95809580, 0x96969600, 0xa85454a8, 0x80959580, 0xaa141414, 0x96960000,
        0xaaaa1414, 0xa05050a0, 0xa0a5a5a0, 0x96000000, 0x40804080, 0xa9a8a9a8, 0xaaaaaa44, 0x2a4a5254,
    ];

    private static ReadOnlySpan<ushort> TwoAnchors =>
    [
        0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001,
        0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001,
        0x8001, 0x0005, 0x0101, 0x0005, 0x0005, 0x0101, 0x0101, 0x8001,
        0x0005, 0x0101, 0x0005, 0x0005, 0x0101, 0x0101, 0x0005, 0x0005,
        0x8001, 0x8001, 0x0041, 0x0101, 0x0005, 0x0101, 0x8001, 0x8001,
        0x0005, 0x0101, 0x0005, 0x0005, 0x0005, 0x8001, 0x8001, 0x0041,
        0x0041, 0x0005, 0x0041, 0x0101, 0x8001, 0x8001, 0x0005, 0x0005,
        0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x0005, 0x0005, 0x8001,
    ];

    private static ReadOnlySpan<ushort> ThreeAnchors =>
    [
        0x8009, 0x0109, 0x8101, 0x8009, 0x8101, 0x8009, 0x8009, 0x8101,
        0x8101, 0x8101, 0x8041, 0x8041, 0x8041, 0x8021, 0x8009, 0x0109,
        0x8009, 0x0109, 0x8101, 0x8009, 0x8009, 0x0109, 0x8041, 0x0501,
        0x0029, 0x8101, 0x0141, 0x0441, 0x8101, 0x8021, 0x8401, 0x8101,
        0x8101, 0x8009, 0x8009, 0x0421, 0x0441, 0x0501, 0x0301, 0x8401,
        0x8041, 0x8009, 0x8101, 0x8021, 0x8009, 0x8041, 0x8041, 0x8101,
        0x8009, 0x8009, 0x8021, 0x8021, 0x8021, 0x8101, 0x8021, 0x8401,
        0x8021, 0x8401, 0x8101, 0xa001, 0x8009, 0x9001, 0x8009, 0x0109,
    ];
}
