using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

// Motion by default: every change to bounds and paint springs, what comes fades in and what goes fades out, a theme
// change fades, and Snap() or MotionMode.Off turn it off. What follows the pointer, virtualised rows as they
// scroll, first frames and window resizes are placed at once.
public class MotionTests
{
    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, CompositorSink Sink) Make()
    {
        var sink = new CompositorSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        return (new ElementTree<Msg>(sink), new Ui<Msg>(), sink);
    }

    private static RectF Presented(HeadlessHost host, string name, Role role)
    {
        host.Compositor.TryGetBounds(host.Find(name, role).VisualId, host.Now, out RectF bounds);
        return bounds;
    }

    [Test]
    public async Task WhatAnExpanderPushesDownSlidesWithIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Screen.Mail) { LoadDictionaries = false };
        using HeadlessHost host = GalleryTests.Open(app, fonts);
        host.Settle();
        float before = Presented(host, "Subject", Role.TextField).Y;
        host.Click("Cc and Bcc", Role.Button);
        host.Advance(0.05);
        float mid = Presented(host, "Subject", Role.TextField).Y;
        host.Settle();
        float after = Presented(host, "Subject", Role.TextField).Y;
        await Assert.That(after).IsGreaterThan(before + 40);
        await Assert.That(mid).IsGreaterThan(before).And.IsLessThan(after - 5);
    }

    [Test]
    public async Task AThemeChangeFadesEveryColourTogether()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Screen.Mail) { LoadDictionaries = false, Theme = Theme.Light };
        using HeadlessHost host = GalleryTests.Open(app, fonts);
        host.Settle();
        await Assert.That(host.Compositor.Background).IsEqualTo(Theme.Light.Background);
        float fieldLight = FillIn(host, "Subject", Role.TextField);
        app.Theme = Theme.Dark;
        host.Advance(0.1);
        ColorF mid = host.Compositor.Background;
        await Assert.That(mid.R).IsLessThan(Theme.Light.Background.R).And.IsGreaterThan(Theme.Dark.Background.R);
        float fieldMid = FillIn(host, "Subject", Role.TextField);
        host.Settle();
        await Assert.That(host.Compositor.Background).IsEqualTo(Theme.Dark.Background);
        await Assert.That(host.Compositor.IsAnimating).IsFalse();
        float fieldDark = FillIn(host, "Subject", Role.TextField);

        // An element's fill is as far through its fade as the window's background, not before it or after.
        float backgroundGone = (Theme.Light.Background.R - mid.R)
            / (Theme.Light.Background.R - Theme.Dark.Background.R);
        float fieldGone = (fieldLight - fieldMid) / (fieldLight - fieldDark);
        string seen = $"background {backgroundGone:0.00} of the way, the field {fieldGone:0.00}";
        await Assert.That(fieldGone).IsGreaterThan(0.1f).Because(seen);
        await Assert.That(Math.Abs(fieldGone - backgroundGone)).IsLessThan(0.15f).Because(seen);
    }

    // The red of the pixel just inside an element's bottom-right corner, from 0 to 1.
    private static float FillIn(HeadlessHost host, string name, Role role)
    {
        RectF bounds = Presented(host, name, role);
        float scale = host.Compositor.Scale;
        Span<byte> pixel = host.Capture().Pixel((int)((bounds.Right - 6) * scale), (int)((bounds.Bottom - 6) * scale));
        return pixel[0] / 255f;
    }

    [Test]
    public async Task WithMotionOffOrReducedMotionAThemeChangeIsOneFrame()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool reduced in new[] { false, true })
        {
            var app = new GalleryApp(Screen.Mail) { LoadDictionaries = false, Theme = Theme.Light };
            if (reduced)
            {
                app.ReducedMotion = true;
            }
            else
            {
                app.Motion = MotionMode.Off;
            }

            using HeadlessHost host = GalleryTests.Open(app, fonts);
            host.Settle();
            app.Theme = Theme.Dark;
            host.Advance(1 / 60.0);
            await Assert.That(host.Compositor.Background).IsEqualTo(Theme.Dark.Background);
            await Assert.That(host.Compositor.IsAnimating).IsFalse();

            // and the expander's siblings jump
            host.Click("Cc and Bcc", Role.Button);
            float y = Presented(host, "Subject", Role.TextField).Y;
            host.Settle();
            if (reduced)
            {
                await Assert.That(Presented(host, "Subject", Role.TextField).Y).IsEqualTo(y);
            }
        }
    }

    // A dialog fades in as it opens and out as it closes, as all that comes and goes does, and with motion off it
    // comes and goes at once as the rest does, the focus ring on its first field too (shown after a key): both faded
    // with motion off, so a page opening a dialog every 50 ms drew every frame (237 a second) where it needed 20.
    [Test]
    [Arguments(MotionMode.Full)]
    [Arguments(MotionMode.Off)]
    public async Task ADialogFadesOnlyWhenMotionIsOn(MotionMode motion)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        var editor = new TextEditor("Ada");
        var app = new SceneApp(ui =>
        {
            ui.Text("Settings");
            if (open)
            {
                using (ui.Dialog(label: "Edit profile"))
                {
                    ui.TextField(editor, label: "Name");
                }
            }
        })
        {
            Motion = motion,
        };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Key(Keys.Tab); // what has the focus from here on shows the ring
        host.Settle();
        bool fades = motion == MotionMode.Full;
        foreach (bool opening in new[] { true, false })
        {
            open = opening;
            app.Rerender();
            host.Advance(1 / 60.0);
            await Assert.That(host.Compositor.IsAnimating).IsEqualTo(fades);
            host.Settle();
        }
    }

    [Test]
    public async Task AWindowDrawnOnTheCpuHasItsMotionOff()
    {
        // On a CPU adapter (WARP, lavapipe) each frame costs a core, so what would spring goes at once there, as
        // with the system's reduced motion, whatever the app set.
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool software in new[] { false, true })
        {
            float width = 40;
            var app = new SceneApp(ui => ui.Box().Id(1).Size(width, 40).Fill(ColorF.Black).Animate(Theme.Dark.Spring));
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts });
            host.Ui.SoftwareRendering = software;
            host.Settle();
            width = 200;
            app.Rerender();
            host.Advance(1 / 60.0);
            await Assert.That(host.Ui.ReducedMotion).IsEqualTo(software);
            await Assert.That(host.Compositor.IsAnimating).IsEqualTo(!software);
        }
    }

    [Test]
    public async Task SnapPlacesASubtreeAtOnceAndAnimateInsideBringsMotionBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        float height = 50, inside = 10;
        var app = new SceneApp(ui =>
        {
            ui.Box().Id(1).Height(height).Role(Role.Group).Label("Above");
            using (ui.Column().Id(2).Snap())
            {
                ui.Box().Id(1).Height(inside).Role(Role.Group).Label("Snapped");
                ui.Box().Id(2).Height(10).Animate(SpringSpec.Snappy).Role(Role.Group).Label("Animated");
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        float snappedBefore = Presented(host, "Snapped", Role.Group).Y;
        float animatedBefore = Presented(host, "Animated", Role.Group).Y;
        height = 100;
        inside = 30;
        app.Rerender();
        host.Advance(0.03);

        // The box above grows on its spring; the snapped column and its child are at their new places at once; the
        // child marked Animate goes with the column's jump at once and moves the 20 px the child above it grew on a
        // spring of its own. Springing the column's jump too, it trailed behind what moved with it.
        float above = Presented(host, "Above", Role.Group).Height;
        float snapped = Presented(host, "Snapped", Role.Group).Y;
        float animated = Presented(host, "Animated", Role.Group).Y;
        string seen = $"above {above}, snapped {snappedBefore} to {snapped}, animated {animatedBefore} to {animated}";
        await Assert.That(above).IsGreaterThan(50).And.IsLessThan(100).Because(seen);
        await Assert.That(snapped).IsEqualTo(snappedBefore + 50).Because(seen);
        await Assert.That(animated).IsGreaterThan(animatedBefore + 50).And.IsLessThan(animatedBefore + 70)
            .Because(seen);
    }

    [Test]
    public async Task ColoursChangeOnTheQuickSpringAndLayoutOnTheThemes()
    {
        var (tree, ui, sink) = Make();
        var theme = new Theme { Spring = new SpringSpec(0.5, 0.2) };
        CompositorCommand last = default;
        var spy = new SpySink(sink, command =>
        {
            if (command.Kind == CommandKind.SetProperty && command.SpringDuration > 0)
            {
                last = command;
            }
        });
        tree = new ElementTree<Msg>(spy);
        void Render(ColorF fill, float height)
        {
            ui.Reset(400, 400);
            ui.Theme = theme;
            ui.Box().Id(1).Height(height).Fill(fill);
        }

        Render(ColorF.White, 10);
        tree.Update(ui, 0);
        Render(ColorF.Black, 10);
        tree.Update(ui, 0);
        await Assert.That((double)last.SpringDuration)
            .IsEqualTo(ElementTree<Msg>.InteractionSpring.Duration)
            .Within(1e-6);
        Render(ColorF.Black, 20);
        tree.Update(ui, 0);
        await Assert.That(last.Property).IsEqualTo(VisualProperty.Bounds);
        await Assert.That((double)last.SpringDuration).IsEqualTo(0.5).Within(1e-6);
    }

    private sealed class SpySink(CompositorSink inner, Action<CompositorCommand> spy) : ICompositorSink
    {
        public void Send(in CompositorCommand command)
        {
            spy(command);
            inner.Send(command);
        }

        public void SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs) => inner.SendGlyphs(visual, glyphs);
    }

    [Test]
    public async Task AVirtualisedListsRowsDoNotSlideWhenItScrolls()
    {
        var (tree, ui, sink) = Make();
        const int Count = 1000;
        const float RowHeight = 40;
        void Describe()
        {
            ui.Reset(400, 600);
            using (var listElement = ui.Column().Id(1).Height(400).Virtualize(Count, RowHeight))
            {
                foreach (int row in listElement.RowsOnScreen)
                {
                    ui.Text($"Row {row}").Fill(ColorF.White); // with no id: matched by slot
                }
            }
        }

        void Pass(double time)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                Describe();
                tree.Update(ui, time);
                if (!tree.VirtualWindowsStale)
                {
                    break;
                }
            }
        }

        tree.Shaper = new FakeShaper();
        tree.Attach(ui);
        Pass(0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double time = 0;
        tree.Wheel(list, 0, 30 * RowHeight, time);
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (sink.Compositor.Tick(time) || i < 2); i++)
        {
            sink.Compositor.BuildScene(scene, time);
            time += 1 / 240.0;
        }

        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, time);
        tree.SyncScrollOffsets(snapshot);
        await Assert.That(tree.VirtualWindowsStale).IsTrue();
        sink.ResetCounts();
        Pass(time);
        await Assert.That(tree.RealisedRows(list).First).IsGreaterThan(0);
        await Assert.That(sink.Animates).IsEqualTo(0);
    }

    [Test]
    public async Task WhatThePointerDragsFollowsItWithoutASpring()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Screen.Drag);
        using HeadlessHost host = GalleryTests.Open(app, fonts);
        host.Settle();
        // A swipe notice is held by OnDrag and snaps to the pointer while it's held: nothing it does springs.
        SemanticNode card = host.Find("Your parcel is out for delivery. Swipe or press Delete to dismiss", Role.Group);
        RectF box = host.ScrollIntoView(card);
        host.Settle();
        float x = box.X + 100, y = box.Y + box.Height / 2;
        host.PointerDown(x, y);
        host.PointerMove(x + 10, y);
        host.Settle();
        for (int i = 2; i <= 4; i++)
        {
            host.PointerMove(x + i * 10, y);
            await Assert.That(host.Compositor.DescribeActive(host.Now)).IsEqualTo("");
        }

        host.PointerUp(x + 40, y);
    }

    // A turn or a move that never settles was said to be "still animating" with nothing named, as only the box's own
    // springs were looked at.
    [Test]
    public async Task WhatIsStillMovingIsNamed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool turned = false;
        var app = new SceneApp(ui => ui.Box(role: Role.Image, label: "Dial").Size(40, 40).Fill(ColorF.Black)
            .Rotate(turned ? 90 : 0).Animate(SpringSpec.Smooth), _ => { });
        using HeadlessHost host = new(app, new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts });
        host.Settle();
        turned = true;
        app.Rerender();
        host.Pump();
        await Assert.That(host.Compositor.DescribeActive(host.Now, _ => "Dial")).StartsWith("Dial: rotation ");
        Exception? stuck = null;
        try
        {
            host.Settle(maxSeconds: 0.05);
        }
        catch (Exception error)
        {
            stuck = error;
        }

        await Assert.That(stuck?.Message).Contains("'Dial' (").And.Contains("rotation").And.Contains("MotionTests.cs:");
        host.Settle();
        await Assert.That(host.Compositor.DescribeActive(host.Now)).IsEqualTo("");
    }

    [Test]
    public async Task NumbersThatChangeWhereTheyStandLeaveNothingMoving()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool changed = false;
        var app = new SceneApp(
            ui =>
            {
                using (ui.Column().Width(200))
                {
                    using (ui.Row().Gap(8))
                    {
                        ui.Text("Requests").Share();
                        ui.Text(changed ? "12,345" : "7");
                    }

                    ui.Text(changed ? "100 %" : "9 %").SelfCenter();
                    ui.Text(changed ? "down" : "up").TextColor(changed ? ColorF.Black : ColorF.White);
                }
            },
            _ => { });
        using HeadlessHost host = new(app, new HeadlessOptions { Width = 240, Height = 100, Fonts = fonts });
        host.Settle();
        changed = true;
        app.Rerender();
        host.Pump();
        await Assert.That(host.Compositor.DescribeActive(host.Now)).IsEqualTo("");
    }

    [Test]
    [Arguments("moved")]
    [Arguments("filled")]
    [Arguments("recoloured")]
    [Arguments("asked")]
    public async Task TextThatMovesOrShowsItsWidthStillGlides(string how)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool changed = false;
        var app = new SceneApp(
            ui =>
            {
                using (ui.Column().Width(200))
                {
                    ui.Box().Height(changed && how == "moved" ? 30 : 10);
                    var text = ui.Text(changed && how != "recoloured" ? "12,345" : "7").SelfStart();
                    if (how == "filled")
                    {
                        text.Fill(ColorF.White);
                    }
                    else if (how == "recoloured")
                    {
                        text.TextColor(changed ? ColorF.Black : ColorF.White);
                    }
                    else if (how == "asked")
                    {
                        text.Animate(SpringSpec.Smooth);
                    }
                }
            },
            _ => { });
        using HeadlessHost host = new(app, new HeadlessOptions { Width = 240, Height = 100, Fonts = fonts });
        host.Settle();
        int number = host.Find("7", Role.Text).VisualId;
        changed = true;
        app.Rerender();
        host.Pump();
        string moving = host.Compositor.DescribeActive(host.Now, id => id == number ? "the number" : "another");
        await Assert.That(moving).Contains("the number");
    }

    private sealed class NotesApp : App<SMsg>
    {
        public readonly TextEditor Notes = new(2048) { Multiline = true };
        protected override void Render()
        {
            using (Column().Id(1).Width(320).Pad(16).Gap(12))
            {
                TextField(Notes, "Notes").Id(1);
                Text("Below").Id(2);
            }
        }
        protected override void Update(UiContext ui, SMsg message) { }
    }

    [Test]
    public async Task WhatTypingReflowsMovesAtOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NotesApp();
        app.Notes.SetText("The quick brown fox jumps over the lazy");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Notes", Role.TextField);
        host.Key(Keys.End, KeyModifiers.Ctrl);
        host.Settle();
        float before = Presented(host, "Below", Role.Text).Y;
        for (int i = 0; i < 12; i++)
        {
            host.Type(" dog");
            host.Pump();
            await Assert.That(host.Compositor.DescribeActive(host.Now)).IsEqualTo("");
        }

        // It wrapped, and the label moved down at once.
        await Assert.That(Presented(host, "Below", Role.Text).Y).IsGreaterThan(before + 10);
    }

    // A chart as the Gallery's RMM page draws one: placed at once, its grid lines too, and a plot over them that
    // animates, in a card a notice pushes down.
    private sealed class ChartUnderNoticeApp : App<SubMsg>
    {
        private bool _notice;

        protected override void Render()
        {
            Root.Pad(20).Gap(10);
            Box().Size(20, 20).OnClick(new SubMsg(1)).Role(Role.Button).Label("Notice");
            if (_notice)
            {
                Box(id: 1).Height(60).FillWidth().Fill(Colors.Accent);
            }

            using (Column(id: 5, role: Role.Group, label: "Card").Pad(10))
            using (Column(id: 2, role: Role.Group, label: "Chart").Size(300, 100).Clip().Snap())
            {
                Box(id: 3, role: Role.Image, label: "Grid line").Height(1).FillWidth().Absolute(0, 50)
                    .Fill(Colors.Border);
                Box(id: 4, role: Role.Image, label: "Plot").Size(300, 100).Absolute(0, 0)
                    .Animate(Colors.Spring);
            }
        }

        protected override void Update(UiContext ui, SubMsg message) => _notice = !_notice;
    }

    [Test]
    public async Task WhatIsPlacedAtOnceOrAnimatedMovesWithTheCardItsIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new ChartUnderNoticeApp(), new HeadlessOptions
        {
            Width = 400,
            Height = 400,
            Fonts = fonts,
        });
        host.Settle();
        float before = Presented(host, "Grid line", Role.Image).Y;

        // Each frame of the push the card slides on its spring, and the chart, its grid lines and its plot keep their
        // places in it. Before, the chart and its grid lines jumped ahead of the card while the plot sprang the whole
        // way behind them.
        host.Click("Notice", Role.Button);
        bool slid = false;
        for (int frame = 0; frame < 10; frame++)
        {
            host.Advance(1.0 / 60);
            float card = Presented(host, "Card", Role.Group).Y;
            float chart = Presented(host, "Chart", Role.Group).Y;
            float grid = Presented(host, "Grid line", Role.Image).Y;
            float plot = Presented(host, "Plot", Role.Image).Y;
            string seen = $"frame {frame}: card {card}, chart {chart}, grid {grid}, plot {plot}";
            await Assert.That(chart - card).IsEqualTo(10f).Within(0.5f).Because(seen);
            await Assert.That(grid - chart).IsEqualTo(50f).Within(0.5f).Because(seen);
            await Assert.That(plot - chart).IsEqualTo(0f).Within(0.5f).Because(seen);
            slid |= grid > before + 5 && grid < before + 65;
        }

        await Assert.That(slid).IsTrue();

        host.Settle();
        await Assert.That(Presented(host, "Grid line", Role.Image).Y).IsEqualTo(before + 70).Within(0.5f);
    }
}
