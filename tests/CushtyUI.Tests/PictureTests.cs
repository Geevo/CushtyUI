using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform.Win32;
using CushtyUI.Rendering;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A button that copies a picture, and whether it did.
internal sealed partial class CopyApp(ImageSource picture) : App
{
    private string _status = "Nothing yet";

    protected override void Render()
    {
        Button("Copy", CopyCommand);
        Text(_status);
    }

    [Command]
    private void Copy() => _status = SetClipboard(picture) ? "Copied" : "Not copied";
}

/// <summary>A picture enlarged with sharp pixels, and one copied to the clipboard.</summary>
public class PictureTests
{
    private const int Side = 4, Room = 200;

    // Black and white squares, a pixel each.
    private static ImageSource Squares()
    {
        byte[] pixels = new byte[Side * Side * 4];
        for (int pixel = 0; pixel < Side * Side; pixel++)
        {
            byte shade = (pixel % Side + pixel / Side) % 2 == 0 ? (byte)255 : (byte)0;
            pixels.AsSpan(pixel * 4, 3).Fill(shade);
            pixels[(pixel * 4) + 3] = 255;
        }

        return ImageSource.FromPixels(Side, Side, pixels);
    }

    private static HeadlessHost Open(SceneApp app, FontLibrary fonts, RendererBackend backend = default) =>
        new(app, new HeadlessOptions { Width = Room, Height = Room, Fonts = fonts, Renderer = backend });

    // How many pixels across a row of squares are neither black nor white.
    private static int Blended(RgbaImage shot, int y, int from, int to)
    {
        int blended = 0;
        for (int x = from; x < to; x++)
        {
            blended += shot.Pixel(x, y)[0] is > 2 and < 253 ? 1 : 0;
        }

        return blended;
    }

    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(TestBackend.SdlGpu)]
    public async Task APixelatedPictureKeepsEachPixelOneColour(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        using FontLibrary fonts = Headless.BundledFonts();
        ImageSource squares = Squares();
        bool sharp = false;
        float side = 160;
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(new ColorF(0, 0, 0));
            ui.Image(squares, id: 1, label: "Squares").Absolute(0, 0).Size(side, side).Pixelated(sharp);
        });
        using HeadlessHost host = Open(app, fonts, backend);
        host.Settle();
        await Assert.That(Blended(host.Capture(), 20, 0, 160)).IsGreaterThan(40);

        sharp = true;
        app.Rerender();
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(Blended(shot, 20, 0, 160)).IsEqualTo(0);
        int[] corners = [shot.Pixel(0, 0)[0], shot.Pixel(39, 39)[0], shot.Pixel(40, 39)[0], shot.Pixel(159, 159)[0]];
        await Assert.That(string.Join(' ', corners)).IsEqualTo("255 255 0 255");

        side = 150; // 37.5 a pixel: one blended pixel where an edge falls inside it
        app.Rerender();
        host.Settle();
        await Assert.That(Blended(host.Capture(), 20, 0, 150)).IsBetween(1, 2);
    }

    [Test]
    public async Task ACroppedAndAScaledPictureStaySharp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ImageSource squares = Squares();
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(new ColorF(0, 0, 0));
            ui.Image(squares, id: 1, label: "Cropped").Absolute(0, 0).Size(160, 80).Fit(ImageFit.Cover).Pixelated();
            ui.Image(squares, id: 2, label: "Scaled").Absolute(60, 120).Size(40, 40).Scale(2).Pixelated();
        });
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(Blended(shot, 20, 0, 160)).IsEqualTo(0);
        await Assert.That(Blended(shot, 110, 41, 119)).IsEqualTo(0);
        int whites = 0;
        for (int x = 40; x < 120; x++)
        {
            whites += shot.Pixel(x, 110)[0] > 250 ? 1 : 0;
        }

        await Assert.That(whites).IsEqualTo(40); // two of its four squares, 20 wide each
    }

    [Test]
    public async Task ACopiedPictureKeepsItsPixels()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        byte[] pixels = [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 0, 0, 10, 20, 30, 255];
        var picture = ImageSource.FromPixels(2, 2, (byte[])pixels.Clone());
        using HeadlessHost host = CommandTests.Open(new CopyApp(picture), fonts);
        host.Settle();
        host.TextInput.Clipboard = "words";

        host.Click("Copy", Role.Button);
        await Assert.That(host.Find("Copied", Role.Text)).IsNotNull();
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("");
        byte[] copied = host.TextInput.ClipboardImage!;
        ImageSource pasted = ImageSource.FromEncoded(copied);
        await Eventually(() => pasted.State == ImageState.Ready);
        RgbaImage back = pasted.ToRgba()!;
        await Assert.That($"{back.Width} x {back.Height}").IsEqualTo("2 x 2");
        await Assert.That(back.Pixels.SequenceEqual(pixels)).IsTrue();
    }

    [Test]
    [Arguments(700, 500)] // a little over a megabyte: two pieces, the second short
    [Arguments(1024, 1365)] // four pieces
    public async Task ABigPictureIsWrittenInPiecesAndReadWhole(int width, int height)
    {
        var picture = new RgbaImage(width, height);
        var random = new Random(1);
        for (int i = 0; i < picture.Pixels.Length; i++)
        {
            picture.Pixels[i] = (byte)((i / 4 % width / 8) + random.Next(3)); // near enough a photo's
        }

        RgbaImage read = Png.Read(new MemoryStream(Png.Encode(picture)));
        await Assert.That(read.Pixels.SequenceEqual(picture.Pixels)).IsTrue();
        var zlib = new System.IO.Compression.ZLibStream(
            new MemoryStream(Deflate.Compress(picture.Pixels)), System.IO.Compression.CompressionMode.Decompress);
        var unpacked = new MemoryStream();
        await zlib.CopyToAsync(unpacked);
        await Assert.That(unpacked.ToArray().SequenceEqual(picture.Pixels)).IsTrue();
    }

    [Test]
    public async Task APictureThatFailedLeavesTheClipboardAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ImageSource broken = ImageSource.FromEncoded([1, 2, 3]);
        using HeadlessHost host = CommandTests.Open(new CopyApp(broken), fonts);
        host.Settle();
        host.TextInput.Clipboard = "words";
        await Eventually(() => broken.State != ImageState.Loading);

        host.Click("Copy", Role.Button);
        await Assert.That(host.Find("Not copied", Role.Text)).IsNotNull();
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("words");
    }

    [Test]
    public async Task APictureTheClipboardRefusesIsNotCopied()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new CopyApp(ImageSource.FromPixels(1, 1, [255, 0, 0, 255])), fonts);
        host.Settle();
        host.TextInput.ClipboardRefuses = true;
        host.Click("Copy", Role.Button);
        await Assert.That(host.Find("Not copied", Role.Text)).IsNotNull();
        await Assert.That(host.TextInput.ClipboardImage).IsNull();
    }

    [Test]
    public async Task TheBitmapBesideItIsTheRightWayUpOnWhite()
    {
        var picture = new RgbaImage(1, 2);
        byte[] pixels = [255, 0, 0, 255, 0, 0, 0, 0]; // red above, nothing below
        pixels.CopyTo(picture.Pixels, 0);
        byte[] file = Win32Clipboard.BitmapFile(Win32Clipboard.Bitmap(picture))!;

        ImageSource read = ImageSource.FromEncoded(file);
        await Eventually(() => read.State == ImageState.Ready);
        byte[] shown = read.ToRgba()!.Pixels;
        await Assert.That(string.Join(' ', shown)).IsEqualTo("255 0 0 255 255 255 255 255");
    }

    private static async Task Eventually(Func<bool> met)
    {
        for (int wait = 0; wait < 200 && !met(); wait++)
        {
            await Task.Delay(10);
        }

        await Assert.That(met()).IsTrue();
    }
}
