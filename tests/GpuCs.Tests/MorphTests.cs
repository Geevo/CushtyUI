using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

internal sealed class MorphState
{
    public bool Open { get; set; }
}

/// <summary>A round button that opens into a panel and closes back: two elements with one morph key.</summary>
internal static class MorphScene
{
    public const int Width = 480, Height = 320;
    public static readonly RectF Button = new(24, 24, 56, 56);
    public static readonly RectF Panel = new(120, 70, 320, 210);

    public static void Render(Ui<Msg> ui, MorphState state)
    {
        Theme theme = ui.Theme;
        ui.Root.LinearGradient(theme.IsDark ? new ColorF(0.12f, 0.14f, 0.28f) : new ColorF(0.75f, 0.85f, 1f),
            theme.IsDark ? new ColorF(0.30f, 0.10f, 0.28f) : new ColorF(1f, 0.88f, 0.80f), 135);
        if (!state.Open)
        {
            using (ui.Column().Id(1)
                .Absolute(Button.X, Button.Y).Size(Button.Width, Button.Height)
                .Radius(28).Fill(theme.Accent)
                .Center().Morph("player"))
            {
                ui.Text("+").Id(1).FontSize(26).TextColor(theme.OnAccent);
            }
        }
        else
        {
            using (ui.Column().Id(2)
                .Absolute(Panel.X, Panel.Y).Size(Panel.Width, Panel.Height).Radius(18).Pad(18).Gap(8)
                .Fill(theme.Surface).Shadow(0, 8, 24, new ColorF(0, 0, 0, 0.3f)).Clip().Morph("player"))
            {
                ui.Text("Now playing").Id(1).FontSize(20);
                ui.Text("The button opened into this panel and closes back into it.").Id(2).Wrap();
            }
        }
    }
}

public class MorphTests
{
    private static HeadlessHost Open(Theme theme, float scale, FontLibrary fonts, MorphState state, out SceneApp app,
        bool render = true)
    {
        app = new SceneApp(ui => MorphScene.Render(ui, state)) { Theme = theme };
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = MorphScene.Width,
            Height = MorphScene.Height,
            Scale = scale,
            Fonts = fonts,
            Render = render,
        });
        host.Settle();
        return host;
    }

    private static RectF BoundsOf(HeadlessHost host, SceneApp app, int key)
    {
        int id = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, key);
        host.Compositor.TryGetBounds(id, host.Now, out RectF bounds);
        return bounds;
    }

    private static void Toggle(HeadlessHost host, SceneApp app, MorphState state)
    {
        state.Open = !state.Open;
        app.Rerender();
        host.Pump();
    }

    [Test]
    public async Task TheNewElementStartsWhereTheOldOneWasAndSpringsToItsPlace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out SceneApp app, render: false);

        Toggle(host, app, state);
        await Assert.That(BoundsOf(host, app, 2)).IsEqualTo(MorphScene.Button);
        host.Advance(0.1);
        RectF mid = BoundsOf(host, app, 2);
        await Assert.That(mid.X).IsGreaterThan(MorphScene.Button.X).And.IsLessThan(MorphScene.Panel.X);
        await Assert.That(mid.Width).IsGreaterThan(MorphScene.Button.Width).And.IsLessThan(MorphScene.Panel.Width);
        host.Settle();
        await Assert.That(BoundsOf(host, app, 2)).IsEqualTo(MorphScene.Panel);

        // And back.
        Toggle(host, app, state);
        await Assert.That(BoundsOf(host, app, 1)).IsEqualTo(MorphScene.Panel);
        host.Settle();
        await Assert.That(BoundsOf(host, app, 1)).IsEqualTo(MorphScene.Button);
    }

    // A tile on a page moved up by a transform, which opens over the whole window: the page isn't a scroller, and
    // moves its tiles on the screen all the same.
    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task ItStartsWhereATranslatedOrScaledPageShowsTheOldOne(float pageScale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Absolute(0, 0).Size(480, 320).Translate(10, -60).Scale(pageScale))
            {
                if (!open)
                {
                    ui.Box().Id(2).Absolute(100, 200).Size(80, 40).Fill(ui.Theme.Accent).Morph("tile");
                }
            }

            if (open)
            {
                ui.Box().Id(3).Absolute(0, 0).Size(480, 320).Fill(ui.Theme.Accent).Morph("tile");
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 480,
            Height = 320,
            Fonts = fonts,
            Render = false,
        });
        host.Settle();

        // The page is scaled about its middle, at 240 by 160, and then moved.
        var shown = new RectF(
            240 + ((100 - 240) * pageScale) + 10, 160 + ((200 - 160) * pageScale) - 60, 80 * pageScale, 40 * pageScale);
        open = true;
        app.Rerender();
        host.Pump();
        RectF starts = BoundsOf(host, app, 3);
        await Assert.That(starts.X).IsEqualTo(shown.X).Within(0.01f);
        await Assert.That(starts.Y).IsEqualTo(shown.Y).Within(0.01f);
        await Assert.That(starts.Width).IsEqualTo(shown.Width).Within(0.01f);

        // And back into the tile's place on its page, from the whole window: in the page's own space.
        host.Settle();
        open = false;
        app.Rerender();
        host.Pump();
        int page = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int tile = app.Tree.FindChild(page, 2);
        host.Compositor.TryGetBounds(tile, host.Now, out RectF from);
        await Assert.That(from.X).IsEqualTo(240 + ((0 - 10 - 240) / pageScale)).Within(0.01f);
        await Assert.That(from.Y).IsEqualTo(160 + ((0 + 60 - 160) / pageScale)).Within(0.01f);
        await Assert.That(from.Width).IsEqualTo(480 / pageScale).Within(0.01f);
        host.Settle();
        host.Compositor.TryGetBounds(tile, host.Now, out RectF rest);
        await Assert.That(rest).IsEqualTo(new RectF(100, 200, 80, 40));
    }

    [Test]
    public async Task WrappedTextInsideKeepsItsSizeAndTravelsWithTheRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out SceneApp app, render: false);
        Toggle(host, app, state);
        int panel = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        int title = app.Tree.FindChild(panel, 1), body = app.Tree.FindChild(panel, 2);
        host.Settle();
        host.Compositor.TryGetBounds(body, host.Now, out RectF bodyEnd);
        host.Compositor.TryGetBounds(title, host.Now, out RectF titleEnd);
        await Assert.That(bodyEnd.Height).IsGreaterThan(30f); // it wraps: measured unwrapped, then placed again
        Toggle(host, app, state);
        Toggle(host, app, state);
        panel = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        title = app.Tree.FindChild(panel, 1);
        body = app.Tree.FindChild(panel, 2);
        for (int i = 0; i < 40; i++)
        {
            host.Compositor.TryGetBounds(body, host.Now, out RectF bodyBounds);
            host.Compositor.TryGetBounds(title, host.Now, out RectF titleBounds);
            await Assert.That(bodyBounds.Height).IsEqualTo(bodyEnd.Height);
            await Assert.That(bodyBounds.Y - titleBounds.Y).IsEqualTo(bodyEnd.Y - titleEnd.Y).Within(0.01f);
            host.Advance(1.0 / 120);
        }
    }

    [Test]
    public async Task AnElementThatStartsLoopingUnderTheSameKeyTakesOverFromTheOld()
    {
        // A banner's button that becomes a spinner under the same key: kept as one element, the spinner sprang from the
        // button's box and drew the button's fill, turned by its spin, a tall tilted pill across the banner.
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Id(1).Width(400).Height(40).Animate(ElementTree<Msg>.MorphSpring))
            {
                ui.Text("A new version is ready.").Id(1).Grow();
                if (state.Open)
                {
                    ui.Spinner().Id(5).Size(18, 18);
                }
                else
                {
                    ui.Button("Restart", Msg.Inner).Id(5);
                }
            }
        });
        using HeadlessHost host = new(app,
            new HeadlessOptions { Width = 480, Height = 120, Fonts = fonts, Render = false });
        host.Settle();
        int row = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int button = app.Tree.FindChild(row, 5);
        Toggle(host, app, state);
        int spinner = app.Tree.FindChild(row, 5);
        await Assert.That(spinner).IsNotEqualTo(button);
        host.Compositor.TryGetBounds(spinner, host.Now, out RectF start);
        await Assert.That(start.Width).IsEqualTo(18f);
        await Assert.That(start.Height).IsEqualTo(18f);
        // It isn't a snap: the button shrinks into the spinner as it fades, and the spinner fades in.
        await Assert.That(host.Compositor.RetiringVisualCount).IsGreaterThan(0);
        host.Compositor.TryGetOnScreen(spinner, host.Now, out _, out float opacity);
        await Assert.That(opacity).IsLessThan(0.5f);
        host.Settle();
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);

        // And back: the button grows from the spinner's box.
        Toggle(host, app, state);
        int again = app.Tree.FindChild(row, 5);
        await Assert.That(again).IsNotEqualTo(spinner);
        host.Compositor.TryGetBounds(again, host.Now, out RectF from);
        await Assert.That(from.Width).IsLessThan(30f);
        host.Settle();
        host.Compositor.TryGetBounds(again, host.Now, out RectF end);
        await Assert.That(end.Width).IsGreaterThan(50f);
    }

    [Test]
    public async Task TheOldContentsFadeOutAndAreGoneWhenTheMorphEnds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out SceneApp app, render: false);
        Toggle(host, app, state);
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(2); // the button and its label
        host.Settle();
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        await Assert.That(app.Tree.NodeCount).IsEqualTo(4); // root, panel, two labels
    }

    [Test]
    public async Task WithoutAMatchTheElementJustGoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        var app = new SceneApp(ui =>
        {
            if (!state.Open)
            {
                ui.Box().Id(1).Size(50, 50).Fill(new ColorF(1, 0, 0)).Morph("alone");
            }
        });
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 200, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        state.Open = true;
        app.Rerender();
        host.Pump();
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        await Assert.That(app.Tree.NodeCount).IsEqualTo(1);
    }

    [Test]
    public async Task ReducedMotionMorphsAtOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out SceneApp app, render: false);
        host.Ui.ReducedMotion = true;
        Toggle(host, app, state);
        await Assert.That(BoundsOf(host, app, 2)).IsEqualTo(MorphScene.Panel);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task HalfwayThroughAMorphMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        using HeadlessHost host = Open(dark ? Theme.Dark : Theme.Light, scale, fonts, state, out SceneApp app);
        Toggle(host, app, state);
        host.Advance(0.1);
        ImageDiff diff = Headless.CheckGolden(host, $"morph-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task MorphingBackAndForthAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out SceneApp app);
        void Round()
        {
            Toggle(host, app, state);
            host.Settle();
            Toggle(host, app, state);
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
