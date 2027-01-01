using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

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
        foreach (float width in (float[])[590, 420, 431, 426, 417, 412, 300, 306, 610])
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

    // A column that glides or is dragged changes by a little at a time, and most of those steps move no word.
    [Test]
    public async Task AWidthThatMovesNoWordBreaksNothingAgain()
    {
        var layout = new TextLayout();
        layout.Layout(new FakeShaper(), "four five sixes", new TextStyle { Size = 10, Wrap = true }, 60);

        // Each letter is 5 wide: "four five" is 45, and with "sixes" 75.
        await Assert.That(layout.LineCount).IsEqualTo(2);
        await Assert.That(layout.BreaksAlikeAt(45)).IsTrue();
        await Assert.That(layout.BreaksAlikeAt(44)).IsFalse();
        await Assert.That(layout.BreaksAlikeAt(74)).IsTrue();
        await Assert.That(layout.BreaksAlikeAt(75)).IsFalse();
    }

    [Test]
    [Arguments(Words)]
    [Arguments("well-known state-of-the-art anti-aliasing, e.g. 3.14 / 2 (or 50%)... end")]
    [Arguments("a  b   c    d wide   spaces  and trailing ones      \n\n   leading, then more words")]
    [Arguments("https://example.org/a/long/path?with=no&room=to&break=in in a line of short words")]
    [Arguments("\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD and back 123 \u05D0\u05D1\u05D2 again")]
    [Arguments("e\u0301te\u0301 tre\u0300s Tj Wa AV \u6F22\u5B57\u304B\u306A no spaces \u6F22\u5B57\u6F22")]
    public async Task ManySmallStepsBreakTextAsAfresh(string text)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var style = new TextStyle { Font = FontId.Regular, Size = 13, Wrap = true };
        var kept = new TextLayout();
        kept.Layout(shaper, text, style, 200);
        var random = new Random(3);
        float width = 200;
        string? wrong = null;
        for (int step = 0; step < 4000 && wrong == null; step++)
        {
            width = Math.Clamp(width + ((random.NextSingle() - 0.5f) * 9), 1, 420);
            string before = Ranges(kept.Lines);
            bool changed = kept.Rebreak(width);
            var fresh = new TextLayout();
            fresh.Layout(shaper, text, style, width);
            bool same = Ranges(kept.Lines) == Ranges(fresh.Lines) && changed == (Ranges(kept.Lines) != before);
            wrong = same ? null : $"at {width}: {Ranges(kept.Lines)}, afresh {Ranges(fresh.Lines)}";
        }

        await Assert.That(wrong).IsNull();
    }
}
