using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CushtyUI.Imaging.Codecs;

/// <summary>
/// The planes a lossy WebP decodes to: luma at full size, the two chroma planes at half each way, each from its
/// start in its array. When <see cref="InPixels"/>, all three are in the end of the image's own RGBA array.
/// </summary>
internal readonly struct YuvImage(
    int width, int height, int lumaStride, int chromaStride, byte[] luma, byte[] blue, byte[] red,
    (int Luma, int Blue, int Red) starts = default, bool inPixels = false)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int LumaStride { get; } = lumaStride;
    public int ChromaStride { get; } = chromaStride;
    public byte[] Luma { get; } = luma;
    public byte[] BlueDifference { get; } = blue;
    public byte[] RedDifference { get; } = red;
    public int LumaStart { get; } = starts.Luma;
    public int BlueStart { get; } = starts.Blue;
    public int RedStart { get; } = starts.Red;
    public bool InPixels { get; } = inPixels;

    public void ReturnBuffers()
    {
        if (InPixels)
        {
            return;
        }

        if (Luma != null)
        {
            Scratch.Return(Luma);
        }

        if (BlueDifference != null)
        {
            Scratch.Return(BlueDifference);
        }

        if (RedDifference != null)
        {
            Scratch.Return(RedDifference);
        }
    }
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
    private const int DCMode = 0;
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
    private const int DCNoTop = 4;
    private const int DCNoLeft = 5;
    private const int DCNoTopLeft = 6;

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
        -DCMode, 1, -TrueMotionMode, 2, -VerticalMode, 3, 4, 6, -HorizontalMode, 5, -DownRightMode,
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

    private sealed class Workspace
    {
        public readonly byte[] Probabilities = new byte[CoefficientTypes * Bands * Contexts * TokenNodes];
        public readonly byte[] SegmentProbabilities = [255, 255, 255];
        public readonly int[] SegmentQuantizers = new int[Segments];
        public readonly int[] SegmentFilterStrengths = new int[Segments];
        public readonly int[] ReferenceFilterDeltas = new int[4];
        public readonly int[] ModeFilterDeltas = new int[4];
        public readonly int[] Quantizers = new int[Segments * 6];
        public readonly FilterStrength[] Strengths = new FilterStrength[Segments * 2];
        public readonly BoolReader[] TokenPartitions = new BoolReader[8];
        public readonly byte[] Work = new byte[WorkSize];
        public readonly short[] Coefficients = new short[384];
        public readonly byte[] Modes = new byte[16];
        public readonly byte[] LeftModes = new byte[4];

        public void Reset()
        {
            SegmentProbabilities[0] = 255;
            SegmentProbabilities[1] = 255;
            SegmentProbabilities[2] = 255;
            Array.Clear(SegmentQuantizers);
            Array.Clear(SegmentFilterStrengths);
            Array.Clear(ReferenceFilterDeltas);
            Array.Clear(ModeFilterDeltas);
            Array.Clear(Quantizers);
            Array.Clear(Strengths);
            Array.Clear(TokenPartitions);
        }
    }

    [ThreadStatic]
    private static Workspace? s_workspace;

    private readonly ReadOnlySpan<byte> _data;
    private readonly byte[] _probabilities;
    private readonly byte[] _segmentProbabilities;
    private readonly int[] _segmentQuantizers;
    private readonly int[] _segmentFilterStrengths;
    private readonly int[] _referenceFilterDeltas;
    private readonly int[] _modeFilterDeltas;

    // For each segment: the DC and AC steps for luma, the second-order luma block, and chroma.
    private readonly int[] _quantizers;
    private readonly FilterStrength[] _strengths;
    private readonly BoolReader[] _tokenPartitions;
    private readonly byte[] _work;
    private readonly short[] _coefficients;
    private readonly byte[] _modes;
    private readonly byte[] _leftModes;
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

    private WebpLossyDecoder(ReadOnlySpan<byte> data, Workspace workspace)
    {
        _data = data;
        _probabilities = workspace.Probabilities;
        _segmentProbabilities = workspace.SegmentProbabilities;
        _segmentQuantizers = workspace.SegmentQuantizers;
        _segmentFilterStrengths = workspace.SegmentFilterStrengths;
        _referenceFilterDeltas = workspace.ReferenceFilterDeltas;
        _modeFilterDeltas = workspace.ModeFilterDeltas;
        _quantizers = workspace.Quantizers;
        _strengths = workspace.Strengths;
        _tokenPartitions = workspace.TokenPartitions;
        _work = workspace.Work;
        _coefficients = workspace.Coefficients;
        _modes = workspace.Modes;
        _leftModes = workspace.LeftModes;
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
        Workspace workspace = s_workspace ??= new Workspace();
        workspace.Reset();
        var decoder = new WebpLossyDecoder(data, workspace);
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
        if (reader.Position <= reader.End - 4)
        {
            uint raw = BinaryPrimitives.ReadUInt32BigEndian(_data.Slice(reader.Position, sizeof(uint)));
            reader.Value = (reader.Value << 32) | raw;
            reader.Bits += 32;
            reader.Position += 4;
            return;
        }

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
            steps[0] = Vp8Tables.DCQuantizers[Math.Clamp(index + lumaDc, 0, 127)];
            steps[1] = Vp8Tables.ACQuantizers[Math.Clamp(index, 0, 127)];
            steps[2] = Vp8Tables.DCQuantizers[Math.Clamp(index + secondDc, 0, 127)] * 2;

            // The second-order AC step is 155/100 of the table's, and never under 8.
            steps[3] = Math.Max(8, (Vp8Tables.ACQuantizers[Math.Clamp(index + secondAc, 0, 127)] * 101581) >> 16);
            steps[4] = Vp8Tables.DCQuantizers[Math.Clamp(index + chromaDc, 0, 117)];
            steps[5] = Vp8Tables.ACQuantizers[Math.Clamp(index + chromaAc, 0, 127)];
        }
    }

    private void ReadProbabilities()
    {
        ulong val = _header.Value;
        uint range = _header.Range;
        int bits = _header.Bits;
        int pos = _header.Position;
        int end = _header.End;
        bool pastEnd = _header.PastEnd;
        ReadOnlySpan<byte> data = _data;
        Span<byte> probabilities = _probabilities;
        ReadOnlySpan<byte> updates = Vp8Tables.CoefficientUpdateProbabilities;

        for (int index = 0; index < _probabilities.Length; index++)
        {
            if (bits < 0)
            {
                if (pos <= end - 4)
                {
                    val = (val << 32) | BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, sizeof(uint)));
                    bits += 32;
                    pos += 4;
                }
                else if (pos < end)
                {
                    val = (val << 8) | data[pos++];
                    bits += 8;
                }
                else if (!pastEnd)
                {
                    val <<= 8;
                    bits += 8;
                    pastEnd = true;
                }
                else
                {
                    bits = 0;
                }
            }

            uint split = (range * updates[index]) >> 8;
            uint window = (uint)(val >> bits);
            if (window > split)
            {
                range -= split;
                val -= (ulong)(split + 1) << bits;
                int shift = 7 ^ BitOperations.Log2(range);
                range = (range << shift) - 1;
                bits -= shift;

                int prob = 0;
                for (int bit = 7; bit >= 0; bit--)
                {
                    if (bits < 0)
                    {
                        if (pos <= end - 4)
                        {
                            val = (val << 32) | BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, sizeof(uint)));
                            bits += 32;
                            pos += 4;
                        }
                        else if (pos < end)
                        {
                            val = (val << 8) | data[pos++];
                            bits += 8;
                        }
                        else if (!pastEnd)
                        {
                            val <<= 8;
                            bits += 8;
                            pastEnd = true;
                        }
                        else
                        {
                            bits = 0;
                        }
                    }

                    uint bSplit = (range * 0x80u) >> 8;
                    uint bv = (uint)(val >> bits);
                    if (bv > bSplit)
                    {
                        range -= bSplit;
                        val -= (ulong)(bSplit + 1) << bits;
                        prob |= 1 << bit;
                    }
                    else
                    {
                        range = bSplit + 1;
                    }

                    int bShift = 7 ^ BitOperations.Log2(range);
                    range = (range << bShift) - 1;
                    bits -= bShift;
                }

                probabilities[index] = (byte)prob;
            }
            else
            {
                range = split + 1;
                int shift = 7 ^ BitOperations.Log2(range);
                range = (range << shift) - 1;
                bits -= shift;
            }
        }

        _header.Value = val;
        _header.Range = range;
        _header.Bits = bits;
        _header.Position = pos;
        _header.PastEnd = pastEnd;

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
        int lumaWidth = _blocksAcross * 16;
        int chromaWidth = _blocksAcross * 8;

        // The planes go in the end of the image's own memory while they fit, so a decode needs little more than
        // the image: a luma row and then a chroma row in each slot, blue in even slots and red in odd ones.
        // Converted top down, the image's rows are written behind the planes until the last few (see ToRgba).
        long slotBytes = lumaWidth + chromaWidth;
        long planeBytes = slotBytes * _blocksDown * 16;
        long pixelBytes = (long)_width * _height * 4;
        bool inPixels = planeBytes <= pixelBytes;
        byte[] luma;
        byte[] blue;
        byte[] red;
        int lumaStride;
        int chromaStride;
        (int Luma, int Blue, int Red) starts = default;
        if (inPixels)
        {
            luma = new byte[pixelBytes];
            (blue, red) = (luma, luma);
            lumaStride = (int)slotBytes;
            chromaStride = 2 * lumaStride;
            int start = (int)(pixelBytes - planeBytes);
            starts = (start, start + lumaWidth, start + lumaStride + lumaWidth);
        }
        else
        {
            (lumaStride, chromaStride) = (lumaWidth, chromaWidth);
            luma = Scratch.Rent<byte>(lumaStride * _blocksDown * 16);
            blue = Scratch.Rent<byte>(chromaStride * _blocksDown * 8);
            red = Scratch.Rent<byte>(chromaStride * _blocksDown * 8);
        }

        // What each macroblock passes to the one below: its modes, which of its blocks had coefficients, and
        // its bottom rows before any filtering, packed into one rented scratch buffer.
        int topModesLen = _blocksAcross * 4;
        int topNonZeroOffset = topModesLen;
        int topNonZeroDcOffset = topNonZeroOffset + _blocksAcross;
        int topLumaOffset = topNonZeroDcOffset + _blocksAcross;
        int topBlueOffset = topLumaOffset + (_blocksAcross * 16);
        int topRedOffset = topBlueOffset + (_blocksAcross * 8);
        int scratchLen = topRedOffset + (_blocksAcross * 8);
        byte[] scratch = Scratch.Rent<byte>(scratchLen);
        FilterStrength[]? filters = _filterKind > 0
            ? Scratch.Rent<FilterStrength>(_blocksAcross * _blocksDown)
            : null;
        bool returned = false;
        try
        {
            scratch.AsSpan(0, topLumaOffset).Clear();
            Span<byte> topModes = scratch.AsSpan(0, topModesLen);
            Span<byte> topNonZero = scratch.AsSpan(topNonZeroOffset, _blocksAcross);
            Span<byte> topNonZeroDc = scratch.AsSpan(topNonZeroDcOffset, _blocksAcross);
            Span<byte> topLuma = scratch.AsSpan(topLumaOffset, _blocksAcross * 16);
            Span<byte> topBlue = scratch.AsSpan(topBlueOffset, _blocksAcross * 8);
            Span<byte> topRed = scratch.AsSpan(topRedOffset, _blocksAcross * 8);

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
                    Span<byte> above = topModes.Slice(blockX * 4, 4);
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
                        filters![(blockY * _blocksAcross) + blockX] = strength;
                    }

                    if (tokens.PastEnd)
                    {
                        throw new InvalidDataException("The WebP image is cut short.");
                    }

                    Reconstruct(
                        blockX, blockY, subblocks, chromaMode, nonZeroLuma, nonZeroChroma, topLuma, topBlue, topRed);
                    int lumaAt = (blockY * 16 * lumaStride) + (blockX * 16);
                    int chromaAt = (blockY * 8 * chromaStride) + (blockX * 8);
                    CopyOut(luma, starts.Luma + lumaAt, lumaStride, LumaStart, 16);
                    CopyOut(blue, starts.Blue + chromaAt, chromaStride, BlueStart, 8);
                    CopyOut(red, starts.Red + chromaAt, chromaStride, RedStart, 8);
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
                            filters![(blockY * _blocksAcross) + blockX], blockX, blockY, luma, blue, red, lumaStride,
                            chromaStride, starts);
                    }
                }
            }

            returned = true;
            return new YuvImage(_width, _height, lumaStride, chromaStride, luma, blue, red, starts, inPixels);
        }
        finally
        {
            Scratch.Return(scratch);
            if (filters != null)
            {
                Scratch.Return(filters);
            }

            if (!returned && !inPixels)
            {
                Scratch.Return(luma);
                Scratch.Return(blue);
                Scratch.Return(red);
            }
        }
    }

    private readonly void CopyOut(byte[] plane, int offset, int planeStride, int start, int size)
    {
        for (int row = 0; row < size; row++)
        {
            _work.AsSpan(start + (row * Stride), size).CopyTo(plane.AsSpan(offset + (row * planeStride), size));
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
                : (ReadBit(ref _header, 163) != 0 ? VerticalMode : DCMode);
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
            return DCMode;
        }

        if (ReadBit(ref _header, 114) == 0)
        {
            return VerticalMode;
        }

        return ReadBit(ref _header, 183) != 0 ? TrueMotionMode : HorizontalMode;
    }

    // Coefficients (RFC 6386 section 13) -------------------------------------------------------------

    // One block's coefficients from position first on, dequantized into zigzag order. Returns one past the last
    // position that held one.
    private readonly int ReadCoefficients(
        ref BoolReader tokens, int type, int context, int stepDC, int stepAC, int first, Span<short> block)
    {
        ulong val = tokens.Value;
        uint range = tokens.Range;
        int bits = tokens.Bits;
        int pos = tokens.Position;
        int end = tokens.End;
        bool pastEnd = tokens.PastEnd;

        ReadOnlySpan<byte> data = _data;
        ReadOnlySpan<byte> probs = _probabilities;
        ReadOnlySpan<byte> bandOf = BandOf;
        ReadOnlySpan<byte> zigzag = Zigzag;

        int typeBase = type * (Bands * Contexts * TokenNodes);
        int position = first;
        int nodes = typeBase + (((bandOf[position] * Contexts) + context) * TokenNodes);
        for (; position < 16; position++)
        {
            // EOB bit (node 0).
            if (bits < 0)
            {
                if (pos <= end - 4)
                {
                    val = (val << 32) | BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, sizeof(uint)));
                    bits += 32;
                    pos += 4;
                }
                else if (pos < end)
                {
                    val = (val << 8) | data[pos++];
                    bits += 8;
                }
                else if (!pastEnd)
                {
                    val <<= 8;
                    bits += 8;
                    pastEnd = true;
                }
                else
                {
                    bits = 0;
                }
            }

            uint split = (range * probs[nodes]) >> 8;
            uint window = (uint)(val >> bits);
            if (window <= split)
            {
                range = split + 1;
                int shift = 7 ^ BitOperations.Log2(range);
                range = (range << shift) - 1;
                bits -= shift;
                tokens.Value = val;
                tokens.Range = range;
                tokens.Bits = bits;
                tokens.Position = pos;
                tokens.PastEnd = pastEnd;
                return position;
            }

            range -= split;
            val -= (ulong)(split + 1) << bits;
            int shift1 = 7 ^ BitOperations.Log2(range);
            range = (range << shift1) - 1;
            bits -= shift1;

            // Zero-run loop (node 1).
            while (true)
            {
                if (bits < 0)
                {
                    if (pos <= end - 4)
                    {
                        val = (val << 32) | BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, sizeof(uint)));
                        bits += 32;
                        pos += 4;
                    }
                    else if (pos < end)
                    {
                        val = (val << 8) | data[pos++];
                        bits += 8;
                    }
                    else if (!pastEnd)
                    {
                        val <<= 8;
                        bits += 8;
                        pastEnd = true;
                    }
                    else
                    {
                        bits = 0;
                    }
                }

                uint zSplit = (range * probs[nodes + 1]) >> 8;
                uint zv = (uint)(val >> bits);
                if (zv > zSplit)
                {
                    range -= zSplit;
                    val -= (ulong)(zSplit + 1) << bits;
                    int zShift = 7 ^ BitOperations.Log2(range);
                    range = (range << zShift) - 1;
                    bits -= zShift;
                    break;
                }

                range = zSplit + 1;
                int zShift0 = 7 ^ BitOperations.Log2(range);
                range = (range << zShift0) - 1;
                bits -= zShift0;
                position++;
                if (position == 16)
                {
                    tokens.Value = val;
                    tokens.Range = range;
                    tokens.Bits = bits;
                    tokens.Position = pos;
                    tokens.PastEnd = pastEnd;
                    return 16;
                }

                nodes = typeBase + (bandOf[position] * (Contexts * TokenNodes));
            }

            // Magnitude == 1 vs > 1 (node 2).
            int nextBand = bandOf[position + 1];
            if (bits < 0)
            {
                if (pos <= end - 4)
                {
                    val = (val << 32) | BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, sizeof(uint)));
                    bits += 32;
                    pos += 4;
                }
                else if (pos < end)
                {
                    val = (val << 8) | data[pos++];
                    bits += 8;
                }
                else if (!pastEnd)
                {
                    val <<= 8;
                    bits += 8;
                    pastEnd = true;
                }
                else
                {
                    bits = 0;
                }
            }

            uint mSplit = (range * probs[nodes + 2]) >> 8;
            uint mv = (uint)(val >> bits);
            int value;
            if (mv <= mSplit)
            {
                range = mSplit + 1;
                int mShift = 7 ^ BitOperations.Log2(range);
                range = (range << mShift) - 1;
                bits -= mShift;
                value = 1;
                nodes = typeBase + (((nextBand * Contexts) + 1) * TokenNodes);
            }
            else
            {
                range -= mSplit;
                val -= (ulong)(mSplit + 1) << bits;
                int mShift = 7 ^ BitOperations.Log2(range);
                range = (range << mShift) - 1;
                bits -= mShift;
                tokens.Value = val;
                tokens.Range = range;
                tokens.Bits = bits;
                tokens.Position = pos;
                tokens.PastEnd = pastEnd;
                value = ReadLargeValue(ref tokens, nodes);
                val = tokens.Value;
                range = tokens.Range;
                bits = tokens.Bits;
                pos = tokens.Position;
                pastEnd = tokens.PastEnd;
                nodes = typeBase + (((nextBand * Contexts) + 2) * TokenNodes);
            }

            // Sign bit (even odds).
            if (bits < 0)
            {
                if (pos <= end - 4)
                {
                    val = (val << 32) | BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, sizeof(uint)));
                    bits += 32;
                    pos += 4;
                }
                else if (pos < end)
                {
                    val = (val << 8) | data[pos++];
                    bits += 8;
                }
                else if (!pastEnd)
                {
                    val <<= 8;
                    bits += 8;
                    pastEnd = true;
                }
                else
                {
                    bits = 0;
                }
            }

            uint sSplit = range >> 1;
            uint sv = (uint)(val >> bits);
            int sMask = (int)(sSplit - sv) >> 31;
            val -= (ulong)((sSplit + 1) & (uint)sMask) << bits;
            bits -= 1;
            range = (range + (uint)sMask) | 1;
            int signedValue = (value ^ sMask) - sMask;
            block[zigzag[position]] = (short)(signedValue * (position > 0 ? stepAC : stepDC));
        }

        tokens.Value = val;
        tokens.Range = range;
        tokens.Bits = bits;
        tokens.Position = pos;
        tokens.PastEnd = pastEnd;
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
    private static uint WithBlock(uint blocks, int count, bool nonZeroDC)
    {
        uint code = count > 3 ? 3u : (count > 1 ? 2u : (nonZeroDC ? 1u : 0u));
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
        int blockX, int blockY, bool subblocks, int chromaMode, uint nonZeroLuma, uint nonZeroChroma,
        Span<byte> topLuma, Span<byte> topBlue, Span<byte> topRed)
    {
        Span<byte> work = _work;

        // The last columns of the macroblock to the left become this one's left edge, the corner above included.
        if (blockX > 0)
        {
            for (int row = -1; row < 16; row++)
            {
                int rowBase = LumaStart + (row * Stride);
                work.Slice(rowBase + 12, 4).CopyTo(work.Slice(rowBase - 4, 4));
            }

            for (int row = -1; row < 8; row++)
            {
                int blueBase = BlueStart + (row * Stride);
                work.Slice(blueBase + 4, 4).CopyTo(work.Slice(blueBase - 4, 4));
                int redBase = RedStart + (row * Stride);
                work.Slice(redBase + 4, 4).CopyTo(work.Slice(redBase - 4, 4));
            }
        }

        if (blockY > 0)
        {
            topLuma.Slice(blockX * 16, 16).CopyTo(work[(LumaStart - Stride)..]);
            topBlue.Slice(blockX * 8, 8).CopyTo(work[(BlueStart - Stride)..]);
            topRed.Slice(blockX * 8, 8).CopyTo(work[(RedStart - Stride)..]);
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
                    topLuma.Slice((blockX + 1) * 16, 4).CopyTo(topRight);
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
            work.Slice(LumaStart + (15 * Stride), 16).CopyTo(topLuma[(blockX * 16)..]);
            work.Slice(BlueStart + (7 * Stride), 8).CopyTo(topBlue[(blockX * 8)..]);
            work.Slice(RedStart + (7 * Stride), 8).CopyTo(topRed[(blockX * 8)..]);
        }
    }

    private static int EdgeMode(int blockX, int blockY, int mode)
    {
        if (mode != DCMode)
        {
            return mode;
        }

        if (blockX == 0)
        {
            return blockY == 0 ? DCNoTopLeft : DCNoLeft;
        }

        return blockY == 0 ? DCNoTop : DCMode;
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
            case DCNoTopLeft:
                value = 0x80;
                break;

            case DCNoTop:
            case DCNoLeft:
                {
                    int sum = size >> 1;
                    for (int index = 0; index < size; index++)
                    {
                        sum += mode == DCNoTop ? work[start - 1 + (index * Stride)] : work[start + index - Stride];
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
        if (Sse2.IsSupported && size >= 8)
        {
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<short> corner = Vector128.Create((short)work[start - Stride - 1]);
            if (size == 16)
            {
                Vector128<byte> top = Load16(work, start - Stride);
                Vector128<short> topLo = Sse2.Subtract(Sse2.UnpackLow(top, zero).AsInt16(), corner);
                Vector128<short> topHi = Sse2.Subtract(Sse2.UnpackHigh(top, zero).AsInt16(), corner);
                for (int row = 0; row < 16; row++)
                {
                    int rowStart = start + (row * Stride);
                    Vector128<short> left = Vector128.Create((short)work[rowStart - 1]);
                    Vector128<byte> packed = Sse2.PackUnsignedSaturate(
                        Sse2.Add(topLo, left), Sse2.Add(topHi, left));
                    packed.CopyTo(work.Slice(rowStart, Vector128<byte>.Count));
                }

                return;
            }

            Vector128<byte> top8 = Load8(work, start - Stride);
            Vector128<short> topDiff = Sse2.Subtract(Sse2.UnpackLow(top8, zero).AsInt16(), corner);
            for (int row = 0; row < 8; row++)
            {
                int rowStart = start + (row * Stride);
                Vector128<short> left = Vector128.Create((short)work[rowStart - 1]);
                Vector128<ulong> packed = Sse2.PackUnsignedSaturate(Sse2.Add(topDiff, left), Vector128<short>.Zero)
                    .AsUInt64();
                BinaryPrimitives.WriteUInt64LittleEndian(work.Slice(rowStart, sizeof(ulong)), packed.ToScalar());
            }

            return;
        }

        int cornerScalar = work[start - Stride - 1];
        for (int row = 0; row < size; row++)
        {
            int left = work[start + (row * Stride) - 1];
            for (int column = 0; column < size; column++)
            {
                int value = work[start - Stride + column] + left - cornerScalar;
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
    // the corner: RFC 6386's A to H are above0 to above7, I to L left0 to left3 and X the corner.
    private static void PredictSubblock(Span<byte> work, int start, int mode)
    {
        int top = start - Stride;
        int corner = work[top - 1];
        int above0 = work[top];
        int above1 = work[top + 1];
        int above2 = work[top + 2];
        int above3 = work[top + 3];
        int above4 = work[top + 4];
        int above5 = work[top + 5];
        int above6 = work[top + 6];
        int above7 = work[top + 7];
        int left0 = work[start - 1];
        int left1 = work[start - 1 + Stride];
        int left2 = work[start - 1 + (2 * Stride)];
        int left3 = work[start - 1 + (3 * Stride)];
        Span<byte> pixels = stackalloc byte[16];
        switch (mode)
        {
            case DCMode:
                {
                    int sum = 4 + above0 + above1 + above2 + above3 + left0 + left1 + left2 + left3;
                    pixels.Fill((byte)(sum >> 3));
                    break;
                }

            case TrueMotionMode:
                TrueMotion(work, start, 4);
                return;

            case VerticalMode:
                for (int row = 0; row < 4; row++)
                {
                    pixels[row * 4] = Average3(corner, above0, above1);
                    pixels[(row * 4) + 1] = Average3(above0, above1, above2);
                    pixels[(row * 4) + 2] = Average3(above1, above2, above3);
                    pixels[(row * 4) + 3] = Average3(above2, above3, above4);
                }

                break;

            case HorizontalMode:
                pixels[..4].Fill(Average3(corner, left0, left1));
                pixels.Slice(4, 4).Fill(Average3(left0, left1, left2));
                pixels.Slice(8, 4).Fill(Average3(left1, left2, left3));
                pixels.Slice(12, 4).Fill(Average3(left2, left3, left3));
                break;

            case DownRightMode:
                pixels[12] = Average3(left1, left2, left3);
                pixels[13] = pixels[8] = Average3(left0, left1, left2);
                pixels[14] = pixels[9] = pixels[4] = Average3(corner, left0, left1);
                pixels[15] = pixels[10] = pixels[5] = pixels[0] = Average3(above0, corner, left0);
                pixels[11] = pixels[6] = pixels[1] = Average3(above1, above0, corner);
                pixels[7] = pixels[2] = Average3(above2, above1, above0);
                pixels[3] = Average3(above3, above2, above1);
                break;

            case DownLeftMode:
                pixels[0] = Average3(above0, above1, above2);
                pixels[1] = pixels[4] = Average3(above1, above2, above3);
                pixels[2] = pixels[5] = pixels[8] = Average3(above2, above3, above4);
                pixels[3] = pixels[6] = pixels[9] = pixels[12] = Average3(above3, above4, above5);
                pixels[7] = pixels[10] = pixels[13] = Average3(above4, above5, above6);
                pixels[11] = pixels[14] = Average3(above5, above6, above7);
                pixels[15] = Average3(above6, above7, above7);
                break;

            case VerticalRightMode:
                pixels[0] = pixels[9] = Average2(corner, above0);
                pixels[1] = pixels[10] = Average2(above0, above1);
                pixels[2] = pixels[11] = Average2(above1, above2);
                pixels[3] = Average2(above2, above3);
                pixels[12] = Average3(left2, left1, left0);
                pixels[8] = Average3(left1, left0, corner);
                pixels[4] = pixels[13] = Average3(left0, corner, above0);
                pixels[5] = pixels[14] = Average3(corner, above0, above1);
                pixels[6] = pixels[15] = Average3(above0, above1, above2);
                pixels[7] = Average3(above1, above2, above3);
                break;

            case VerticalLeftMode:
                pixels[0] = Average2(above0, above1);
                pixels[1] = pixels[8] = Average2(above1, above2);
                pixels[2] = pixels[9] = Average2(above2, above3);
                pixels[3] = pixels[10] = Average2(above3, above4);
                pixels[4] = Average3(above0, above1, above2);
                pixels[5] = pixels[12] = Average3(above1, above2, above3);
                pixels[6] = pixels[13] = Average3(above2, above3, above4);
                pixels[7] = pixels[14] = Average3(above3, above4, above5);
                pixels[11] = Average3(above4, above5, above6);
                pixels[15] = Average3(above5, above6, above7);
                break;

            case HorizontalUpMode:
                pixels[0] = Average2(left0, left1);
                pixels[2] = pixels[4] = Average2(left1, left2);
                pixels[6] = pixels[8] = Average2(left2, left3);
                pixels[1] = Average3(left0, left1, left2);
                pixels[3] = pixels[5] = Average3(left1, left2, left3);
                pixels[7] = pixels[9] = Average3(left2, left3, left3);
                pixels[11] = pixels[10] = pixels[12] = pixels[13] = pixels[14] = pixels[15] = (byte)left3;
                break;

            default:
                pixels[0] = pixels[6] = Average2(left0, corner);
                pixels[4] = pixels[10] = Average2(left1, left0);
                pixels[8] = pixels[14] = Average2(left2, left1);
                pixels[12] = Average2(left3, left2);
                pixels[3] = Average3(above0, above1, above2);
                pixels[2] = Average3(corner, above0, above1);
                pixels[1] = pixels[7] = Average3(left0, corner, above0);
                pixels[5] = pixels[11] = Average3(left1, left0, corner);
                pixels[9] = pixels[15] = Average3(left2, left1, left0);
                pixels[13] = Average3(left3, left2, left1);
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
        block = block[..16];
        Span<int> columns = stackalloc int[16];
        for (int index = 0; index < 4; index++)
        {
            int b0 = block[index];
            int b4 = block[index + 4];
            int b8 = block[index + 8];
            int b12 = block[index + 12];
            int sum = b0 + b8;
            int difference = b0 - b8;
            int odd1 = ((b4 * 35468) >> 16) - (((b12 * 20091) >> 16) + b12);
            int odd2 = (((b4 * 20091) >> 16) + b4) + ((b12 * 35468) >> 16);
            int dstCol = index * 4;
            columns[dstCol] = sum + odd2;
            columns[dstCol + 1] = difference + odd1;
            columns[dstCol + 2] = difference - odd1;
            columns[dstCol + 3] = sum - odd2;
        }

        for (int row = 0; row < 4; row++)
        {
            int c0 = columns[row] + 4;
            int c4 = columns[row + 4];
            int c8 = columns[row + 8];
            int c12 = columns[row + 12];
            int sum = c0 + c8;
            int difference = c0 - c8;
            int odd1 = ((c4 * 35468) >> 16) - (((c12 * 20091) >> 16) + c12);
            int odd2 = (((c4 * 20091) >> 16) + c4) + ((c12 * 35468) >> 16);
            Span<byte> pixels = work.Slice(start + (row * Stride), 4);
            pixels[0] = ClampPixel(pixels[0] + ((sum + odd2) >> 3));
            pixels[1] = ClampPixel(pixels[1] + ((difference + odd1) >> 3));
            pixels[2] = ClampPixel(pixels[2] + ((difference - odd1) >> 3));
            pixels[3] = ClampPixel(pixels[3] + ((sum - odd2) >> 3));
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

    // A chroma plane's four blocks, each transformed according to its 2-bit non-zero code.
    private static void AddChromaTransforms(uint bits, ReadOnlySpan<short> blocks, Span<byte> work, int start)
    {
        if ((bits & 0xFF) == 0)
        {
            return;
        }

        for (int block = 0; block < 4; block++)
        {
            uint kind = (bits >> (6 - (block * 2))) & 3;
            if (kind == 0)
            {
                continue;
            }

            int at = start + ((block & 1) * 4) + ((block >> 1) * 4 * Stride);
            AddTransform(kind, blocks.Slice(block * 16, 16), work, at);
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
        int chromaStride, (int Luma, int Blue, int Red) starts)
    {
        int limit = strength.Limit;
        if (limit == 0)
        {
            return;
        }

        int interior = strength.InteriorLimit;
        int variance = strength.HighEdgeVariance;
        int lumaAt = starts.Luma + (blockY * 16 * lumaStride) + (blockX * 16);
        int chromaAt = (blockY * 8 * chromaStride) + (blockX * 8);
        int blueAt = starts.Blue + chromaAt;
        int redAt = starts.Red + chromaAt;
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
            FilterEdge(blue, blueAt, 1, chromaStride, 8, limit + 4, interior, variance, macroblockEdge: true);
            FilterEdge(red, redAt, 1, chromaStride, 8, limit + 4, interior, variance, macroblockEdge: true);
        }

        if (strength.InnerEdges)
        {
            for (int edge = 4; edge < 16; edge += 4)
            {
                FilterEdge(luma, lumaAt + edge, 1, lumaStride, 16, limit, interior, variance, macroblockEdge: false);
            }

            FilterEdge(blue, blueAt + 4, 1, chromaStride, 8, limit, interior, variance, macroblockEdge: false);
            FilterEdge(red, redAt + 4, 1, chromaStride, 8, limit, interior, variance, macroblockEdge: false);
        }

        if (blockY > 0)
        {
            FilterEdge(luma, lumaAt, lumaStride, 1, 16, limit + 4, interior, variance, macroblockEdge: true);
            FilterEdge(blue, blueAt, chromaStride, 1, 8, limit + 4, interior, variance, macroblockEdge: true);
            FilterEdge(red, redAt, chromaStride, 1, 8, limit + 4, interior, variance, macroblockEdge: true);
        }

        if (strength.InnerEdges)
        {
            for (int edge = 4; edge < 16; edge += 4)
            {
                int at = lumaAt + (edge * lumaStride);
                FilterEdge(luma, at, lumaStride, 1, 16, limit, interior, variance, macroblockEdge: false);
            }

            int blueInner = blueAt + (4 * chromaStride);
            int redInner = redAt + (4 * chromaStride);
            FilterEdge(blue, blueInner, chromaStride, 1, 8, limit, interior, variance, macroblockEdge: false);
            FilterEdge(red, redInner, chromaStride, 1, 8, limit, interior, variance, macroblockEdge: false);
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

    private static Vector128<byte> Load16(ReadOnlySpan<byte> data, int at)
    {
        return Vector128.Create(data.Slice(at, Vector128<byte>.Count));
    }

    private static Vector128<byte> Load8(ReadOnlySpan<byte> data, int at)
    {
        return Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(at, sizeof(ulong)))).AsByte();
    }

    private static void Store16(Span<byte> data, int at, Vector128<byte> value)
    {
        value.CopyTo(data.Slice(at, Vector128<byte>.Count));
    }

    private static void Store8(Span<byte> data, int at, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(data.Slice(at, sizeof(ulong)), value);
    }

    private static void Store4(Span<byte> data, int at, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.Slice(at, sizeof(uint)), value);
    }

    private static byte ClampPixel(int value)
    {
        return (byte)Math.Clamp(value, 0, 255);
    }

    private static Vector128<byte> AbsDiff(Vector128<byte> first, Vector128<byte> second)
    {
        return Sse2.Or(Sse2.SubtractSaturate(first, second), Sse2.SubtractSaturate(second, first));
    }

    // The simple filter along one edge of sixteen pixels. across is the step over the edge, along the step
    // from one pixel of it to the next.
    private static void SimpleFilter(byte[] plane, int start, int across, int along, int limit)
    {
        Span<byte> data = plane;
        int threshold = (2 * limit) + 1;
        for (int index = 0; index < 16; index++)
        {
            int at = start + (index * along);
            int p1 = data[at - (2 * across)];
            int p0 = data[at - across];
            int q0 = data[at];
            int q1 = data[at + across];
            if ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) <= threshold)
            {
                FilterTwo(data, at, across, p1, p0, q0, q1);
            }
        }
    }

    // The normal filter along one edge: where the pixels either side are close enough to be one surface, the
    // two nearest are adjusted where the edge is sharp, and four or six where it is not.
    private static void FilterEdge(
        byte[] plane, int start, int across, int along, int size, int limit, int interior, int variance,
        bool macroblockEdge)
    {
        Span<byte> data = plane;
        if (Sse2.IsSupported && along == 1 && (size == 16 || size == 8))
        {
            Vector128<byte> p3;
            Vector128<byte> p2;
            Vector128<byte> p1;
            Vector128<byte> p0;
            Vector128<byte> q0;
            Vector128<byte> q1;
            Vector128<byte> q2;
            Vector128<byte> q3;
            if (size == 16)
            {
                p3 = Load16(data, start - (4 * across));
                p2 = Load16(data, start - (3 * across));
                p1 = Load16(data, start - (2 * across));
                p0 = Load16(data, start - across);
                q0 = Load16(data, start);
                q1 = Load16(data, start + across);
                q2 = Load16(data, start + (2 * across));
                q3 = Load16(data, start + (3 * across));
            }
            else
            {
                p3 = Load8(data, start - (4 * across));
                p2 = Load8(data, start - (3 * across));
                p1 = Load8(data, start - (2 * across));
                p0 = Load8(data, start - across);
                q0 = Load8(data, start);
                q1 = Load8(data, start + across);
                q2 = Load8(data, start + (2 * across));
                q3 = Load8(data, start + (3 * across));
            }

            int active = ComputeFilterMask(p3, p2, p1, p0, q0, q1, q2, q3, limit, interior, out Vector128<byte> mask);
            if (size == 8)
            {
                active &= 0xFF;
            }

            if (active == 0)
            {
                return;
            }

            Vector128<byte> varianceVec = Vector128.Create((byte)variance);
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<byte> sharpMask = Sse2.AndNot(
                Sse2.And(
                    Sse2.CompareEqual(Sse2.SubtractSaturate(AbsDiff(p1, p0), varianceVec), zero),
                    Sse2.CompareEqual(Sse2.SubtractSaturate(AbsDiff(q1, q0), varianceVec), zero)),
                Vector128.Create((byte)0xFF));

            if (size == 16)
            {
                FilterHorizontal16Sse2(
                    data, start, across, p2, p1, p0, q0, q1, q2, mask, sharpMask, macroblockEdge);
            }
            else
            {
                FilterHorizontal8Sse2(
                    data, start, across, p2, p1, p0, q0, q1, q2, mask, sharpMask, macroblockEdge);
            }

            return;
        }

        if (Sse2.IsSupported && across == 1 && (size == 16 || size == 8))
        {
            FilterVerticalEdgeSse2(data, start, along, size, limit, interior, variance, macroblockEdge);
            return;
        }

        int threshold = (2 * limit) + 1;
        for (int index = 0; index < size; index++)
        {
            int at = start + (index * along);
            int p0 = data[at - across];
            int q0 = data[at];
            int p1 = data[at - (2 * across)];
            int q1 = data[at + across];
            if ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) > threshold)
            {
                continue;
            }

            int p3 = data[at - (4 * across)];
            int p2 = data[at - (3 * across)];
            int q2 = data[at + (2 * across)];
            int q3 = data[at + (3 * across)];
            bool smooth = Math.Abs(p3 - p2) <= interior && Math.Abs(p2 - p1) <= interior
                && Math.Abs(p1 - p0) <= interior && Math.Abs(q3 - q2) <= interior
                && Math.Abs(q2 - q1) <= interior && Math.Abs(q1 - q0) <= interior;
            if (!smooth)
            {
                continue;
            }

            if (Math.Abs(p1 - p0) > variance || Math.Abs(q1 - q0) > variance)
            {
                FilterTwo(data, at, across, p1, p0, q0, q1);
            }
            else if (macroblockEdge)
            {
                FilterSix(data, at, across, p2, p1, p0, q0, q1, q2);
            }
            else
            {
                FilterFour(data, at, across, p1, p0, q0, q1);
            }
        }
    }

    private static int ComputeFilterMask(
        Vector128<byte> p3, Vector128<byte> p2, Vector128<byte> p1, Vector128<byte> p0,
        Vector128<byte> q0, Vector128<byte> q1, Vector128<byte> q2, Vector128<byte> q3,
        int limit, int interior, out Vector128<byte> mask)
    {
        Vector128<byte> d0 = AbsDiff(p0, q0);
        Vector128<byte> d1 = AbsDiff(p1, q1);
        Vector128<byte> halfD1 = Sse2.And(
            Sse2.ShiftRightLogical(d1.AsUInt16(), 1).AsByte(), Vector128.Create((byte)0x7F));
        Vector128<byte> edgeDiff = Sse2.AddSaturate(Sse2.AddSaturate(d0, d0), halfD1);
        Vector128<byte> limitVec = Vector128.Create((byte)Math.Min(limit, 255));
        Vector128<byte> interiorVec = Vector128.Create((byte)interior);
        Vector128<byte> zero = Vector128<byte>.Zero;

        Vector128<byte> maxInt = Sse2.Max(
            Sse2.Max(AbsDiff(p3, p2), AbsDiff(p2, p1)),
            Sse2.Max(
                Sse2.Max(AbsDiff(p1, p0), AbsDiff(q1, q0)),
                Sse2.Max(AbsDiff(q3, q2), AbsDiff(q2, q1))));
        mask = Sse2.And(
            Sse2.CompareEqual(Sse2.SubtractSaturate(edgeDiff, limitVec), zero),
            Sse2.CompareEqual(Sse2.SubtractSaturate(maxInt, interiorVec), zero));
        return Sse2.MoveMask(mask);
    }

    private static void Filter8Shorts(
        Vector128<short> p2, Vector128<short> p1, Vector128<short> p0,
        Vector128<short> q0, Vector128<short> q1, Vector128<short> q2,
        Vector128<short> activeMask, Vector128<short> sharpMask, bool macroblockEdge,
        out Vector128<short> outP2, out Vector128<short> outP1, out Vector128<short> outP0,
        out Vector128<short> outQ0, out Vector128<short> outQ1, out Vector128<short> outQ2)
    {
        Vector128<short> diff0 = Sse2.Subtract(q0, p0);
        Vector128<short> threeDiff = Sse2.Add(diff0, Sse2.ShiftLeftLogical(diff0, 1));
        Vector128<short> p1MinusQ1 = Sse2.Min(
            Sse2.Max(Sse2.Subtract(p1, q1), Vector128.Create((short)-128)),
            Vector128.Create((short)127));
        Vector128<short> min16 = Vector128.Create((short)-16);
        Vector128<short> max15 = Vector128.Create((short)15);
        Vector128<short> c3 = Vector128.Create((short)3);
        Vector128<short> c4 = Vector128.Create((short)4);
        Vector128<short> notSharp = Sse2.AndNot(sharpMask, activeMask);

        if (!macroblockEdge)
        {
            Vector128<short> change = Sse2.Add(threeDiff, Sse2.And(p1MinusQ1, sharpMask));
            Vector128<short> towardsQ = Sse2.And(
                Sse2.Min(Sse2.Max(Sse2.ShiftRightArithmetic(Sse2.Add(change, c4), 3), min16), max15),
                activeMask);
            Vector128<short> towardsP = Sse2.And(
                Sse2.Min(Sse2.Max(Sse2.ShiftRightArithmetic(Sse2.Add(change, c3), 3), min16), max15),
                activeMask);
            Vector128<short> outer = Sse2.And(
                Sse2.ShiftRightArithmetic(Sse2.Add(towardsQ, Vector128.Create((short)1)), 1),
                notSharp);
            outP2 = p2;
            outP1 = Sse2.Add(p1, outer);
            outP0 = Sse2.Add(p0, towardsP);
            outQ0 = Sse2.Subtract(q0, towardsQ);
            outQ1 = Sse2.Subtract(q1, outer);
            outQ2 = q2;
            return;
        }

        Vector128<short> rawChange = Sse2.Add(threeDiff, p1MinusQ1);
        Vector128<short> towardsQ2 = Sse2.Min(
            Sse2.Max(Sse2.ShiftRightArithmetic(Sse2.Add(rawChange, c4), 3), min16), max15);
        Vector128<short> towardsP2 = Sse2.Min(
            Sse2.Max(Sse2.ShiftRightArithmetic(Sse2.Add(rawChange, c3), 3), min16), max15);

        Vector128<short> clamped = Sse2.Min(
            Sse2.Max(rawChange, Vector128.Create((short)-128)), Vector128.Create((short)127));
        Vector128<short> c63 = Vector128.Create((short)63);
        Vector128<short> near = Sse2.ShiftRightArithmetic(
            Sse2.Add(Sse2.MultiplyLow(clamped, Vector128.Create((short)27)), c63), 7);
        Vector128<short> middle = Sse2.ShiftRightArithmetic(
            Sse2.Add(Sse2.MultiplyLow(clamped, Vector128.Create((short)18)), c63), 7);
        Vector128<short> far = Sse2.ShiftRightArithmetic(
            Sse2.Add(Sse2.MultiplyLow(clamped, Vector128.Create((short)9)), c63), 7);

        Vector128<short> activeSharp = Sse2.And(activeMask, sharpMask);
        Vector128<short> deltaP0 = Sse2.Or(Sse2.And(towardsP2, activeSharp), Sse2.And(near, notSharp));
        Vector128<short> deltaQ0 = Sse2.Or(Sse2.And(towardsQ2, activeSharp), Sse2.And(near, notSharp));
        Vector128<short> delta1 = Sse2.And(middle, notSharp);
        Vector128<short> delta2 = Sse2.And(far, notSharp);

        outP2 = Sse2.Add(p2, delta2);
        outP1 = Sse2.Add(p1, delta1);
        outP0 = Sse2.Add(p0, deltaP0);
        outQ0 = Sse2.Subtract(q0, deltaQ0);
        outQ1 = Sse2.Subtract(q1, delta1);
        outQ2 = Sse2.Subtract(q2, delta2);
    }

    private static void FilterHorizontal16Sse2(
        Span<byte> data, int start, int across,
        Vector128<byte> p2, Vector128<byte> p1, Vector128<byte> p0,
        Vector128<byte> q0, Vector128<byte> q1, Vector128<byte> q2,
        Vector128<byte> mask, Vector128<byte> sharpMask, bool macroblockEdge)
    {
        Vector128<byte> zero = Vector128<byte>.Zero;
        Filter8Shorts(
            Sse2.UnpackLow(p2, zero).AsInt16(), Sse2.UnpackLow(p1, zero).AsInt16(),
            Sse2.UnpackLow(p0, zero).AsInt16(), Sse2.UnpackLow(q0, zero).AsInt16(),
            Sse2.UnpackLow(q1, zero).AsInt16(), Sse2.UnpackLow(q2, zero).AsInt16(),
            Sse2.UnpackLow(mask, mask).AsInt16(), Sse2.UnpackLow(sharpMask, sharpMask).AsInt16(), macroblockEdge,
            out Vector128<short> lp2, out Vector128<short> lp1, out Vector128<short> lp0,
            out Vector128<short> lq0, out Vector128<short> lq1, out Vector128<short> lq2);
        Filter8Shorts(
            Sse2.UnpackHigh(p2, zero).AsInt16(), Sse2.UnpackHigh(p1, zero).AsInt16(),
            Sse2.UnpackHigh(p0, zero).AsInt16(), Sse2.UnpackHigh(q0, zero).AsInt16(),
            Sse2.UnpackHigh(q1, zero).AsInt16(), Sse2.UnpackHigh(q2, zero).AsInt16(),
            Sse2.UnpackHigh(mask, mask).AsInt16(), Sse2.UnpackHigh(sharpMask, sharpMask).AsInt16(), macroblockEdge,
            out Vector128<short> hp2, out Vector128<short> hp1, out Vector128<short> hp0,
            out Vector128<short> hq0, out Vector128<short> hq1, out Vector128<short> hq2);

        if (macroblockEdge)
        {
            Store16(data, start - (3 * across), Sse2.PackUnsignedSaturate(lp2, hp2));
            Store16(data, start + (2 * across), Sse2.PackUnsignedSaturate(lq2, hq2));
        }

        Store16(data, start - (2 * across), Sse2.PackUnsignedSaturate(lp1, hp1));
        Store16(data, start - across, Sse2.PackUnsignedSaturate(lp0, hp0));
        Store16(data, start, Sse2.PackUnsignedSaturate(lq0, hq0));
        Store16(data, start + across, Sse2.PackUnsignedSaturate(lq1, hq1));
    }

    private static void FilterHorizontal8Sse2(
        Span<byte> data, int start, int across,
        Vector128<byte> p2, Vector128<byte> p1, Vector128<byte> p0,
        Vector128<byte> q0, Vector128<byte> q1, Vector128<byte> q2,
        Vector128<byte> mask, Vector128<byte> sharpMask, bool macroblockEdge)
    {
        Vector128<byte> zero = Vector128<byte>.Zero;
        Vector128<short> zeroShort = Vector128<short>.Zero;
        Filter8Shorts(
            Sse2.UnpackLow(p2, zero).AsInt16(), Sse2.UnpackLow(p1, zero).AsInt16(),
            Sse2.UnpackLow(p0, zero).AsInt16(), Sse2.UnpackLow(q0, zero).AsInt16(),
            Sse2.UnpackLow(q1, zero).AsInt16(), Sse2.UnpackLow(q2, zero).AsInt16(),
            Sse2.UnpackLow(mask, mask).AsInt16(), Sse2.UnpackLow(sharpMask, sharpMask).AsInt16(), macroblockEdge,
            out Vector128<short> lp2, out Vector128<short> lp1, out Vector128<short> lp0,
            out Vector128<short> lq0, out Vector128<short> lq1, out Vector128<short> lq2);

        if (macroblockEdge)
        {
            Store8(data, start - (3 * across), Sse2.PackUnsignedSaturate(lp2, zeroShort).AsUInt64().ToScalar());
            Store8(data, start + (2 * across), Sse2.PackUnsignedSaturate(lq2, zeroShort).AsUInt64().ToScalar());
        }

        Store8(data, start - (2 * across), Sse2.PackUnsignedSaturate(lp1, zeroShort).AsUInt64().ToScalar());
        Store8(data, start - across, Sse2.PackUnsignedSaturate(lp0, zeroShort).AsUInt64().ToScalar());
        Store8(data, start, Sse2.PackUnsignedSaturate(lq0, zeroShort).AsUInt64().ToScalar());
        Store8(data, start + across, Sse2.PackUnsignedSaturate(lq1, zeroShort).AsUInt64().ToScalar());
    }

    private static void LoadTranspose8x8(
        Span<byte> data, int start, int along,
        out Vector128<ulong> c01, out Vector128<ulong> c23, out Vector128<ulong> c45, out Vector128<ulong> c67)
    {
        int rowStart = start - 4;
        Vector128<byte> r0 = Load8(data, rowStart);
        Vector128<byte> r1 = Load8(data, rowStart + along);
        Vector128<byte> r2 = Load8(data, rowStart + (2 * along));
        Vector128<byte> r3 = Load8(data, rowStart + (3 * along));
        Vector128<byte> r4 = Load8(data, rowStart + (4 * along));
        Vector128<byte> r5 = Load8(data, rowStart + (5 * along));
        Vector128<byte> r6 = Load8(data, rowStart + (6 * along));
        Vector128<byte> r7 = Load8(data, rowStart + (7 * along));

        Vector128<short> a0 = Sse2.UnpackLow(r0, r1).AsInt16();
        Vector128<short> a1 = Sse2.UnpackLow(r2, r3).AsInt16();
        Vector128<short> a2 = Sse2.UnpackLow(r4, r5).AsInt16();
        Vector128<short> a3 = Sse2.UnpackLow(r6, r7).AsInt16();

        Vector128<int> b0 = Sse2.UnpackLow(a0, a1).AsInt32();
        Vector128<int> b1 = Sse2.UnpackHigh(a0, a1).AsInt32();
        Vector128<int> b2 = Sse2.UnpackLow(a2, a3).AsInt32();
        Vector128<int> b3 = Sse2.UnpackHigh(a2, a3).AsInt32();

        c01 = Sse2.UnpackLow(b0, b2).AsUInt64();
        c23 = Sse2.UnpackHigh(b0, b2).AsUInt64();
        c45 = Sse2.UnpackLow(b1, b3).AsUInt64();
        c67 = Sse2.UnpackHigh(b1, b3).AsUInt64();
    }

    private static void StoreVertical8(
        Span<byte> data, int start, int along,
        Vector128<byte> p3, Vector128<byte> p2, Vector128<byte> p1, Vector128<byte> p0,
        Vector128<byte> q0, Vector128<byte> q1, Vector128<byte> q2, Vector128<byte> q3,
        bool macroblockEdge)
    {
        if (!macroblockEdge)
        {
            // Only p1, p0, q0, q1 (4 contiguous bytes at start - 2) changed.
            Vector128<short> p10 = Sse2.UnpackLow(p1, p0).AsInt16();
            Vector128<short> q01 = Sse2.UnpackLow(q0, q1).AsInt16();
            Vector128<uint> rows03 = Sse2.UnpackLow(p10, q01).AsUInt32();
            Vector128<uint> rows47 = Sse2.UnpackHigh(p10, q01).AsUInt32();
            int rowStart = start - 2;
            Store4(data, rowStart, rows03.GetElement(0));
            Store4(data, rowStart + along, rows03.GetElement(1));
            Store4(data, rowStart + (2 * along), rows03.GetElement(2));
            Store4(data, rowStart + (3 * along), rows03.GetElement(3));
            Store4(data, rowStart + (4 * along), rows47.GetElement(0));
            Store4(data, rowStart + (5 * along), rows47.GetElement(1));
            Store4(data, rowStart + (6 * along), rows47.GetElement(2));
            Store4(data, rowStart + (7 * along), rows47.GetElement(3));
            return;
        }

        // Write all 8 bytes (p3..q3) at start - 4 as 8 ulongs.
        Vector128<short> p32 = Sse2.UnpackLow(p3, p2).AsInt16();
        Vector128<short> p10m = Sse2.UnpackLow(p1, p0).AsInt16();
        Vector128<short> q01m = Sse2.UnpackLow(q0, q1).AsInt16();
        Vector128<short> q23 = Sse2.UnpackLow(q2, q3).AsInt16();

        Vector128<int> left03 = Sse2.UnpackLow(p32, p10m).AsInt32();
        Vector128<int> left47 = Sse2.UnpackHigh(p32, p10m).AsInt32();
        Vector128<int> right03 = Sse2.UnpackLow(q01m, q23).AsInt32();
        Vector128<int> right47 = Sse2.UnpackHigh(q01m, q23).AsInt32();

        Vector128<ulong> r01 = Sse2.UnpackLow(left03, right03).AsUInt64();
        Vector128<ulong> r23 = Sse2.UnpackHigh(left03, right03).AsUInt64();
        Vector128<ulong> r45 = Sse2.UnpackLow(left47, right47).AsUInt64();
        Vector128<ulong> r67 = Sse2.UnpackHigh(left47, right47).AsUInt64();

        int dst = start - 4;
        Store8(data, dst, r01.GetElement(0));
        Store8(data, dst + along, r01.GetElement(1));
        Store8(data, dst + (2 * along), r23.GetElement(0));
        Store8(data, dst + (3 * along), r23.GetElement(1));
        Store8(data, dst + (4 * along), r45.GetElement(0));
        Store8(data, dst + (5 * along), r45.GetElement(1));
        Store8(data, dst + (6 * along), r67.GetElement(0));
        Store8(data, dst + (7 * along), r67.GetElement(1));
    }

    private static void FilterVerticalEdgeSse2(
        Span<byte> data, int start, int along, int size, int limit, int interior, int variance, bool macroblockEdge)
    {
        LoadTranspose8x8(
            data, start, along,
            out Vector128<ulong> lo01, out Vector128<ulong> lo23, out Vector128<ulong> lo45, out Vector128<ulong> lo67);
        Vector128<byte> zero = Vector128<byte>.Zero;
        Vector128<byte> varianceVec = Vector128.Create((byte)variance);
        Vector128<byte> allOnes = Vector128.Create((byte)0xFF);

        if (size == 16)
        {
            LoadTranspose8x8(
                data, start + (8 * along), along,
                out Vector128<ulong> hi01, out Vector128<ulong> hi23, out Vector128<ulong> hi45,
                out Vector128<ulong> hi67);
            Vector128<byte> p3 = Sse2.UnpackLow(lo01, hi01).AsByte();
            Vector128<byte> p2 = Sse2.UnpackHigh(lo01, hi01).AsByte();
            Vector128<byte> p1 = Sse2.UnpackLow(lo23, hi23).AsByte();
            Vector128<byte> p0 = Sse2.UnpackHigh(lo23, hi23).AsByte();
            Vector128<byte> q0 = Sse2.UnpackLow(lo45, hi45).AsByte();
            Vector128<byte> q1 = Sse2.UnpackHigh(lo45, hi45).AsByte();
            Vector128<byte> q2 = Sse2.UnpackLow(lo67, hi67).AsByte();
            Vector128<byte> q3 = Sse2.UnpackHigh(lo67, hi67).AsByte();
            int active = ComputeFilterMask(p3, p2, p1, p0, q0, q1, q2, q3, limit, interior, out Vector128<byte> mask);
            if (active == 0)
            {
                return;
            }

            Vector128<byte> sharpMask = Sse2.AndNot(
                Sse2.And(
                    Sse2.CompareEqual(Sse2.SubtractSaturate(AbsDiff(p1, p0), varianceVec), zero),
                    Sse2.CompareEqual(Sse2.SubtractSaturate(AbsDiff(q1, q0), varianceVec), zero)),
                allOnes);

            if ((active & 0xFF) != 0)
            {
                Filter8Shorts(
                    Sse2.UnpackLow(p2, zero).AsInt16(), Sse2.UnpackLow(p1, zero).AsInt16(),
                    Sse2.UnpackLow(p0, zero).AsInt16(), Sse2.UnpackLow(q0, zero).AsInt16(),
                    Sse2.UnpackLow(q1, zero).AsInt16(), Sse2.UnpackLow(q2, zero).AsInt16(),
                    Sse2.UnpackLow(mask, mask).AsInt16(), Sse2.UnpackLow(sharpMask, sharpMask).AsInt16(),
                    macroblockEdge,
                    out Vector128<short> lp2, out Vector128<short> lp1, out Vector128<short> lp0,
                    out Vector128<short> lq0, out Vector128<short> lq1, out Vector128<short> lq2);
                Vector128<short> zeroShort = Vector128<short>.Zero;
                StoreVertical8(
                    data, start, along,
                    p3, Sse2.PackUnsignedSaturate(lp2, zeroShort), Sse2.PackUnsignedSaturate(lp1, zeroShort),
                    Sse2.PackUnsignedSaturate(lp0, zeroShort), Sse2.PackUnsignedSaturate(lq0, zeroShort),
                    Sse2.PackUnsignedSaturate(lq1, zeroShort), Sse2.PackUnsignedSaturate(lq2, zeroShort), q3,
                    macroblockEdge);
            }

            if ((active & 0xFF00) != 0)
            {
                Filter8Shorts(
                    Sse2.UnpackHigh(p2, zero).AsInt16(), Sse2.UnpackHigh(p1, zero).AsInt16(),
                    Sse2.UnpackHigh(p0, zero).AsInt16(), Sse2.UnpackHigh(q0, zero).AsInt16(),
                    Sse2.UnpackHigh(q1, zero).AsInt16(), Sse2.UnpackHigh(q2, zero).AsInt16(),
                    Sse2.UnpackHigh(mask, mask).AsInt16(), Sse2.UnpackHigh(sharpMask, sharpMask).AsInt16(),
                    macroblockEdge,
                    out Vector128<short> hp2, out Vector128<short> hp1, out Vector128<short> hp0,
                    out Vector128<short> hq0, out Vector128<short> hq1, out Vector128<short> hq2);
                Vector128<short> zeroShort = Vector128<short>.Zero;
                StoreVertical8(
                    data, start + (8 * along), along,
                    Sse2.ShiftRightLogical128BitLane(p3, 8), Sse2.PackUnsignedSaturate(hp2, zeroShort),
                    Sse2.PackUnsignedSaturate(hp1, zeroShort), Sse2.PackUnsignedSaturate(hp0, zeroShort),
                    Sse2.PackUnsignedSaturate(hq0, zeroShort), Sse2.PackUnsignedSaturate(hq1, zeroShort),
                    Sse2.PackUnsignedSaturate(hq2, zeroShort), Sse2.ShiftRightLogical128BitLane(q3, 8),
                    macroblockEdge);
            }

            return;
        }

        Vector128<byte> cp3 = lo01.AsByte();
        Vector128<byte> cp2 = Sse2.ShiftRightLogical128BitLane(lo01, 8).AsByte();
        Vector128<byte> cp1 = lo23.AsByte();
        Vector128<byte> cp0 = Sse2.ShiftRightLogical128BitLane(lo23, 8).AsByte();
        Vector128<byte> cq0 = lo45.AsByte();
        Vector128<byte> cq1 = Sse2.ShiftRightLogical128BitLane(lo45, 8).AsByte();
        Vector128<byte> cq2 = lo67.AsByte();
        Vector128<byte> cq3 = Sse2.ShiftRightLogical128BitLane(lo67, 8).AsByte();
        int chromaActive = ComputeFilterMask(
            cp3, cp2, cp1, cp0, cq0, cq1, cq2, cq3, limit, interior, out Vector128<byte> chromaMask) & 0xFF;
        if (chromaActive == 0)
        {
            return;
        }

        Vector128<byte> chromaSharp = Sse2.AndNot(
            Sse2.And(
                Sse2.CompareEqual(Sse2.SubtractSaturate(AbsDiff(cp1, cp0), varianceVec), zero),
                Sse2.CompareEqual(Sse2.SubtractSaturate(AbsDiff(cq1, cq0), varianceVec), zero)),
            allOnes);
        Filter8Shorts(
            Sse2.UnpackLow(cp2, zero).AsInt16(), Sse2.UnpackLow(cp1, zero).AsInt16(),
            Sse2.UnpackLow(cp0, zero).AsInt16(), Sse2.UnpackLow(cq0, zero).AsInt16(),
            Sse2.UnpackLow(cq1, zero).AsInt16(), Sse2.UnpackLow(cq2, zero).AsInt16(),
            Sse2.UnpackLow(chromaMask, chromaMask).AsInt16(), Sse2.UnpackLow(chromaSharp, chromaSharp).AsInt16(),
            macroblockEdge,
            out Vector128<short> op2, out Vector128<short> op1, out Vector128<short> op0,
            out Vector128<short> oq0, out Vector128<short> oq1, out Vector128<short> oq2);
        Vector128<short> zShort = Vector128<short>.Zero;
        StoreVertical8(
            data, start, along,
            cp3, Sse2.PackUnsignedSaturate(op2, zShort), Sse2.PackUnsignedSaturate(op1, zShort),
            Sse2.PackUnsignedSaturate(op0, zShort), Sse2.PackUnsignedSaturate(oq0, zShort),
            Sse2.PackUnsignedSaturate(oq1, zShort), Sse2.PackUnsignedSaturate(oq2, zShort), cq3,
            macroblockEdge);
    }

    private static void FilterTwo(Span<byte> plane, int at, int across, int p1, int p0, int q0, int q1)
    {
        int change = (3 * (q0 - p0)) + ClampSigned(p1 - q1);
        int towardsQ = ClampFilter((change + 4) >> 3);
        int towardsP = ClampFilter((change + 3) >> 3);
        plane[at - across] = ClampPixel(p0 + towardsP);
        plane[at] = ClampPixel(q0 - towardsQ);
    }

    private static void FilterFour(Span<byte> plane, int at, int across, int p1, int p0, int q0, int q1)
    {
        int change = 3 * (q0 - p0);
        int towardsQ = ClampFilter((change + 4) >> 3);
        int towardsP = ClampFilter((change + 3) >> 3);
        int outer = (towardsQ + 1) >> 1;
        plane[at - (2 * across)] = ClampPixel(p1 + outer);
        plane[at - across] = ClampPixel(p0 + towardsP);
        plane[at] = ClampPixel(q0 - towardsQ);
        plane[at + across] = ClampPixel(q1 - outer);
    }

    private static void FilterSix(Span<byte> plane, int at, int across, int p2, int p1, int p0, int q0, int q1, int q2)
    {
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
