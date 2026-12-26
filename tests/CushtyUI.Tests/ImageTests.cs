using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

internal static class TestImages
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Images", name);

    private static readonly Lazy<ImageSource> LazyPhoto = new(() => Ready(ImageSource.Load(PathOf("photo.jpg"))));
    private static readonly Lazy<ImageSource> LazyBadge = new(() => Ready(ImageSource.Load(PathOf("badge.png"))));

    /// <summary>
    /// 600×400 JPEG: sky, sun, hills, and a block of 1 px stripes that aliases if drawn small without mips.
    /// </summary>
    public static ImageSource Photo => LazyPhoto.Value;

    /// <summary>64×64 PNG with soft, partly transparent edges.</summary>
    public static ImageSource Badge => LazyBadge.Value;

    public static void InstallDecoder() => ImageSource.InstallDefaultDecoder();

    private static ImageSource Ready(ImageSource source)
    {
        if (!source.Wait(TimeSpan.FromSeconds(10)) || source.State != ImageState.Ready)
        {
            throw new InvalidOperationException(source.ToString());
        }

        return source;
    }

    static TestImages() => InstallDecoder();
}

public class ImageTests
{
    private static HeadlessHost Host(Action<Ui<Msg>> render, int width = 400, int height = 300, bool gpu = true,
        FontLibrary? fonts = null) =>
        new(new SceneApp(render), new HeadlessOptions { Width = width, Height = height, Fonts = fonts, Render = gpu });

    [Test]
    public async Task JpegAndPngDecodeOffThreadWithAMipChain()
    {
        ImageSource photo = TestImages.Photo;
        await Assert.That(ImageSource.Decoder).IsEqualTo(BuiltInDecoder.Instance);
        await Assert.That(photo.PixelWidth).IsEqualTo(600);
        await Assert.That(photo.PixelHeight).IsEqualTo(400);
        // 600 → 300 → 150 → 75 → 38 → 19 → 10 → 5 → 3 → 2 → 1
        ReadOnlySpan<ImageLevel> levels = photo.Levels;
        int count = levels.Length;
        int w1 = levels[1].Width, h1 = levels[1].Height, wl = levels[^1].Width, hl = levels[^1].Height;
        await Assert.That(count).IsEqualTo(10);
        await Assert.That((w1, h1)).IsEqualTo((300, 200));
        await Assert.That((wl, hl)).IsEqualTo((2, 1));

        // Premultiplied: a half-transparent pixel's colour is at most its alpha.
        ImageSource badge = TestImages.Badge;
        byte[] pixels = badge.Levels[0].Pixels;
        int premultipliedOk = 0, partial = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] is 0 or 255)
            {
                continue;
            }

            partial++;
            if (pixels[i] <= pixels[i + 3] && pixels[i + 1] <= pixels[i + 3] && pixels[i + 2] <= pixels[i + 3])
            {
                premultipliedOk++;
            }
        }

        await Assert.That(partial).IsGreaterThan(100);
        await Assert.That(premultipliedOk).IsEqualTo(partial);
    }

    // A photo and its thumbnails, larger together than the 4096 px atlas: the frame used to draw one image in another's
    // place. Now the photo is drawn from half its size until there's room for all of it again.
    [Test]
    public async Task ImagesThatDoNotFitTheAtlasTogetherAreEachDrawn()
    {
        using ImageSource photo = Plain(4000, 2800, 20);
        ImageSource[] thumbs = [Plain(1600, 1200, 80), Plain(1600, 1200, 140), Plain(1600, 1200, 200)];
        int shown = thumbs.Length;
        var app = new SceneApp(ui =>
        {
            ui.Image(photo).Id(1).Label("Photo").Absolute(0, 0).Size(4000, 2800);
            for (int thumb = 0; thumb < shown; thumb++)
            {
                ui.Image(thumbs[thumb]).Id(10 + thumb).Label("Thumb").Absolute(thumb * 200, 300).Size(1600, 1200);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600 });
        host.Settle();
        RgbaImage picture = host.Capture();
        string greys = $"{Grey(picture, 400, 100)} {Grey(picture, 100, 400)} {Grey(picture, 300, 400)} "
            + $"{Grey(picture, 500, 400)}";
        await Assert.That(greys).IsEqualTo("20 80 140 200");
        await Assert.That(PhotoLevel()).IsEqualTo(1);

        shown = 0;
        app.Invalidate();
        host.Settle();
        host.Capture();
        await Assert.That(PhotoLevel()).IsEqualTo(0);
        foreach (ImageSource thumb in thumbs)
        {
            thumb.Dispose();
        }

        int PhotoLevel() => host.Compositor.Images.ChooseLevel(photo, 4000, 2800);
    }

    private static int Grey(RgbaImage picture, int x, int y) => picture.Pixel(x, y)[0];

    private static ImageSource Plain(int width, int height, byte grey)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = i % 4 == 3 ? byte.MaxValue : grey;
        }

        return ImageSource.FromPixels(width, height, pixels);
    }

    // An SVG file decodes, with a viewBox or with only a size: a red circle on nothing, the size the file gives, red
    // in the middle and clear in the corners.
    [Test]
    [Arguments("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 100\">")]
    [Arguments("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\">")]
    public async Task AnSvgDecodesAtItsOwnSize(string open)
    {
        IImageDecoder decoder = BuiltInDecoder.Instance;
        string circle = "<circle cx=\"50\" cy=\"50\" r=\"40\" fill=\"#f00\"/></svg>";
        byte[] svg = System.Text.Encoding.UTF8.GetBytes(open + circle);
        bool decoded = decoder.TryDecode(svg, out int width, out int height, out byte[] rgba, out string? error);
        await Assert.That(decoded).IsTrue().Because(error ?? "");
        await Assert.That((width, height)).IsEqualTo((100, 100));
        int middle = ((50 * width) + 50) * 4;
        await Assert.That((rgba[middle], rgba[middle + 1], rgba[middle + 2], rgba[middle + 3]))
            .IsEqualTo(((byte)255, (byte)0, (byte)0, (byte)255));
        await Assert.That(rgba[3]).IsEqualTo((byte)0);
    }

    [Test]
    public async Task AFileThatIsMissingOrNotAnImageFailsAndSaysWhy()
    {
        TestImages.InstallDecoder();
        using ImageSource broken = ImageSource.Load(TestImages.PathOf("broken.png"));
        using ImageSource missing = ImageSource.Load(TestImages.PathOf("nope.png"));
        await Assert.That(broken.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(missing.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(broken.State).IsEqualTo(ImageState.Failed);
        await Assert.That(missing.State).IsEqualTo(ImageState.Failed);
        await Assert.That(broken.Error).Contains("broken.png: ");
        await Assert.That(missing.Error).Contains("nope.png");
        await Assert.That(broken.Levels.Length).IsEqualTo(0);

        // In a window: nothing drawn, laid out at its fixed size only, and the dump says so.
        using var host = Host(ui =>
        {
            ui.Root.Pad(10).Gap(10);
            ui.Image(broken).Id(1).Width(100).Label("Broken");
            ui.Image(TestImages.Badge).Id(2).Label("Badge");
        }, gpu: false);
        host.Settle();
        await Assert.That(host.Compositor.LastImageCount).IsEqualTo(1);
        string dump = host.Dump();
        await Assert.That(dump).Contains("image \"Broken\" failed hidden id=1");
        await Assert.That(dump).Contains("image \"Badge\" id=2");
    }

    [Test]
    public async Task LayoutFollowsTheImageOnceItLoads()
    {
        TestImages.InstallDecoder();
        using ImageSource photo = ImageSource.Load(TestImages.PathOf("photo.jpg"));
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(0).AlignItems(Align.Start);
            ui.Image(photo).Id(1).Width(150).Label("Photo");     // height from the aspect ratio
            ui.Image(photo).Id(2).Height(50).Label("Photo 2");   // width from the aspect ratio
            ui.Image(photo).Id(3).MaxWidth(120).Label("Photo 3"); // natural size scaled down, aspect kept
            ui.Image(photo).Id(4).Label("Photo 4");               // natural size
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 900, Render = false });
        host.Settle();
        await Assert.That(photo.State).IsEqualTo(ImageState.Ready);
        RectF Rect(int key) => app.Tree.LayoutRect(app.Tree.FindChild(ElementTree<Msg>.RootVisualId, key));
        await Assert.That((Rect(1).Width, Rect(1).Height)).IsEqualTo((150f, 100f));
        await Assert.That((Rect(2).Width, Rect(2).Height)).IsEqualTo((75f, 50f));
        await Assert.That((Rect(3).Width, Rect(3).Height)).IsEqualTo((120f, 80f));
        await Assert.That((Rect(4).Width, Rect(4).Height)).IsEqualTo((600f, 400f));
    }

    // An image finishing loads anywhere in the process; only a window that shows it renders again. Every window
    // rendered again for any image, so a page in one test drew a second time when another test's photo loaded.
    [Test]
    public async Task AnImageLoadingElsewhereDoesNotRenderThisWindowAgain()
    {
        TestImages.InstallDecoder();
        var plain = new SceneApp(ui => ui.Text("No images here").Id(1));
        using var host = new HeadlessHost(plain, new HeadlessOptions { Width = 300, Height = 200, Render = false });
        host.Settle();
        int renders = plain.RenderStats.RenderCount;

        using ImageSource photo = ImageSource.Load(TestImages.PathOf("photo.jpg"));
        await Assert.That(photo.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        host.Advance(3);
        await Assert.That(plain.RenderStats.RenderCount).IsEqualTo(renders);

        // A window showing it while it loads renders once more when it is ready.
        using ImageSource badge = ImageSource.Load(TestImages.PathOf("badge.png"));
        var shows = new SceneApp(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            ui.Image(badge).Id(1).Label("Badge");
        });
        using var other = new HeadlessHost(shows, new HeadlessOptions { Width = 300, Height = 200, Render = false });
        await Assert.That(badge.Wait(TimeSpan.FromSeconds(10))).IsTrue();
        other.Settle();
        await Assert.That(other.Find("Badge", Role.Image).Bounds.Width).IsEqualTo(64f);
    }

    [Test]
    public async Task UnlabelledImagesAreFlaggedAndDecorationsAreNot()
    {
        using var host = Host(ui =>
        {
            ui.Image(TestImages.Badge).Id(1);
            ui.Image(TestImages.Badge).Id(2).Role(Role.Decoration);
        }, gpu: false);
        host.Settle();
        List<SemanticNode> unnamed = Semantics.FindUnnamed(host.Semantics());
        await Assert.That(unnamed.Count).IsEqualTo(1);
        await Assert.That(unnamed[0].Key).IsEqualTo(1);
    }

    /// <summary>
    /// The fit modes, rounded corners, alpha over a fill, opacity, and a photo drawn at a quarter of its size.
    /// </summary>
    internal static void Gallery(Ui<Msg> ui)
    {
        ColorF frame = new(0.2f, 0.21f, 0.26f);
        ui.Root.Pad(12).Gap(10);
        using (ui.Row().Gap(10))
        {
            ui.Image(TestImages.Photo).Size(120, 60).Fill(frame).Fit(ImageFit.Contain);
            ui.Image(TestImages.Photo).Size(120, 60).Fill(frame).Fit(ImageFit.Cover);
            ui.Image(TestImages.Photo).Size(120, 60).Fill(frame).Fit(ImageFit.Fill);
            ui.Image(TestImages.Photo).Size(120, 60).Fill(frame).Fit(ImageFit.None);
        }

        using (ui.Row().Gap(10).AlignItems(Align.Center))
        {
            ui.Image(TestImages.Photo).Size(150, 100).Fit(ImageFit.Cover).Radius(20);
            ui.Image(TestImages.Photo).Width(150); // a quarter: mip level 2, the stripes average to grey
            using (ui.Column().Size(80, 80).Fill(new ColorF(0.1f, 0.6f, 0.4f)).Center())
            {
                ui.Image(TestImages.Badge);
            }

            ui.Image(TestImages.Badge).Size(48, 48).Opacity(0.5f).Radius(24);
        }
    }

    [Test]
    public async Task ImagesMatchTheirGolden()
    {
        using var host = Host(Gallery, width: 560, height: 210);
        host.Settle();
        await Assert.That(host.Compositor.LastImageCount).IsEqualTo(8);
        ImageDiff diff = Headless.CheckGolden(host, "images");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task ASmallPhotoIsFilteredNotAliased()
    {
        // The stripe block (pixels 40..219 × 40..160 in the photo) drawn at 1/4 must come out an even grey:
        // point sampling level 0 would give black and white columns.
        using var host = Host(ui => ui.Image(TestImages.Photo).Width(150), width: 150, height: 100);
        host.Settle();
        RgbaImage image = host.Capture();
        int min = 255, max = 0;
        for (int y = 14; y < 36; y++)
        {
            for (int x = 14; x < 50; x++)
            {
                int green = image.Pixels[(y * image.Width + x) * 4 + 1];
                min = Math.Min(min, green);
                max = Math.Max(max, green);
            }
        }

        await Assert.That(max - min).IsLessThan(40);
        await Assert.That(min).IsGreaterThan(90);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task RedrawingAndResizingImagesAllocatesNothing()
    {
        using var host = Host(Gallery, width: 560, height: 210);
        host.Settle();
        long worst = 0;
        int frames = 0;
        for (int round = 0; round < 8; round++)
        {
            int width = round % 2 == 0 ? 600 : 560;
            host.Post(new PlatformEvent { Kind = PlatformEventKind.Resized, Width = width, Height = 210, Scale = 1 });
            int start = host.FramesRendered;
            for (int i = 0; i < 10; i++)
            {
                host.Clock.Set(host.Now + 1.0 / 60);
                host.Compositor.Invalidate(); // redraw every step, not just after the resize
                host.Pump();
                if (round >= 2 && host.FramesRendered > start + i)
                {
                    worst = Math.Max(worst, host.LastFrameAllocatedBytes);
                }
            }

            frames += host.FramesRendered - start;
        }

        await Assert.That(frames).IsGreaterThan(60);
        await Assert.That(host.Compositor.LastImageCount).IsEqualTo(8);
        await Allocations.AssertNone(worst);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task ScrollingAListOfImagesAllocatesNothing()
    {
        using var host = Host(ui =>
        {
            using (var list = ui.Column().Id(1).Grow().Virtualize(200, 60).Gap(4))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    using (ui.Row().Id(row).Height(60).Gap(8))
                    {
                        ui.Image(row % 2 == 0 ? TestImages.Photo : TestImages.Badge)
                            .Size(90, 60)
                            .Fit(ImageFit.Cover).Radius(6);
                        ui.Box().Grow().Height(60).Fill(Scenes.Panel);
                    }
                }
            }
        }, width: 300, height: 300);
        host.Settle();
        long worstFrame = 0;
        for (int i = 0; i < 240; i++)
        {
            host.Wheel(100, 150, 0, i < 120 ? 40 : -40);
            host.Clock.Set(host.Now + 1.0 / 60);
            host.Pump();
            if (i >= 20)
            {
                worstFrame = Math.Max(worstFrame, host.LastFrameAllocatedBytes);
            }
        }

        await Assert.That(host.Compositor.LastImageCount).IsGreaterThan(3);
        await Allocations.AssertNone(worstFrame);
    }

    [Test]
    public async Task AnIconFillingItsColumnKeepsItsShape()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        Banner(ui, 300);
        tree.Update(ui, 0);
        int col = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 1))).IsEqualTo(new RectF(0, 0, 300, 150));
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 2)).Y).IsEqualTo(150); // what follows it moves too
        Banner(ui, 200);
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 1))).IsEqualTo(new RectF(0, 0, 200, 100));
        await Assert.That(tree.LayoutRect(tree.FindChild(col, 2)).Y).IsEqualTo(100);
    }

    // ---- An icon's height follows its width ------------------------------------------------------------------------

    private static readonly VectorPath Wide = VectorPath.Parse("M0 0H40V20H0Z", new RectF(0, 0, 40, 20));

    private static void Banner(Ui<Msg> ui, float width)
    {
        ui.Reset(400, 400);
        using (ui.Column().Id(1).Width(width))
        {
            ui.Icon(Wide).Id(1).FillWidth().Role(Role.Decoration);
            ui.Box().Id(2).Size(10, 10);
        }
    }

    [Test]
    public async Task AnSvgThatStatesItsSizeGetsTheViewBoxItImplies()
    {
        await Assert.That(WithViewBox("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\" "
                + "width=\"40\" height=\"20px\"><rect width=\"100%\" height=\"100%\"/></svg>"))
            .IsEqualTo("<?xml version=\"1.0\"?><svg viewBox=\"0 0 40 20\" xmlns=\"http://www.w3.org/2000/svg\" "
                + "width=\"40\" height=\"20px\"><rect width=\"100%\" height=\"100%\"/></svg>");
        await Assert.That(WithViewBox("<svg width=\"40\" height=\"20\" viewBox=\"0 0 4 2\"></svg>")).IsNull();
        await Assert.That(WithViewBox("<svg width=\"50%\" height=\"20\"></svg>")).IsNull();
        await Assert.That(WithViewBox("<svg></svg>")).IsNull();
        await Assert.That(WithViewBox("\u0089PNG")).IsNull();
    }

    // A background drawn as a percentage of an SVG that states its size and no viewBox, as mail often draws one,
    // fills the picture, as in a browser.
    [Test]
    public async Task AnSvgWithNoViewBoxDrawsPercentagesOfItsStatedSize()
    {
        byte[] svg = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" "
            + "height=\"20\"><rect width=\"100%\" height=\"100%\" fill=\"#00f\"/></svg>");
        bool decoded = BuiltInDecoder.Instance.TryDecode(
            svg, out int width, out int height, out byte[] rgba, out string? error);
        await Assert.That(decoded).IsTrue().Because(error ?? "");
        await Assert.That((width, height)).IsEqualTo((40, 20));
        int lastPixel = rgba.Length - 4;
        await Assert.That((rgba[2], rgba[3], rgba[lastPixel + 2], rgba[lastPixel + 3]))
            .IsEqualTo(((byte)255, (byte)255, (byte)255, (byte)255));
    }

    // ---- SVG without a viewBox --------------------------------------------------------------------------------------

    private static string? WithViewBox(string svg) =>
        SvgViewBox.Add(System.Text.Encoding.UTF8.GetBytes(svg)) is { } bytes
            ? System.Text.Encoding.UTF8.GetString(bytes)
            : null;
}
