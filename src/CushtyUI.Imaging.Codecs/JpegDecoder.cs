using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CushtyUI.Imaging.Codecs;

/// <summary>
/// JPEG (ITU T.81) with Huffman coding at 8 bits a sample: baseline, extended sequential and progressive,
/// greyscale, YCbCr, RGB, and CMYK or YCCK as Adobe writes them, any sampling whose factors divide evenly,
/// restart intervals. Not read: arithmetic coding, 12-bit samples, lossless and hierarchical JPEG.
///
/// The inverse transform, the chroma upsampling and the colour conversion follow stb_image's fixed-point
/// arithmetic (public domain, Sean Barrett), which SDL_image decoded JPEG with, so a picture comes out the same
/// to the last bit as it did. Like stb_image it shows what it has of a file cut short after its first scan.
/// </summary>
internal static class JpegDecoder
{
    private const byte NoMarker = 0xFF;
    private const byte StartOfImage = 0xD8;
    private const byte EndOfImage = 0xD9;
    private const byte StartOfScan = 0xDA;
    private const byte QuantizationTables = 0xDB;
    private const byte NumberOfLines = 0xDC;
    private const byte RestartInterval = 0xDD;
    private const byte HuffmanTables = 0xC4;
    private const byte BaselineFrame = 0xC0;
    private const byte ExtendedFrame = 0xC1;
    private const byte ProgressiveFrame = 0xC2;
    private const byte Comment = 0xFE;
    private const byte AdobeSegment = 0xEE;
    private const byte JfifSegment = 0xE0;

    // Codes this short are decoded by one table lookup.
    private const int FastBits = 9;

    // A progressive file has a dozen scans or so. Past this many a file is only costing time.
    private const int MostScans = 256;

    // Where the coefficient at each place of the zigzag order sits in a block, row by row; the tail lets a
    // damaged run index past 63 without leaving the block.
    private static ReadOnlySpan<byte> Dezigzag =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14,
        21, 28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53,
        60, 61, 54, 47, 55, 62, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63,
    ];

    // (-1 << n) + 1: what turns n received bits into a negative difference.
    private static ReadOnlySpan<int> Bias =>
        [0, -1, -3, -7, -15, -31, -63, -127, -255, -511, -1023, -2047, -4095, -8191, -16383, -32767];

    public static bool Matches(ReadOnlySpan<byte> data)
    {
        return data.Length >= 3 && data[0] == 0xFF && data[1] == StartOfImage && data[2] == 0xFF;
    }

    [ThreadStatic]
    private static Workspace? s_workspace;

    private sealed class Workspace
    {
        public readonly Component[] Components = [new Component(), new Component(), new Component(), new Component()];
        public readonly HuffmanTable[] DCTables =
            [new HuffmanTable(), new HuffmanTable(), new HuffmanTable(), new HuffmanTable()];
        public readonly HuffmanTable[] ACTables =
            [new HuffmanTable(), new HuffmanTable(), new HuffmanTable(), new HuffmanTable()];
        public readonly ushort[][] Quantization =
            [new ushort[64], new ushort[64], new ushort[64], new ushort[64]];
        public readonly int[] ScanOrder = new int[4];

        public void Reset()
        {
            for (int index = 0; index < 4; index++)
            {
                Components[index].Reset();
                DCTables[index].Defined = false;
                ACTables[index].Defined = false;
                Array.Clear(Quantization[index]);
            }

            Array.Clear(ScanOrder);
        }
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        Workspace workspace = s_workspace ??= new Workspace();
        workspace.Reset();
        var decoder = new Decoder(data, maxPixels, workspace);
        try
        {
            return decoder.Decode();
        }
        finally
        {
            decoder.ReturnBuffers();
        }
    }

    private sealed class Component
    {
        public int Id;
        public int Horizontal;
        public int Vertical;
        public int QuantizationTable;
        public int DCTable;
        public int ACTable;
        public int DCPrediction;

        // Its size in samples, and its plane: whole MCUs, from Start in Samples, rows Stride apart.
        public int Width;
        public int Height;
        public int Start;
        public int Stride;
        public byte[] Samples = [];
        public bool SamplesRented;

        // A progressive file's coefficients, kept until every scan has added to them.
        public short[] Coefficients = [];
        public bool CoefficientsRented;
        public int BlocksAcross;

        public void Reset()
        {
            Id = 0;
            Horizontal = 0;
            Vertical = 0;
            QuantizationTable = 0;
            DCTable = 0;
            ACTable = 0;
            DCPrediction = 0;
            Width = 0;
            Height = 0;
            Start = 0;
            Stride = 0;
            Samples = [];
            SamplesRented = false;
            Coefficients = [];
            CoefficientsRented = false;
            BlocksAcross = 0;
        }

        public void ReturnBuffers()
        {
            if (SamplesRented)
            {
                Scratch.Return(Samples);
                Samples = [];
                SamplesRented = false;
            }

            if (CoefficientsRented)
            {
                Scratch.Return(Coefficients);
                Coefficients = [];
                CoefficientsRented = false;
            }
        }

        /// <summary>Where a block's first sample is in <see cref="Samples"/>.</summary>
        public int BlockStart(int column, int row)
        {
            return Start + (Stride * row * 8) + (column * 8);
        }

        /// <summary>A block's 64 coefficients in <see cref="Coefficients"/>.</summary>
        public Span<short> BlockCoefficients(int column, int row)
        {
            return Coefficients.AsSpan(64 * (column + (row * BlocksAcross)), 64);
        }
    }

    private sealed class HuffmanTable
    {
        public readonly byte[] Fast = new byte[1 << FastBits];
        public readonly ushort[] Codes = new ushort[256];
        public readonly byte[] Values = new byte[256];
        public readonly byte[] Sizes = new byte[257];
        public readonly uint[] MaxCode = new uint[18];
        public readonly int[] Delta = new int[17];

        // For an AC table: a small coefficient with its run and length, decoded by the same lookup.
        public readonly short[] FastAc = new short[1 << FastBits];
        public bool Defined;

        // T.81 annex C: codes in order of length from how many there are of each.
        public void Build(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values, bool ac)
        {
            int symbols = 0;
            for (int length = 0; length < 16; length++)
            {
                for (int count = 0; count < counts[length]; count++)
                {
                    Sizes[symbols++] = (byte)(length + 1);
                }
            }

            Sizes[symbols] = 0;
            uint code = 0;
            int symbol = 0;
            for (int length = 1; length <= 16; length++)
            {
                Delta[length] = symbol - (int)code;
                if (Sizes[symbol] == length)
                {
                    while (Sizes[symbol] == length)
                    {
                        Codes[symbol++] = (ushort)code++;
                    }

                    if (code - 1 >= 1u << length)
                    {
                        throw new InvalidDataException("The JPEG has a Huffman table whose lengths can't be.");
                    }
                }

                MaxCode[length] = code << (16 - length);
                code <<= 1;
            }

            MaxCode[17] = 0xFFFFFFFF;
            values.CopyTo(Values);
            Fast.AsSpan().Fill(255);
            for (int index = 0; index < symbol; index++)
            {
                int size = Sizes[index];
                if (size <= FastBits)
                {
                    int first = Codes[index] << (FastBits - size);
                    Fast.AsSpan(first, 1 << (FastBits - size)).Fill((byte)index);
                }
            }

            Defined = true;
            if (ac)
            {
                BuildFastAc();
            }
        }

        private void BuildFastAc()
        {
            for (int index = 0; index < FastAc.Length; index++)
            {
                FastAc[index] = 0;
                byte fast = Fast[index];
                if (fast == 255)
                {
                    continue;
                }

                int runAndSize = Values[fast];
                int run = (runAndSize >> 4) & 15;
                int magnitudeBits = runAndSize & 15;
                int length = Sizes[fast];
                if (magnitudeBits == 0 || length + magnitudeBits > FastBits)
                {
                    continue;
                }

                int value = ((index << length) & ((1 << FastBits) - 1)) >> (FastBits - magnitudeBits);
                if (value < 1 << (magnitudeBits - 1))
                {
                    value += (int)(~0U << magnitudeBits) + 1;
                }

                if (value is >= -128 and <= 127)
                {
                    FastAc[index] = (short)((value * 256) + (run * 16) + length + magnitudeBits);
                }
            }
        }
    }

    private ref struct Decoder
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly long _maxPixels;
        private int _position;

        // The entropy-coded bits, most significant first, and the marker that ended them if one has.
        private ulong _bits;
        private int _bitCount;
        private byte _marker;
        private bool _noMoreBits;

        private readonly Component[] _components;
        private readonly HuffmanTable[] _huffmanDC;
        private readonly HuffmanTable[] _huffmanAC;
        private readonly ushort[][] _quantization;
        private int _componentCount;
        private int _width;
        private int _height;
        private bool _progressive;
        private bool _jfif;
        private int _adobeTransform;
        private int _rgbIds;
        private int _maxHorizontal;
        private int _maxVertical;
        private int _mcusAcross;
        private int _mcusDown;
        private int _restartInterval;
        private int _untilRestart;
        private int _endOfBandRun;

        // The scan being read: its components, its band of coefficients, and its successive-approximation bits.
        private readonly int[] _scanOrder;
        private int _scanComponents;
        private int _spectralStart;
        private int _spectralEnd;
        private int _approximationHigh;
        private int _approximationLow;

        // The image, allocated with the frame; the planes are in its end while they fit, rows interleaved.
        private byte[] _rgba;
        private bool _planesInPixels;

        public Decoder(ReadOnlySpan<byte> data, long maxPixels, Workspace workspace)
        {
            _data = data;
            _maxPixels = maxPixels;
            _marker = NoMarker;
            _adobeTransform = -1;
            _components = workspace.Components;
            _huffmanDC = workspace.DCTables;
            _huffmanAC = workspace.ACTables;
            _quantization = workspace.Quantization;
            _scanOrder = workspace.ScanOrder;
            _rgba = [];
        }

        public readonly void ReturnBuffers()
        {
            for (int index = 0; index < _components.Length; index++)
            {
                _components[index].ReturnBuffers();
            }
        }

        public DecodedImage Decode()
        {
            if (NextMarker() != StartOfImage)
            {
                throw new InvalidDataException("Not a JPEG file.");
            }

            byte marker = NextMarker();
            while (marker is not (BaselineFrame or ExtendedFrame or ProgressiveFrame))
            {
                ReadSegment(marker);
                marker = NextMarker();
                while (marker == NoMarker)
                {
                    if (_position >= _data.Length)
                    {
                        throw new InvalidDataException("The JPEG has no frame.");
                    }

                    marker = NextMarker();
                }
            }

            _progressive = marker == ProgressiveFrame;
            ReadFrameHeader();

            // Scans and tables until the image ends. A file that stops or goes wrong after a scan is shown as
            // far as it got.
            int scans = 0;
            marker = NextMarker();
            while (marker != EndOfImage)
            {
                if (marker == StartOfScan)
                {
                    if (++scans > MostScans)
                    {
                        throw new InvalidDataException("The JPEG has more scans than are read.");
                    }

                    ReadScanHeader();
                    ReadScan();
                    if (_marker == NoMarker)
                    {
                        _marker = SkipToMarker();
                    }

                    marker = NextMarker();
                    if (marker is >= 0xD0 and <= 0xD7)
                    {
                        marker = NextMarker();
                    }
                }
                else if (marker == NumberOfLines)
                {
                    int length = Get16();
                    int lines = Get16();
                    if (length != 4 || lines != _height)
                    {
                        throw new InvalidDataException("The JPEG states its height twice, differently.");
                    }

                    marker = NextMarker();
                }
                else
                {
                    if (!TryReadSegment(marker))
                    {
                        break;
                    }

                    marker = NextMarker();
                }
            }

            if (scans == 0)
            {
                throw new InvalidDataException("The JPEG has no scan.");
            }

            if (_progressive)
            {
                FinishProgressive();
            }

            return Output();
        }

        // Bytes ---------------------------------------------------------------------------------------

        private byte Get8()
        {
            return _position < _data.Length ? _data[_position++] : (byte)0;
        }

        private int Get16()
        {
            int high = Get8();
            return (high << 8) | Get8();
        }

        private void Skip(int count)
        {
            _position = (int)Math.Min((long)_position + Math.Max(0, count), _data.Length);
        }

        // The marker waiting, or the one the next bytes are; NoMarker when they aren't one.
        private byte NextMarker()
        {
            if (_marker != NoMarker)
            {
                byte waiting = _marker;
                _marker = NoMarker;
                return waiting;
            }

            byte next = Get8();
            if (next != 0xFF)
            {
                return NoMarker;
            }

            while (next == 0xFF && _position < _data.Length)
            {
                next = Get8();
            }

            return next;
        }

        // Some files have bytes after a scan that belong to nothing: on to what looks like a marker.
        private byte SkipToMarker()
        {
            while (_position < _data.Length)
            {
                byte next = Get8();
                while (next == 0xFF)
                {
                    if (_position >= _data.Length)
                    {
                        return NoMarker;
                    }

                    next = Get8();
                    if (next is not (0x00 or 0xFF))
                    {
                        return next;
                    }
                }
            }

            return NoMarker;
        }

        // Tables and segments -------------------------------------------------------------------------

        private void ReadSegment(byte marker)
        {
            if (!TryReadSegment(marker))
            {
                throw new InvalidDataException("The JPEG has a segment that isn't understood or is wrong.");
            }
        }

        private bool TryReadSegment(byte marker)
        {
            switch (marker)
            {
                case NoMarker:
                    return false;

                case RestartInterval:
                    if (Get16() != 4)
                    {
                        return false;
                    }

                    _restartInterval = Get16();
                    return true;

                case QuantizationTables:
                    return ReadQuantizationTables();

                case HuffmanTables:
                    return ReadHuffmanTables();
            }

            bool application = marker is >= 0xE0 and <= 0xEF;
            if (!application && marker != Comment)
            {
                return false;
            }

            int length = Get16();
            if (length < 2)
            {
                return false;
            }

            length -= 2;
            if (marker == JfifSegment && length >= 5)
            {
                bool jfif = true;
                foreach (byte expected in "JFIF\0"u8)
                {
                    jfif &= Get8() == expected;
                }

                length -= 5;
                _jfif |= jfif;
            }
            else if (marker == AdobeSegment && length >= 12)
            {
                bool adobe = true;
                foreach (byte expected in "Adobe\0"u8)
                {
                    adobe &= Get8() == expected;
                }

                length -= 6;
                if (adobe)
                {
                    // A version and two words of flags, then how the colours were transformed: not at all, to
                    // YCbCr, or to YCCK.
                    Skip(5);
                    _adobeTransform = Get8();
                    length -= 6;
                }
            }

            Skip(length);
            return true;
        }

        private bool ReadQuantizationTables()
        {
            int length = Get16() - 2;
            while (length > 0)
            {
                int header = Get8();
                int precision = header >> 4;
                int table = header & 15;
                if (precision > 1 || table > 3)
                {
                    return false;
                }

                for (int index = 0; index < 64; index++)
                {
                    _quantization[table][Dezigzag[index]] = (ushort)(precision == 1 ? Get16() : Get8());
                }

                length -= precision == 1 ? 129 : 65;
            }

            return length == 0;
        }

        private bool ReadHuffmanTables()
        {
            Span<byte> counts = stackalloc byte[16];
            Span<byte> values = stackalloc byte[256];
            int length = Get16() - 2;
            while (length > 0)
            {
                int header = Get8();
                int kind = header >> 4;
                int table = header & 15;
                if (kind > 1 || table > 3)
                {
                    return false;
                }

                int symbols = 0;
                for (int index = 0; index < 16; index++)
                {
                    counts[index] = Get8();
                    symbols += counts[index];
                }

                if (symbols > 256)
                {
                    return false;
                }

                values.Clear();
                for (int index = 0; index < symbols; index++)
                {
                    values[index] = Get8();
                }

                (kind == 0 ? _huffmanDC : _huffmanAC)[table].Build(counts, values, ac: kind == 1);
                length -= 17 + symbols;
            }

            return length == 0;
        }

        private void ReadFrameHeader()
        {
            int length = Get16();
            int precision = Get8();
            _height = Get16();
            _width = Get16();
            _componentCount = Get8();
            if (precision != 8)
            {
                throw new InvalidDataException("The JPEG is not 8 bits a sample, which is all that is read.");
            }

            bool known = _width > 0 && _height > 0 && _componentCount is 1 or 3 or 4
                && length == 8 + (3 * _componentCount);
            if (!known)
            {
                throw new InvalidDataException("The JPEG's frame header is wrong.");
            }

            ImageCodec.CheckSize(_width, _height, _maxPixels);
            _maxHorizontal = 1;
            _maxVertical = 1;
            for (int index = 0; index < _componentCount; index++)
            {
                Component component = _components[index];
                component.Id = Get8();
                if (_componentCount == 3 && component.Id == "RGB"u8[index])
                {
                    _rgbIds++;
                }

                int sampling = Get8();
                component.Horizontal = sampling >> 4;
                component.Vertical = sampling & 15;
                component.QuantizationTable = Get8();
                bool allowed = component.Horizontal is >= 1 and <= 4 && component.Vertical is >= 1 and <= 4
                    && component.QuantizationTable <= 3;
                if (!allowed)
                {
                    throw new InvalidDataException("The JPEG's frame header is wrong.");
                }

                _maxHorizontal = Math.Max(_maxHorizontal, component.Horizontal);
                _maxVertical = Math.Max(_maxVertical, component.Vertical);
            }

            _mcusAcross = (_width + (_maxHorizontal * 8) - 1) / (_maxHorizontal * 8);
            _mcusDown = (_height + (_maxVertical * 8) - 1) / (_maxVertical * 8);
            long slotBytes = 0;
            for (int index = 0; index < _componentCount; index++)
            {
                Component component = _components[index];
                if (_maxHorizontal % component.Horizontal != 0 || _maxVertical % component.Vertical != 0)
                {
                    throw new InvalidDataException("The JPEG samples a component at a ratio that isn't whole.");
                }

                component.Width = ((_width * component.Horizontal) + _maxHorizontal - 1) / _maxHorizontal;
                component.Height = ((_height * component.Vertical) + _maxVertical - 1) / _maxVertical;
                slotBytes += _mcusAcross * component.Horizontal * 8;
            }

            // The planes go in the image's own memory, at its end, so a decode needs little more than the image.
            // A full-size row of each plane after another: one slot each image row, a row of a plane sampled at
            // half height every other slot. Converted top down, the image's rows are written behind the samples
            // they're made from until the last few, which Output moves out of the way first.
            long pixelBytes = (long)_width * _height * 4;
            long slots = (long)_mcusDown * _maxVertical * 8;
            _rgba = new byte[pixelBytes];
            _planesInPixels = slotBytes * slots <= pixelBytes;
            int start = (int)(pixelBytes - (slotBytes * slots));
            for (int index = 0; index < _componentCount; index++)
            {
                Component component = _components[index];
                int planeWidth = _mcusAcross * component.Horizontal * 8;
                int rows = _mcusDown * component.Vertical * 8;
                if (_planesInPixels)
                {
                    component.Samples = _rgba;
                    component.Start = start;
                    component.Stride = (int)slotBytes * (_maxVertical / component.Vertical);
                    start += planeWidth;
                }
                else
                {
                    int sampleCount = planeWidth * rows;
                    component.Samples = Scratch.Rent<byte>(sampleCount);
                    component.SamplesRented = true;
                    component.Samples.AsSpan(0, sampleCount).Clear();
                    component.Stride = planeWidth;
                }

                if (_progressive)
                {
                    int coefficientCount = planeWidth * rows;
                    component.BlocksAcross = planeWidth / 8;
                    component.Coefficients = Scratch.Rent<short>(coefficientCount);
                    component.CoefficientsRented = true;
                    component.Coefficients.AsSpan(0, coefficientCount).Clear();
                }
            }
        }

        private void ReadScanHeader()
        {
            int length = Get16();
            _scanComponents = Get8();
            bool counted = _scanComponents >= 1 && _scanComponents <= _componentCount
                && length == 6 + (2 * _scanComponents);
            if (!counted)
            {
                throw new InvalidDataException("The JPEG's scan header is wrong.");
            }

            for (int index = 0; index < _scanComponents; index++)
            {
                int id = Get8();
                int tables = Get8();
                int which = 0;
                while (which < _componentCount && _components[which].Id != id)
                {
                    which++;
                }

                if (which == _componentCount || tables >> 4 > 3 || (tables & 15) > 3)
                {
                    throw new InvalidDataException("The JPEG's scan header is wrong.");
                }

                _components[which].DCTable = tables >> 4;
                _components[which].ACTable = tables & 15;
                _scanOrder[index] = which;
            }

            _spectralStart = Get8();
            _spectralEnd = Get8();
            int approximation = Get8();
            _approximationHigh = approximation >> 4;
            _approximationLow = approximation & 15;
            if (_progressive)
            {
                bool band = _spectralStart <= 63 && _spectralEnd <= 63 && _spectralStart <= _spectralEnd
                    && _approximationHigh <= 13 && _approximationLow <= 13;
                if (!band)
                {
                    throw new InvalidDataException("The JPEG's scan header is wrong.");
                }
            }
            else
            {
                if (_spectralStart != 0 || approximation != 0)
                {
                    throw new InvalidDataException("The JPEG's scan header is wrong.");
                }

                _spectralEnd = 63;
            }
        }

        // Bits ----------------------------------------------------------------------------------------

        // More of the scan's bytes into the bit buffer. A byte 0xFF is followed by a zero that isn't data, or by
        // a marker, which ends the scan's bits: zeros stand in from there.
        private void FillBits()
        {
            if (!_noMoreBits && _bitCount <= 24 && _position <= _data.Length - 4)
            {
                uint raw = BinaryPrimitives.ReadUInt32LittleEndian(_data[_position..]);
                uint notFf = ~raw;
                if (((notFf - 0x01010101u) & ~notFf & 0x80808080u) == 0)
                {
                    int bytes = (32 - _bitCount) >> 3;
                    ulong bigEndian = (ulong)BinaryPrimitives.ReverseEndianness(raw) << 32;
                    ulong masked = bigEndian & (~0UL << (64 - (bytes << 3)));
                    _bits |= masked >> _bitCount;
                    _position += bytes;
                    _bitCount += bytes << 3;
                    return;
                }
            }

            do
            {
                uint next = _noMoreBits ? 0u : Get8();
                if (next == 0xFF)
                {
                    int after = Get8();
                    while (after == 0xFF && _position < _data.Length)
                    {
                        after = Get8();
                    }

                    if (after != 0)
                    {
                        _marker = (byte)after;
                        _noMoreBits = true;
                        return;
                    }
                }

                _bits |= (ulong)next << (56 - _bitCount);
                _bitCount += 8;
            }
            while (_bitCount <= 24);
        }

        private int DecodeSymbol(HuffmanTable table)
        {
            if (!table.Defined)
            {
                throw new InvalidDataException("The JPEG uses a Huffman table it never defines.");
            }

            if (_bitCount < 16)
            {
                FillBits();
            }

            int fast = table.Fast[(int)(_bits >> (64 - FastBits))];
            if (fast < 255)
            {
                int size = table.Sizes[fast];
                if (size > _bitCount)
                {
                    throw new InvalidDataException("The JPEG's image data is wrong.");
                }

                _bits <<= size;
                _bitCount -= size;
                return table.Values[fast];
            }

            uint sixteen = (uint)(_bits >> 48);
            int length = FastBits + 1;
            while (sixteen >= table.MaxCode[length])
            {
                length++;
            }

            if (length == 17 || length > _bitCount)
            {
                throw new InvalidDataException("The JPEG's image data is wrong.");
            }

            int symbol = (int)((_bits >> (64 - length)) & ((1UL << length) - 1)) + table.Delta[length];
            if (symbol is < 0 or >= 256)
            {
                throw new InvalidDataException("The JPEG's image data is wrong.");
            }

            _bitCount -= length;
            _bits <<= length;
            return table.Values[symbol];
        }

        // T.81's RECEIVE and EXTEND: count bits as a signed value.
        private int ReceiveExtended(int count)
        {
            if (_bitCount < count)
            {
                FillBits();
            }

            if (_bitCount < count)
            {
                return 0;
            }

            int positive = (int)(_bits >> 63);
            int value = (int)(_bits >> (64 - count));
            _bits <<= count;
            _bitCount -= count;
            return value + (Bias[count] & (positive - 1));
        }

        private int ReceiveBits(int count)
        {
            if (_bitCount < count)
            {
                FillBits();
            }

            if (_bitCount < count)
            {
                return 0;
            }

            int value = (int)(_bits >> (64 - count));
            _bits <<= count;
            _bitCount -= count;
            return value;
        }

        private bool ReceiveBit()
        {
            return ReceiveBits(1) != 0;
        }

        // Scans ---------------------------------------------------------------------------------------

        private void ResetAtRestart()
        {
            _bitCount = 0;
            _bits = 0;
            _noMoreBits = false;
            foreach (Component component in _components)
            {
                component.DCPrediction = 0;
            }

            _marker = NoMarker;
            _untilRestart = _restartInterval != 0 ? _restartInterval : int.MaxValue;
            _endOfBandRun = 0;
        }

        // After each MCU: at the end of a restart interval the next marker must be a restart. False where it
        // isn't, which ends the scan with what it has.
        private bool ContinueAfterMcu()
        {
            if (--_untilRestart > 0)
            {
                return true;
            }

            if (_bitCount < 24)
            {
                FillBits();
            }

            if (_marker is not (>= 0xD0 and <= 0xD7))
            {
                return false;
            }

            ResetAtRestart();
            return true;
        }

        private void ReadScan()
        {
            ResetAtRestart();
            Span<short> block = stackalloc short[64];
            if (_scanComponents == 1)
            {
                // One component: its blocks in rows, as many as its own size needs.
                Component component = _components[_scanOrder[0]];
                int across = (component.Width + 7) >> 3;
                int down = (component.Height + 7) >> 3;
                for (int row = 0; row < down; row++)
                {
                    for (int column = 0; column < across; column++)
                    {
                        if (_progressive)
                        {
                            ReadProgressiveBlock(component, component.BlockCoefficients(column, row));
                        }
                        else
                        {
                            ReadBlock(component, block);
                            int start = component.BlockStart(column, row);
                            InverseTransform(component.Samples, start, component.Stride, block);
                        }

                        if (!ContinueAfterMcu())
                        {
                            return;
                        }
                    }
                }

                return;
            }

            // Several components: MCU by MCU, each component's blocks of it in turn.
            for (int mcuRow = 0; mcuRow < _mcusDown; mcuRow++)
            {
                for (int mcuColumn = 0; mcuColumn < _mcusAcross; mcuColumn++)
                {
                    for (int index = 0; index < _scanComponents; index++)
                    {
                        Component component = _components[_scanOrder[index]];
                        for (int y = 0; y < component.Vertical; y++)
                        {
                            for (int x = 0; x < component.Horizontal; x++)
                            {
                                int column = (mcuColumn * component.Horizontal) + x;
                                int row = (mcuRow * component.Vertical) + y;
                                if (_progressive)
                                {
                                    ReadProgressiveDc(component, component.BlockCoefficients(column, row));
                                }
                                else
                                {
                                    ReadBlock(component, block);
                                    int start = component.BlockStart(column, row);
                                    InverseTransform(component.Samples, start, component.Stride, block);
                                }
                            }
                        }
                    }

                    if (!ContinueAfterMcu())
                    {
                        return;
                    }
                }
            }
        }

        // A sequential block: its DC as a difference from the last, then runs of zeros and AC values, each
        // multiplied back by its quantization step.
        private void ReadBlock(Component component, scoped Span<short> block)
        {
            ushort[] quantization = _quantization[component.QuantizationTable];
            HuffmanTable huffmanAC = _huffmanAC[component.ACTable];
            if (_bitCount < 16)
            {
                FillBits();
            }

            int size = DecodeSymbol(_huffmanDC[component.DCTable]);
            if (size > 15)
            {
                throw new InvalidDataException("The JPEG's image data is wrong.");
            }

            block.Clear();
            int difference = size != 0 ? ReceiveExtended(size) : 0;
            long dc = (long)component.DCPrediction + difference;
            if (dc is < int.MinValue or > int.MaxValue || !FitsShort(dc * quantization[0]))
            {
                throw new InvalidDataException("The JPEG's image data is wrong.");
            }

            component.DCPrediction = (int)dc;
            block[0] = (short)(dc * quantization[0]);

            if (!huffmanAC.Defined)
            {
                throw new InvalidDataException("The JPEG uses a Huffman table it never defines.");
            }

            int position = 1;
            do
            {
                if (_bitCount < 16)
                {
                    FillBits();
                }

                int fast = huffmanAC.FastAc[(int)(_bits >> (64 - FastBits))];
                if (fast != 0)
                {
                    position += (fast >> 4) & 15;
                    int length = fast & 15;
                    if (length > _bitCount)
                    {
                        throw new InvalidDataException("The JPEG's image data is wrong.");
                    }

                    _bits <<= length;
                    _bitCount -= length;
                    int place = Dezigzag[position++];
                    block[place] = (short)((fast >> 8) * quantization[place]);
                    continue;
                }

                int runAndSize = DecodeSymbol(huffmanAC);
                int magnitudeBits = runAndSize & 15;
                int run = runAndSize >> 4;
                if (magnitudeBits == 0)
                {
                    if (runAndSize != 0xF0)
                    {
                        break;
                    }

                    position += 16;
                }
                else
                {
                    position += run;
                    int place = Dezigzag[position++];
                    block[place] = (short)(ReceiveExtended(magnitudeBits) * quantization[place]);
                }
            }
            while (position < 64);
        }

        private static bool FitsShort(long value)
        {
            return value is >= short.MinValue and <= short.MaxValue;
        }

        private void ReadProgressiveBlock(Component component, scoped Span<short> coefficients)
        {
            if (_spectralStart == 0)
            {
                ReadProgressiveDc(component, coefficients);
            }
            else
            {
                ReadProgressiveAc(_huffmanAC[component.ACTable], coefficients);
            }
        }

        // A progressive DC scan: the first gives the value less its low bits, each later one a bit more.
        private void ReadProgressiveDc(Component component, scoped Span<short> coefficients)
        {
            if (_spectralEnd != 0)
            {
                throw new InvalidDataException("The JPEG has a scan of DC and AC together, which progressive has not.");
            }

            if (_bitCount < 16)
            {
                FillBits();
            }

            if (_approximationHigh != 0)
            {
                if (ReceiveBit())
                {
                    coefficients[0] += (short)(1 << _approximationLow);
                }

                return;
            }

            coefficients.Clear();
            int size = DecodeSymbol(_huffmanDC[component.DCTable]);
            if (size > 15)
            {
                throw new InvalidDataException("The JPEG's image data is wrong.");
            }

            int difference = size != 0 ? ReceiveExtended(size) : 0;
            long dc = (long)component.DCPrediction + difference;
            if (dc is < int.MinValue or > int.MaxValue || !FitsShort(dc * (1 << _approximationLow)))
            {
                throw new InvalidDataException("The JPEG's image data is wrong.");
            }

            component.DCPrediction = (int)dc;
            coefficients[0] = (short)(dc * (1 << _approximationLow));
        }

        // A progressive AC scan over a band of coefficients (T.81 annex G).
        private void ReadProgressiveAc(HuffmanTable table, scoped Span<short> coefficients)
        {
            if (_approximationHigh == 0)
            {
                // The first scan of the band: values less their low bits, and runs of blocks with nothing in it.
                if (_endOfBandRun != 0)
                {
                    _endOfBandRun--;
                    return;
                }

                if (!table.Defined)
                {
                    throw new InvalidDataException("The JPEG uses a Huffman table it never defines.");
                }

                int position = _spectralStart;
                do
                {
                    if (_bitCount < 16)
                    {
                        FillBits();
                    }

                    int fast = table.FastAc[(int)(_bits >> (64 - FastBits))];
                    if (fast != 0)
                    {
                        position += (fast >> 4) & 15;
                        int length = fast & 15;
                        if (length > _bitCount)
                        {
                            throw new InvalidDataException("The JPEG's image data is wrong.");
                        }

                        _bits <<= length;
                        _bitCount -= length;
                        coefficients[Dezigzag[position++]] = (short)((fast >> 8) * (1 << _approximationLow));
                        continue;
                    }

                    int runAndSize = DecodeSymbol(table);
                    int magnitudeBits = runAndSize & 15;
                    int run = runAndSize >> 4;
                    if (magnitudeBits == 0)
                    {
                        if (run < 15)
                        {
                            _endOfBandRun = 1 << run;
                            if (run != 0)
                            {
                                _endOfBandRun += ReceiveBits(run);
                            }

                            _endOfBandRun--;
                            break;
                        }

                        position += 16;
                    }
                    else
                    {
                        position += run;
                        int value = ReceiveExtended(magnitudeBits) * (1 << _approximationLow);
                        coefficients[Dezigzag[position++]] = (short)value;
                    }
                }
                while (position <= _spectralEnd);

                return;
            }

            // A refinement: one more bit for each value already there, and new values of one bit among them.
            short bit = (short)(1 << _approximationLow);
            if (_endOfBandRun != 0)
            {
                _endOfBandRun--;
                for (int position = _spectralStart; position <= _spectralEnd; position++)
                {
                    Refine(ref coefficients[Dezigzag[position]], bit);
                }

                return;
            }

            int at = _spectralStart;
            do
            {
                int runAndSize = DecodeSymbol(table);
                int magnitudeBits = runAndSize & 15;
                int run = runAndSize >> 4;
                int newValue = 0;
                if (magnitudeBits == 0)
                {
                    if (run < 15)
                    {
                        _endOfBandRun = (1 << run) - 1;
                        if (run != 0)
                        {
                            _endOfBandRun += ReceiveBits(run);
                        }

                        // To the end of the band, refining what is there.
                        run = 64;
                    }
                }
                else
                {
                    if (magnitudeBits != 1)
                    {
                        throw new InvalidDataException("The JPEG's image data is wrong.");
                    }

                    newValue = ReceiveBit() ? bit : -bit;
                }

                while (at <= _spectralEnd)
                {
                    ref short coefficient = ref coefficients[Dezigzag[at++]];
                    if (coefficient != 0)
                    {
                        Refine(ref coefficient, bit);
                    }
                    else
                    {
                        if (run == 0)
                        {
                            coefficient = (short)newValue;
                            break;
                        }

                        run--;
                    }
                }
            }
            while (at <= _spectralEnd);
        }

        // One more bit of a value that is already not zero: away from zero if the bit is set.
        private void Refine(scoped ref short coefficient, short bit)
        {
            if (coefficient == 0 || !ReceiveBit() || (coefficient & bit) != 0)
            {
                return;
            }

            coefficient = (short)(coefficient > 0 ? coefficient + bit : coefficient - bit);
        }

        private readonly void FinishProgressive()
        {
            Span<short> block = stackalloc short[64];
            for (int index = 0; index < _componentCount; index++)
            {
                Component component = _components[index];
                ushort[] quantization = _quantization[component.QuantizationTable];
                int across = (component.Width + 7) >> 3;
                int down = (component.Height + 7) >> 3;
                for (int row = 0; row < down; row++)
                {
                    for (int column = 0; column < across; column++)
                    {
                        ReadOnlySpan<short> coefficients = component.BlockCoefficients(column, row);
                        for (int place = 0; place < 64; place++)
                        {
                            block[place] = (short)(coefficients[place] * quantization[place]);
                        }

                        int start = component.BlockStart(column, row);
                        InverseTransform(component.Samples, start, component.Stride, block);
                    }
                }
            }
        }

        // Pixels --------------------------------------------------------------------------------------

        private readonly DecodedImage Output()
        {
            byte[] rgba = _rgba;
            bool rgb = _componentCount == 3 && (_rgbIds == 3 || (_adobeTransform == 0 && !_jfif));
            Span<Upsampler> upsamplers = [default, default, default, default];
            int lineStride = _width + 3;
            byte[] rentedLines = Scratch.Rent<byte>(_componentCount * lineStride);
            try
            {
                rentedLines.AsSpan(0, _componentCount * lineStride).Clear();
                for (int index = 0; index < _componentCount; index++)
                {
                    Component component = _components[index];
                    int across = _maxHorizontal / component.Horizontal;
                    upsamplers[index] = new Upsampler
                    {
                        Across = across,
                        Down = _maxVertical / component.Vertical,
                        Step = (_maxVertical / component.Vertical) >> 1,
                        Width = (_width + across - 1) / across,
                        Line0 = component.Start,
                        Line1 = component.Start,
                    };
                }

                bool moved = !_planesInPixels;

                Span<int> starts = stackalloc int[4];
                Span<bool> inLine = stackalloc bool[4];
                for (int y = 0; y < _height; y++)
                {
                    if (!moved)
                    {
                        moved = MoveSamplesAhead(upsamplers, (y + 1) * _width * 4);
                    }

                    for (int index = 0; index < _componentCount; index++)
                    {
                        Component component = _components[index];
                        ref Upsampler upsampler = ref upsamplers[index];
                        bool lower = upsampler.Step >= upsampler.Down >> 1;
                        int near = lower ? upsampler.Line1 : upsampler.Line0;
                        int far = lower ? upsampler.Line0 : upsampler.Line1;
                        inLine[index] = Upsample(
                            component.Samples, near, far, rentedLines.AsSpan(index * lineStride, lineStride),
                            upsampler.Width, upsampler.Across, upsampler.Down);
                        starts[index] = near;
                        if (++upsampler.Step >= upsampler.Down)
                        {
                            upsampler.Step = 0;
                            upsampler.Line0 = upsampler.Line1;
                            if (++upsampler.Row < component.Height)
                            {
                                upsampler.Line1 += component.Stride;
                            }
                        }
                    }

                    Span<byte> row = rgba.AsSpan(y * _width * 4, _width * 4);
                    ReadOnlySpan<byte> first = Line(0, rentedLines, lineStride, inLine, starts);
                    if (_componentCount == 1)
                    {
                        for (int x = 0; x < _width; x++)
                        {
                            row[x * 4] = first[x];
                            row[(x * 4) + 1] = first[x];
                            row[(x * 4) + 2] = first[x];
                            row[(x * 4) + 3] = 255;
                        }

                        continue;
                    }

                    ReadOnlySpan<byte> second = Line(1, rentedLines, lineStride, inLine, starts);
                    ReadOnlySpan<byte> third = Line(2, rentedLines, lineStride, inLine, starts);
                    if (rgb)
                    {
                        for (int x = 0; x < _width; x++)
                        {
                            row[x * 4] = first[x];
                            row[(x * 4) + 1] = second[x];
                            row[(x * 4) + 2] = third[x];
                            row[(x * 4) + 3] = 255;
                        }

                        continue;
                    }

                    if (_componentCount == 4 && _adobeTransform == 0)
                    {
                        // CMYK as Adobe stores it, inverted: each colour scaled by the black.
                        ReadOnlySpan<byte> black = Line(3, rentedLines, lineStride, inLine, starts);
                        for (int x = 0; x < _width; x++)
                        {
                            row[x * 4] = Scale(first[x], black[x]);
                            row[(x * 4) + 1] = Scale(second[x], black[x]);
                            row[(x * 4) + 2] = Scale(third[x], black[x]);
                            row[(x * 4) + 3] = 255;
                        }

                        continue;
                    }

                    YCbCrToRgb(row, first, second, third, _width);
                    if (_componentCount == 4 && _adobeTransform == 2)
                    {
                        // YCCK: the colour is CMY once converted, to be inverted and scaled by the black.
                        ReadOnlySpan<byte> black = Line(3, rentedLines, lineStride, inLine, starts);
                        for (int x = 0; x < _width; x++)
                        {
                            row[x * 4] = Scale((byte)(255 - row[x * 4]), black[x]);
                            row[(x * 4) + 1] = Scale((byte)(255 - row[(x * 4) + 1]), black[x]);
                            row[(x * 4) + 2] = Scale((byte)(255 - row[(x * 4) + 2]), black[x]);
                        }
                    }
                }

                return new DecodedImage(_width, _height, rgba);
            }
            finally
            {
                Scratch.Return(rentedLines);
            }
        }

        // Whether the samples still to be read had to move: when the image's row about to be written, ending at
        // writtenTo, would reach the first of them. They go to their own array, which the planes then read from.
        private readonly bool MoveSamplesAhead(Span<Upsampler> upsamplers, int writtenTo)
        {
            int firstNeeded = int.MaxValue;
            for (int index = 0; index < _componentCount; index++)
            {
                firstNeeded = Math.Min(firstNeeded, Math.Min(upsamplers[index].Line0, upsamplers[index].Line1));
            }

            if (writtenTo <= firstNeeded)
            {
                return false;
            }

            byte[] ahead = _rgba.AsSpan(firstNeeded).ToArray();
            for (int index = 0; index < _componentCount; index++)
            {
                _components[index].Samples = ahead;
                upsamplers[index].Line0 -= firstNeeded;
                upsamplers[index].Line1 -= firstNeeded;
            }

            return true;
        }

        // A component's row at full size: the line it was upsampled into, or its own samples where it needed none.
        private readonly ReadOnlySpan<byte> Line(
            int index, byte[] rentedLines, int lineStride, ReadOnlySpan<bool> inLine, ReadOnlySpan<int> starts)
        {
            return inLine[index]
                ? rentedLines.AsSpan(index * lineStride, lineStride)
                : _components[index].Samples.AsSpan(starts[index]);
        }
    }

    // Where a component's upsampling stands: its factors, the two rows it is between, and how far through them.
    private struct Upsampler
    {
        public int Across;
        public int Down;
        public int Step;
        public int Width;
        public int Row;
        public int Line0;
        public int Line1;
    }

    // One row of a component brought to the image's width, from the row nearer the output row and the one
    // farther. False when the row needs nothing done and is used as it is.
    private static bool Upsample(byte[] samples, int near, int far, Span<byte> line, int width, int across, int down)
    {
        ReadOnlySpan<byte> nearRow = samples.AsSpan(near);
        ReadOnlySpan<byte> farRow = samples.AsSpan(far);
        if (across == 1 && down == 1)
        {
            return false;
        }

        if (across == 1 && down == 2)
        {
            for (int index = 0; index < width; index++)
            {
                line[index] = (byte)(((3 * nearRow[index]) + farRow[index] + 2) >> 2);
            }

            return true;
        }

        if (across == 2 && down == 1)
        {
            if (width == 1)
            {
                line[0] = nearRow[0];
                line[1] = nearRow[0];
                return true;
            }

            line[0] = nearRow[0];
            line[1] = (byte)(((nearRow[0] * 3) + nearRow[1] + 2) >> 2);
            for (int index = 1; index < width - 1; index++)
            {
                int centre = (3 * nearRow[index]) + 2;
                line[index * 2] = (byte)((centre + nearRow[index - 1]) >> 2);
                line[(index * 2) + 1] = (byte)((centre + nearRow[index + 1]) >> 2);
            }

            line[(width - 1) * 2] = (byte)(((nearRow[width - 2] * 3) + nearRow[width - 1] + 2) >> 2);
            line[((width - 1) * 2) + 1] = nearRow[width - 1];
            return true;
        }

        if (across == 2 && down == 2)
        {
            if (width == 1)
            {
                byte only = (byte)(((3 * nearRow[0]) + farRow[0] + 2) >> 2);
                line[0] = only;
                line[1] = only;
                return true;
            }

            int current = (3 * nearRow[0]) + farRow[0];
            line[0] = (byte)((current + 2) >> 2);
            for (int index = 1; index < width; index++)
            {
                int previous = current;
                current = (3 * nearRow[index]) + farRow[index];
                line[(index * 2) - 1] = (byte)(((3 * previous) + current + 8) >> 4);
                line[index * 2] = (byte)(((3 * current) + previous + 8) >> 4);
            }

            line[(width * 2) - 1] = (byte)((current + 2) >> 2);
            return true;
        }

        // Any other ratio: each sample repeated.
        for (int index = 0; index < width; index++)
        {
            line.Slice(index * across, across).Fill(nearRow[index]);
        }

        return true;
    }

    // x * y / 255, rounded.
    private static byte Scale(byte value, byte by)
    {
        uint product = ((uint)value * by) + 128;
        return (byte)((product + (product >> 8)) >> 8);
    }

    // JFIF's YCbCr to RGB in 20-bit fixed point, as stb_image has it.
    private static void YCbCrToRgb(
        Span<byte> rgba, ReadOnlySpan<byte> luma, ReadOnlySpan<byte> blueDifference, ReadOnlySpan<byte> redDifference,
        int count)
    {
        int index = 0;
        if (Sse2.IsSupported && count >= 8)
        {
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<short> bias128 = Vector128.Create((short)128);
            Vector128<int> round11 = Vector128.Create(1 << 11);
            Vector128<int> maskLowByte = Vector128.Create(~0xFF);
            Vector128<short> coeffRed = Vector128.Create(4096, 5743, 4096, 5743, 4096, 5743, 4096, 5743);
            Vector128<short> coeffBlue = Vector128.Create(4096, 7258, 4096, 7258, 4096, 7258, 4096, 7258);
            Vector128<short> coeffGreenCr = Vector128.Create(4096, -2925, 4096, -2925, 4096, -2925, 4096, -2925);
            Vector128<short> coeffGreenCb = Vector128.Create(0, -1410, 0, -1410, 0, -1410, 0, -1410);
            Vector128<byte> opaque = Vector128.Create((byte)255);

            // Eight pixels a step: eight bytes of each plane in, two vectors of RGBA out.
            int groups = count / 8;
            ReadOnlySpan<ulong> lumaGroups = MemoryMarshal.Cast<byte, ulong>(luma[..count])[..groups];
            ReadOnlySpan<ulong> blueGroups = MemoryMarshal.Cast<byte, ulong>(blueDifference[..count]);
            ReadOnlySpan<ulong> redGroups = MemoryMarshal.Cast<byte, ulong>(redDifference[..count]);
            Span<Vector128<byte>> outVectors = MemoryMarshal.Cast<byte, Vector128<byte>>(rgba[..(count * 4)]);
            for (int group = 0; group < lumaGroups.Length; group++)
            {
                Vector128<short> y16 = Sse2.UnpackLow(
                    Vector128.CreateScalar(lumaGroups[group]).AsByte(), zero).AsInt16();
                Vector128<short> cb16 = Sse2.Subtract(
                    Sse2.UnpackLow(Vector128.CreateScalar(blueGroups[group]).AsByte(), zero).AsInt16(), bias128);
                Vector128<short> cr16 = Sse2.Subtract(
                    Sse2.UnpackLow(Vector128.CreateScalar(redGroups[group]).AsByte(), zero).AsInt16(), bias128);

                Vector128<short> yCrLo = Sse2.UnpackLow(y16, cr16);
                Vector128<short> yCrHi = Sse2.UnpackHigh(y16, cr16);
                Vector128<short> yCbLo = Sse2.UnpackLow(y16, cb16);
                Vector128<short> yCbHi = Sse2.UnpackHigh(y16, cb16);

                Vector128<int> rLo = Sse2.ShiftRightArithmetic(
                    Sse2.Add(Sse2.MultiplyAddAdjacent(yCrLo, coeffRed), round11), 12);
                Vector128<int> rHi = Sse2.ShiftRightArithmetic(
                    Sse2.Add(Sse2.MultiplyAddAdjacent(yCrHi, coeffRed), round11), 12);

                Vector128<int> bLo = Sse2.ShiftRightArithmetic(
                    Sse2.Add(Sse2.MultiplyAddAdjacent(yCbLo, coeffBlue), round11), 12);
                Vector128<int> bHi = Sse2.ShiftRightArithmetic(
                    Sse2.Add(Sse2.MultiplyAddAdjacent(yCbHi, coeffBlue), round11), 12);

                Vector128<int> gLo = Sse2.ShiftRightArithmetic(
                    Sse2.Add(
                        Sse2.Add(Sse2.MultiplyAddAdjacent(yCrLo, coeffGreenCr), round11),
                        Sse2.And(Sse2.MultiplyAddAdjacent(yCbLo, coeffGreenCb), maskLowByte)),
                    12);
                Vector128<int> gHi = Sse2.ShiftRightArithmetic(
                    Sse2.Add(
                        Sse2.Add(Sse2.MultiplyAddAdjacent(yCrHi, coeffGreenCr), round11),
                        Sse2.And(Sse2.MultiplyAddAdjacent(yCbHi, coeffGreenCb), maskLowByte)),
                    12);

                Vector128<short> zeroShort = Vector128<short>.Zero;
                Vector128<byte> r8 = Sse2.PackUnsignedSaturate(Sse2.PackSignedSaturate(rLo, rHi), zeroShort);
                Vector128<byte> g8 = Sse2.PackUnsignedSaturate(Sse2.PackSignedSaturate(gLo, gHi), zeroShort);
                Vector128<byte> b8 = Sse2.PackUnsignedSaturate(Sse2.PackSignedSaturate(bLo, bHi), zeroShort);

                Vector128<byte> rg = Sse2.UnpackLow(r8, g8);
                Vector128<byte> ba = Sse2.UnpackLow(b8, opaque);
                Vector128<byte> rgba0 = Sse2.UnpackLow(rg.AsInt16(), ba.AsInt16()).AsByte();
                Vector128<byte> rgba1 = Sse2.UnpackHigh(rg.AsInt16(), ba.AsInt16()).AsByte();
                outVectors[group * 2] = rgba0;
                outVectors[(group * 2) + 1] = rgba1;
            }

            index = groups * 8;
        }

        const int RedFromCr = 5743 << 8;
        const int GreenFromCr = 2925 << 8;
        const int GreenFromCb = 1410 << 8;
        const int BlueFromCb = 7258 << 8;
        for (; index < count; index++)
        {
            int y = (luma[index] << 20) + (1 << 19);
            int cr = redDifference[index] - 128;
            int cb = blueDifference[index] - 128;
            int red = (y + (cr * RedFromCr)) >> 20;
            int green = (y + (cr * -GreenFromCr) + (int)((uint)(cb * -GreenFromCb) & 0xFFFF0000)) >> 20;
            int blue = (y + (cb * BlueFromCb)) >> 20;
            rgba[index * 4] = (byte)Math.Clamp(red, 0, 255);
            rgba[(index * 4) + 1] = (byte)Math.Clamp(green, 0, 255);
            rgba[(index * 4) + 2] = (byte)Math.Clamp(blue, 0, 255);
            rgba[(index * 4) + 3] = 255;
        }
    }

    // The 8 x 8 inverse cosine transform in 12-bit fixed point, columns then rows (after libjpeg's slow integer
    // one), level-shifted and clamped into bytes.
    private static void InverseTransform(byte[] samples, int offset, int stride, ReadOnlySpan<short> block)
    {
        if (Sse2.IsSupported)
        {
            InverseTransformSse2(samples, offset, stride, block);
            return;
        }

        Span<int> columns = stackalloc int[64];
        for (int column = 0; column < 8; column++)
        {
            bool onlyDc = block[column + 8] == 0 && block[column + 16] == 0 && block[column + 24] == 0
                && block[column + 32] == 0 && block[column + 40] == 0 && block[column + 48] == 0
                && block[column + 56] == 0;
            if (onlyDc)
            {
                int dc = block[column] * 4;
                for (int row = 0; row < 8; row++)
                {
                    columns[column + (row * 8)] = dc;
                }

                continue;
            }

            Transform1D(
                block[column], block[column + 8], block[column + 16], block[column + 24], block[column + 32],
                block[column + 40], block[column + 48], block[column + 56], out Halves halves);

            // The constants scaled everything up by 4,096; down again, keeping two bits more.
            const int Round = 512;
            columns[column] = (halves.Even0 + Round + halves.Odd3) >> 10;
            columns[column + 56] = (halves.Even0 + Round - halves.Odd3) >> 10;
            columns[column + 8] = (halves.Even1 + Round + halves.Odd2) >> 10;
            columns[column + 48] = (halves.Even1 + Round - halves.Odd2) >> 10;
            columns[column + 16] = (halves.Even2 + Round + halves.Odd1) >> 10;
            columns[column + 40] = (halves.Even2 + Round - halves.Odd1) >> 10;
            columns[column + 24] = (halves.Even3 + Round + halves.Odd0) >> 10;
            columns[column + 32] = (halves.Even3 + Round - halves.Odd0) >> 10;
        }

        for (int row = 0; row < 8; row++)
        {
            ReadOnlySpan<int> input = columns.Slice(row * 8, 8);
            Transform1D(
                input[0], input[1], input[2], input[3], input[4], input[5], input[6], input[7], out Halves halves);

            // 17 bits to take off, rounded, and 128 added to bring -128..127 to 0..255.
            const int Round = 65536 + (128 << 17);
            Span<byte> output = samples.AsSpan(offset + (row * stride), 8);
            output[0] = Clamp((halves.Even0 + Round + halves.Odd3) >> 17);
            output[7] = Clamp((halves.Even0 + Round - halves.Odd3) >> 17);
            output[1] = Clamp((halves.Even1 + Round + halves.Odd2) >> 17);
            output[6] = Clamp((halves.Even1 + Round - halves.Odd2) >> 17);
            output[2] = Clamp((halves.Even2 + Round + halves.Odd1) >> 17);
            output[5] = Clamp((halves.Even2 + Round - halves.Odd1) >> 17);
            output[3] = Clamp((halves.Even3 + Round + halves.Odd0) >> 17);
            output[4] = Clamp((halves.Even3 + Round - halves.Odd0) >> 17);
        }
    }

    private static void InverseTransformSse2(byte[] samples, int offset, int stride, ReadOnlySpan<short> block)
    {
        // The block's eight rows of eight; the last read first, so one check covers the rest.
        ReadOnlySpan<Vector128<short>> rows = MemoryMarshal.Cast<short, Vector128<short>>(block);
        Vector128<short> r7 = rows[7];
        Vector128<short> r0 = rows[0];
        Vector128<short> r1 = rows[1];
        Vector128<short> r2 = rows[2];
        Vector128<short> r3 = rows[3];
        Vector128<short> r4 = rows[4];
        Vector128<short> r5 = rows[5];
        Vector128<short> r6 = rows[6];

        // Column pass: 12-bit fixed point >> 10 with rounding 512.
        Transform8(
            r0, r1, r2, r3, r4, r5, r6, r7, Vector128.Create(512), rowPass: false,
            out Vector128<short> c0, out Vector128<short> c1, out Vector128<short> c2, out Vector128<short> c3,
            out Vector128<short> c4, out Vector128<short> c5, out Vector128<short> c6, out Vector128<short> c7);

        Transpose8x8(ref c0, ref c1, ref c2, ref c3, ref c4, ref c5, ref c6, ref c7);

        // Row pass: 17-bit shift with rounding + 128 level shift.
        Transform8(
            c0, c1, c2, c3, c4, c5, c6, c7, Vector128.Create(65536 + (128 << 17)), rowPass: true,
            out Vector128<short> p0, out Vector128<short> p1, out Vector128<short> p2, out Vector128<short> p3,
            out Vector128<short> p4, out Vector128<short> p5, out Vector128<short> p6, out Vector128<short> p7);

        Transpose8x8(ref p0, ref p1, ref p2, ref p3, ref p4, ref p5, ref p6, ref p7);

        Vector128<ulong> row01 = Sse2.PackUnsignedSaturate(p0, p1).AsUInt64();
        Vector128<ulong> row23 = Sse2.PackUnsignedSaturate(p2, p3).AsUInt64();
        Vector128<ulong> row45 = Sse2.PackUnsignedSaturate(p4, p5).AsUInt64();
        Vector128<ulong> row67 = Sse2.PackUnsignedSaturate(p6, p7).AsUInt64();

        // Eight rows of eight bytes, a stride apart.
        Span<byte> output = samples.AsSpan(offset, (stride * 7) + 8);
        BinaryPrimitives.WriteUInt64LittleEndian(output, row01.GetElement(0));
        BinaryPrimitives.WriteUInt64LittleEndian(output[stride..], row01.GetElement(1));
        BinaryPrimitives.WriteUInt64LittleEndian(output[(stride * 2)..], row23.GetElement(0));
        BinaryPrimitives.WriteUInt64LittleEndian(output[(stride * 3)..], row23.GetElement(1));
        BinaryPrimitives.WriteUInt64LittleEndian(output[(stride * 4)..], row45.GetElement(0));
        BinaryPrimitives.WriteUInt64LittleEndian(output[(stride * 5)..], row45.GetElement(1));
        BinaryPrimitives.WriteUInt64LittleEndian(output[(stride * 6)..], row67.GetElement(0));
        BinaryPrimitives.WriteUInt64LittleEndian(output[(stride * 7)..], row67.GetElement(1));
    }

    private static void Transform8(
        Vector128<short> s0, Vector128<short> s1, Vector128<short> s2, Vector128<short> s3,
        Vector128<short> s4, Vector128<short> s5, Vector128<short> s6, Vector128<short> s7,
        Vector128<int> round, bool rowPass,
        out Vector128<short> o0, out Vector128<short> o1, out Vector128<short> o2, out Vector128<short> o3,
        out Vector128<short> o4, out Vector128<short> o5, out Vector128<short> o6, out Vector128<short> o7)
    {
        Transform4(
            Sse2.UnpackLow(s0, s4), Sse2.UnpackLow(s2, s6), Sse2.UnpackLow(s1, s3), Sse2.UnpackLow(s5, s7),
            round, rowPass,
            out Vector128<int> l0, out Vector128<int> l1, out Vector128<int> l2, out Vector128<int> l3,
            out Vector128<int> l4, out Vector128<int> l5, out Vector128<int> l6, out Vector128<int> l7);
        Transform4(
            Sse2.UnpackHigh(s0, s4), Sse2.UnpackHigh(s2, s6), Sse2.UnpackHigh(s1, s3), Sse2.UnpackHigh(s5, s7),
            round, rowPass,
            out Vector128<int> h0, out Vector128<int> h1, out Vector128<int> h2, out Vector128<int> h3,
            out Vector128<int> h4, out Vector128<int> h5, out Vector128<int> h6, out Vector128<int> h7);

        o0 = Sse2.PackSignedSaturate(l0, h0);
        o1 = Sse2.PackSignedSaturate(l1, h1);
        o2 = Sse2.PackSignedSaturate(l2, h2);
        o3 = Sse2.PackSignedSaturate(l3, h3);
        o4 = Sse2.PackSignedSaturate(l4, h4);
        o5 = Sse2.PackSignedSaturate(l5, h5);
        o6 = Sse2.PackSignedSaturate(l6, h6);
        o7 = Sse2.PackSignedSaturate(l7, h7);
    }

    private static void Transform4(
        Vector128<short> s04, Vector128<short> s26, Vector128<short> s13, Vector128<short> s57,
        Vector128<int> round, bool rowPass,
        out Vector128<int> o0, out Vector128<int> o1, out Vector128<int> o2, out Vector128<int> o3,
        out Vector128<int> o4, out Vector128<int> o5, out Vector128<int> o6, out Vector128<int> o7)
    {
        Vector128<short> cSum = Vector128.Create(4096, 4096, 4096, 4096, 4096, 4096, 4096, 4096);
        Vector128<short> cDiff = Vector128.Create(4096, -4096, 4096, -4096, 4096, -4096, 4096, -4096);
        Vector128<short> cEven2 = Vector128.Create(2217, -5350, 2217, -5350, 2217, -5350, 2217, -5350);
        Vector128<short> cEven3 = Vector128.Create(5352, 2217, 5352, 2217, 5352, 2217, 5352, 2217);

        Vector128<int> sum = Sse2.Add(Sse2.MultiplyAddAdjacent(s04, cSum), round);
        Vector128<int> diff = Sse2.Add(Sse2.MultiplyAddAdjacent(s04, cDiff), round);
        Vector128<int> even2 = Sse2.MultiplyAddAdjacent(s26, cEven2);
        Vector128<int> even3 = Sse2.MultiplyAddAdjacent(s26, cEven3);

        Vector128<int> e0 = Sse2.Add(sum, even3);
        Vector128<int> e3 = Sse2.Subtract(sum, even3);
        Vector128<int> e1 = Sse2.Add(diff, even2);
        Vector128<int> e2 = Sse2.Subtract(diff, even2);

        Vector128<short> cOdd3A = Vector128.Create(5683, 4816, 5683, 4816, 5683, 4816, 5683, 4816);
        Vector128<short> cOdd3B = Vector128.Create(3219, 1131, 3219, 1131, 3219, 1131, 3219, 1131);
        Vector128<short> cOdd2A = Vector128.Create(4816, -1129, 4816, -1129, 4816, -1129, 4816, -1129);
        Vector128<short> cOdd2B = Vector128.Create(-5681, -3218, -5681, -3218, -5681, -3218, -5681, -3218);
        Vector128<short> cOdd1A = Vector128.Create(3219, -5681, 3219, -5681, 3219, -5681, 3219, -5681);
        Vector128<short> cOdd1B = Vector128.Create(1132, 4816, 1132, 4816, 1132, 4816, 1132, 4816);
        Vector128<short> cOdd0A = Vector128.Create(1131, -3218, 1131, -3218, 1131, -3218, 1131, -3218);
        Vector128<short> cOdd0B = Vector128.Create(4816, -5680, 4816, -5680, 4816, -5680, 4816, -5680);

        Vector128<int> odd3 = Sse2.Add(Sse2.MultiplyAddAdjacent(s13, cOdd3A), Sse2.MultiplyAddAdjacent(s57, cOdd3B));
        Vector128<int> odd2 = Sse2.Add(Sse2.MultiplyAddAdjacent(s13, cOdd2A), Sse2.MultiplyAddAdjacent(s57, cOdd2B));
        Vector128<int> odd1 = Sse2.Add(Sse2.MultiplyAddAdjacent(s13, cOdd1A), Sse2.MultiplyAddAdjacent(s57, cOdd1B));
        Vector128<int> odd0 = Sse2.Add(Sse2.MultiplyAddAdjacent(s13, cOdd0A), Sse2.MultiplyAddAdjacent(s57, cOdd0B));

        if (rowPass)
        {
            o0 = Sse2.ShiftRightArithmetic(Sse2.Add(e0, odd3), 17);
            o7 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e0, odd3), 17);
            o1 = Sse2.ShiftRightArithmetic(Sse2.Add(e1, odd2), 17);
            o6 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e1, odd2), 17);
            o2 = Sse2.ShiftRightArithmetic(Sse2.Add(e2, odd1), 17);
            o5 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e2, odd1), 17);
            o3 = Sse2.ShiftRightArithmetic(Sse2.Add(e3, odd0), 17);
            o4 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e3, odd0), 17);
        }
        else
        {
            o0 = Sse2.ShiftRightArithmetic(Sse2.Add(e0, odd3), 10);
            o7 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e0, odd3), 10);
            o1 = Sse2.ShiftRightArithmetic(Sse2.Add(e1, odd2), 10);
            o6 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e1, odd2), 10);
            o2 = Sse2.ShiftRightArithmetic(Sse2.Add(e2, odd1), 10);
            o5 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e2, odd1), 10);
            o3 = Sse2.ShiftRightArithmetic(Sse2.Add(e3, odd0), 10);
            o4 = Sse2.ShiftRightArithmetic(Sse2.Subtract(e3, odd0), 10);
        }
    }

    private static void Transpose8x8(
        ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, ref Vector128<short> r3,
        ref Vector128<short> r4, ref Vector128<short> r5, ref Vector128<short> r6, ref Vector128<short> r7)
    {
        Vector128<int> a0 = Sse2.UnpackLow(r0, r1).AsInt32();
        Vector128<int> a1 = Sse2.UnpackHigh(r0, r1).AsInt32();
        Vector128<int> a2 = Sse2.UnpackLow(r2, r3).AsInt32();
        Vector128<int> a3 = Sse2.UnpackHigh(r2, r3).AsInt32();
        Vector128<int> a4 = Sse2.UnpackLow(r4, r5).AsInt32();
        Vector128<int> a5 = Sse2.UnpackHigh(r4, r5).AsInt32();
        Vector128<int> a6 = Sse2.UnpackLow(r6, r7).AsInt32();
        Vector128<int> a7 = Sse2.UnpackHigh(r6, r7).AsInt32();

        Vector128<long> b0 = Sse2.UnpackLow(a0, a2).AsInt64();
        Vector128<long> b1 = Sse2.UnpackHigh(a0, a2).AsInt64();
        Vector128<long> b2 = Sse2.UnpackLow(a1, a3).AsInt64();
        Vector128<long> b3 = Sse2.UnpackHigh(a1, a3).AsInt64();
        Vector128<long> b4 = Sse2.UnpackLow(a4, a6).AsInt64();
        Vector128<long> b5 = Sse2.UnpackHigh(a4, a6).AsInt64();
        Vector128<long> b6 = Sse2.UnpackLow(a5, a7).AsInt64();
        Vector128<long> b7 = Sse2.UnpackHigh(a5, a7).AsInt64();

        r0 = Sse2.UnpackLow(b0, b4).AsInt16();
        r1 = Sse2.UnpackHigh(b0, b4).AsInt16();
        r2 = Sse2.UnpackLow(b1, b5).AsInt16();
        r3 = Sse2.UnpackHigh(b1, b5).AsInt16();
        r4 = Sse2.UnpackLow(b2, b6).AsInt16();
        r5 = Sse2.UnpackHigh(b2, b6).AsInt16();
        r6 = Sse2.UnpackLow(b3, b7).AsInt16();
        r7 = Sse2.UnpackHigh(b3, b7).AsInt16();
    }

    private static byte Clamp(int value)
    {
        return (byte)Math.Clamp(value, 0, 255);
    }

    // What one pass of the transform leaves: four sums from the even inputs and four from the odd, which the
    // caller adds and subtracts into its eight outputs.
    private struct Halves
    {
        public int Even0;
        public int Even1;
        public int Even2;
        public int Even3;
        public int Odd0;
        public int Odd1;
        public int Odd2;
        public int Odd3;
    }

    // The constants are the cosines' products times 4,096, rounded.
    private static void Transform1D(
        int s0, int s1, int s2, int s3, int s4, int s5, int s6, int s7, out Halves halves)
    {
        int part1 = (s2 + s6) * 2217;
        int even2 = part1 + (s6 * -7567);
        int even3 = part1 + (s2 * 3135);
        int sum = (s0 + s4) * 4096;
        int difference = (s0 - s4) * 4096;
        halves.Even0 = sum + even3;
        halves.Even3 = sum - even3;
        halves.Even1 = difference + even2;
        halves.Even2 = difference - even2;

        int odd0 = s7;
        int odd1 = s5;
        int odd2 = s3;
        int odd3 = s1;
        int part3 = odd0 + odd2;
        int part4 = odd1 + odd3;
        part1 = odd0 + odd3;
        int part2 = odd1 + odd2;
        int part5 = (part3 + part4) * 4816;
        odd0 *= 1223;
        odd1 *= 8410;
        odd2 *= 12586;
        odd3 *= 6149;
        part1 = part5 + (part1 * -3685);
        part2 = part5 + (part2 * -10497);
        part3 *= -8034;
        part4 *= -1597;
        halves.Odd3 = odd3 + part1 + part4;
        halves.Odd2 = odd2 + part2 + part3;
        halves.Odd1 = odd1 + part2 + part4;
        halves.Odd0 = odd0 + part1 + part3;
    }
}
