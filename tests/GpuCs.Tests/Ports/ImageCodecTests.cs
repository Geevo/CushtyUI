using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Imaging.Codecs;

namespace GpuCs.Tests.Ports;

/// <summary>
/// The C# image decoders (GpuCs.Imaging.Codecs) against SDL_image, the library they take the place of, over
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
    /// Pictures of noise and of flat colour, written by gpu-cs's own PNG writer at zlib's hardest setting, read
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

    [Test]
    public async Task DamagedPngsAreRefusedWithoutAnErrorOrALongWait()
    {
        List<byte[]> seeds = [];
        foreach (string file in PngSuiteFiles())
        {
            seeds.Add(File.ReadAllBytes(file));
        }

        // A megapixel is the most a mutated header may ask for, so the run isn't spent clearing memory.
        const long MostPixels = 1 << 20;
        FuzzResult result = Fuzz.Run(
            "png",
            input =>
            {
                if (!ImageCodec.TryDecode(input, MostPixels, out DecodedImage image, out string? error))
                {
                    GC.KeepAlive(error!.Length);
                    return;
                }

                if (image.Rgba.Length != image.Width * image.Height * 4)
                {
                    throw new InvalidOperationException("the pixels are not the size stated");
                }
            },
            seeds,
            TimeSpan.FromSeconds(4));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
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
