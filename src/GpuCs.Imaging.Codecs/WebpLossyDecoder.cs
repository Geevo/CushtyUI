using System.Numerics;

namespace GpuCs.Imaging.Codecs;

/// <summary>The planes a lossy WebP decodes to: luma at full size, the two chroma planes at half each way.</summary>
internal sealed class YuvImage(
    int width, int height, int lumaStride, int chromaStride, byte[] luma, byte[] blue, byte[] red)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int LumaStride { get; } = lumaStride;
    public int ChromaStride { get; } = chromaStride;
    public byte[] Luma { get; } = luma;
    public byte[] BlueDifference { get; } = blue;
    public byte[] RedDifference { get; } = red;
}

/// <summary>
/// WebP's lossy format: a VP8 key frame (RFC 6386). The format fixes every step to the bit: the boolean decoder,
/// the token tree, the 4 x 4 transforms, the intra predictors and the loop filter, so each decoder gives the
/// same planes. This one is laid out as libwebp's (BSD, Google) is where the RFC leaves a choice of how, so that
/// a file libwebp refuses as cut short is refused here at the same point.
/// </summary>
internal ref struct WebpLossyDecoder
{
    private const int FrameHeaderLength = 10;
    private const int Segments = 4;
    private const int CoefficientTypes = 4;
    private const int Bands = 8;
    private const int Contexts = 3;
    private const int TokenNodes = 11;

    // The 4 x 4 prediction modes, in the order the tree gives them.
    private const int DcMode = 0;
    private const int TrueMotionMode = 1;
    private const int VerticalMode = 2;
    private const int HorizontalMode = 3;
    private const int DownRightMode = 4;
    private const int VerticalRightMode = 5;
    private const int DownLeftMode = 6;
    private const int VerticalLeftMode = 7;
    private const int HorizontalDownMode = 8;
    private const int HorizontalUpMode = 9;

    // DC prediction where a macroblock has no row above, no column to its left, or neither.
    private const int DcNoTop = 4;
    private const int DcNoLeft = 5;
    private const int DcNoTopLeft = 6;

    // The working area a macroblock is predicted and rebuilt in: 32 bytes a row, luma with a row above and a
    // column to the left, then the two chroma blocks side by side with theirs.
    private const int Stride = 32;
    private const int WorkSize = (Stride * 17) + (Stride * 9);
    private const int LumaStart = Stride + 8;
    private const int BlueStart = LumaStart + (Stride * 16) + Stride;
    private const int RedStart = BlueStart + 16;

    // The key frame tree for 4 x 4 modes: a pair for each node, a mode negated or the next node.
    private static ReadOnlySpan<sbyte> SubblockModeTree =>
    [
        -DcMode, 1, -TrueMotionMode, 2, -VerticalMode, 3, 4, 6, -HorizontalMode, 5, -DownRightMode,
        -VerticalRightMode, -DownLeftMode, 7, -VerticalLeftMode, 8, -HorizontalDownMode, -HorizontalUpMode,
    ];

    // Which band of probabilities each coefficient position uses, and one past the end.
    private static ReadOnlySpan<byte> BandOf => [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0];
    private static ReadOnlySpan<byte> Zigzag => [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];

    // The extra bits of the four largest coefficient categories, each with its own fixed probabilities.
    private static ReadOnlySpan<byte> Category3 => [173, 148, 140];
    private static ReadOnlySpan<byte> Category4 => [176, 155, 140, 135];
    private static ReadOnlySpan<byte> Category5 => [180, 157, 141, 134, 130];
    private static ReadOnlySpan<byte> Category6 => [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129];

    // The boolean decoder's state for one partition of the data.
    private struct BoolReader
    {
        public int Position;
        public int End;
        public ulong Value;
        public uint Range;
        public int Bits;
        public bool PastEnd;
    }

    private struct FilterStrength
    {
        public byte Limit;
        public byte InteriorLimit;
        public byte HighEdgeVariance;
        public bool InnerEdges;
    }

    private readonly ReadOnlySpan<byte> _data;
    private readonly byte[] _probabilities = new byte[CoefficientTypes * Bands * Contexts * TokenNodes];
    private readonly byte[] _segmentProbabilities = [255, 255, 255];
    private readonly int[] _segmentQuantizers = new int[Segments];
    private readonly int[] _segmentFilterStrengths = new int[Segments];
    private readonly int[] _referenceFilterDeltas = new int[4];
    private readonly int[] _modeFilterDeltas = new int[4];

    // For each segment: the DC and AC steps for luma, the second-order luma block, and chroma.
    private readonly int[] _quantizers = new int[Segments * 6];
    private readonly FilterStrength[] _strengths = new FilterStrength[Segments * 2];
    private readonly BoolReader[] _tokenPartitions = new BoolReader[8];
    private readonly byte[] _work = new byte[WorkSize];
    private readonly short[] _coefficients = new short[384];
    private readonly byte[] _modes = new byte[16];
    private readonly byte[] _leftModes = new byte[4];
    private BoolReader _header;
    private int _width;
    private int _height;
    private int _blocksAcross;
    private int _blocksDown;
    private bool _useSegments;
    private bool _updateSegmentMap;
    private bool _absoluteSegmentValues;
    private bool _simpleFilter;
    private int _filterLevel;
    private int _sharpness;
    private bool _useFilterDeltas;
    private int _filterKind;
    private int _partitionMask;
    private bool _useSkipProbability;
    private byte _skipProbability;

    private WebpLossyDecoder(ReadOnlySpan<byte> data)
    {
        _data = data;
    }

    /// <summary>The size a VP8 chunk states, from the ten bytes a key frame starts with.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        (width, height) = (0, 0);
        bool keyFrame = data.Length >= FrameHeaderLength && (data[0] & 1) == 0
            && data[3] == 0x9D && data[4] == 0x01 && data[5] == 0x2A;
        if (!keyFrame)
        {
            return false;
        }

        width = (data[6] | (data[7] << 8)) & 0x3FFF;
        height = (data[8] | (data[9] << 8)) & 0x3FFF;
        return width > 0 && height > 0;
    }

    public static YuvImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        var decoder = new WebpLossyDecoder(data);
        return decoder.DecodeFrame(maxPixels);
    }

    private YuvImage DecodeFrame(long maxPixels)
    {
        if (!TryReadSize(_data, out _width, out _height))
        {
            throw new InvalidDataException("Not a lossy WebP image.");
        }

        uint tag = (uint)(_data[0] | (_data[1] << 8) | (_data[2] << 16));
        int profile = (int)(tag >> 1) & 7;
        bool shown = ((tag >> 4) & 1) != 0;
        int firstPartitionLength = (int)(tag >> 5);
        if (profile > 3 || !shown || firstPartitionLength > _data.Length - FrameHeaderLength)
        {
            throw new InvalidDataException("The WebP image's frame header is wrong.");
        }

        ImageCodec.CheckSize(_width, _height, maxPixels);
        _blocksAcross = (_width + 15) >> 4;
        _blocksDown = (_height + 15) >> 4;
        Vp8Tables.CoefficientProbabilities.CopyTo(_probabilities);
        _header = Open(FrameHeaderLength, firstPartitionLength);

        // The colour space and whether pixels need clamping: neither changes anything here.
        ReadValue(ref _header, 2);
        ReadSegmentHeader();
        ReadFilterHeader();
        ReadPartitions(FrameHeaderLength + firstPartitionLength);
        ReadQuantizers();

        // Whether the probabilities are kept for the next frame: there is none.
        ReadValue(ref _header, 1);
        ReadProbabilities();
        if (_header.PastEnd)
        {
            throw new InvalidDataException("The WebP image is cut short.");
        }

        ComputeFilterStrengths();
        return DecodeBlocks();
    }

    // The boolean decoder (RFC 6386 section 7), kept as libwebp keeps it: the range less one, and a value of
    // which Bits more than the top eight are still to come ---------------------------------------------

    private readonly BoolReader Open(int start, int length)
    {
        var reader = new BoolReader { Position = start, End = start + length, Range = 254, Bits = -8 };
        Load(ref reader);
        return reader;
    }

    private readonly void Load(ref BoolReader reader)
    {
        if (reader.Position < reader.End)
        {
            reader.Bits += 8;
            reader.Value = _data[reader.Position++] | (reader.Value << 8);
        }
        else if (!reader.PastEnd)
        {
            reader.Value <<= 8;
            reader.Bits += 8;
            reader.PastEnd = true;
        }
        else
        {
            reader.Bits = 0;
        }
    }

    private readonly int ReadBit(ref BoolReader reader, int probability)
    {
        uint range = reader.Range;
        if (reader.Bits < 0)
        {
            Load(ref reader);
        }

        int position = reader.Bits;
        uint split = (range * (uint)probability) >> 8;
        uint value = (uint)(reader.Value >> position);
        int bit = value > split ? 1 : 0;
        if (bit != 0)
        {
            range -= split;
            reader.Value -= (ulong)(split + 1) << position;
        }
        else
        {
            range = split + 1;
        }

        int shift = 7 ^ BitOperations.Log2(range);
        range <<= shift;
        reader.Bits -= shift;
        reader.Range = range - 1;
        return bit;
    }

    // A value's sign, at even odds, applied to it.
    private readonly int ReadSigned(ref BoolReader reader, int magnitude)
    {
        if (reader.Bits < 0)
        {
            Load(ref reader);
        }

        int position = reader.Bits;
        uint split = reader.Range >> 1;
        uint value = (uint)(reader.Value >> position);
        int mask = (int)(split - value) >> 31;
        reader.Bits -= 1;
        reader.Range += (uint)mask;
        reader.Range |= 1;
        reader.Value -= (ulong)((split + 1) & (uint)mask) << position;
        return (magnitude ^ mask) - mask;
    }

    private readonly int ReadValue(ref BoolReader reader, int bits)
    {
        int value = 0;
        while (bits-- > 0)
        {
            value |= ReadBit(ref reader, 0x80) << bits;
        }

        return value;
    }

    private readonly bool ReadFlag(ref BoolReader reader)
    {
        return ReadBit(ref reader, 0x80) != 0;
    }

    private readonly int ReadSignedValue(ref BoolReader reader, int bits)
    {
        int value = ReadValue(ref reader, bits);
        return ReadFlag(ref reader) ? -value : value;
    }

    // The frame header (RFC 6386 section 9) ----------------------------------------------------------

    private void ReadSegmentHeader()
    {
        _useSegments = ReadFlag(ref _header);
        if (!_useSegments)
        {
            return;
        }

        _updateSegmentMap = ReadFlag(ref _header);
        if (ReadFlag(ref _header))
        {
            _absoluteSegmentValues = ReadFlag(ref _header);
            for (int segment = 0; segment < Segments; segment++)
            {
                _segmentQuantizers[segment] = ReadFlag(ref _header) ? ReadSignedValue(ref _header, 7) : 0;
            }

            for (int segment = 0; segment < Segments; segment++)
            {
                _segmentFilterStrengths[segment] = ReadFlag(ref _header) ? ReadSignedValue(ref _header, 6) : 0;
            }
        }

        if (_updateSegmentMap)
        {
            for (int node = 0; node < _segmentProbabilities.Length; node++)
            {
                _segmentProbabilities[node] = ReadFlag(ref _header) ? (byte)ReadValue(ref _header, 8) : (byte)255;
            }
        }
    }

    private void ReadFilterHeader()
    {
        _simpleFilter = ReadFlag(ref _header);
        _filterLevel = ReadValue(ref _header, 6);
        _sharpness = ReadValue(ref _header, 3);
        _useFilterDeltas = ReadFlag(ref _header);
        if (_useFilterDeltas && ReadFlag(ref _header))
        {
            for (int index = 0; index < _referenceFilterDeltas.Length; index++)
            {
                if (ReadFlag(ref _header))
                {
                    _referenceFilterDeltas[index] = ReadSignedValue(ref _header, 6);
                }
            }

            for (int index = 0; index < _modeFilterDeltas.Length; index++)
            {
                if (ReadFlag(ref _header))
                {
                    _modeFilterDeltas[index] = ReadSignedValue(ref _header, 6);
                }
            }
        }

        // 0 for no filter, 1 for the simple one, 2 for the normal one.
        _filterKind = _filterLevel == 0 ? 0 : (_simpleFilter ? 1 : 2);
    }

    // The coefficient data is in 1, 2, 4 or 8 partitions, each macroblock row using the next in turn. All but the
    // last have their lengths, three bytes each, before the first of them.
    private void ReadPartitions(int start)
    {
        int lastPartition = (1 << ReadValue(ref _header, 2)) - 1;
        _partitionMask = lastPartition;
        int left = _data.Length - start;
        if (left < 3 * lastPartition)
        {
            throw new InvalidDataException("The WebP image is cut short.");
        }

        int sizes = start;
        int partitionStart = start + (lastPartition * 3);
        left -= lastPartition * 3;
        for (int partition = 0; partition < lastPartition; partition++)
        {
            int length = _data[sizes] | (_data[sizes + 1] << 8) | (_data[sizes + 2] << 16);
            length = Math.Min(length, left);
            _tokenPartitions[partition] = Open(partitionStart, length);
            partitionStart += length;
            left -= length;
            sizes += 3;
        }

        _tokenPartitions[lastPartition] = Open(partitionStart, left);
        if (partitionStart >= _data.Length)
        {
            throw new InvalidDataException("The WebP image is cut short.");
        }
    }

    private void ReadQuantizers()
    {
        int baseIndex = ReadValue(ref _header, 7);
        int lumaDc = ReadFlag(ref _header) ? ReadSignedValue(ref _header, 4) : 0;
        int secondDc = ReadFlag(ref _header) ? ReadSignedValue(ref _header, 4) : 0;
        int secondAc = ReadFlag(ref _header) ? ReadSignedValue(ref _header, 4) : 0;
        int chromaDc = ReadFlag(ref _header) ? ReadSignedValue(ref _header, 4) : 0;
        int chromaAc = ReadFlag(ref _header) ? ReadSignedValue(ref _header, 4) : 0;
        for (int segment = 0; segment < Segments; segment++)
        {
            int index = baseIndex;
            if (_useSegments)
            {
                index = _segmentQuantizers[segment] + (_absoluteSegmentValues ? 0 : baseIndex);
            }

            Span<int> steps = _quantizers.AsSpan(segment * 6, 6);
            steps[0] = Vp8Tables.DcQuantizers[Math.Clamp(index + lumaDc, 0, 127)];
            steps[1] = Vp8Tables.AcQuantizers[Math.Clamp(index, 0, 127)];
            steps[2] = Vp8Tables.DcQuantizers[Math.Clamp(index + secondDc, 0, 127)] * 2;

            // The second-order AC step is 155/100 of the table's, and never under 8.
            steps[3] = Math.Max(8, (Vp8Tables.AcQuantizers[Math.Clamp(index + secondAc, 0, 127)] * 101581) >> 16);
            steps[4] = Vp8Tables.DcQuantizers[Math.Clamp(index + chromaDc, 0, 117)];
            steps[5] = Vp8Tables.AcQuantizers[Math.Clamp(index + chromaAc, 0, 127)];
        }
    }

    private void ReadProbabilities()
    {
        ReadOnlySpan<byte> updates = Vp8Tables.CoefficientUpdateProbabilities;
        for (int index = 0; index < _probabilities.Length; index++)
        {
            if (ReadBit(ref _header, updates[index]) != 0)
            {
                _probabilities[index] = (byte)ReadValue(ref _header, 8);
            }
        }

        _useSkipProbability = ReadFlag(ref _header);
        if (_useSkipProbability)
        {
            _skipProbability = (byte)ReadValue(ref _header, 8);
        }
    }

    // How strongly each segment's macroblocks are filtered, for 16 x 16 and for 4 x 4 prediction.
    private readonly void ComputeFilterStrengths()
    {
        if (_filterKind == 0)
        {
            return;
        }

        for (int segment = 0; segment < Segments; segment++)
        {
            int baseLevel = _filterLevel;
            if (_useSegments)
            {
                baseLevel = _segmentFilterStrengths[segment] + (_absoluteSegmentValues ? 0 : _filterLevel);
            }

            for (int subblocks = 0; subblocks <= 1; subblocks++)
            {
                int level = baseLevel;
                if (_useFilterDeltas)
                {
                    level += _referenceFilterDeltas[0] + (subblocks == 1 ? _modeFilterDeltas[0] : 0);
                }

                level = Math.Clamp(level, 0, 63);
                var strength = new FilterStrength { InnerEdges = subblocks == 1 };
                if (level > 0)
                {
                    int interior = level;
                    if (_sharpness > 0)
                    {
                        interior >>= _sharpness > 4 ? 2 : 1;
                        interior = Math.Min(interior, 9 - _sharpness);
                    }

                    interior = Math.Max(interior, 1);
                    strength.InteriorLimit = (byte)interior;
                    strength.Limit = (byte)((2 * level) + interior);
                    strength.HighEdgeVariance = (byte)(level >= 40 ? 2 : (level >= 15 ? 1 : 0));
                }

                _strengths[(segment * 2) + subblocks] = strength;
            }
        }
    }

    // Macroblocks ----------------------------------------------------------------------------------

    private YuvImage DecodeBlocks()
    {
        int lumaStride = _blocksAcross * 16;
        int chromaStride = _blocksAcross * 8;
        byte[] luma = new byte[lumaStride * _blocksDown * 16];
        byte[] blue = new byte[chromaStride * _blocksDown * 8];
        byte[] red = new byte[chromaStride * _blocksDown * 8];

        // What each macroblock passes to the one below: its modes, which of its blocks had coefficients, and
        // its bottom rows before any filtering.
        byte[] topModes = new byte[_blocksAcross * 4];
        byte[] topNonZero = new byte[_blocksAcross];
        byte[] topNonZeroDc = new byte[_blocksAcross];
        byte[] topLuma = new byte[_blocksAcross * 16];
        byte[] topBlue = new byte[_blocksAcross * 8];
        byte[] topRed = new byte[_blocksAcross * 8];
        var filters = new FilterStrength[_blocksAcross * _blocksDown];
        for (int blockY = 0; blockY < _blocksDown; blockY++)
        {
            ref BoolReader tokens = ref _tokenPartitions[blockY & _partitionMask];
            byte leftNonZero = 0;
            byte leftNonZeroDc = 0;
            _leftModes.AsSpan().Clear();
            PrepareRow(blockY);
            for (int blockX = 0; blockX < _blocksAcross; blockX++)
            {
                int segment = 0;
                if (_updateSegmentMap)
                {
                    segment = ReadBit(ref _header, _segmentProbabilities[0]) == 0
                        ? ReadBit(ref _header, _segmentProbabilities[1])
                        : ReadBit(ref _header, _segmentProbabilities[2]) + 2;
                }

                bool skip = _useSkipProbability && ReadBit(ref _header, _skipProbability) != 0;
                bool subblocks = ReadBit(ref _header, 145) == 0;
                Span<byte> above = topModes.AsSpan(blockX * 4, 4);
                ReadLumaModes(subblocks, above);
                int chromaMode = ReadChromaMode();

                uint nonZeroLuma = 0;
                uint nonZeroChroma = 0;
                if (!skip)
                {
                    bool none = ReadResiduals(
                        ref tokens, subblocks, segment, ref topNonZero[blockX], ref leftNonZero,
                        ref topNonZeroDc[blockX], ref leftNonZeroDc, out nonZeroLuma, out nonZeroChroma);
                    skip = none;
                }
                else
                {
                    topNonZero[blockX] = 0;
                    leftNonZero = 0;
                    if (!subblocks)
                    {
                        topNonZeroDc[blockX] = 0;
                        leftNonZeroDc = 0;
                    }
                }

                if (_filterKind > 0)
                {
                    FilterStrength strength = _strengths[(segment * 2) + (subblocks ? 1 : 0)];
                    strength.InnerEdges |= !skip;
                    filters[(blockY * _blocksAcross) + blockX] = strength;
                }

                if (tokens.PastEnd)
                {
                    throw new InvalidDataException("The WebP image is cut short.");
                }

                Reconstruct(
                    blockX, blockY, subblocks, chromaMode, nonZeroLuma, nonZeroChroma, topLuma, topBlue, topRed);
                CopyOut(luma, (blockY * 16 * lumaStride) + (blockX * 16), lumaStride, LumaStart, 16);
                CopyOut(blue, (blockY * 8 * chromaStride) + (blockX * 8), chromaStride, BlueStart, 8);
                CopyOut(red, (blockY * 8 * chromaStride) + (blockX * 8), chromaStride, RedStart, 8);
            }

            if (_header.PastEnd)
            {
                throw new InvalidDataException("The WebP image is cut short.");
            }
        }

        if (_filterKind > 0)
        {
            for (int blockY = 0; blockY < _blocksDown; blockY++)
            {
                for (int blockX = 0; blockX < _blocksAcross; blockX++)
                {
                    FilterBlock(
                        filters[(blockY * _blocksAcross) + blockX], blockX, blockY, luma, blue, red, lumaStride,
                        chromaStride);
                }
            }
        }

        return new YuvImage(_width, _height, lumaStride, chromaStride, luma, blue, red);
    }

    private readonly void CopyOut(byte[] plane, int offset, int planeStride, int start, int size)
    {
        for (int row = 0; row < size; row++)
        {
            _work.AsSpan(start + (row * Stride), size).CopyTo(plane.AsSpan(offset + (row * planeStride)));
        }
    }

    // The modes of a macroblock's sixteen luma blocks: one for all of them, or each from the ones above and to
    // its left (RFC 6386 section 11).
    private void ReadLumaModes(bool subblocks, Span<byte> above)
    {
        if (!subblocks)
        {
            int mode = ReadBit(ref _header, 156) != 0
                ? (ReadBit(ref _header, 128) != 0 ? TrueMotionMode : HorizontalMode)
                : (ReadBit(ref _header, 163) != 0 ? VerticalMode : DcMode);
            _modes[0] = (byte)mode;
            above.Fill((byte)mode);
            _leftModes.AsSpan().Fill((byte)mode);
            return;
        }

        ReadOnlySpan<byte> probabilities = Vp8Tables.SubblockModeProbabilities;
        for (int y = 0; y < 4; y++)
        {
            int mode = _leftModes[y];
            for (int x = 0; x < 4; x++)
            {
                ReadOnlySpan<byte> nodes = probabilities.Slice(((above[x] * 10) + mode) * 9, 9);
                int node = SubblockModeTree[ReadBit(ref _header, nodes[0])];
                while (node > 0)
                {
                    node = SubblockModeTree[(2 * node) + ReadBit(ref _header, nodes[node])];
                }

                mode = -node;
                above[x] = (byte)mode;
            }

            above.CopyTo(_modes.AsSpan(y * 4));
            _leftModes[y] = (byte)mode;
        }
    }

    private int ReadChromaMode()
    {
        if (ReadBit(ref _header, 142) == 0)
        {
            return DcMode;
        }

        if (ReadBit(ref _header, 114) == 0)
        {
            return VerticalMode;
        }

        return ReadBit(ref _header, 183) != 0 ? TrueMotionMode : HorizontalMode;
    }

    // Coefficients (RFC 6386 section 13) -------------------------------------------------------------

    private static int ProbabilityOffset(int type, int band, int context)
    {
        return ((((type * Bands) + band) * Contexts) + context) * TokenNodes;
    }

    // One block's coefficients from position first on, dequantized into zigzag order. Returns one past the last
    // position that held one.
    private readonly int ReadCoefficients(
        ref BoolReader tokens, int type, int context, int dcStep, int acStep, int first, Span<short> block)
    {
        int position = first;
        int nodes = ProbabilityOffset(type, BandOf[position], context);
        for (; position < 16; position++)
        {
            if (ReadBit(ref tokens, _probabilities[nodes]) == 0)
            {
                return position;
            }

            while (ReadBit(ref tokens, _probabilities[nodes + 1]) == 0)
            {
                nodes = ProbabilityOffset(type, BandOf[++position], 0);
                if (position == 16)
                {
                    return 16;
                }
            }

            int nextBand = BandOf[position + 1];
            int value;
            if (ReadBit(ref tokens, _probabilities[nodes + 2]) == 0)
            {
                value = 1;
                nodes = ProbabilityOffset(type, nextBand, 1);
            }
            else
            {
                value = ReadLargeValue(ref tokens, nodes);
                nodes = ProbabilityOffset(type, nextBand, 2);
            }

            block[Zigzag[position]] = (short)(ReadSigned(ref tokens, value) * (position > 0 ? acStep : dcStep));
        }

        return 16;
    }

    private readonly int ReadLargeValue(ref BoolReader tokens, int nodes)
    {
        ReadOnlySpan<byte> probabilities = _probabilities.AsSpan(nodes, TokenNodes);
        if (ReadBit(ref tokens, probabilities[3]) == 0)
        {
            if (ReadBit(ref tokens, probabilities[4]) == 0)
            {
                return 2;
            }

            return 3 + ReadBit(ref tokens, probabilities[5]);
        }

        if (ReadBit(ref tokens, probabilities[6]) == 0)
        {
            if (ReadBit(ref tokens, probabilities[7]) == 0)
            {
                return 5 + ReadBit(ref tokens, 159);
            }

            int value = 7 + (2 * ReadBit(ref tokens, 165));
            return value + ReadBit(ref tokens, 145);
        }

        int high = ReadBit(ref tokens, probabilities[8]);
        int low = ReadBit(ref tokens, probabilities[9 + high]);
        int category = (2 * high) + low;
        ReadOnlySpan<byte> extra = category switch
        {
            0 => Category3,
            1 => Category4,
            2 => Category5,
            _ => Category6,
        };
        int bits = 0;
        foreach (byte probability in extra)
        {
            bits += bits + ReadBit(ref tokens, probability);
        }

        return bits + 3 + (8 << category);
    }

    // Two bits for a block: 0 for no coefficients, 1 for a DC only, 2 for the first three, 3 for more.
    private static uint WithBlock(uint blocks, int count, bool dcNonZero)
    {
        uint code = count > 3 ? 3u : (count > 1 ? 2u : (dcNonZero ? 1u : 0u));
        return (blocks << 2) | code;
    }

    // A macroblock's coefficients into _coefficients, 16 for each of its 16 luma and 8 chroma blocks. Returns
    // whether there were none at all.
    private readonly bool ReadResiduals(
        ref BoolReader tokens, bool subblocks, int segment, ref byte topNonZero, ref byte leftNonZero,
        ref byte topNonZeroDc, ref byte leftNonZeroDc, out uint nonZeroLuma, out uint nonZeroChroma)
    {
        const int SecondOrder = 1;
        const int LumaAfterSecondOrder = 0;
        const int Chroma = 2;
        const int LumaWithDc = 3;
        ReadOnlySpan<int> steps = _quantizers.AsSpan(segment * 6, 6);
        Span<short> coefficients = _coefficients;
        coefficients.Clear();
        int first = 0;
        int lumaType = LumaWithDc;
        if (!subblocks)
        {
            // The sixteen blocks' DCs were sent as a block of their own, to be spread back by its own transform.
            Span<short> dc = stackalloc short[16];
            dc.Clear();
            int context = topNonZeroDc + leftNonZeroDc;
            int count = ReadCoefficients(ref tokens, SecondOrder, context, steps[2], steps[3], 0, dc);
            byte any = (byte)(count > 0 ? 1 : 0);
            topNonZeroDc = any;
            leftNonZeroDc = any;
            if (count > 1)
            {
                InverseWalshHadamard(dc, coefficients);
            }
            else
            {
                short value = (short)((dc[0] + 3) >> 3);
                for (int block = 0; block < 16; block++)
                {
                    coefficients[block * 16] = value;
                }
            }

            first = 1;
            lumaType = LumaAfterSecondOrder;
        }

        int top = topNonZero & 0x0F;
        int left = leftNonZero & 0x0F;
        nonZeroLuma = 0;
        int at = 0;
        for (int y = 0; y < 4; y++)
        {
            int leftBit = left & 1;
            uint blocks = 0;
            for (int x = 0; x < 4; x++)
            {
                int context = leftBit + (top & 1);
                Span<short> block = coefficients.Slice(at, 16);
                int count = ReadCoefficients(ref tokens, lumaType, context, steps[0], steps[1], first, block);
                leftBit = count > first ? 1 : 0;
                top = (top >> 1) | (leftBit << 7);
                blocks = WithBlock(blocks, count, block[0] != 0);
                at += 16;
            }

            top >>= 4;
            left = (left >> 1) | (leftBit << 7);
            nonZeroLuma = (nonZeroLuma << 8) | blocks;
        }

        int topOut = top;
        int leftOut = left >> 4;
        nonZeroChroma = 0;
        for (int channel = 0; channel < 4; channel += 2)
        {
            uint blocks = 0;
            top = topNonZero >> (4 + channel);
            left = leftNonZero >> (4 + channel);
            for (int y = 0; y < 2; y++)
            {
                int leftBit = left & 1;
                for (int x = 0; x < 2; x++)
                {
                    int context = leftBit + (top & 1);
                    Span<short> block = coefficients.Slice(at, 16);
                    int count = ReadCoefficients(ref tokens, Chroma, context, steps[4], steps[5], 0, block);
                    leftBit = count > 0 ? 1 : 0;
                    top = (top >> 1) | (leftBit << 3);
                    blocks = WithBlock(blocks, count, block[0] != 0);
                    at += 16;
                }

                top >>= 2;
                left = (left >> 1) | (leftBit << 5);
            }

            nonZeroChroma |= blocks << (4 * channel);
            topOut |= (top << 4) << channel;
            leftOut |= (left & 0xF0) << channel;
        }

        topNonZero = (byte)topOut;
        leftNonZero = (byte)leftOut;
        return (nonZeroLuma | nonZeroChroma) == 0;
    }

    // Reconstruction (RFC 6386 sections 12 and 14) ---------------------------------------------------

    // Before a row: the column to the left of its first macroblock is 129, and the row above the first row 127.
    private readonly void PrepareRow(int blockY)
    {
        for (int row = 0; row < 16; row++)
        {
            _work[LumaStart + (row * Stride) - 1] = 129;
        }

        for (int row = 0; row < 8; row++)
        {
            _work[BlueStart + (row * Stride) - 1] = 129;
            _work[RedStart + (row * Stride) - 1] = 129;
        }

        if (blockY > 0)
        {
            _work[LumaStart - 1 - Stride] = 129;
            _work[BlueStart - 1 - Stride] = 129;
            _work[RedStart - 1 - Stride] = 129;
        }
        else
        {
            _work.AsSpan(LumaStart - Stride - 1, 16 + 4 + 1).Fill(127);
            _work.AsSpan(BlueStart - Stride - 1, 8 + 1).Fill(127);
            _work.AsSpan(RedStart - Stride - 1, 8 + 1).Fill(127);
        }
    }

    private readonly void Reconstruct(
        int blockX, int blockY, bool subblocks, int chromaMode, uint nonZeroLuma, uint nonZeroChroma, byte[] topLuma,
        byte[] topBlue, byte[] topRed)
    {
        Span<byte> work = _work;

        // The last columns of the macroblock to the left become this one's left edge, the corner above included.
        if (blockX > 0)
        {
            for (int row = -1; row < 16; row++)
            {
                work.Slice(LumaStart + (row * Stride) + 12, 4).CopyTo(work[(LumaStart + (row * Stride) - 4)..]);
            }

            for (int row = -1; row < 8; row++)
            {
                work.Slice(BlueStart + (row * Stride) + 4, 4).CopyTo(work[(BlueStart + (row * Stride) - 4)..]);
                work.Slice(RedStart + (row * Stride) + 4, 4).CopyTo(work[(RedStart + (row * Stride) - 4)..]);
            }
        }

        if (blockY > 0)
        {
            topLuma.AsSpan(blockX * 16, 16).CopyTo(work[(LumaStart - Stride)..]);
            topBlue.AsSpan(blockX * 8, 8).CopyTo(work[(BlueStart - Stride)..]);
            topRed.AsSpan(blockX * 8, 8).CopyTo(work[(RedStart - Stride)..]);
        }

        ReadOnlySpan<short> coefficients = _coefficients;
        uint bits = nonZeroLuma;
        if (subblocks)
        {
            // The four pixels above and to the right of the macroblock, which the blocks of its right-hand
            // column all use: the next macroblock's top row, or the last pixel again at the row's end.
            Span<byte> topRight = work.Slice(LumaStart - Stride + 16, 4);
            if (blockY > 0)
            {
                if (blockX >= _blocksAcross - 1)
                {
                    topRight.Fill(topLuma[(blockX * 16) + 15]);
                }
                else
                {
                    topLuma.AsSpan((blockX + 1) * 16, 4).CopyTo(topRight);
                }
            }

            for (int row = 1; row <= 3; row++)
            {
                topRight.CopyTo(work[(LumaStart - Stride + 16 + (row * 4 * Stride))..]);
            }

            for (int block = 0; block < 16; block++, bits <<= 2)
            {
                int start = LumaStart + ((block & 3) * 4) + ((block >> 2) * 4 * Stride);
                PredictSubblock(work, start, _modes[block]);
                AddTransform(bits >> 30, coefficients.Slice(block * 16, 16), work, start);
            }
        }
        else
        {
            PredictBlock(work, LumaStart, 16, EdgeMode(blockX, blockY, _modes[0]));
            if (bits != 0)
            {
                for (int block = 0; block < 16; block++, bits <<= 2)
                {
                    int start = LumaStart + ((block & 3) * 4) + ((block >> 2) * 4 * Stride);
                    AddTransform(bits >> 30, coefficients.Slice(block * 16, 16), work, start);
                }
            }
        }

        int mode = EdgeMode(blockX, blockY, chromaMode);
        PredictBlock(work, BlueStart, 8, mode);
        PredictBlock(work, RedStart, 8, mode);
        AddChromaTransforms(nonZeroChroma, coefficients.Slice(16 * 16, 64), work, BlueStart);
        AddChromaTransforms(nonZeroChroma >> 8, coefficients.Slice(20 * 16, 64), work, RedStart);

        if (blockY < _blocksDown - 1)
        {
            work.Slice(LumaStart + (15 * Stride), 16).CopyTo(topLuma.AsSpan(blockX * 16));
            work.Slice(BlueStart + (7 * Stride), 8).CopyTo(topBlue.AsSpan(blockX * 8));
            work.Slice(RedStart + (7 * Stride), 8).CopyTo(topRed.AsSpan(blockX * 8));
        }
    }

    private static int EdgeMode(int blockX, int blockY, int mode)
    {
        if (mode != DcMode)
        {
            return mode;
        }

        if (blockX == 0)
        {
            return blockY == 0 ? DcNoTopLeft : DcNoLeft;
        }

        return blockY == 0 ? DcNoTop : DcMode;
    }

    // A 16 x 16 luma or 8 x 8 chroma block from the row above it and the column to its left.
    private static void PredictBlock(Span<byte> work, int start, int size, int mode)
    {
        int shift = size == 16 ? 4 : 3;
        switch (mode)
        {
            case TrueMotionMode:
                TrueMotion(work, start, size);
                return;

            case VerticalMode:
                for (int row = 0; row < size; row++)
                {
                    work.Slice(start - Stride, size).CopyTo(work[(start + (row * Stride))..]);
                }

                return;

            case HorizontalMode:
                for (int row = 0; row < size; row++)
                {
                    work.Slice(start + (row * Stride), size).Fill(work[start + (row * Stride) - 1]);
                }

                return;
        }

        int value;
        switch (mode)
        {
            case DcNoTopLeft:
                value = 0x80;
                break;

            case DcNoTop:
            case DcNoLeft:
                {
                    int sum = size >> 1;
                    for (int index = 0; index < size; index++)
                    {
                        sum += mode == DcNoTop ? work[start - 1 + (index * Stride)] : work[start + index - Stride];
                    }

                    value = sum >> shift;
                    break;
                }

            default:
                {
                    int sum = size;
                    for (int index = 0; index < size; index++)
                    {
                        sum += work[start - 1 + (index * Stride)] + work[start + index - Stride];
                    }

                    value = sum >> (shift + 1);
                    break;
                }
        }

        for (int row = 0; row < size; row++)
        {
            work.Slice(start + (row * Stride), size).Fill((byte)value);
        }
    }

    // Each pixel is the one above plus the one to the left less the corner, clamped.
    private static void TrueMotion(Span<byte> work, int start, int size)
    {
        int corner = work[start - Stride - 1];
        for (int row = 0; row < size; row++)
        {
            int left = work[start + (row * Stride) - 1];
            for (int column = 0; column < size; column++)
            {
                int value = work[start - Stride + column] + left - corner;
                work[start + (row * Stride) + column] = (byte)Math.Clamp(value, 0, 255);
            }
        }
    }

    private static byte Average3(int first, int second, int third)
    {
        return (byte)((first + (2 * second) + third + 2) >> 2);
    }

    private static byte Average2(int first, int second)
    {
        return (byte)((first + second + 1) >> 1);
    }

    // A 4 x 4 luma block by one of ten rules, from the pixels above (and above to the right), to the left, and
    // the corner. The names are RFC 6386's: A to H along the top, I to L down the left, X the corner.
    private static void PredictSubblock(Span<byte> work, int start, int mode)
    {
        int top = start - Stride;
        int x = work[top - 1];
        int a = work[top];
        int b = work[top + 1];
        int c = work[top + 2];
        int d = work[top + 3];
        int e = work[top + 4];
        int f = work[top + 5];
        int g = work[top + 6];
        int h = work[top + 7];
        int i = work[start - 1];
        int j = work[start - 1 + Stride];
        int k = work[start - 1 + (2 * Stride)];
        int l = work[start - 1 + (3 * Stride)];
        Span<byte> pixels = stackalloc byte[16];
        switch (mode)
        {
            case DcMode:
                {
                    int sum = 4 + a + b + c + d + i + j + k + l;
                    pixels.Fill((byte)(sum >> 3));
                    break;
                }

            case TrueMotionMode:
                TrueMotion(work, start, 4);
                return;

            case VerticalMode:
                for (int row = 0; row < 4; row++)
                {
                    pixels[row * 4] = Average3(x, a, b);
                    pixels[(row * 4) + 1] = Average3(a, b, c);
                    pixels[(row * 4) + 2] = Average3(b, c, d);
                    pixels[(row * 4) + 3] = Average3(c, d, e);
                }

                break;

            case HorizontalMode:
                pixels[..4].Fill(Average3(x, i, j));
                pixels.Slice(4, 4).Fill(Average3(i, j, k));
                pixels.Slice(8, 4).Fill(Average3(j, k, l));
                pixels.Slice(12, 4).Fill(Average3(k, l, l));
                break;

            case DownRightMode:
                pixels[12] = Average3(j, k, l);
                pixels[13] = pixels[8] = Average3(i, j, k);
                pixels[14] = pixels[9] = pixels[4] = Average3(x, i, j);
                pixels[15] = pixels[10] = pixels[5] = pixels[0] = Average3(a, x, i);
                pixels[11] = pixels[6] = pixels[1] = Average3(b, a, x);
                pixels[7] = pixels[2] = Average3(c, b, a);
                pixels[3] = Average3(d, c, b);
                break;

            case DownLeftMode:
                pixels[0] = Average3(a, b, c);
                pixels[1] = pixels[4] = Average3(b, c, d);
                pixels[2] = pixels[5] = pixels[8] = Average3(c, d, e);
                pixels[3] = pixels[6] = pixels[9] = pixels[12] = Average3(d, e, f);
                pixels[7] = pixels[10] = pixels[13] = Average3(e, f, g);
                pixels[11] = pixels[14] = Average3(f, g, h);
                pixels[15] = Average3(g, h, h);
                break;

            case VerticalRightMode:
                pixels[0] = pixels[9] = Average2(x, a);
                pixels[1] = pixels[10] = Average2(a, b);
                pixels[2] = pixels[11] = Average2(b, c);
                pixels[3] = Average2(c, d);
                pixels[12] = Average3(k, j, i);
                pixels[8] = Average3(j, i, x);
                pixels[4] = pixels[13] = Average3(i, x, a);
                pixels[5] = pixels[14] = Average3(x, a, b);
                pixels[6] = pixels[15] = Average3(a, b, c);
                pixels[7] = Average3(b, c, d);
                break;

            case VerticalLeftMode:
                pixels[0] = Average2(a, b);
                pixels[1] = pixels[8] = Average2(b, c);
                pixels[2] = pixels[9] = Average2(c, d);
                pixels[3] = pixels[10] = Average2(d, e);
                pixels[4] = Average3(a, b, c);
                pixels[5] = pixels[12] = Average3(b, c, d);
                pixels[6] = pixels[13] = Average3(c, d, e);
                pixels[7] = pixels[14] = Average3(d, e, f);
                pixels[11] = Average3(e, f, g);
                pixels[15] = Average3(f, g, h);
                break;

            case HorizontalUpMode:
                pixels[0] = Average2(i, j);
                pixels[2] = pixels[4] = Average2(j, k);
                pixels[6] = pixels[8] = Average2(k, l);
                pixels[1] = Average3(i, j, k);
                pixels[3] = pixels[5] = Average3(j, k, l);
                pixels[7] = pixels[9] = Average3(k, l, l);
                pixels[11] = pixels[10] = pixels[12] = pixels[13] = pixels[14] = pixels[15] = (byte)l;
                break;

            default:
                pixels[0] = pixels[6] = Average2(i, x);
                pixels[4] = pixels[10] = Average2(j, i);
                pixels[8] = pixels[14] = Average2(k, j);
                pixels[12] = Average2(l, k);
                pixels[3] = Average3(a, b, c);
                pixels[2] = Average3(x, a, b);
                pixels[1] = pixels[7] = Average3(i, x, a);
                pixels[5] = pixels[11] = Average3(j, i, x);
                pixels[9] = pixels[15] = Average3(k, j, i);
                pixels[13] = Average3(l, k, j);
                break;
        }

        for (int row = 0; row < 4; row++)
        {
            pixels.Slice(row * 4, 4).CopyTo(work[(start + (row * Stride))..]);
        }
    }

    // Transforms -------------------------------------------------------------------------------------

    private static int Multiply1(int value)
    {
        return ((value * 20091) >> 16) + value;
    }

    private static int Multiply2(int value)
    {
        return (value * 35468) >> 16;
    }

    private static void Store(Span<byte> work, int at, int value)
    {
        work[at] = (byte)Math.Clamp(work[at] + (value >> 3), 0, 255);
    }

    // A block's coefficients added to its prediction, by how many of them there are: none, a DC, the first
    // three, or any.
    private static void AddTransform(uint kind, ReadOnlySpan<short> block, Span<byte> work, int start)
    {
        switch (kind)
        {
            case 3:
                AddFullTransform(block, work, start);
                break;

            case 2:
                AddThreeCoefficientTransform(block, work, start);
                break;

            case 1:
                AddDcTransform(block, work, start);
                break;
        }
    }

    private static void AddFullTransform(ReadOnlySpan<short> block, Span<byte> work, int start)
    {
        Span<int> columns = stackalloc int[16];
        for (int index = 0; index < 4; index++)
        {
            int sum = block[index] + block[index + 8];
            int difference = block[index] - block[index + 8];
            int odd1 = Multiply2(block[index + 4]) - Multiply1(block[index + 12]);
            int odd2 = Multiply1(block[index + 4]) + Multiply2(block[index + 12]);
            columns[index * 4] = sum + odd2;
            columns[(index * 4) + 1] = difference + odd1;
            columns[(index * 4) + 2] = difference - odd1;
            columns[(index * 4) + 3] = sum - odd2;
        }

        for (int row = 0; row < 4; row++)
        {
            int dc = columns[row] + 4;
            int sum = dc + columns[row + 8];
            int difference = dc - columns[row + 8];
            int odd1 = Multiply2(columns[row + 4]) - Multiply1(columns[row + 12]);
            int odd2 = Multiply1(columns[row + 4]) + Multiply2(columns[row + 12]);
            int at = start + (row * Stride);
            Store(work, at, sum + odd2);
            Store(work, at + 1, difference + odd1);
            Store(work, at + 2, difference - odd1);
            Store(work, at + 3, sum - odd2);
        }
    }

    private static void AddThreeCoefficientTransform(ReadOnlySpan<short> block, Span<byte> work, int start)
    {
        int dc = block[0] + 4;
        int down1 = Multiply2(block[4]);
        int down2 = Multiply1(block[4]);
        int across1 = Multiply2(block[1]);
        int across2 = Multiply1(block[1]);
        Span<int> rows = [dc + down2, dc + down1, dc - down1, dc - down2];
        for (int row = 0; row < 4; row++)
        {
            int at = start + (row * Stride);
            Store(work, at, rows[row] + across2);
            Store(work, at + 1, rows[row] + across1);
            Store(work, at + 2, rows[row] - across1);
            Store(work, at + 3, rows[row] - across2);
        }
    }

    private static void AddDcTransform(ReadOnlySpan<short> block, Span<byte> work, int start)
    {
        int dc = block[0] + 4;
        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 4; column++)
            {
                Store(work, start + (row * Stride) + column, dc);
            }
        }
    }

    // A chroma plane's four blocks: all transformed in full if any has more than a DC, else each DC that isn't
    // zero.
    private static void AddChromaTransforms(uint bits, ReadOnlySpan<short> blocks, Span<byte> work, int start)
    {
        if ((bits & 0xFF) == 0)
        {
            return;
        }

        bool anyAc = (bits & 0xAA) != 0;
        for (int block = 0; block < 4; block++)
        {
            int at = start + ((block & 1) * 4) + ((block >> 1) * 4 * Stride);
            ReadOnlySpan<short> coefficients = blocks.Slice(block * 16, 16);
            if (anyAc)
            {
                AddFullTransform(coefficients, work, at);
            }
            else if (coefficients[0] != 0)
            {
                AddDcTransform(coefficients, work, at);
            }
        }
    }

    // The sixteen luma DCs from the block they were sent as, each into the first place of its block.
    private static void InverseWalshHadamard(ReadOnlySpan<short> input, Span<short> coefficients)
    {
        Span<int> columns = stackalloc int[16];
        for (int index = 0; index < 4; index++)
        {
            int a0 = input[index] + input[12 + index];
            int a1 = input[4 + index] + input[8 + index];
            int a2 = input[4 + index] - input[8 + index];
            int a3 = input[index] - input[12 + index];
            columns[index] = a0 + a1;
            columns[8 + index] = a0 - a1;
            columns[4 + index] = a3 + a2;
            columns[12 + index] = a3 - a2;
        }

        for (int row = 0; row < 4; row++)
        {
            int dc = columns[row * 4] + 3;
            int a0 = dc + columns[(row * 4) + 3];
            int a1 = columns[(row * 4) + 1] + columns[(row * 4) + 2];
            int a2 = columns[(row * 4) + 1] - columns[(row * 4) + 2];
            int a3 = dc - columns[(row * 4) + 3];
            int at = row * 64;
            coefficients[at] = (short)((a0 + a1) >> 3);
            coefficients[at + 16] = (short)((a3 + a2) >> 3);
            coefficients[at + 32] = (short)((a0 - a1) >> 3);
            coefficients[at + 48] = (short)((a3 - a2) >> 3);
        }
    }

    // The loop filter (RFC 6386 section 15), over the finished planes --------------------------------

    private readonly void FilterBlock(
        FilterStrength strength, int blockX, int blockY, byte[] luma, byte[] blue, byte[] red, int lumaStride,
        int chromaStride)
    {
        int limit = strength.Limit;
        if (limit == 0)
        {
            return;
        }

        int interior = strength.InteriorLimit;
        int variance = strength.HighEdgeVariance;
        int lumaAt = (blockY * 16 * lumaStride) + (blockX * 16);
        int chromaAt = (blockY * 8 * chromaStride) + (blockX * 8);
        if (_filterKind == 1)
        {
            // The simple filter: luma only, two pixels either side.
            if (blockX > 0)
            {
                SimpleFilter(luma, lumaAt, 1, lumaStride, limit + 4);
            }

            for (int edge = 4; edge < 16 && strength.InnerEdges; edge += 4)
            {
                SimpleFilter(luma, lumaAt + edge, 1, lumaStride, limit);
            }

            if (blockY > 0)
            {
                SimpleFilter(luma, lumaAt, lumaStride, 1, limit + 4);
            }

            for (int edge = 4; edge < 16 && strength.InnerEdges; edge += 4)
            {
                SimpleFilter(luma, lumaAt + (edge * lumaStride), lumaStride, 1, limit);
            }

            return;
        }

        // Left edge, inner vertical edges, top edge, inner horizontal edges: in that order, each on what the one
        // before left.
        if (blockX > 0)
        {
            FilterEdge(luma, lumaAt, 1, lumaStride, 16, limit + 4, interior, variance, macroblockEdge: true);
            FilterEdge(blue, chromaAt, 1, chromaStride, 8, limit + 4, interior, variance, macroblockEdge: true);
            FilterEdge(red, chromaAt, 1, chromaStride, 8, limit + 4, interior, variance, macroblockEdge: true);
        }

        if (strength.InnerEdges)
        {
            for (int edge = 4; edge < 16; edge += 4)
            {
                FilterEdge(luma, lumaAt + edge, 1, lumaStride, 16, limit, interior, variance, macroblockEdge: false);
            }

            FilterEdge(blue, chromaAt + 4, 1, chromaStride, 8, limit, interior, variance, macroblockEdge: false);
            FilterEdge(red, chromaAt + 4, 1, chromaStride, 8, limit, interior, variance, macroblockEdge: false);
        }

        if (blockY > 0)
        {
            FilterEdge(luma, lumaAt, lumaStride, 1, 16, limit + 4, interior, variance, macroblockEdge: true);
            FilterEdge(blue, chromaAt, chromaStride, 1, 8, limit + 4, interior, variance, macroblockEdge: true);
            FilterEdge(red, chromaAt, chromaStride, 1, 8, limit + 4, interior, variance, macroblockEdge: true);
        }

        if (strength.InnerEdges)
        {
            for (int edge = 4; edge < 16; edge += 4)
            {
                int at = lumaAt + (edge * lumaStride);
                FilterEdge(luma, at, lumaStride, 1, 16, limit, interior, variance, macroblockEdge: false);
            }

            int chromaInner = chromaAt + (4 * chromaStride);
            FilterEdge(blue, chromaInner, chromaStride, 1, 8, limit, interior, variance, macroblockEdge: false);
            FilterEdge(red, chromaInner, chromaStride, 1, 8, limit, interior, variance, macroblockEdge: false);
        }
    }

    private static int ClampSigned(int value)
    {
        return Math.Clamp(value, -128, 127);
    }

    private static int ClampFilter(int value)
    {
        return Math.Clamp(value, -16, 15);
    }

    private static byte ClampPixel(int value)
    {
        return (byte)Math.Clamp(value, 0, 255);
    }

    // The simple filter along one edge of sixteen pixels. across is the step over the edge, along the step
    // from one pixel of it to the next.
    private static void SimpleFilter(byte[] plane, int start, int across, int along, int limit)
    {
        int threshold = (2 * limit) + 1;
        for (int index = 0; index < 16; index++)
        {
            int at = start + (index * along);
            int p1 = plane[at - (2 * across)];
            int p0 = plane[at - across];
            int q0 = plane[at];
            int q1 = plane[at + across];
            if ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) <= threshold)
            {
                FilterTwo(plane, at, across);
            }
        }
    }

    // The normal filter along one edge: where the pixels either side are close enough to be one surface, the
    // two nearest are adjusted where the edge is sharp, and four or six where it is not.
    private static void FilterEdge(
        byte[] plane, int start, int across, int along, int size, int limit, int interior, int variance,
        bool macroblockEdge)
    {
        int threshold = (2 * limit) + 1;
        for (int index = 0; index < size; index++)
        {
            int at = start + (index * along);
            int p3 = plane[at - (4 * across)];
            int p2 = plane[at - (3 * across)];
            int p1 = plane[at - (2 * across)];
            int p0 = plane[at - across];
            int q0 = plane[at];
            int q1 = plane[at + across];
            int q2 = plane[at + (2 * across)];
            int q3 = plane[at + (3 * across)];
            if ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) > threshold)
            {
                continue;
            }

            bool smooth = Math.Abs(p3 - p2) <= interior && Math.Abs(p2 - p1) <= interior
                && Math.Abs(p1 - p0) <= interior && Math.Abs(q3 - q2) <= interior
                && Math.Abs(q2 - q1) <= interior && Math.Abs(q1 - q0) <= interior;
            if (!smooth)
            {
                continue;
            }

            bool sharp = Math.Abs(p1 - p0) > variance || Math.Abs(q1 - q0) > variance;
            if (sharp)
            {
                FilterTwo(plane, at, across);
            }
            else if (macroblockEdge)
            {
                FilterSix(plane, at, across);
            }
            else
            {
                FilterFour(plane, at, across);
            }
        }
    }

    private static void FilterTwo(byte[] plane, int at, int across)
    {
        int p1 = plane[at - (2 * across)];
        int p0 = plane[at - across];
        int q0 = plane[at];
        int q1 = plane[at + across];
        int change = (3 * (q0 - p0)) + ClampSigned(p1 - q1);
        int towardsQ = ClampFilter((change + 4) >> 3);
        int towardsP = ClampFilter((change + 3) >> 3);
        plane[at - across] = ClampPixel(p0 + towardsP);
        plane[at] = ClampPixel(q0 - towardsQ);
    }

    private static void FilterFour(byte[] plane, int at, int across)
    {
        int p1 = plane[at - (2 * across)];
        int p0 = plane[at - across];
        int q0 = plane[at];
        int q1 = plane[at + across];
        int change = 3 * (q0 - p0);
        int towardsQ = ClampFilter((change + 4) >> 3);
        int towardsP = ClampFilter((change + 3) >> 3);
        int outer = (towardsQ + 1) >> 1;
        plane[at - (2 * across)] = ClampPixel(p1 + outer);
        plane[at - across] = ClampPixel(p0 + towardsP);
        plane[at] = ClampPixel(q0 - towardsQ);
        plane[at + across] = ClampPixel(q1 - outer);
    }

    private static void FilterSix(byte[] plane, int at, int across)
    {
        int p2 = plane[at - (3 * across)];
        int p1 = plane[at - (2 * across)];
        int p0 = plane[at - across];
        int q0 = plane[at];
        int q1 = plane[at + across];
        int q2 = plane[at + (2 * across)];
        int change = ClampSigned((3 * (q0 - p0)) + ClampSigned(p1 - q1));
        int near = ((27 * change) + 63) >> 7;
        int middle = ((18 * change) + 63) >> 7;
        int far = ((9 * change) + 63) >> 7;
        plane[at - (3 * across)] = ClampPixel(p2 + far);
        plane[at - (2 * across)] = ClampPixel(p1 + middle);
        plane[at - across] = ClampPixel(p0 + near);
        plane[at] = ClampPixel(q0 - near);
        plane[at + across] = ClampPixel(q1 - middle);
        plane[at + (2 * across)] = ClampPixel(q2 - far);
    }
}
