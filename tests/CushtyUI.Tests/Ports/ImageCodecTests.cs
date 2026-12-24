using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# image decoders (CushtyUI.Imaging.Codecs) against SDL_image, the library they take the place of, over
/// PngSuite and over images made here.
/// </summary>
public class ImageCodecTests
{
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

    // The two of PngSuite's damaged files whose damage is a chunk's checksum: the image data's, and the header's.
    // The C# refuses a critical chunk whose checksum is wrong, as libpng does.
    private static readonly string[] WrongChecksum = ["xcsn0g01.png", "xhdn0g08.png"];

    private static string[] PngSuiteFiles()
    {
        string readme = Corpus.Require("pngsuite/PngSuite.README");
        string[] files = Directory.GetFiles(Path.GetDirectoryName(readme)!, "*.png");
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    /// <summary>
    /// Every PngSuite image: where SDL_image reads one, the C# reads the same size and the same pixels, and
    /// where SDL_image refuses one (the suite's files damaged on purpose, their names starting with x), so does
    /// the C#, which also refuses the two with a wrong checksum.
    /// </summary>
    [Test]
    public async Task PngSuiteDecodesAsSdlImageDecodesIt()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("PngSuite, the port against SDL_image", shown: 40);
        int decoded = 0;
        int refused = 0;
        foreach (string file in PngSuiteFiles())
        {
            byte[] data = File.ReadAllBytes(file);
            string name = Path.GetFileName(file);
            bool oracleRead = oracle.TryDecodeWithSdl(
                data, out int width, out int height, out byte[] expected, out _);
            bool portRead = ImageCodec.TryDecode(
                data, ImageHeader.MaxPixels, out DecodedImage image, out string? error);
            if (WrongChecksum.Contains(name))
            {
                // SDL_image, reading PNG with stb_image, checks no checksum and shows what these hold.
                differences.Compare($"{name} read by SDL_image", oracleRead, true);
                differences.Compare($"{name} refused ({error})", portRead, false);
                refused++;
                continue;
            }

            differences.Compare($"{name} read ({error})", portRead, oracleRead);
            if (!oracleRead || !portRead)
            {
                refused++;
                continue;
            }

            decoded++;
            differences.Compare($"{name} size", (image.Width, image.Height), (width, height));
            differences.Compare<string, byte>(name, image.Rgba, expected);
        }

        differences.AssertNone();
        await Assert.That(decoded).IsGreaterThan(150);
        await Assert.That(refused).IsGreaterThan(10);
    }

    /// <summary>
    /// Pictures of noise and of flat colour, written by CushtyUI's own PNG writer at zlib's hardest setting, read
    /// back to the pixels written: long matches, stored blocks and the block's own Huffman codes all come up.
    /// </summary>
    [Test]
    public async Task ImagesWrittenHereAreReadBackToTheirPixels()
    {
        var random = new Random(21);
        var differences = new Differences("PNG written here and read back");
        const int Images = 60;
        for (int sample = 0; sample < Images; sample++)
        {
            int width = 1 + random.Next(300);
            int height = 1 + random.Next(300);
            byte[] pixels = new byte[width * height * 4];
            switch (sample % 3)
            {
                case 0:
                    random.NextBytes(pixels);
                    break;

                case 1:
                    pixels.AsSpan().Fill((byte)random.Next(256));
                    break;

                default:
                    // Runs of a few colours: matches at every distance.
                    for (int index = 0; index < pixels.Length; index++)
                    {
                        pixels[index] = (byte)((index / (1 + (sample % 17))) % (2 + (sample % 5)) * 40);
                    }

                    break;
            }

            using var stream = new MemoryStream();
            var written = new RgbaImage(width, height);
            pixels.CopyTo(written.Pixels, 0);
            Png.Write(written, stream);
            bool read = ImageCodec.TryDecode(
                stream.ToArray(), ImageHeader.MaxPixels, out DecodedImage image, out string? error);
            differences.Compare($"image {sample} read ({error})", read, true);
            if (read)
            {
                differences.Compare<string, byte>($"image {sample}, {width}x{height}", image.Rgba, pixels);
            }
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsEqualTo(Images * 2);
    }

    [Test]
    [NotInParallel]
    public async Task AnImagePastTheLimitIsRefusedBeforeItIsDecoded()
    {
        using var stream = new MemoryStream();
        Png.Write(new RgbaImage(64, 64), stream);
        byte[] data = stream.ToArray();

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool read = ImageCodec.TryDecode(data, maxPixels: 64 * 63, out _, out string? error);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(read).IsFalse();
        await Assert.That(error).Contains("larger than an image is let be");

        // Nothing the size of the pixels: 64 x 64 x 4 is 16,384 B.
        await Assert.That(allocated).IsLessThan(4_096L);
        await Assert.That(ImageCodec.TryDecode(data, 64 * 64, out DecodedImage image, out _)).IsTrue();
        await Assert.That(image.Rgba.Length).IsEqualTo(64 * 64 * 4);
    }

    /// <summary>
    /// PNGs of every colour type but indexed and of every depth, their rows filtered every way, their data in one
    /// chunk and in two, decode as SDL_image decodes them: the rows are inflated into the image's own memory, at
    /// its end or (an RGBA image's being a few bytes too long) from its start, each read before it's written over.
    /// </summary>
    [Test]
    public async Task PngsOfEveryKindDecodeAsSdlImageDecodesThem()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("PNGs made here, the port against SDL_image", shown: 20);
        var random = new Random(8);
        // Not indexed: a row filtered at random points past a palette, which the C# refuses and SDL_image doesn't.
        int[] colourTypes = [0, 2, 4, 6];
        int[] greyDepths = [1, 2, 4, 8, 16];
        int compared = 0;
        for (int sample = 0; sample < 120; sample++)
        {
            int colourType = colourTypes[sample % colourTypes.Length];
            int depth = colourType == 0 ? greyDepths[sample / 4 % greyDepths.Length] : (sample % 3 == 0 ? 16 : 8);
            int width = 1 + random.Next(sample % 2 == 0 ? 9 : 200);
            int height = 1 + random.Next(sample % 3 == 0 ? 9 : 150);
            byte[] data = WriteSyntheticPng(random, width, height, colourType, depth, splitData: sample % 2 == 1);
            bool oracleRead = oracle.TryDecodeWithSdl(
                data, out int oracleWidth, out int oracleHeight, out byte[] expected, out _);
            bool portRead = ImageCodec.TryDecode(
                data, ImageHeader.MaxPixels, out DecodedImage image, out string? error);
            string name = $"{width}x{height}, type {colourType}, {depth} bits";
            differences.Compare($"{name} read ({error})", portRead, oracleRead);
            if (oracleRead && portRead)
            {
                differences.Compare($"{name} size", (image.Width, image.Height), (oracleWidth, oracleHeight));
                differences.Compare<string, byte>(name, image.Rgba, expected);
                compared++;
            }
        }

        differences.AssertNone();
        await Assert.That(compared).IsGreaterThan(100);
    }

    [Test]
    public async Task DamagedPngsAreRefusedWithoutAnErrorOrALongWait()
    {
        List<byte[]> seeds = BuildPngFuzzSeeds();

        // A megapixel is the most a mutated header may ask for, so the run isn't spent clearing memory.
        const long MostPixels = 1 << 20;
        FuzzResult result = Fuzz.Run(
            "png",
            input =>
            {
                DecodeFuzzedPng(input, MostPixels);

                // Repair chunk CRCs on a copy so mutations inside IHDR/PLTE/IDAT reach Inflate and unfiltering.
                byte[] repaired = input.ToArray();
                RepairPngChunkCrcs(repaired);
                DecodeFuzzedPng(repaired, MostPixels);
            },
            seeds,
            TimeSpan.FromSeconds(4));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    private static void DecodeFuzzedPng(ReadOnlySpan<byte> input, long maxPixels)
    {
        if (!ImageCodec.TryDecode(input, maxPixels, out DecodedImage image, out string? error))
        {
            GC.KeepAlive(error!.Length);
            return;
        }

        if (image.Rgba.Length != image.Width * image.Height * 4)
        {
            throw new InvalidOperationException("the pixels are not the size stated");
        }
    }

    private static List<byte[]> BuildPngFuzzSeeds()
    {
        List<byte[]> seeds = [];
        var random = new Random(5);
        (int Type, int[] Depths)[] kinds =
        [
            (0, [1, 2, 4, 8, 16]),
            (2, [8, 16]),
            (3, [1, 2, 4, 8]),
            (4, [8, 16]),
            (6, [8, 16]),
        ];
        foreach ((int colourType, int[] depths) in kinds)
        {
            foreach (int depth in depths)
            {
                foreach (bool splitData in (bool[])[false, true])
                {
                    int width = 3 + random.Next(30);
                    int height = 2 + random.Next(20);
                    seeds.Add(WriteSyntheticPng(random, width, height, colourType, depth, splitData));
                }
            }
        }

        string images = Path.Combine(AppContext.BaseDirectory, "Images");
        foreach (string file in Directory.GetFiles(images, "*.png"))
        {
            seeds.Add(File.ReadAllBytes(file));
        }

        return seeds;
    }

    private static byte[] WriteSyntheticPng(
        Random random, int width, int height, int colourType, int depth, bool splitData)
    {
        int channels = colourType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            _ => 4,
        };
        int rowBytes = ((width * channels * depth) + 7) / 8;
        using var raw = new MemoryStream();
        byte[] row = new byte[rowBytes];
        for (int y = 0; y < height; y++)
        {
            raw.WriteByte((byte)random.Next(5));
            random.NextBytes(row);
            if (colourType == 3 && depth == 8)
            {
                for (int index = 0; index < row.Length; index++)
                {
                    row[index] &= 0x0F;
                }
            }

            raw.Write(row);
        }

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw.ToArray());
        }

        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = (byte)depth;
        header[9] = (byte)colourType;
        WritePngChunk(file, "IHDR", header);
        if (colourType == 3)
        {
            byte[] palette = new byte[16 * 3];
            random.NextBytes(palette);
            WritePngChunk(file, "PLTE", palette);
            WritePngChunk(file, "tRNS", [0, 128, 255, 7]);
        }

        byte[] compressed = packed.ToArray();
        if (splitData)
        {
            int half = compressed.Length / 2;
            WritePngChunk(file, "IDAT", compressed[..half]);
            WritePngChunk(file, "IDAT", compressed[half..]);
        }
        else
        {
            WritePngChunk(file, "IDAT", compressed);
        }

        WritePngChunk(file, "IEND", []);
        return file.ToArray();
    }

    /// <summary>
    /// Transparency as the tRNS chunk gives it: none, one entry, fewer entries than the palette has, every one
    /// opaque, at each palette depth; and the one grey or colour made clear at each depth of grey and of RGB. Each
    /// decodes as SDL_image decodes it.
    /// </summary>
    [Test]
    public async Task PngTransparencyDecodesAsSdlImageDecodesIt()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("PNG transparency, the port against SDL_image", shown: 20);
        var cases = new List<(string Name, byte[] Png)>();
        byte[]?[] paletteAlphas = [null, [0], [128], [255, 0], [0, 0], [255, 255, 255, 255]];
        foreach (int depth in (int[])[1, 2, 4, 8])
        {
            foreach (byte[]? alphas in paletteAlphas)
            {
                string alphaText = alphas == null ? "none" : string.Join(' ', alphas);
                cases.Add(($"indexed, {depth} bits, tRNS {alphaText}", WriteTransparentPng(3, depth, alphas)));
            }
        }

        foreach (int depth in (int[])[1, 2, 4, 8, 16])
        {
            cases.Add(($"grey, {depth} bits, tRNS 1", WriteTransparentPng(0, depth, [0, 1])));
        }

        foreach (int depth in (int[])[8, 16])
        {
            cases.Add(($"RGB, {depth} bits, tRNS 1 1 1", WriteTransparentPng(2, depth, [0, 1, 0, 1, 0, 1])));
        }

        foreach ((string name, byte[] png) in cases)
        {
            bool oracleRead = oracle.TryDecodeWithSdl(png, out _, out _, out byte[] expected, out _);
            bool portRead = ImageCodec.TryDecode(png, ImageHeader.MaxPixels, out DecodedImage image, out _);
            differences.Compare($"{name} read", portRead, oracleRead);
            if (oracleRead && portRead)
            {
                differences.Compare<string, byte>(name, image.Rgba, expected);
            }
        }

        differences.AssertNone();
        await Assert.That(cases.Count).IsEqualTo(31);
    }

    /// <summary>
    /// A palette whose every entry the tRNS chunk makes clear is clear, as PNG says. SDL_image gives it opaque:
    /// SDL's surface conversion takes a palette of nothing but alpha 0 for one that never set its alpha.
    /// </summary>
    [Test]
    public async Task APaletteMadeAllClearDecodesClear()
    {
        byte[] png = WriteTransparentPng(3, 8, [0, 0, 0, 0]);
        await Assert.That(ImageCodec.TryDecode(png, ImageHeader.MaxPixels, out DecodedImage image, out _)).IsTrue();
        await Assert.That(image.Rgba.Where((value, index) => index % 4 == 3).All(alpha => alpha == 0)).IsTrue();
    }

    // An 8 by 2 picture of the colour type and depth, its samples counting up (a palette's through its four
    // colours), with the third pixel of each row the one a grey or RGB tRNS makes clear.
    private static byte[] WriteTransparentPng(int colourType, int depth, byte[]? transparency)
    {
        const int Width = 8;
        const int Height = 2;
        const int ClearColumn = 2;
        int channels = colourType == 2 ? 3 : 1;
        int largest = (1 << Math.Min(depth, 8)) - 1;
        int rowBytes = ((Width * channels * depth) + 7) / 8;
        using var raw = new MemoryStream();
        for (int y = 0; y < Height; y++)
        {
            raw.WriteByte(0);
            byte[] row = new byte[rowBytes];
            for (int x = 0; x < Width; x++)
            {
                for (int channel = 0; channel < channels; channel++)
                {
                    int sample = colourType == 3
                        ? (x + y) % Math.Min(largest + 1, 4)
                        : ((x * 37) + (y * 11) + channel) & largest;
                    if (colourType != 3 && x == ClearColumn)
                    {
                        sample = 1;
                    }

                    int bit = ((x * channels) + channel) * depth;
                    if (depth == 16)
                    {
                        row[(bit / 8) + 1] = (byte)sample;
                    }
                    else
                    {
                        row[bit / 8] |= (byte)(sample << (8 - depth - (bit % 8)));
                    }
                }
            }

            raw.Write(row);
        }

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw.ToArray());
        }

        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, Width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), Height);
        header[8] = (byte)depth;
        header[9] = (byte)colourType;
        WritePngChunk(file, "IHDR", header);
        if (colourType == 3)
        {
            WritePngChunk(file, "PLTE", [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120]);
        }

        if (transparency != null)
        {
            WritePngChunk(file, "tRNS", transparency);
        }

        WritePngChunk(file, "IDAT", packed.ToArray());
        WritePngChunk(file, "IEND", []);
        return file.ToArray();
    }

    private static void WritePngChunk(MemoryStream file, string kind, byte[] data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(word, (uint)data.Length);
        file.Write(word);
        byte[] body = [.. Encoding.ASCII.GetBytes(kind), .. data];
        file.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(word, Crc32.Of(body));
        file.Write(word);
    }

    private static void RepairPngChunkCrcs(byte[] file)
    {
        int position = 8;
        while (position + 12 <= file.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position));
            if (length > file.Length - position - 12)
            {
                return;
            }

            uint crc = Crc32.Of(file.AsSpan(position + 4, 4 + (int)length));
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(position + 8 + (int)length), crc);
            position += 12 + (int)length;
        }
    }

    private static string[] JpegFiles()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Images");
        string[] written = Directory.GetFiles(Path.Combine(folder, "jpeg"), "*.jpg");
        string[] files = [.. written, Path.Combine(folder, "photo.jpg")];
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    /// <summary>
    /// The JPEG files eng/jpeg-test-images.py wrote, one picture in each kind a JPEG has, and the suite's own
    /// photograph: the C# reads each to the size and the pixels SDL_image does, to the last bit, its inverse
    /// transform, upsampling and colour conversion being the same arithmetic.
    /// </summary>
    [Test]
    public async Task JpegFilesDecodeToThePixelsSdlImageGives()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("JPEG, the port against SDL_image", shown: 45);
        string[] files = JpegFiles();
        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            string name = Path.GetFileName(file);
            bool oracleRead = oracle.TryDecodeWithSdl(
                data, out int width, out int height, out byte[] expected, out string? oracleError);
            bool portRead = ImageCodec.TryDecode(
                data, ImageHeader.MaxPixels, out DecodedImage image, out string? error);
            differences.Compare($"{name} read by SDL_image ({oracleError})", oracleRead, true);
            differences.Compare($"{name} read ({error})", portRead, true);
            if (oracleRead && portRead)
            {
                differences.Compare($"{name} size", (image.Width, image.Height), (width, height));
                differences.Compare<string, byte>(name, image.Rgba, expected);
            }
        }

        differences.AssertNone();
        await Assert.That(files.Length).IsGreaterThan(40);
    }

    /// <summary>
    /// A file cut off part way through its image data still shows what it holds, and cut before its first scan
    /// is refused, each as SDL_image does; and where SDL_image's pixels are all its own, they are the same.
    /// </summary>
    [Test]
    public async Task ATruncatedJpegShowsWhatItHasAsSdlImageDoes()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("truncated JPEG, the port against SDL_image", shown: 20);
        int compared = 0;
        foreach (string file in JpegFiles())
        {
            byte[] whole = File.ReadAllBytes(file);
            string name = Path.GetFileName(file);
            foreach (int keep in (int[])[whole.Length * 3 / 4, whole.Length / 2, 60])
            {
                byte[] data = whole[..keep];
                bool oracleRead = oracle.TryDecodeWithSdl(data, out _, out _, out byte[] expected, out _);
                bool portRead = ImageCodec.TryDecode(data, ImageHeader.MaxPixels, out DecodedImage image, out _);
                differences.Compare($"{name} cut to {keep} read", portRead, oracleRead);

                // Where a scan stops early stb_image leaves the samples it never reached as its allocation
                // came, which is whatever was there: a progressive file's, none of which it transforms once a
                // marker fails, and a restart interval's after the cut. A sequential file with no restarts it
                // reads on as zeros to the last block, so those can be compared.
                bool everySampleWritten = !name.Contains("progressive", StringComparison.Ordinal)
                    && !name.Contains("restart", StringComparison.Ordinal);
                if (oracleRead && portRead && everySampleWritten)
                {
                    compared++;
                    differences.Compare<string, byte>($"{name} cut to {keep}", image.Rgba, expected);
                }
            }
        }

        differences.AssertNone();
        await Assert.That(compared).IsGreaterThan(20);
    }

    [Test]
    public async Task DamagedJpegsAreRefusedOrShownWithoutAnErrorOrALongWait()
    {
        List<byte[]> seeds = [];
        foreach (string file in JpegFiles())
        {
            seeds.Add(File.ReadAllBytes(file));
        }

        const long MostPixels = 1 << 20;
        FuzzResult result = Fuzz.Run(
            "jpeg",
            input =>
            {
                if (ImageCodec.TryDecode(input, MostPixels, out DecodedImage image, out _)
                    && image.Rgba.Length != image.Width * image.Height * 4)
                {
                    throw new InvalidOperationException("the pixels are not the size stated");
                }
            },
            seeds,
            TimeSpan.FromSeconds(5));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    /// <summary>
    /// Pooled and thread-static JPEG buffers must not carry state between decodes: a damaged file decoded before
    /// and after another JPEG must give the exact same result and pixels.
    /// </summary>
    [Test]
    public async Task DamagedJpegDecodesIdenticallyAfterAnotherImage()
    {
        string[] files = JpegFiles();
        byte[] other = File.ReadAllBytes(files[0]);
        List<byte[]> seeds = [];
        foreach (string file in files)
        {
            seeds.Add(File.ReadAllBytes(file));
        }

        var random = new Random(17);
        const long MostPixels = 1 << 20;
        for (int sample = 0; sample < 200; sample++)
        {
            byte[] damaged = [.. seeds[random.Next(seeds.Count)]];
            int edits = 1 + random.Next(8);
            for (int edit = 0; edit < edits && damaged.Length > 2; edit++)
            {
                int at = 2 + random.Next(damaged.Length - 2);
                damaged[at] = (byte)random.Next(256);
            }

            bool firstRead = ImageCodec.TryDecode(damaged, MostPixels, out DecodedImage first, out _);
            ImageCodec.TryDecode(other, MostPixels, out _, out _);
            bool secondRead = ImageCodec.TryDecode(damaged, MostPixels, out DecodedImage second, out _);
            await Assert.That(secondRead).IsEqualTo(firstRead);
            if (firstRead)
            {
                await Assert.That((second.Width, second.Height)).IsEqualTo((first.Width, first.Height));
                await Assert.That(second.Rgba.AsSpan().SequenceEqual(first.Rgba)).IsTrue();
            }
        }
    }

    private static string[] WebpFiles(string kind)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Images", "webp");
        string[] files = Directory.GetFiles(folder, kind + "-*.webp");
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    /// <summary>
    /// The lossless WebP files eng/webp-test-images.py wrote, pictures of several characters at several efforts so
    /// that each of the format's tools is used somewhere: the C# reads each to the size and the pixels SDL_image
    /// does through libwebp. The format is exact, so there is one right answer.
    /// </summary>
    [Test]
    public async Task LosslessWebpFilesDecodeToThePixelsSdlImageGives()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("lossless WebP, the port against SDL_image", shown: 50);
        string[] files = WebpFiles("lossless");
        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            string name = Path.GetFileName(file);
            bool oracleRead = oracle.TryDecodeWithSdl(
                data, out int width, out int height, out byte[] expected, out string? oracleError);
            bool portRead = ImageCodec.TryDecode(
                data, ImageHeader.MaxPixels, out DecodedImage image, out string? error);
            differences.Compare($"{name} read by SDL_image ({oracleError})", oracleRead, true);
            differences.Compare($"{name} read ({error})", portRead, true);
            if (oracleRead && portRead)
            {
                differences.Compare($"{name} size", (image.Width, image.Height), (width, height));
                differences.Compare<string, byte>(name, image.Rgba, expected);
            }
        }

        differences.AssertNone();
        await Assert.That(files.Length).IsGreaterThan(40);
    }

    /// <summary>
    /// The lossy WebP files, with and without an alpha plane, and three animations for their first frames: the
    /// C# reads each to the size and the pixels SDL_image does through libwebp. The lossy format fixes its planes
    /// to the bit; turning them to RGB follows libwebp's own arithmetic.
    /// </summary>
    [Test]
    public async Task LossyAndAnimatedWebpFilesDecodeToThePixelsSdlImageGives()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("lossy WebP, the port against SDL_image", shown: 50);
        string[] files = [.. WebpFiles("lossy"), .. WebpFiles("animated")];
        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            string name = Path.GetFileName(file);
            bool oracleRead = oracle.TryDecodeWithSdl(
                data, out int width, out int height, out byte[] expected, out string? oracleError);
            bool portRead = ImageCodec.TryDecode(
                data, ImageHeader.MaxPixels, out DecodedImage image, out string? error);
            differences.Compare($"{name} read by SDL_image ({oracleError})", oracleRead, true);
            differences.Compare($"{name} read ({error})", portRead, true);
            if (oracleRead && portRead)
            {
                differences.Compare($"{name} size", (image.Width, image.Height), (width, height));
                differences.Compare<string, byte>(name, image.Rgba, expected);
            }
        }

        differences.AssertNone();
        await Assert.That(files.Length).IsGreaterThan(30);
    }

    // Inputs the long fuzz runs found, each one that once threw rather than being refused or decoded.
    private static readonly string[] WebpsTheFuzzerFound =
    [
        // A lossy frame 33 by 9.
        "52494646AA00000057454250565038209E0000005006009D012A210009003E6D2E9245A422A19556004006C4B5004E99"
            + "42381BCAFF137F0039C3340BB9BF800C100F40034C00722E4C51037EF767C000FEFF1FE432C07FC30BE457FFD3636806"
            + "D7EE19C272CEAF14860DB5B5FFFCCF5B90C2CDE5FFE67ADC9BFDF5E40218C056A400008000F2D8240C4B59D1C8C85D45"
            + "7F0DFD063E7FE46C6F19A1FEF62F9FF937FE04F0D6EB75E73D79CF5E4773BA0E0000",
    ];

    /// <summary>
    /// Inputs the long fuzz runs found: each is read to the pixels SDL_image gives through libwebp, or refused,
    /// never an exception.
    /// </summary>
    [Test]
    public async Task WebpsTheFuzzerFoundDecodeAsSdlImageDecodesThem()
    {
        SdlImage oracle = RequireSdlImage();
        var differences = new Differences("WebPs the fuzzer found, the port against SDL_image", shown: 50);
        for (int found = 0; found < WebpsTheFuzzerFound.Length; found++)
        {
            byte[] data = Convert.FromHexString(WebpsTheFuzzerFound[found]);
            bool oracleRead = oracle.TryDecodeWithSdl(
                data, out int width, out int height, out byte[] expected, out string? oracleError);
            bool portRead = ImageCodec.TryDecode(
                data, ImageHeader.MaxPixels, out DecodedImage image, out string? error);
            differences.Compare($"input {found} read by SDL_image ({oracleError})", oracleRead, portRead);
            if (oracleRead && portRead)
            {
                differences.Compare($"input {found} size", (image.Width, image.Height), (width, height));
                differences.Compare<string, byte>($"input {found}", image.Rgba, expected);
            }
        }

        differences.AssertNone();
        await Assert.That(WebpsTheFuzzerFound.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task DamagedWebpsAreRefusedWithoutAnErrorOrALongWait()
    {
        List<byte[]> seeds = [];
        foreach (string file in (string[])[.. WebpFiles("lossless"), .. WebpFiles("lossy"), .. WebpFiles("animated")])
        {
            seeds.Add(File.ReadAllBytes(file));
        }

        const long MostPixels = 1 << 20;
        FuzzResult result = Fuzz.Run(
            "webp",
            input =>
            {
                if (ImageCodec.TryDecode(input, MostPixels, out DecodedImage image, out _)
                    && image.Rgba.Length != image.Width * image.Height * 4)
                {
                    throw new InvalidOperationException("the pixels are not the size stated");
                }
            },
            seeds,
            TimeSpan.FromSeconds(5));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }
}
