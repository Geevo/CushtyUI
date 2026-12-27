using System.Buffers.Binary;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Rendering;

namespace CushtyUI.Tests;

public class DdsTests
{
    // Write the DXGI values from the file format independently of the reader.
    private const int Bc1 = 71;
    private const int Bc3 = 77;
    private const int Bc7 = 98;

    private static void Put(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

    private static byte[] FileWithBlocks(int width, int height, int length, int format = Bc7)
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

    [Test]
    [Arguments(Bc1, 16)]
    [Arguments(Bc3, 32)]
    [Arguments(Bc7, 32)]
    public async Task TheEdgeBlockIsPaddedButTheImageIsNot(int format, int bytes)
    {
        byte[] data = FileWithBlocks(7, 3, bytes, format);
        using ImageSource image = ImageSource.FromDds(data, 7, 3)!;
        await Assert.That(image.PixelWidth).IsEqualTo(7);
        await Assert.That(image.PixelHeight).IsEqualTo(3);
        await Assert.That(image.BlockBytes).IsEqualTo(bytes);
        await Assert.That(image.Wait(TimeSpan.Zero)).IsTrue();
        await Assert.That(image.ToRgba()).IsNull();
        await Assert.That(ImageSource.FromDds(data.AsSpan(0, data.Length - 1), 7, 3)).IsNull();
    }

    [Test]
    [Arguments("DXT1", 8)]
    [Arguments("DXT5", 16)]
    public async Task LegacyBlocksFollowTheShortHeader(string tag, int bytes)
    {
        byte[] data = FileWithBlocks(4, 4, 0);
        System.Text.Encoding.ASCII.GetBytes(tag, data.AsSpan(84));
        data[128] = 55;
        using ImageSource image = ImageSource.FromDds(data.AsSpan(0, 128 + bytes), 4, 4)!;
        await Assert.That((int)image.Compressed!.Blocks[0]).IsEqualTo(55);
        await Assert.That(image.BlockBytes).IsEqualTo(bytes);
    }

    [Test]
    public async Task TheSmallestCoveringMipOwnsItsBytes()
    {
        byte[] data = FileWithBlocks(16, 16, 256 + 64 + 16);
        Put(data, 28, 3);
        data[148 + 256] = 42;
        using ImageSource image = ImageSource.FromDds(data, 5, 6)!;
        Array.Clear(data);
        await Assert.That(image.PixelWidth).IsEqualTo(8);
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
    public async Task AnUnsupportedHeaderLeavesDecodingToTheCaller(int offset, int value)
    {
        byte[] data = FileWithBlocks(4, 4, 16);
        Put(data, offset, value);
        await Assert.That(ImageSource.FromDds(data, 4, 4)).IsNull();
    }

    [Test]
    public async Task BothDimensionsMustFitAndTheChosenMipMustBeComplete()
    {
        // BC7 levels 13x9, 6x4 and 3x2 take 12, 2 and 1 blocks. Only the last is too short.
        byte[] data = FileWithBlocks(13, 9, 15 * 16);
        Put(data, 28, 3);
        await Assert.That(ImageSource.FromDds(data, 0, 3)).IsNull();
        await Assert.That(ImageSource.FromDds(data, 3, -1)).IsNull();
        data[148 + (12 * 16)] = 42;
        using ImageSource image = ImageSource.FromDds(data, 3, 3)!;
        await Assert.That(image.PixelWidth).IsEqualTo(6);
        await Assert.That(image.PixelHeight).IsEqualTo(4);
        await Assert.That(image.BlockBytes).IsEqualTo(32);
        await Assert.That((int)image.Compressed!.Blocks[0]).IsEqualTo(42);
        for (int size = 0; size < 148 + (14 * 16); size++)
        {
            await Assert.That(ImageSource.FromDds(data.AsSpan(0, size), 3, 3)).IsNull();
        }
    }

    [Test]
    public async Task LimitsApplyToTheSelectedLevel()
    {
        // A 4096x2048 BC7 level occupies exactly 8 MiB. One more block column exceeds the limit.
        byte[] data = FileWithBlocks(4097, 2048, 4100 * 2048);
        await Assert.That(ImageSource.FromDds(data, 4097, 2048)).IsNull();
        Put(data, 16, 4096);
        await Assert.That(ImageSource.FromDds(data, 1023, 512)).IsNull();
        await Assert.That(ImageSource.FromDds(data, 1024, 511)).IsNull();
        using ImageSource image = ImageSource.FromDds(data, 1024, 512)!;
        await Assert.That(image.BlockBytes).IsEqualTo(8 * 1024 * 1024);
    }

    [Test]
    public async Task TransparentBlueDoesNotBleedIntoRedWhenFiltering()
    {
        OwnRendererTests.SkipWithout(RendererBackend.D3D11);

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
            return ImageSource.FromDds(data, 4, 4)!;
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
            Renderer = RendererBackend.D3D11,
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

    [Test]
    public async Task ImagesAlternateWithTheAtlasAndSurviveDeviceReplacement()
    {
        OwnRendererTests.SkipWithout(RendererBackend.D3D11);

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
        using ImageSource redImage = ImageSource.FromDds(red, 4, 4)!;
        using var greenImage = ImageSource.FromPixels(1, 1, [0, 255, 0, 255]);
        using ImageSource blueImage = ImageSource.FromDds(blue, 4, 4)!;
        using ImageSource whiteImage = ImageSource.FromDds(white, 4, 4)!;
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
            Renderer = RendererBackend.D3D11,
        });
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

        IRenderer renderer = host.Renderer!;
        renderer.ForceDeviceLoss();
        await Assert.That(renderer.BeginFrame()).IsEqualTo(FrameStatus.DeviceLost);
        renderer.RecreateDevice(AdapterUse.Software);
        await Assert.That(OwnRendererTests.LargestDifference(before, host.Capture())).IsLessThanOrEqualTo(2);
    }
}
