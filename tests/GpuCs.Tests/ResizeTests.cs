using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A window dragged by its edge goes through many sizes. A page that went by none of them as it rendered is laid out at
// each without rendering, its text broken and sent again only where that changes; what shows is what a render shows.
public class ResizeTests
{
    private const string Words = "The quick brown fox jumps over the lazy dog, then sleeps in the afternoon sun.";

    private sealed class SizedApp(Action<UiContext, Ui<Command>> page) : UiApp
    {
        protected override void Render() => page(Context, CurrentUi);
    }

    private static HeadlessHost Open(UiApp app, FontLibrary fonts, float width = 600, float height = 400,
        bool render = false) =>
        new(app, new HeadlessOptions
        {
            Width = (int)width,
            Height = (int)height,
            Fonts = fonts,
            Render = render,
        });

    // How many times a resize from 600 px wide to `width` rendered the page.
    private static int RendersAt(float width, Action<UiContext, Ui<Command>> page)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SizedApp(page);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int renders = app.RenderStats.RenderCount;
        host.Resize(width, 400);
        return app.RenderStats.RenderCount - renders;
    }

    [Test]
    public async Task APageThatReadNoSizeIsLaidOutWithoutRendering()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SizedApp((_, ui) => ui.Box().Id("bar").FillWidth().Height(20));
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int renders = app.RenderStats.RenderCount;
        host.Resize(500, 400);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);
        await Assert.That(app.LaidOutBoundsOf("bar").Width).IsEqualTo(500f);
    }

    [Test]
    public async Task APageAskingBelowRendersOnlyAcrossTheWidthItAsked()
    {
        static void Page(UiContext context, Ui<Command> ui) => ui.Text(ui.Below(500) ? "narrow" : "wide");
        await Assert.That(RendersAt(500, Page)).IsEqualTo(0);
        await Assert.That(RendersAt(900, Page)).IsEqualTo(0);
        await Assert.That(RendersAt(499, Page)).IsEqualTo(1);
    }

    // Rendered before it was laid out at the new size, a page fitting its content to an element had the size before,
    // and nothing rendered it again; the window's bounds were one behind too, in a headless window.
    [Test]
    public async Task APageFittedToAnElementReadsItsNewSizeAsTheWindowIsResized()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        SizedApp app = null!;
        (float Box, float Window) read = default;
        app = new SizedApp((context, ui) =>
        {
            read = (app.LaidOutBoundsOf("bar").Width, context.Window!.Bounds.Width);
            ui.Box().Id("bar").FillWidth().Height(20);
        });
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Resize(500, 400);
        await Assert.That(read).IsEqualTo((500f, 500f));
        host.Resize(300, 400);
        await Assert.That(read).IsEqualTo((300f, 300f));
    }

    [Test]
    public async Task APageThatReadASizeRendersAtEach()
    {
        await Assert.That(RendersAt(590, (_, ui) => ui.Text($"{ui.Width}"))).IsEqualTo(1);
        await Assert.That(RendersAt(590, (_, ui) => ui.Text($"{ui.Height}"))).IsEqualTo(1);
        await Assert.That(RendersAt(590, (context, ui) => ui.Text($"{context.Width}"))).IsEqualTo(1);
        await Assert.That(RendersAt(590, (context, ui) => ui.Text($"{context.Window!.Bounds.Width}"))).IsEqualTo(1);
    }

    [Test]
    public async Task APageChangedSinceItsLastRenderRendersAsItIsResized()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string shown = "before";
        var app = new SizedApp((_, ui) => ui.Text(shown));
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        shown = "after";
        app.Invalidate();
        host.Resize(500, 400);
        await Assert.That(host.Find("after").Name).IsEqualTo("after");
    }

    [Test]
    [MethodDataSource(typeof(GalleryTests), nameof(GalleryTests.AllPages))]
    public async Task EveryPageLaidOutAloneIsAsARenderWouldHaveIt(Screen page)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(page, 1) { LoadDictionaries = false };
        using HeadlessHost host = Open(app, fonts, GalleryApp.Width, GalleryApp.Height);
        host.Settle();
        foreach ((float width, float height) in ((float, float)[])[(1187, 760), (1031, 611), (1313, 833), (907, 700)])
        {
            host.Resize(width, height);
            if (page == Screen.Home)
            {
                continue; // it shows how many times it has rendered
            }

            string laidOut = host.ElementDump(parts: true);
            app.Invalidate();
            host.Pump();
            await Assert.That(laidOut).IsEqualTo(host.ElementDump(parts: true));
        }
    }

    // Text that keeps its place isn't sent again, so every way of placing it is checked in pixels against a window
    // opened at the size.
    [Test]
    public async Task ResizedTextIsDrawnAsInAWindowOpenedAtThatSize()
    {
        static void Page(UiContext context, Ui<Command> ui)
        {
            using (ui.Column().Fill(ui.Theme.Surface).FillWidth().Grow().Pad(8).Gap(4))
            {
                foreach (TextAlign align in Enum.GetValues<TextAlign>())
                {
                    ui.Text(Words).Wrap().TextAlign(align).FillWidth();
                    ui.Text(Words).Ellipsis().TextAlign(align).FillWidth();
                    ui.Text("שלום עולם, זהו משפט ארוך יותר").Wrap().TextAlign(align).FillWidth();
                    ui.Text("Short").TextAlign(align).FillWidth();
                }

                ui.Text("Tall").Grow();
            }
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost resized = Open(new SizedApp(Page), fonts, render: true);
        resized.Settle();
        foreach (float width in (float[])[590, 420, 431, 300, 610])
        {
            resized.Resize(width, 380);
            using HeadlessHost opened = Open(new SizedApp(Page), fonts, width, 380, render: true);
            opened.Settle();
            ImageDiff diff = ImageDiff.Compare(resized.Capture(), opened.Capture(), 0);
            await Assert.That(diff.Within).IsTrue().Because($"at {width} px: {diff}");
        }
    }

    // Each line's characters, width and top.
    private static string Ranges(ReadOnlySpan<TextLine> lines)
    {
        var text = new System.Text.StringBuilder();
        foreach (TextLine line in lines)
        {
            text.Append($"{line.CharStart}-{line.CharEnd} {line.Width} {line.Top}; ");
        }

        return text.ToString();
    }

    [Test]
    public async Task TextBrokenAtOneWidthAfterAnotherIsBrokenAsAfresh()
    {
        var shaper = new FakeShaper();
        var style = new TextStyle { Size = 10, Wrap = true };
        var kept = new TextLayout();
        kept.Layout(shaper, Words + "\n" + Words, style, 0);
        var random = new Random(7);
        for (int i = 0; i < 2000; i++)
        {
            float width = (random.NextSingle() * 500) + 1;
            TextLine[] before = kept.Lines.ToArray();
            bool changed = kept.Rebreak(width);
            var fresh = new TextLayout();
            fresh.Layout(shaper, Words + "\n" + Words, style, width);
            await Assert.That(Ranges(kept.Lines)).IsEqualTo(Ranges(fresh.Lines)).Because($"at {width}");
            await Assert.That(changed).IsEqualTo(Ranges(kept.Lines) != Ranges(before)).Because($"at {width}");
        }
    }
}
