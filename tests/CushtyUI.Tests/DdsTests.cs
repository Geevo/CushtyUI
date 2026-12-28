using System.Buffers.Binary;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Imaging.Codecs;
using CushtyUI.Rendering;
using CushtyUI.Web;

namespace CushtyUI.Tests;

public class DdsTests
{
    // Write the DXGI values from the file format independently of the reader.
    internal const int Bc1 = 71;
    private const int Bc3 = 77;
    private const int Bc7 = 98;

    private static void Put(byte[] data, int offset, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
    }

    internal static byte[] FileWithBlocks(int width, int height, int length, int format = Bc7)
    {
        byte[] data = new byte[148 + length];
        "DDS "u8.CopyTo(data);
        Put(data, 4, 124);
        Put(data, 12, height);
        Put(data, 16, width);
        Put(data, 76, 32);
        Put(data, 80, 4);
        "DX10"u8.CopyTo(data.AsSpan(84));
        Put(data, 128, format);
        Put(data, 132, 3);
        Put(data, 140, 1);
        return data;
    }

    internal static ImageSource Ready(ImageSource image)
    {
        if (!image.Wait(TimeSpan.FromSeconds(10)) || image.State != ImageState.Ready)
        {
            throw new InvalidOperationException(image.ToString());
        }

        return image;
    }

    internal static void SkipWithoutBlocks(HeadlessHost host)
    {
        Skip.When(host.Compositor.LargestBlockImage == 0, "the GPU can't read BC textures");
    }

    [Test]
    public async Task EncodedBc1UsesTheUsualLoaderAndDensity()
    {
        byte[] data = FileWithBlocks(4, 4, 8, Bc1);
        data[149] = 0xf8;
        using var image = ImageSource.FromEncoded(data, density: 2);
        await Assert.That(image.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(image.State).IsEqualTo(ImageState.Ready).Because(image.Error ?? "");
        await Assert.That(image.Size.X).IsEqualTo(2);
        await Assert.That((int)image.ToRgba()!.Pixel(0, 0)[0]).IsEqualTo(255);
    }

    [Test]
    [Arguments(Bc1, 16)]
    [Arguments(Bc3, 32)]
    [Arguments(Bc7, 32)]
    public async Task TheEdgeBlockIsPaddedButTheImageIsNot(int format, int bytes)
    {
        byte[] data = FileWithBlocks(7, 3, bytes, format);
        using ImageSource image = Ready(ImageSource.FromEncoded(data));
        await Assert.That(image.PixelWidth).IsEqualTo(7);
        await Assert.That(image.PixelHeight).IsEqualTo(3);
        await Assert.That(image.BlockBytes).IsEqualTo(bytes);
        await Assert.That(image.ToRgba()!.Pixels.Length).IsEqualTo(7 * 3 * 4);
        using var truncated = ImageSource.FromEncoded(data[..^1]);
        await Assert.That(truncated.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(truncated.State).IsEqualTo(ImageState.Failed);
    }

    [Test]
    [Arguments("DXT1", 8)]
    [Arguments("DXT5", 16)]
    public async Task LegacyBlocksFollowTheShortHeader(string tag, int bytes)
    {
        byte[] data = FileWithBlocks(4, 4, 0);
        System.Text.Encoding.ASCII.GetBytes(tag, data.AsSpan(84));
        data[128] = 55;
        using ImageSource image = Ready(ImageSource.FromEncoded(data[..(128 + bytes)]));
        await Assert.That((int)image.Compressed!.Blocks[0]).IsEqualTo(55);
        await Assert.That(image.BlockBytes).IsEqualTo(bytes);
    }

    [Test]
    public async Task TheSmallestCoveringMipOwnsItsBytes()
    {
        byte[] data = FileWithBlocks(16, 16, 256 + 64 + 16);
        Put(data, 28, 3);
        data[148 + 256] = 42;
        using ImageSource original = Ready(ImageSource.FromEncoded(data));
        await Assert.That(original.BlockBytes).IsEqualTo(256);
        using ImageSource image = Ready(ImageSource.FromEncoded(data, width: 5, height: 6, density: 2));
        Array.Clear(data);
        await Assert.That(image.PixelWidth).IsEqualTo(16);
        await Assert.That(image.Size.X).IsEqualTo(8);
        await Assert.That(image.Compressed!.Width).IsEqualTo(8);
        await Assert.That(image.Levels.Length).IsEqualTo(0);
        await Assert.That(image.BlockBytes).IsEqualTo(64);
        await Assert.That((int)image.Compressed!.Blocks[0]).IsEqualTo(42);
    }

    [Test]
    [Arguments(0, 0)]
    [Arguments(4, 0)]
    [Arguments(12, 0)]
    [Arguments(16, int.MaxValue)]
    [Arguments(24, 2)]
    [Arguments(28, 99)]
    [Arguments(76, 0)]
    [Arguments(80, 0)]
    [Arguments(84, 0)]
    [Arguments(112, 512)]
    [Arguments(128, 28)]
    [Arguments(132, 4)]
    [Arguments(136, 4)]
    [Arguments(140, 2)]
    [Arguments(144, 4)]
    public async Task AnUnsupportedHeaderFailsLikeAnyOtherImage(int offset, int value)
    {
        byte[] data = FileWithBlocks(4, 4, 16);
        Put(data, offset, value);
        using var image = ImageSource.FromEncoded(data, width: 4, height: 4);
        await Assert.That(image.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(image.State).IsEqualTo(ImageState.Failed);
        await Assert.That(image.Error).IsNotNull();
        await Assert.That(image.BlockBytes).IsEqualTo(0);
    }

    [Test]
    public async Task BothDimensionsMustFitAndTheChosenMipMustBeComplete()
    {
        // BC7 levels 13x9, 6x4 and 3x2 take 12, 2 and 1 blocks. Only the last is too short.
        byte[] data = FileWithBlocks(13, 9, (15 * 16) - 1);
        Put(data, 28, 3);
        await Assert.That(() => ImageSource.FromEncoded(data, 0, 3)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => ImageSource.Load("photo.dds", 3, -1)).Throws<ArgumentOutOfRangeException>();
        data[148 + (12 * 16)] = 42;
        using ImageSource image = Ready(ImageSource.FromEncoded(data, width: 3, height: 3));
        await Assert.That((image.PixelWidth, image.PixelHeight)).IsEqualTo((13, 9));
        await Assert.That((image.Compressed!.Width, image.Compressed.Height)).IsEqualTo((6, 4));
        await Assert.That(image.BlockBytes).IsEqualTo(32);
        await Assert.That((int)image.Compressed!.Blocks[0]).IsEqualTo(42);
        using var truncated = ImageSource.FromEncoded(data, width: 3, height: 2);
        await Assert.That(truncated.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(truncated.State).IsEqualTo(ImageState.Failed);
        for (int size = 0; size < 148 + (12 * 16); size++)
        {
            bool decoded = ImageCodec.TryDecode(data.AsSpan(0, size), ImageHeader.MaxPixels, out _, out _);
            await Assert.That(decoded).IsFalse();
        }
    }

    [Test]
    public async Task LevelsOutsideTheUploadLimitsStillDecode()
    {
        // A 4096x2048 BC7 level occupies exactly 8 MiB. One more block column exceeds the limit.
        byte[] data = FileWithBlocks(4097, 2048, 4100 * 2048);
        using ImageSource large = Ready(ImageSource.FromEncoded(data));
        await Assert.That(large.BlockBytes).IsEqualTo(0);
        await Assert.That(large.Levels[0].Width).IsEqualTo(4097);
        using ImageSource small = Ready(ImageSource.FromEncoded(FileWithBlocks(20, 16, 320), 4, 4));
        await Assert.That(small.BlockBytes).IsEqualTo(0);
        await Assert.That(small.Levels[0].Width).IsEqualTo(20);
        Put(data, 16, 4096);
        using ImageSource image = Ready(ImageSource.FromEncoded(data, 1024, 512));
        await Assert.That(image.BlockBytes).IsEqualTo(8 * 1024 * 1024);
    }

    private static byte[] TwoColourMip()
    {
        // The full image is black. The 8 by 4 mip has one red block followed by one blue block.
        const int MipOffset = 148 + 64;
        byte[] data = FileWithBlocks(16, 8, 64 + 16, Bc1);
        Put(data, 28, 2);
        data[MipOffset + 1] = 0xf8;
        data[MipOffset + 8] = 31;
        return data;
    }

    [Test]
    public async Task LoadAndExportUseTheSelectedMipButLayoutSeesTheOriginal()
    {
        byte[] data = TwoColourMip();
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, data);
            using ImageSource image = Ready(ImageSource.Load(path, width: 7, height: 3, density: 4));
            await Assert.That(image.Path).IsEqualTo(path);
            await Assert.That((image.Size.X, image.Size.Y)).IsEqualTo((4f, 2f));
            await Assert.That(image.BlockBytes).IsEqualTo(16);
            await Assert.That(image.SavePng(path)).IsTrue();
            RgbaImage saved = Png.Load(path);
            await Assert.That((saved.Width, saved.Height)).IsEqualTo((8, 4));
            await Assert.That((int)saved.Pixel(0, 0)[0]).IsEqualTo(255);
            await Assert.That((int)saved.Pixel(7, 3)[2]).IsEqualTo(255);
            await Assert.That(image.HasPixels).IsFalse();

            using ImageSource png = Ready(ImageSource.Load(path, width: 1, height: 1, density: 2));
            await Assert.That((png.Size.X, png.Size.Y)).IsEqualTo((4f, 2f));
            await Assert.That(png.BlockBytes).IsEqualTo(0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task TheDecoderReturnsStraightAlphaButTheAtlasKeepsPremultipliedPixels()
    {
        byte[] data = FileWithBlocks(4, 4, 16, Bc3);
        Put(data, 144, 2);
        data[148] = 132;
        Put(data, 156, 0x8000); // Premultiplied red at alpha 132.
        bool decoded = BuiltInDecoder.Instance.TryDecode(data, out int width, out int height,
            out byte[] rgba, out string? error);
        await Assert.That(decoded).IsTrue().Because(error ?? "");
        await Assert.That((width, height)).IsEqualTo((4, 4));
        await Assert.That((int)rgba[0]).IsEqualTo(255);
        await Assert.That((int)rgba[3]).IsEqualTo(132);
        using ImageSource image = Ready(ImageSource.FromEncoded(data));
        var app = new SceneApp(ui => ui.Image(image, label: "Red").Size(32, 32));
        using var host = new HeadlessHost(app, new HeadlessOptions { Render = false });
        host.Settle();
        await Assert.That((int)image.Levels[0].Pixels[0]).IsEqualTo(132);
        await Assert.That((int)image.ToRgba()!.Pixels[0]).IsEqualTo(255);
    }

    [Test]
    public async Task AFileOverThePixelLimitIsRefusedBeforeAllocatingForIt()
    {
        byte[] data = FileWithBlocks(16384, 16384, 0);
        using var image = ImageSource.FromEncoded(data, width: 4, height: 4);
        await Assert.That(image.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(image.State).IsEqualTo(ImageState.Failed);
        await Assert.That(image.Error).Contains("larger than");
        await Assert.That(ImageCodec.TryDecode(FileWithBlocks(4, 4, 16), 15, out _, out _)).IsFalse();
    }

    [Test, NotInParallel]
    public async Task AnAppCanLeaveDdsOutEvenOnTheDirectPath()
    {
        const string DdsSwitch = "CushtyUI.Imaging.Codecs.Dds";
        AppContext.SetSwitch(DdsSwitch, false);
        try
        {
            using var image = ImageSource.FromEncoded(FileWithBlocks(4, 4, 16), width: 4, height: 4);
            await Assert.That(image.Wait(TimeSpan.FromSeconds(10))).IsTrue();
            await Assert.That(image.State).IsEqualTo(ImageState.Failed);
            await Assert.That(image.Error).Contains("<CushtyImageFormats>png;dds</CushtyImageFormats>");
        }
        finally
        {
            AppContext.SetSwitch(DdsSwitch, true);
        }
    }

    [Test]
    public async Task AnAtlasRequestsPixelsAndRedrawsWhenTheyArrive()
    {
        byte[] data = FileWithBlocks(8, 8, 64 + 16, Bc3);
        Put(data, 28, 2);
        data[148 + 64] = 128; // Blue at half opacity in the small mip.
        data[148 + 72] = 31;
        using ImageSource image = Ready(ImageSource.FromEncoded(data, width: 4, height: 4));
        var app = new SceneApp(ui => ui.Image(image, label: "Blue").Absolute(0, 0).Size(32, 32));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 32, Height = 32, Render = false });
        host.Settle();
        await Assert.That(host.Compositor.LastImageCount).IsEqualTo(1);
        await Assert.That(host.Compositor.Images.EntryCount).IsEqualTo(1);
        await Assert.That(image.Levels[0].Width).IsEqualTo(4);
        byte[] pixels = image.Levels[0].Pixels;
        await Assert.That((int)pixels[2]).IsEqualTo(128);
        await Assert.That((int)pixels[3]).IsEqualTo(128);
    }

    [Test]
    public async Task WebHostUploadsTheDecodedAtlasAfterTheWorkerFinishes()
    {
        byte[] data = FileWithBlocks(4, 4, 8, Bc1);
        data[149] = 0xf8;
        using ImageSource image = Ready(ImageSource.FromEncoded(data));
        var bridge = new FakeWebBridge();
        using var host = new WebHost<int>(new WebPicture(image), bridge, 32, 32);
        host.OnFrame(bridge.Clock);
        bool woke = SpinWait.SpinUntil(() => image.HasPixels && host.IsFrameScheduled, TimeSpan.FromSeconds(5));
        await Assert.That(woke).IsTrue();
        host.OnFrame(bridge.Clock + 0.016);
        await Assert.That(bridge.UploadedImagePixels).IsTrue();
    }

    private sealed class WebPicture(ImageSource image) : IWebApp<int>
    {
        public void Render(Ui<int> ui) => ui.Image(image, label: "Red").Size(32, 32);

        public void Update(int message)
        {
        }
    }

    [Test]
    [Arguments(RendererBackend.Auto)]
    [Arguments(RendererBackend.Vulkan)]
    public async Task TheSelectedMipCoversTheWholePicture(RendererBackend renderer)
    {
        if (renderer == RendererBackend.Vulkan)
        {
            OwnRendererTests.SkipWithout(renderer);
        }

        byte[] data = TwoColourMip();
        using ImageSource image = Ready(ImageSource.FromEncoded(data, width: 8, height: 4, density: 2));
        var app = new SceneApp(ui => ui.Image(image, label: "Red and blue").Absolute(0, 0).Size(64, 32));
        var options = new HeadlessOptions { Width = 64, Height = 32, Renderer = renderer };
        using var host = new HeadlessHost(app, options);
        host.Settle();
        RgbaImage picture = host.Capture();
        await Assert.That((int)picture.Pixel(12, 16)[0]).IsEqualTo(255);
        await Assert.That((int)picture.Pixel(54, 16)[2]).IsEqualTo(255);
        await Assert.That(image.HasPixels).IsEqualTo(host.Compositor.LargestBlockImage == 0);
    }

    [Test]
    [Arguments(Bc1, RendererBackend.D3D11)]
    [Arguments(Bc3, RendererBackend.D3D11)]
    [Arguments(Bc7, RendererBackend.D3D11)]
    [Arguments(Bc1, RendererBackend.Vulkan)]
    [Arguments(Bc3, RendererBackend.Vulkan)]
    [Arguments(Bc7, RendererBackend.Vulkan)]
    [Arguments(Bc1, RendererBackend.Gles)]
    [Arguments(Bc3, RendererBackend.Gles)]
    [Arguments(Bc7, RendererBackend.Gles)]
    [Arguments(Bc1, RendererBackend.Metal)]
    [Arguments(Bc3, RendererBackend.Metal)]
    [Arguments(Bc7, RendererBackend.Metal)]
    public async Task AtlasPixelsMatchDirectUpload(int format, RendererBackend renderer)
    {
        OwnRendererTests.SkipWithout(renderer);

        // One block for every BC7 mode and partition, exercising both index streams and channel rotations.
        const int Width = 64 * 4;
        const int Height = 8 * 4;
        int blockBytes = format == Bc1 ? 8 : 16;
        byte[] data = FileWithBlocks(Width, Height, 64 * 8 * blockBytes, format);
        new Random(8341).NextBytes(data.AsSpan(148));
        if (format == Bc7)
        {
            for (int mode = 0; mode < 8; mode++)
            {
                for (int partition = 0; partition < 64; partition++)
                {
                    int offset = 148 + (((mode * 64) + partition) * 16);
                    int prefix = (1 << mode) | (partition << (mode + 1));
                    int mask = (1 << (mode + 7)) - 1;
                    int start = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
                    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)((start & ~mask) | prefix));
                }
            }
        }

        using ImageSource image = Ready(ImageSource.FromEncoded(data));
        var app = new SceneApp(ui => ui.Image(image, label: "Blocks").Absolute(0, 0).Size(Width, Height));
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = Width,
            Height = Height,
            Renderer = renderer,
        });
        SkipWithoutBlocks(host);
        host.Settle();
        // D3D11 section 19.5.2 allows hardware-dependent interpolation for BC1 and BC3. Use the
        // same reference device on every machine to check those formats to within two display bytes.
        // The other renderers have no such device, so what GPUs are known to differ by is allowed there.
        int allowed = 2;
        if (format != Bc7 && renderer == RendererBackend.D3D11)
        {
            host.Renderer!.RecreateDevice(AdapterUse.Software);
        }
        else if (format != Bc7)
        {
            allowed = 8;
        }

        RgbaImage direct = host.Capture();
        await Assert.That(image.HasPixels).IsFalse();
        await Assert.That(host.Compositor.Images.EntryCount).IsEqualTo(0);

        host.Compositor.LargestBlockImage = Width - 1; // more than the GPU can hold: unpacked instead
        host.Compositor.Invalidate();
        host.Settle();
        await Assert.That(host.Compositor.Images.EntryCount).IsEqualTo(1);
        RgbaImage atlas = host.Capture();
        await Assert.That(OwnRendererTests.LargestDifference(direct, atlas)).IsLessThanOrEqualTo(allowed);

        host.Compositor.LargestBlockImage = Width;
        await Assert.That(OwnRendererTests.LargestDifference(direct, host.Capture())).IsEqualTo(0);
    }

    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task TransparentBlueDoesNotBleedIntoRedWhenFiltering(RendererBackend renderer)
    {
        OwnRendererTests.SkipWithout(renderer);

        // Two BC3 blocks represent the same edge. The left half has alpha 132 and the right is clear.
        // Straight RGB has hidden blue on the right. Premultiplied RGB must have black there.
        static ImageSource Edge(bool premultiplied)
        {
            byte[] data = FileWithBlocks(4, 4, 16, Bc3);
            Put(data, 144, premultiplied ? 2 : 1);
            data[148] = 132;
            // Each row selects endpoints 0, 0, 1, 1 with three bits per alpha and two per colour.
            ReadOnlySpan<byte> indices = [0x40, 0x02, 0x24, 0x40, 0x02, 0x24];
            indices.CopyTo(data.AsSpan(150));
            Put(data, 156, premultiplied ? 0x8000 : 0x001ff800); // RGB565 red and black or red and blue.
            Put(data, 160, 0x50505050);
            return Ready(ImageSource.FromEncoded(data));
        }

        using ImageSource straight = Edge(false);
        using ImageSource premultiplied = Edge(true);
        var app = new SceneApp(ui =>
        {
            ui.Image(straight, id: 1, label: "Straight").Absolute(0, 0).Size(32, 32);
            ui.Image(premultiplied, id: 2, label: "Premultiplied").Absolute(32, 0).Size(32, 32);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 64,
            Height = 32,
            Renderer = renderer,
        });
        host.Settle();
        RgbaImage pixels = host.Capture();
        await Assert.That(pixels.Pixel(4, 16)[0] - pixels.Pixel(27, 16)[0]).IsGreaterThan(90);
        for (int x = 0; x < 32; x++)
        {
            for (int channel = 0; channel < 4; channel++)
            {
                int difference = pixels.Pixel(x, 16)[channel] - pixels.Pixel(x + 32, 16)[channel];
                await Assert.That(Math.Abs(difference)).IsLessThanOrEqualTo(2);
            }
        }
    }

    // White lines four texels wide on black, 32 apart: an even dark grey once they are too fine to see.
    private static byte[] FineLines(int size)
    {
        int across = size / 4;
        byte[] data = FileWithBlocks(size, size, across * across * 8, Bc1);
        for (int block = 0; block < across * across; block += 8)
        {
            data.AsSpan(148 + (block * 8), 2).Fill(255);
        }

        return data;
    }

    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task ALargePictureDrawnSmallHasNoStripes(RendererBackend renderer)
    {
        OwnRendererTests.SkipWithout(renderer);
        using ImageSource image = Ready(ImageSource.FromEncoded(FineLines(2048)));
        var app = new SceneApp(ui => ui.Image(image, label: "Lines").Absolute(0, 0).Size(60, 60));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 60, Height = 60, Renderer = renderer });
        host.Settle();
        RgbaImage picture = host.Capture();
        int darkest = 255;
        int brightest = 0;
        for (int x = 2; x < 58; x++)
        {
            int red = picture.Pixel(x, 30)[0];
            darkest = Math.Min(darkest, red);
            brightest = Math.Max(brightest, red);
        }

        await Assert.That(darkest).IsGreaterThan(0);
        await Assert.That(brightest - darkest).IsLessThanOrEqualTo(4);
    }

    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task APictureThatShrinksIsNeverMissing(RendererBackend renderer)
    {
        OwnRendererTests.SkipWithout(renderer);
        using ImageSource image = Ready(ImageSource.FromEncoded(FineLines(256)));
        int size = 200;
        var app = new SceneApp(ui => ui.Image(image, label: "Lines").Absolute(0, 0).Size(size, size));
        var options = new HeadlessOptions { Width = 200, Height = 200, Renderer = renderer };
        using var host = new HeadlessHost(app, options);
        SkipWithoutBlocks(host);
        host.Settle();
        await Assert.That(image.HasPixels).IsFalse(); // near its own size: the blocks alone, nothing decoded
        size = 40;
        app.Rerender();
        host.Pump();
        await Assert.That(host.Compositor.LastImageCount).IsEqualTo(1);
        host.Settle();
        await Assert.That(image.HasPixels).IsTrue();
        await Assert.That(host.Compositor.LastImageCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task ImagesAlternateWithTheAtlasAndSurviveDeviceReplacement(RendererBackend renderer)
    {
        OwnRendererTests.SkipWithout(renderer);

        byte[] red = FileWithBlocks(4, 4, 8, Bc1);
        red[149] = 0xf8; // BC1 RGB565 endpoint, all indices zero
        byte[] blue = FileWithBlocks(4, 4, 16, Bc3);
        blue[148] = 128;
        blue[156] = 31;
        // BC7 mode 6, both endpoints white with their low bits set, all indices zero.
        byte[] white = FileWithBlocks(4, 4, 16);
        white[148] = 0xc0;
        white.AsSpan(149, 7).Fill(255);
        white[156] = 1;
        using ImageSource redImage = Ready(ImageSource.FromEncoded(red));
        using var greenImage = ImageSource.FromPixels(1, 1, [0, 255, 0, 255]);
        using ImageSource blueImage = Ready(ImageSource.FromEncoded(blue));
        using ImageSource whiteImage = Ready(ImageSource.FromEncoded(white));
        var app = new SceneApp(ui =>
        {
            ui.Image(redImage, id: 1, label: "Red").Absolute(0, 0).Size(32, 32);
            ui.Image(greenImage, id: 2, label: "Green").Absolute(32, 0).Size(32, 32);
            ui.Image(blueImage, id: 3, label: "Blue").Absolute(64, 0).Size(32, 32);
            ui.Image(redImage, id: 4, label: "Red again").Absolute(96, 0).Size(32, 32);
            ui.Image(whiteImage, id: 5, label: "White").Absolute(128, 0).Size(32, 32);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 160,
            Height = 32,
            Renderer = renderer,
        });
        SkipWithoutBlocks(host);
        host.Settle();
        RgbaImage before = host.Capture();
        await Assert.That((int)before.Pixel(16, 16)[0]).IsEqualTo(255);
        await Assert.That((int)before.Pixel(48, 16)[1]).IsEqualTo(255);
        await Assert.That((int)before.Pixel(80, 16)[2]).IsBetween(125, 160);
        await Assert.That((int)before.Pixel(112, 16)[0]).IsEqualTo(255);
        await Assert.That((int)before.Pixel(144, 16)[0]).IsEqualTo(255);
        await Assert.That((int)before.Pixel(144, 16)[1]).IsEqualTo(255);
        await Assert.That((int)before.Pixel(144, 16)[2]).IsEqualTo(255);
        await Assert.That(host.Compositor.Images.EntryCount).IsEqualTo(1);

        IRenderer drawing = host.Renderer!;
        drawing.ForceDeviceLoss();
        await Assert.That(drawing.BeginFrame()).IsEqualTo(FrameStatus.DeviceLost);
        drawing.RecreateDevice(drawing.IsSoftware ? AdapterUse.Software : AdapterUse.GpuOnly);
        await Assert.That(OwnRendererTests.LargestDifference(before, host.Capture())).IsLessThanOrEqualTo(2);
    }

    // Each picture is a draw of its own with the atlas's between: more of both than a frame makes room for at first.
    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task ManyPicturesInAFrameEachKeepTheirOwn(RendererBackend renderer)
    {
        OwnRendererTests.SkipWithout(renderer);

        const int Count = 40;
        const int Side = 8;
        var pictures = new ImageSource[Count];
        for (int i = 0; i < Count; i++)
        {
            byte[] file = FileWithBlocks(4, 4, 8, Bc1);
            file[149] = (byte)(i % 2 == 0 ? 0xf8 : 0x07); // the first colour's high byte: red, or most of green
            pictures[i] = Ready(ImageSource.FromEncoded(file));
        }

        using var blue = ImageSource.FromPixels(1, 1, [0, 0, 255, 255]);
        var app = new SceneApp(ui =>
        {
            for (int i = 0; i < Count; i++)
            {
                ui.Image(pictures[i], id: i, label: "Compressed").Absolute(2 * i * Side, 0).Size(Side, Side);
                ui.Image(blue, id: Count + i, label: "Blue").Absolute(((2 * i) + 1) * Side, 0).Size(Side, Side);
            }
        });
        var options = new HeadlessOptions { Width = 2 * Count * Side, Height = Side, Renderer = renderer };
        using var host = new HeadlessHost(app, options);
        SkipWithoutBlocks(host);
        host.Settle();
        for (int frame = 0; frame < 4; frame++) // past the frames the GPU works on at once, whose sets are used again
        {
            RgbaImage shown = host.Capture();
            for (int i = 0; i < Count; i++)
            {
                int middle = (2 * i * Side) + (Side / 2);
                await Assert.That((int)shown.Pixel(middle, 4)[i % 2]).IsGreaterThan(200);
                await Assert.That((int)shown.Pixel(middle, 4)[1 - (i % 2)]).IsLessThan(40);
                await Assert.That((int)shown.Pixel(middle + Side, 4)[2]).IsEqualTo(255);
            }
        }

        // One let go of while it's on screen leaves its place empty, and the rest as they were.
        pictures[0].Dispose();
        RgbaImage without = host.Capture();
        await Assert.That((int)without.Pixel(Side / 2, 4)[0]).IsLessThan(255);
        await Assert.That((int)without.Pixel((2 * Side) + (Side / 2), 4)[1]).IsGreaterThan(200);
        foreach (ImageSource picture in pictures)
        {
            picture.Dispose();
        }
    }
}
