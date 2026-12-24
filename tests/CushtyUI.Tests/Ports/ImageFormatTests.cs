using System.Buffers.Binary;
using CushtyUI.Imaging;
using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# decoders for QOI, BMP, TGA and GIF against SDL_image over files written here, in each of the kinds a
/// format has: the tests hold a small writer for each, so a picture is known before either side reads it.
/// </summary>
public class ImageFormatTests
{
    // A picture to write: its pixels as RGBA, and for the formats that have one, a palette it was drawn with.
    private sealed record Picture(int Width, int Height, byte[] Rgba);

    private static Picture RandomPicture(Random random, int mostColours, bool alpha, int longestSide = 40)
    {
        int width = 1 + random.Next(longestSide);
        int height = 1 + random.Next(longestSide);
        var palette = new byte[mostColours * 4];
        random.NextBytes(palette);
        byte[] rgba = new byte[width * height * 4];
        int colour = 0;
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            // Mostly runs, so the run-length and dictionary coders have something to find.
            if (random.Next(4) == 0)
            {
                colour = random.Next(mostColours);
            }

            palette.AsSpan(colour * 4, 4).CopyTo(rgba.AsSpan(pixel * 4));
            if (!alpha)
            {
                rgba[(pixel * 4) + 3] = 255;
            }
        }

        return new Picture(width, height, rgba);
    }

    // The colours of a picture in the order they first appear, and each pixel's place among them.
    private static (List<uint> Colours, byte[] Indices) Indexed(Picture picture)
    {
        var colours = new List<uint>();
        byte[] indices = new byte[picture.Width * picture.Height];
        for (int pixel = 0; pixel < indices.Length; pixel++)
        {
            uint colour = BinaryPrimitives.ReadUInt32LittleEndian(picture.Rgba.AsSpan(pixel * 4));
            int index = colours.IndexOf(colour);
            if (index < 0)
            {
                index = colours.Count;
                colours.Add(colour);
            }

            indices[pixel] = (byte)index;
        }

        return (colours, indices);
    }

    private static SdlImage RequireSdlImage()
    {
        Oracle.Require();
        SdlImage? decoder = SdlImage.TryCreate();
        if (decoder == null)
        {
            Skip.Test("no SDL_image to compare with");
        }

        return decoder;
    }

    // Both sides read the file, to the same size and pixels; and where the format keeps a picture exactly, to
    // the picture written.
    private static void Compare(
        Differences differences, SdlImage oracle, string name, byte[] file, byte[]? written, bool tga = false,
        bool sdlReadsIt = true)
    {
        bool portRead = ImageCodec.TryDecode(file, ImageHeader.MaxPixels, out DecodedImage image, out string? error);
        differences.Compare($"{name} read ({error})", portRead, true);
        if (!portRead)
        {
            return;
        }

        if (written != null)
        {
            differences.Compare<string, byte>($"{name} against what was written", image.Rgba, written);
        }

        if (!sdlReadsIt)
        {
            return;
        }

        bool oracleRead = oracle.TryDecodeWithSdl(
            file, out int width, out int height, out byte[] expected, out string? oracleError, tga);
        differences.Compare($"{name} read by SDL_image ({oracleError})", oracleRead, true);
        if (oracleRead)
        {
            differences.Compare($"{name} size", (image.Width, image.Height), (width, height));
            differences.Compare<string, byte>($"{name} against SDL_image", image.Rgba, expected);
        }
    }

    // Each pixel twice across: every run of a colour is then of an even length.
    private static Picture DoubledAcross(Picture picture)
    {
        byte[] rgba = new byte[picture.Rgba.Length * 2];
        for (int pixel = 0; pixel < picture.Width * picture.Height; pixel++)
        {
            ReadOnlySpan<byte> source = picture.Rgba.AsSpan(pixel * 4, 4);
            source.CopyTo(rgba.AsSpan(pixel * 8));
            source.CopyTo(rgba.AsSpan((pixel * 8) + 4));
        }

        return new Picture(picture.Width * 2, picture.Height, rgba);
    }

    // QOI ---------------------------------------------------------------------------------------------

    private static byte[] WriteQoi(Picture picture, int channels)
    {
        var file = new List<byte>();
        file.AddRange("qoif"u8);
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)picture.Width);
        BinaryPrimitives.WriteUInt32BigEndian(size[4..], (uint)picture.Height);
        file.AddRange(size);
        file.Add((byte)channels);
        file.Add(0);

        Span<uint> seen = stackalloc uint[64];
        seen.Clear();
        (byte Red, byte Green, byte Blue, byte Alpha) before = (0, 0, 0, 255);
        int run = 0;
        int pixels = picture.Width * picture.Height;
        for (int pixel = 0; pixel < pixels; pixel++)
        {
            ReadOnlySpan<byte> source = picture.Rgba.AsSpan(pixel * 4, 4);
            (byte Red, byte Green, byte Blue, byte Alpha) now = (source[0], source[1], source[2], source[3]);
            if (now == before)
            {
                run++;
                if (run == 62 || pixel == pixels - 1)
                {
                    file.Add((byte)(0xC0 | (run - 1)));
                    run = 0;
                }

                continue;
            }

            if (run > 0)
            {
                file.Add((byte)(0xC0 | (run - 1)));
                run = 0;
            }

            int slot = ((now.Red * 3) + (now.Green * 5) + (now.Blue * 7) + (now.Alpha * 11)) % 64;
            uint packed = now.Red | ((uint)now.Green << 8) | ((uint)now.Blue << 16) | ((uint)now.Alpha << 24);
            int red = (sbyte)(now.Red - before.Red);
            int green = (sbyte)(now.Green - before.Green);
            int blue = (sbyte)(now.Blue - before.Blue);
            bool small = red is >= -2 and <= 1 && green is >= -2 and <= 1 && blue is >= -2 and <= 1;
            bool medium = green is >= -32 and <= 31 && red - green is >= -8 and <= 7 && blue - green is >= -8 and <= 7;
            if (seen[slot] == packed && pixel > 0)
            {
                file.Add((byte)slot);
            }
            else if (now.Alpha != before.Alpha)
            {
                file.AddRange([0xFF, now.Red, now.Green, now.Blue, now.Alpha]);
            }
            else if (small)
            {
                file.Add((byte)(0x40 | ((red + 2) << 4) | ((green + 2) << 2) | (blue + 2)));
            }
            else if (medium)
            {
                file.Add((byte)(0x80 | (green + 32)));
                file.Add((byte)(((red - green + 8) << 4) | (blue - green + 8)));
            }
            else
            {
                file.AddRange([0xFE, now.Red, now.Green, now.Blue]);
            }

            seen[slot] = packed;
            before = now;
        }

        file.AddRange([0, 0, 0, 0, 0, 0, 0, 1]);
        return [.. file];
    }

    [Test]
    public async Task QoiFilesDecodeAsSdlImageDecodesThemAndAsWritten()
    {
        SdlImage oracle = RequireSdlImage();
        var random = new Random(31);
        var differences = new Differences("QOI, the port against SDL_image");
        const int Pictures = 300;
        for (int sample = 0; sample < Pictures; sample++)
        {
            bool alpha = sample % 2 == 0;

            // Few colours for runs and repeats, many for differences and whole pixels; some close to each other.
            Picture picture = RandomPicture(random, sample % 3 == 0 ? 4 : 200, alpha);
            if (sample % 5 == 0)
            {
                for (int index = 0; index < picture.Rgba.Length; index++)
                {
                    bool colour = index % 4 != 3;
                    picture.Rgba[index] = colour ? (byte)(100 + random.Next(12)) : picture.Rgba[index];
                }
            }

            Compare(differences, oracle, $"qoi {sample}", WriteQoi(picture, alpha ? 4 : 3), picture.Rgba);
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsEqualTo(Pictures * 5);
    }

    // BMP ---------------------------------------------------------------------------------------------

    private enum BmpKind
    {
        Bgr24,
        Bgr24TopDown,
        Bgr24CoreHeader,
        Bgra32,
        Bgrx32,
        Palette8,
        Palette4,
        Palette1,
        RunLength8,
        RunLength4,
        Rgb555,
        Rgb565,
        Masks32,
    }

    private static void U16(List<byte> file, int value)
    {
        file.Add((byte)value);
        file.Add((byte)(value >> 8));
    }

    private static void U32(List<byte> file, uint value)
    {
        U16(file, (int)(value & 0xFFFF));
        U16(file, (int)(value >> 16));
    }

    // A BMP of one kind. Returns the file and, where the kind keeps fewer bits than the picture has, null for
    // "not the pixels written".
    private static byte[] WriteBmp(Picture picture, BmpKind kind)
    {
        (List<uint> colours, byte[] indices) = Indexed(picture);
        int width = picture.Width;
        int height = picture.Height;
        bool core = kind == BmpKind.Bgr24CoreHeader;
        bool topDown = kind == BmpKind.Bgr24TopDown;
        int bits = kind switch
        {
            BmpKind.Bgra32 or BmpKind.Bgrx32 or BmpKind.Masks32 => 32,
            BmpKind.Palette8 or BmpKind.RunLength8 => 8,
            BmpKind.Palette4 or BmpKind.RunLength4 => 4,
            BmpKind.Palette1 => 1,
            BmpKind.Rgb555 or BmpKind.Rgb565 => 16,
            _ => 24,
        };
        uint compression = kind switch
        {
            BmpKind.RunLength8 => 1,
            BmpKind.RunLength4 => 2,
            BmpKind.Rgb565 or BmpKind.Masks32 => 3,
            _ => 0,
        };

        var pixels = new List<byte>();
        if (kind is BmpKind.RunLength8 or BmpKind.RunLength4)
        {
            for (int y = height - 1; y >= 0; y--)
            {
                int x = 0;
                while (x < width)
                {
                    int run = 1;
                    while (x + run < width && run < 255 && indices[(y * width) + x + run] == indices[(y * width) + x])
                    {
                        run++;
                    }

                    int index = indices[(y * width) + x];
                    pixels.Add((byte)run);
                    pixels.Add(kind == BmpKind.RunLength8 ? (byte)index : (byte)((index << 4) | index));
                    x += run;
                }

                pixels.AddRange([0, 0]); // end of line
            }

            pixels.AddRange([0, 1]); // end of bitmap
        }
        else
        {
            for (int row = 0; row < height; row++)
            {
                int y = topDown ? row : height - 1 - row;
                int rowStart = pixels.Count;
                int packed = 0;
                int packedBits = 0;
                for (int x = 0; x < width; x++)
                {
                    ReadOnlySpan<byte> source = picture.Rgba.AsSpan(((y * width) + x) * 4, 4);
                    switch (bits)
                    {
                        case 32 when kind == BmpKind.Masks32:
                            // Alpha, blue, green, red from the top byte down, said by the header's masks.
                            pixels.AddRange([source[0], source[1], source[2], source[3]]);
                            break;
                        case 32:
                            byte fourth = kind == BmpKind.Bgra32 ? source[3] : (byte)0;
                            pixels.AddRange([source[2], source[1], source[0], fourth]);
                            break;
                        case 24:
                            pixels.AddRange([source[2], source[1], source[0]]);
                            break;
                        case 16 when kind == BmpKind.Rgb565:
                            U16(pixels, ((source[0] >> 3) << 11) | ((source[1] >> 2) << 5) | (source[2] >> 3));
                            break;
                        case 16:
                            U16(pixels, ((source[0] >> 3) << 10) | ((source[1] >> 3) << 5) | (source[2] >> 3));
                            break;
                        default:
                            packed = (packed << bits) | indices[(y * width) + x];
                            packedBits += bits;
                            if (packedBits == 8)
                            {
                                pixels.Add((byte)packed);
                                (packed, packedBits) = (0, 0);
                            }

                            break;
                    }
                }

                if (packedBits > 0)
                {
                    pixels.Add((byte)(packed << (8 - packedBits)));
                }

                while ((pixels.Count - rowStart) % 4 != 0)
                {
                    pixels.Add(0);
                }
            }
        }

        var palette = new List<byte>();
        if (bits <= 8)
        {
            foreach (uint colour in colours)
            {
                palette.AddRange([(byte)(colour >> 16), (byte)(colour >> 8), (byte)colour]);
                if (!core)
                {
                    palette.Add(0);
                }
            }
        }

        var masks = new List<byte>();
        if (kind == BmpKind.Rgb565)
        {
            U32(masks, 0xF800);
            U32(masks, 0x07E0);
            U32(masks, 0x001F);
        }

        int headerLength = core ? 12 : kind == BmpKind.Masks32 ? 56 : 40;
        int offset = 14 + headerLength + masks.Count + palette.Count;
        var file = new List<byte>();
        file.AddRange("BM"u8);
        U32(file, (uint)(offset + pixels.Count));
        U32(file, 0);
        U32(file, (uint)offset);
        U32(file, (uint)headerLength);
        if (core)
        {
            U16(file, width);
            U16(file, height);
            U16(file, 1);
            U16(file, bits);
        }
        else
        {
            U32(file, (uint)width);
            U32(file, (uint)(topDown ? -height : height));
            U16(file, 1);
            U16(file, bits);
            U32(file, compression);
            U32(file, (uint)pixels.Count);
            U32(file, 2835);
            U32(file, 2835);
            U32(file, bits <= 8 ? (uint)colours.Count : 0);
            U32(file, 0);
            if (kind == BmpKind.Masks32)
            {
                U32(file, 0x000000FF);
                U32(file, 0x0000FF00);
                U32(file, 0x00FF0000);
                U32(file, 0xFF000000);
            }
        }

        file.AddRange(masks);
        file.AddRange(palette);
        file.AddRange(pixels);
        return [.. file];
    }

    [Test]
    public async Task BmpFilesOfEveryKindDecodeAsSdlDecodesThem()
    {
        SdlImage oracle = RequireSdlImage();
        var random = new Random(41);
        var differences = new Differences("BMP, the port against SDL", shown: 20);
        const int PicturesAKind = 40;
        foreach (BmpKind kind in Enum.GetValues<BmpKind>())
        {
            int mostColours = kind switch
            {
                BmpKind.Palette1 => 2,
                BmpKind.Palette4 or BmpKind.RunLength4 => 16,
                BmpKind.Palette8 or BmpKind.RunLength8 => 256,
                _ => 500,
            };
            bool alpha = kind is BmpKind.Bgra32 or BmpKind.Masks32;
            bool exact = kind is not (BmpKind.Rgb555 or BmpKind.Rgb565);
            for (int sample = 0; sample < PicturesAKind; sample++)
            {
                Picture picture = RandomPicture(random, mostColours, alpha);

                // SDL reads a 4-bit run a byte, two pixels, at a time, so a run of an odd length puts every pixel
                // after it in the row one place out. Half the pictures have only even runs, which it reads; the
                // rest are held to what was written.
                bool evenRuns = kind == BmpKind.RunLength4 && sample % 2 == 0;
                if (evenRuns)
                {
                    picture = DoubledAcross(picture);
                }

                bool sdlReadsIt = kind != BmpKind.RunLength4 || evenRuns;
                byte[] file = WriteBmp(picture, kind);
                Compare(
                    differences, oracle, $"{kind} {sample}", file, exact ? picture.Rgba : null,
                    sdlReadsIt: sdlReadsIt);
            }
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(PicturesAKind * 13 * 3);
    }

    // TGA ---------------------------------------------------------------------------------------------

    private enum TgaKind
    {
        Bgr24,
        Bgra32,
        Rgb555,
        Grey8,
        Mapped24,
        Mapped32,
        Mapped16,
    }

    private static byte[] WriteTga(Picture picture, TgaKind kind, bool runLength, bool topDown, int idLength)
    {
        (List<uint> colours, byte[] indices) = Indexed(picture);
        bool mapped = kind is TgaKind.Mapped24 or TgaKind.Mapped32 or TgaKind.Mapped16;
        int type = mapped ? 1 : kind == TgaKind.Grey8 ? 3 : 2;
        int bits = kind switch
        {
            TgaKind.Bgr24 => 24,
            TgaKind.Bgra32 => 32,
            TgaKind.Rgb555 => 16,
            _ => 8,
        };
        int mapBits = kind switch
        {
            TgaKind.Mapped24 => 24,
            TgaKind.Mapped32 => 32,
            TgaKind.Mapped16 => 16,
            _ => 0,
        };
        var file = new List<byte> { (byte)idLength, (byte)(mapped ? 1 : 0), (byte)(runLength ? type + 8 : type) };
        U16(file, 0);
        U16(file, mapped ? colours.Count : 0);
        file.Add((byte)mapBits);
        U16(file, 0);
        U16(file, 0);
        U16(file, picture.Width);
        U16(file, picture.Height);
        file.Add((byte)bits);
        file.Add((byte)((topDown ? 0x20 : 0) | (bits == 32 ? 8 : 0)));
        for (int index = 0; index < idLength; index++)
        {
            file.Add((byte)('a' + index));
        }

        if (mapped)
        {
            foreach (uint colour in colours)
            {
                byte red = (byte)colour;
                byte green = (byte)(colour >> 8);
                byte blue = (byte)(colour >> 16);
                byte alpha = (byte)(colour >> 24);
                if (mapBits == 16)
                {
                    U16(file, ((red >> 3) << 10) | ((green >> 3) << 5) | (blue >> 3));
                }
                else
                {
                    file.AddRange([blue, green, red]);
                    if (mapBits == 32)
                    {
                        file.Add(alpha);
                    }
                }
            }
        }

        int bytes = bits / 8;
        var stored = new List<byte>();
        for (int row = 0; row < picture.Height; row++)
        {
            int y = topDown ? row : picture.Height - 1 - row;
            for (int x = 0; x < picture.Width; x++)
            {
                ReadOnlySpan<byte> source = picture.Rgba.AsSpan(((y * picture.Width) + x) * 4, 4);
                switch (kind)
                {
                    case TgaKind.Bgr24:
                        stored.AddRange([source[2], source[1], source[0]]);
                        break;
                    case TgaKind.Bgra32:
                        stored.AddRange([source[2], source[1], source[0], source[3]]);
                        break;
                    case TgaKind.Rgb555:
                        U16(stored, ((source[0] >> 3) << 10) | ((source[1] >> 3) << 5) | (source[2] >> 3));
                        break;
                    case TgaKind.Grey8:
                        stored.Add(source[0]);
                        break;
                    default:
                        stored.Add(indices[(y * picture.Width) + x]);
                        break;
                }
            }
        }

        if (!runLength)
        {
            file.AddRange(stored);
            return [.. file];
        }

        // Packets across the whole image, rows and all: a repeat for a run of equal pixels, else one as it is.
        int pixels = stored.Count / bytes;
        int at = 0;
        while (at < pixels)
        {
            int run = 1;
            while (at + run < pixels && run < 128 && SamePixel(stored, at, at + run, bytes))
            {
                run++;
            }

            if (run > 1)
            {
                file.Add((byte)(0x80 | (run - 1)));
                file.AddRange(stored.GetRange(at * bytes, bytes));
                at += run;
            }
            else
            {
                int plain = 1;
                while (at + plain < pixels && plain < 128 && !SamePixel(stored, at + plain - 1, at + plain, bytes))
                {
                    plain++;
                }

                file.Add((byte)(plain - 1));
                file.AddRange(stored.GetRange(at * bytes, plain * bytes));
                at += plain;
            }
        }

        return [.. file];
    }

    private static bool SamePixel(List<byte> stored, int first, int second, int bytes)
    {
        for (int index = 0; index < bytes; index++)
        {
            if (stored[(first * bytes) + index] != stored[(second * bytes) + index])
            {
                return false;
            }
        }

        return true;
    }

    [Test]
    public async Task TgaFilesOfEveryKindDecodeAsSdlImagesTgaLoaderDecodesThem()
    {
        SdlImage oracle = RequireSdlImage();
        var random = new Random(51);
        var differences = new Differences("TGA, the port against SDL_image", shown: 20);
        const int PicturesAKind = 20;
        foreach (TgaKind kind in Enum.GetValues<TgaKind>())
        {
            for (int sample = 0; sample < PicturesAKind * 4; sample++)
            {
                bool runLength = sample % 2 == 1;
                bool topDown = sample % 4 >= 2;
                bool alpha = kind is TgaKind.Bgra32 or TgaKind.Mapped32;
                Picture picture = RandomPicture(random, kind == TgaKind.Bgr24 ? 400 : 120, alpha);
                if (kind == TgaKind.Grey8)
                {
                    for (int pixel = 0; pixel < picture.Rgba.Length; pixel += 4)
                    {
                        picture.Rgba[pixel + 1] = picture.Rgba[pixel];
                        picture.Rgba[pixel + 2] = picture.Rgba[pixel];
                    }
                }

                byte[] file = WriteTga(picture, kind, runLength, topDown, idLength: sample % 3);
                await Assert.That(ImageCodec.Identify(file)).IsEqualTo(ImageFormat.Tga);
                bool exact = kind is TgaKind.Bgr24 or TgaKind.Bgra32 or TgaKind.Grey8 or TgaKind.Mapped24;
                string name = $"{kind} {sample}{(runLength ? " run-length" : "")}{(topDown ? " top-down" : "")}";
                Compare(differences, oracle, name, file, exact ? picture.Rgba : null, tga: true);
            }
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(PicturesAKind * 4 * 7 * 4);
    }

    // GIF ---------------------------------------------------------------------------------------------

    // LZW as GIF has it: codes least significant bit first, in sub-blocks of up to 255 bytes.
    private static void WriteGifPixels(List<byte> file, ReadOnlySpan<byte> indices, int minimumCodeBits)
    {
        int clear = 1 << minimumCodeBits;
        int endOfData = clear + 1;
        var codes = new Dictionary<(int Prefix, byte Suffix), int>();
        var bytes = new List<byte>();
        uint held = 0;
        int heldBits = 0;
        int codeBits = minimumCodeBits + 1;
        int nextCode = endOfData + 1;

        void Emit(int code)
        {
            held |= (uint)code << heldBits;
            heldBits += codeBits;
            while (heldBits >= 8)
            {
                bytes.Add((byte)held);
                held >>= 8;
                heldBits -= 8;
            }
        }

        Emit(clear);
        int prefix = indices[0];
        for (int index = 1; index < indices.Length; index++)
        {
            byte suffix = indices[index];
            if (codes.TryGetValue((prefix, suffix), out int known))
            {
                prefix = known;
                continue;
            }

            Emit(prefix);
            if (nextCode < 4096)
            {
                codes[(prefix, suffix)] = nextCode++;
                if (nextCode > 1 << codeBits && codeBits < 12)
                {
                    codeBits++;
                }
            }
            else
            {
                Emit(clear);
                codes.Clear();
                codeBits = minimumCodeBits + 1;
                nextCode = endOfData + 1;
            }

            prefix = suffix;
        }

        Emit(prefix);
        Emit(endOfData);
        if (heldBits > 0)
        {
            bytes.Add((byte)held);
        }

        file.Add((byte)minimumCodeBits);
        for (int at = 0; at < bytes.Count; at += 255)
        {
            int length = Math.Min(255, bytes.Count - at);
            file.Add((byte)length);
            file.AddRange(bytes.GetRange(at, length));
        }

        file.Add(0);
    }

    private static int[] InterlacedOrder(int height)
    {
        var order = new List<int>();
        foreach ((int start, int step) in ((int, int)[])[(0, 8), (4, 8), (2, 4), (1, 2)])
        {
            for (int y = start; y < height; y += step)
            {
                order.Add(y);
            }
        }

        return [.. order];
    }

    // One image on a screen that may be larger than it, with a transparent colour if asked, its table the
    // file's or its own.
    private static (byte[] File, byte[] Screen, int Width, int Height) WriteGif(
        Picture picture, Random random, bool transparency, bool interlaced, bool localTable, bool inset)
    {
        (List<uint> colours, byte[] indices) = Indexed(picture);
        int tableBits = 1;
        while (1 << tableBits < colours.Count)
        {
            tableBits++;
        }

        int left = inset ? random.Next(5) : 0;
        int top = inset ? random.Next(5) : 0;
        int screenWidth = picture.Width + left + (inset ? random.Next(5) : 0);
        int screenHeight = picture.Height + top + (inset ? random.Next(5) : 0);
        int transparent = transparency ? random.Next(colours.Count) : -1;

        var table = new List<byte>();
        for (int index = 0; index < 1 << tableBits; index++)
        {
            uint colour = index < colours.Count ? colours[index] : 0;
            table.AddRange([(byte)colour, (byte)(colour >> 8), (byte)(colour >> 16)]);
        }

        var file = new List<byte>();
        file.AddRange("GIF89a"u8);
        U16(file, screenWidth);
        U16(file, screenHeight);
        file.Add((byte)(localTable ? 0 : 0x80 | (tableBits - 1)));
        file.AddRange([0, 0]);
        if (!localTable)
        {
            file.AddRange(table);
        }

        if (transparency)
        {
            file.AddRange([0x21, 0xF9, 4, 1, 0, 0, (byte)transparent, 0]);
        }

        // A comment, to be passed over.
        file.AddRange([0x21, 0xFE, 2, (byte)'h', (byte)'i', 0]);
        file.Add(0x2C);
        U16(file, left);
        U16(file, top);
        U16(file, picture.Width);
        U16(file, picture.Height);
        file.Add((byte)((localTable ? 0x80 | (tableBits - 1) : 0) | (interlaced ? 0x40 : 0)));
        if (localTable)
        {
            file.AddRange(table);
        }

        byte[] stored = indices;
        if (interlaced)
        {
            stored = new byte[indices.Length];
            int[] order = InterlacedOrder(picture.Height);
            for (int row = 0; row < order.Length; row++)
            {
                indices.AsSpan(order[row] * picture.Width, picture.Width).CopyTo(stored.AsSpan(row * picture.Width));
            }
        }

        WriteGifPixels(file, stored, Math.Max(2, tableBits));
        file.Add(0x3B);

        byte[] screen = new byte[screenWidth * screenHeight * 4];
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                // The transparent colour's red, green and blue stay, under an alpha of zero.
                int index = indices[(y * picture.Width) + x];
                uint alpha = index == transparent ? 0 : 0xFF000000;
                Span<byte> pixel = screen.AsSpan((((y + top) * screenWidth) + x + left) * 4, 4);
                BinaryPrimitives.WriteUInt32LittleEndian(pixel, (colours[index] & 0x00FFFFFF) | alpha);
            }
        }

        return ([.. file], screen, screenWidth, screenHeight);
    }

    [Test]
    public async Task GifFilesDecodeAsSdlImageDecodesTheirFirstFrame()
    {
        SdlImage oracle = RequireSdlImage();
        var random = new Random(61);
        var differences = new Differences("GIF, the port against SDL_image", shown: 20);
        const int Pictures = 400;
        int comparedWithSdl = 0;
        for (int sample = 0; sample < Pictures; sample++)
        {
            bool transparency = sample % 2 == 1;
            bool interlaced = sample % 4 >= 2;
            bool localTable = sample % 8 >= 4;
            bool inset = sample % 16 >= 8;
            int mostColours = (sample % 5) switch
            {
                0 => 2,
                1 => 5,
                2 => 16,
                3 => 100,
                _ => 256,
            };

            // Large enough, some of them, that the code table fills and is cleared.
            Picture picture = RandomPicture(random, mostColours, alpha: false, longestSide: sample % 7 == 0 ? 200 : 40);
            (byte[] file, byte[] screen, _, _) = WriteGif(picture, random, transparency, interlaced, localTable, inset);
            string name = $"gif {sample}{(transparency ? " transparent" : "")}{(interlaced ? " interlaced" : "")}"
                + $"{(localTable ? " local table" : "")}{(inset ? " inset" : "")}";

            // SDL_image 3.4.8 fails on a first image set in from the screen's corner ("Failed to blit frame onto
            // canvas"), and puts the rows of an interlaced image 2 to 4 rows high in the wrong places, a pass
            // with no rows in it not being passed over. Those are held to what was written.
            bool shortInterlaced = interlaced && picture.Height is >= 2 and <= 4;
            bool sdlReadsIt = !inset && !shortInterlaced;
            comparedWithSdl += sdlReadsIt ? 1 : 0;
            Compare(differences, oracle, name, file, screen, sdlReadsIt: sdlReadsIt);
        }

        differences.AssertNone();
        await Assert.That(comparedWithSdl).IsGreaterThan(Pictures / 3);
    }

    // All four ----------------------------------------------------------------------------------------

    [Test]
    public async Task DamagedFilesOfEachFormatAreRefusedWithoutAnErrorOrALongWait()
    {
        var random = new Random(71);
        List<byte[]> seeds = [];
        for (int sample = 0; sample < 12; sample++)
        {
            Picture picture = RandomPicture(random, 16, alpha: sample % 2 == 0);
            seeds.Add(WriteQoi(picture, 4));
            seeds.Add(WriteBmp(picture, Enum.GetValues<BmpKind>()[sample]));
            seeds.Add(WriteTga(picture, Enum.GetValues<TgaKind>()[sample % 7], sample % 2 == 0, sample % 3 == 0, 0));
            bool even = sample % 2 == 0;
            seeds.Add(WriteGif(picture, random, even, sample % 3 == 0, sample % 4 == 0, sample % 5 == 0).File);
        }

        // A megapixel is the most a mutated header may ask for, so the run isn't spent clearing memory.
        const long MostPixels = 1 << 20;
        FuzzResult result = Fuzz.Run(
            "images",
            input =>
            {
                if (ImageCodec.TryDecode(input, MostPixels, out DecodedImage image, out _)
                    && image.Rgba.Length != image.Width * image.Height * 4)
                {
                    throw new InvalidOperationException("the pixels are not the size stated");
                }
            },
            seeds,
            TimeSpan.FromSeconds(4));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    [Test]
    public async Task OtherFilesAreNotTakenForATga()
    {
        // A cursor file starts as an uncompressed true-colour TGA does, then counts its images where a TGA with
        // no colour map has zeros.
        byte[] cursor = [0, 0, 2, 0, 1, 0, 32, 32, 0, 0, 0, 0, 0, 0, 40, 0, 0, 0, 22, 0, 0, 0];
        await Assert.That(ImageCodec.Identify(cursor)).IsEqualTo(ImageFormat.Unknown);
        byte[] svg = [.. "<svg xmlns='http://www.w3.org/2000/svg'/>"u8];
        await Assert.That(ImageCodec.Identify(svg)).IsNotEqualTo(ImageFormat.Tga);
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 74, 70, 73, 70, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0];
        await Assert.That(ImageCodec.Identify(jpeg)).IsNotEqualTo(ImageFormat.Tga);
        await Assert.That(ImageCodec.Identify("RIFF\u0010\u0000\u0000\u0000WEBPVP8 "u8)).IsNotEqualTo(ImageFormat.Tga);
        await Assert.That(ImageCodec.Identify(new byte[64])).IsEqualTo(ImageFormat.Unknown);
    }
}
