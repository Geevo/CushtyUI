using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Pages that replace each other under one morph key, by a transition: a frame that clips them, a page with a card.
/// </summary>
public class TransitionTests
{
    private const int WindowWidth = 400, WindowHeight = 300;

    private sealed class Pages
    {
        public int Page;
        public Transition By = Transition.Slide(TransitionEdge.Bottom);
        public bool Card = true;
    }

    private static HeadlessHost Open(Pages pages, FontLibrary fonts, out SceneApp app, bool render = false,
        float scale = 1)
    {
        app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Grow().FillWidth().Clip().Begin())
            using (ui.Column().Key(10 + pages.Page).Morph("page").Transition(pages.By)
                .Grow().FillWidth().Padding(20)
                .Fill(new ColorF(0.1f, 0.1f, 0.12f)).Begin())
            {
                if (pages.Card)
                {
                    ui.Box().Key(1).Size(100, 40).Fill(new ColorF(0.3f, 0.5f, 1f));
                }

                ui.Text(pages.Page == 0 ? "First" : "Second").Key(2);
            }
        });
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = WindowWidth,
            Height = WindowHeight,
            Fonts = fonts,
            Render = render,
            Scale = scale,
        });
        host.Settle();
        return host;
    }

    private static void Switch(HeadlessHost host, SceneApp app, Pages pages)
    {
        pages.Page = 1 - pages.Page;
        app.Rerender();
        host.Pump();
    }

    private static int PageId(SceneApp app, Pages pages) =>
        app.Tree.FindChild(app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1), 10 + pages.Page);

    // The first visual retired in a host gets the first ghost id: the page that left.
    private const int FirstGhost = -1;

    [Test]
    public async Task ASlideBringsTheNewPageInFromItsEdgeAndTakesTheOldOneOnTheOtherWay()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var pages = new Pages();
        using HeadlessHost host = Open(pages, fonts, out SceneApp app);
        Switch(host, app, pages);
        int page = PageId(app, pages), card = app.Tree.FindChild(page, 1);

        host.Compositor.TryGetOnScreen(page, host.Now, out RectF start, out float startAlpha);
        host.Compositor.TryGetOnScreen(card, host.Now, out RectF cardStart, out _);
        await Assert.That(start.Y).IsEqualTo(Transition.SlideDistance).Within(0.01f);
        await Assert.That(startAlpha).IsLessThan(0.01f);
        await Assert.That(cardStart.Y - start.Y).IsEqualTo(20f).Within(0.01f); // its contents come with it

        host.Advance(0.1);
        host.Compositor.TryGetOnScreen(page, host.Now, out RectF mid, out float midAlpha);
        await Assert.That(host.Compositor.TryGetOnScreen(FirstGhost, host.Now, out RectF old, out float oldAlpha))
            .IsTrue();
        await Assert.That(mid.Y).IsGreaterThan(0f).And.IsLessThan(Transition.SlideDistance);
        await Assert.That(midAlpha).IsGreaterThan(0f).And.IsLessThan(1f);
        await Assert.That(old.Y).IsLessThan(0f); // up, the other way
        await Assert.That(oldAlpha).IsLessThan(midAlpha); // it fades quicker than the new one comes

        host.Settle();
        host.Compositor.TryGetOnScreen(page, host.Now, out RectF end, out float endAlpha);
        await Assert.That(end.Y).IsEqualTo(0f);
        await Assert.That(endAlpha).IsEqualTo(1f);
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
    }

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task APageThatIsStillMovingLooksTheSameAsWhenItHasSettled(float scale)
    {
        // Under a moving transform the text was resampled, softer and a little different, and became crisp the
        // moment the move settled: every page popped at the end of its transition. Then, snapped to whole pixels,
        // it stepped a pixel at a time through the slow end of the slide, further apart each time.
        using FontLibrary fonts = Headless.BundledFonts();
        var pages = new Pages { By = Transition.Push(TransitionEdge.Bottom), Card = false };
        using HeadlessHost host = Open(pages, fonts, out SceneApp app, render: true, scale: scale);
        Switch(host, app, pages);
        int page = PageId(app, pages);
        var ys = new List<float>();
        var shots = new List<RgbaImage>();
        float last = 0; // where it was the frame before it came to rest
        for (int i = 0; i < 600; i++)
        {
            host.Advance(1.0 / 240, 1.0 / 240);
            host.Compositor.TryGetOnScreen(page, host.Now, out RectF onScreen, out _);
            if (onScreen.Y == 0)
            {
                break;
            }

            last = onScreen.Y * scale;
            if (onScreen.Y * scale > 6 || onScreen.Y * scale < 0.05f || shots.Count == 24)
            {
                continue;
            }

            ys.Add(onScreen.Y * scale);
            shots.Add(host.Capture());
        }

        host.Settle();
        RgbaImage settled = host.Capture();
        await Assert.That(shots.Count).IsGreaterThan(8);

        // The centre of the text's ink follows the page's exact place, and settled it is
        // where it was going.
        int top = (int)(10 * scale), bottom = (int)(60 * scale);
        Span<byte> fill = settled.Pixel(settled.Width - 4, bottom + 10);
        int ground = fill[0] + fill[1] + fill[2];
        float rest = InkCentre(settled, top, bottom, ground);
        float worst = 0;
        for (int i = 0; i < shots.Count; i++)
        {
            worst = MathF.Max(worst, MathF.Abs(InkCentre(shots[i], top, bottom, ground) - rest - ys[i]));
        }

        await Assert.That(worst).IsLessThan(0.05f);
        await Assert.That(last).IsLessThan(0.02f * scale); // and its last step, into place, is too small to see
    }

    [Test]
    [Arguments(true, 1f)]
    [Arguments(false, 1f)]
    [Arguments(true, 1.5f)]
    public async Task APageZoomingIntoPlaceEndsOnTheGlyphsItRestsWith(bool inward, float scale)
    {
        // Text under a scale was drawn from size buckets and resampled, then switched to its own glyphs the moment
        // the zoom settled: the same pop the slide had.
        using FontLibrary fonts = Headless.BundledFonts();
        var pages = new Pages { By = Transition.Zoom(inward), Card = false };
        using HeadlessHost host = Open(pages, fonts, out SceneApp app, render: true, scale: scale);
        Switch(host, app, pages);
        int page = PageId(app, pages);
        RgbaImage? before = null; // the frame before it came to rest
        float last = 0; // how far from its own width it was then
        for (int i = 0; i < 600; i++)
        {
            host.Advance(1.0 / 240, 1.0 / 240);
            host.Compositor.TryGetOnScreen(page, host.Now, out RectF onScreen, out _);
            if (onScreen.Width == WindowWidth)
            {
                break;
            }

            last = MathF.Abs(onScreen.Width - WindowWidth) * scale;
            if (last < 0.1f)
            {
                before = host.Capture();
            }
        }

        host.Settle();
        RgbaImage settled = host.Capture();
        await Assert.That(before).IsNotNull();

        // Its last step, into place, changes no pixel by more than a few levels.
        int worst = 0;
        for (int i = 0; i < settled.Pixels.Length; i++)
        {
            worst = Math.Max(worst, Math.Abs(before!.Pixels[i] - settled.Pixels[i]));
        }

        await Assert.That(worst).IsLessThan(8);
        await Assert.That(last).IsLessThan(0.05f * scale);
    }

    // The ink-weighted mean row of rows [top, bottom): the text, as brightness over the page's dark fill.
    private static float InkCentre(RgbaImage image, int top, int bottom, int ground)
    {
        double sum = 0, weight = 0;
        for (int y = top; y < bottom; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                Span<byte> pixel = image.Pixel(x, y);
                double ink = Math.Abs(pixel[0] + pixel[1] + pixel[2] - ground);
                sum += ink * y;
                weight += ink;
            }
        }

        return (float)(sum / weight);
    }

    [Test]
    public async Task APushKeepsBothPagesWholeAndTheOldOneGoesOnceItIsOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var pages = new Pages { By = Transition.Push(TransitionEdge.Right) };
        using HeadlessHost host = Open(pages, fonts, out SceneApp app);
        Switch(host, app, pages);
        int page = PageId(app, pages);
        host.Compositor.TryGetOnScreen(page, host.Now, out RectF start, out float alpha);
        await Assert.That(start.X).IsEqualTo(WindowWidth).Within(0.01f);
        await Assert.That(alpha).IsEqualTo(1f);

        host.Advance(0.15);
        host.Compositor.TryGetOnScreen(page, host.Now, out RectF mid, out _);
        host.Compositor.TryGetOnScreen(FirstGhost, host.Now, out RectF old, out float oldAlpha);
        await Assert.That(oldAlpha).IsEqualTo(1f);
        await Assert.That(old.Right).IsEqualTo(mid.X).Within(0.5f); // side by side: the new one pushes the old one
        await Assert.That(old.X).IsLessThan(0f);

        host.Settle();
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        host.Compositor.TryGetOnScreen(page, host.Now, out RectF end, out _);
        await Assert.That(end.X).IsEqualTo(0f);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AZoomGrowsOrShrinksTheNewPageIntoPlace(bool inward)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var pages = new Pages { By = Transition.Zoom(inward) };
        using HeadlessHost host = Open(pages, fonts, out SceneApp app);
        Switch(host, app, pages);
        int page = PageId(app, pages);
        host.Compositor.TryGetOnScreen(page, host.Now, out RectF start, out _);
        host.Advance(0.1);
        host.Compositor.TryGetOnScreen(FirstGhost, host.Now, out RectF old, out _);
        float scale = 1 + (inward ? -1 : 1) * Transition.ZoomScale;
        await Assert.That(start.Width).IsEqualTo(WindowWidth * scale).Within(0.01f);
        await Assert.That(start.Center.X).IsEqualTo(WindowWidth / 2f).Within(0.01f); // about its centre
        if (inward)
        {
            await Assert.That(old.Width).IsGreaterThan(WindowWidth);
        }
        else
        {
            await Assert.That(old.Width).IsLessThan(WindowWidth);
        }

        host.Settle();
        host.Compositor.TryGetOnScreen(page, host.Now, out RectF end, out _);
        await Assert.That(end.Width).IsEqualTo(WindowWidth);
    }

    [Test]
    public async Task NoneOrReducedMotionSwitchesAtOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var pages = new Pages { By = Transition.None };
        using HeadlessHost host = Open(pages, fonts, out SceneApp app);
        Switch(host, app, pages);
        host.Advance(1.0 / 60);
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        host.Compositor.TryGetOnScreen(PageId(app, pages), host.Now, out RectF onScreen, out float alpha);
        await Assert.That(onScreen.Y).IsEqualTo(0f);
        await Assert.That(alpha).IsEqualTo(1f);

        pages.By = Transition.Slide(TransitionEdge.Bottom);
        host.Ui.ReducedMotion = true;
        Switch(host, app, pages);
        host.Advance(1.0 / 60);
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        host.Compositor.TryGetOnScreen(PageId(app, pages), host.Now, out onScreen, out alpha);
        await Assert.That(onScreen.Y).IsEqualTo(0f);
        await Assert.That(alpha).IsEqualTo(1f);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task SwitchingBackAndForthAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var pages = new Pages();
        using HeadlessHost host = Open(pages, fonts, out SceneApp app, render: true);
        void Round()
        {
            Switch(host, app, pages);
            host.Settle();
            Switch(host, app, pages);
            host.Settle();
        }

        for (int i = 0; i < 5; i++)
        {
            Round();
        }

        int frames = host.FramesRendered;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(host.FramesRendered - frames).IsGreaterThanOrEqualTo(400);
        await Allocations.AssertNone(bytes);
    }
}
