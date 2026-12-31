using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Rendering;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// The pictures a window shows are on one page, which doubles when it's full. The texture it's drawn from is copied on
// the GPU then, and only the pictures added are sent, so each has to come out right: those there before, those added
// in the frame that made it grow, before it did and after, and those from before it grew twice.
public class PicturePageGrowsTests
{
    private const int Width = 920;
    private const int Height = 1330;

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task EachPictureIsRightAfterThePageGrows(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        using var page = new Wall(backend);
        page.Hang(0, 0, 100);
        page.Hang(110, 0, 100);
        await Assert.That(page.Size).IsEqualTo(256);
        await Assert.That(page.Wrong()).IsEmpty();

        // The first of these fits the page as it is, and hasn't been sent when the second makes it grow.
        page.Hang(220, 0, 80, draw: false);
        page.Hang(0, 110, 300);
        await Assert.That(page.Size).IsEqualTo(512);
        await Assert.That(page.Wrong()).IsEmpty();

        // Two growths in one frame, with one waiting to be sent again.
        page.Hang(310, 0, 90, draw: false);
        page.Hang(310, 110, 600, draw: false);
        page.Hang(0, 720, 600);
        await Assert.That(page.Size).IsEqualTo(2048);
        await Assert.That(page.Wrong()).IsEmpty();
    }

    [Test]
    [NotInParallel]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    public async Task OnlyThePicturesAddedAreSentWhenThePageGrows(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        using var page = new Wall(backend);
        page.Hang(310, 110, 600);
        long before = page.Sent;
        page.Hang(0, 720, 600);

        await Assert.That(page.Size).IsEqualTo(2048);
        await Assert.That(page.Sent - before).IsEqualTo(600 * 600 * 4);
        await Assert.That(page.Wrong()).IsEmpty();
    }

    // A new device's texture has nothing to copy, also when the page grew before it was sent.
    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11, false)]
    [Arguments(RendererBackend.D3D11, true)]
    [Arguments(RendererBackend.Vulkan, false)]
    [Arguments(RendererBackend.Vulkan, true)]
    [Arguments(RendererBackend.Gles, true)]
    [Arguments(RendererBackend.Metal, true)]
    public async Task ThePageIsSentWholeToANewDevice(RendererBackend backend, bool grows)
    {
        OwnRendererTests.SkipWithout(backend);
        using var page = new Wall(backend);
        page.Hang(0, 0, 100);
        page.Hang(0, 110, 300);
        page.LoseDevice();
        if (grows)
        {
            page.Grow();
        }

        long before = page.Sent;
        page.Send();
        await Assert.That(page.Size).IsEqualTo(grows ? 1024 : 512);
        await Assert.That(page.Sent - before).IsGreaterThanOrEqualTo(page.UsedBytes);

        page.Hang(310, 0, 90);
        await Assert.That(page.Wrong()).IsEmpty();
    }

    [Test]
    public async Task APageKeepsWhatWasntTakenAsItGrows()
    {
        var page = new AtlasPage(4, initialSize: 64, maxSize: 256);
        Add(page, 20);
        int taken = page.Taken;
        Add(page, 100);
        await Assert.That(page.Size).IsEqualTo(128);
        await Assert.That(page.Taken).IsEqualTo(taken); // it grew, and nobody took what changed

        await Assert.That(page.TryTakeDirty(out int x, out int y, out int width, out int height)).IsTrue();
        await Assert.That((x, y)).IsEqualTo((0, 0));
        await Assert.That(width).IsEqualTo(100);
        await Assert.That(height).IsGreaterThan(100); // both, one under the other
        await Assert.That(page.Taken).IsNotEqualTo(taken);

        taken = page.Taken;
        await Assert.That(page.TryTakeDirty(out _, out _, out _, out _)).IsFalse();
        await Assert.That(page.Taken).IsEqualTo(taken);
        page.Clear();
        await Assert.That(page.Taken).IsNotEqualTo(taken);
    }

    private static void Add(AtlasPage page, int side)
    {
        if (page.Allocate(side, side, out int x, out int y))
        {
            page.Blit(new byte[side * side * 4], side, side, x, y);
        }
    }

    /// <summary>A window that shows pictures at their own size, each pixel of each its own colour.</summary>
    private sealed class Wall : IDisposable
    {
        private readonly List<(ImageSource Picture, int X, int Y, int Side)> _pictures = [];
        private readonly FontLibrary _fonts = Headless.BundledFonts();
        private readonly SceneApp _app;
        private readonly HeadlessHost _host;

        public Wall(RendererBackend backend)
        {
            _app = new SceneApp(Show);
            var options = new HeadlessOptions { Width = Width, Height = Height, Fonts = _fonts, Renderer = backend };
            _host = new HeadlessHost(_app, options);
        }

        public int Size => Page.Size;

        public long Sent => _host.Renderer!.AtlasUploadBytes;

        public long UsedBytes => (long)Page.Size * Page.UsedHeight * Page.BytesPerPixel;

        private AtlasPage Page => _host.Compositor.Images.Page;

        public void Hang(int x, int y, int side, bool draw = true)
        {
            byte[] pixels = new byte[side * side * 4];
            for (int i = 0; i < side * side; i++)
            {
                ColourOf(_pictures.Count, i % side, i / side).CopyTo(pixels.AsSpan(i * 4));
            }

            _pictures.Add((ImageSource.FromPixels(side, side, pixels), x, y, side));
            if (draw)
            {
                _app.Rerender();
                _host.Settle();
            }
        }

        public void LoseDevice()
        {
            _host.Renderer!.ForceDeviceLoss();
            _host.Renderer.BeginFrame();
            _host.Renderer.RecreateDevice(AdapterUse.Display);
        }

        public void Grow() => Page.Allocate(Page.Size, 1, out _, out _); // too wide for it as it is

        /// <summary>Sends the page as the render loop does after a new device, before a frame is drawn.</summary>
        public void Send() => _host.Renderer!.Prepare(0, null, _host.Compositor.Images);

        /// <summary>The first pixel that's wrong of each picture that has one.</summary>
        public List<string> Wrong()
        {
            RgbaImage shown = _host.Capture();
            List<string> wrong = [];
            for (int index = 0; index < _pictures.Count; index++)
            {
                (_, int left, int top, int side) = _pictures[index];
                for (int i = 0; i < side * side; i++)
                {
                    (int x, int y) = (i % side, i / side);
                    ReadOnlySpan<byte> pixel = shown.Pixels.AsSpan((((top + y) * Width) + left + x) * 4, 4);
                    if (!pixel.SequenceEqual(ColourOf(index, x, y)))
                    {
                        wrong.Add($"picture {index} at {x}, {y}: {Convert.ToHexString(pixel)}");
                        break;
                    }
                }
            }

            return wrong;
        }

        public void Dispose()
        {
            _host.Dispose();
            _fonts.Dispose();
            foreach ((ImageSource picture, _, _, _) in _pictures)
            {
                picture.Dispose();
            }
        }

        private static byte[] ColourOf(int picture, int x, int y) =>
            [(byte)(x + (picture * 37)), (byte)(y + (picture * 11)), (byte)(40 + (picture * 30)), 255];

        private void Show(Ui<Msg> ui)
        {
            for (int index = 0; index < _pictures.Count; index++)
            {
                (ImageSource picture, int x, int y, int side) = _pictures[index];
                ui.Image(picture, id: index, label: "Picture").Absolute(x, y).Size(side, side);
            }
        }
    }
}
