using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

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
        host.Compositor.TryGetBounds(host.Find(name, role).VisualId, host.Now, out RectF r);
        return r;
    }

    [Test]
    public async Task WhatAnExpanderPushesDownSlidesWithIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Page.Mail) { LoadDictionaries = false };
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
        var app = new GalleryApp(Page.Mail) { LoadDictionaries = false, Theme = Theme.Light };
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
        float backgroundGone = (Theme.Light.Background.R - mid.R) / (Theme.Light.Background.R - Theme.Dark.Background.R);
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
            var app = new GalleryApp(Page.Mail) { LoadDictionaries = false, Theme = Theme.Light };
            if (reduced) app.ReducedMotion = true;
            else app.Motion = MotionMode.Off;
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
            if (reduced) await Assert.That(Presented(host, "Subject", Role.TextField).Y).IsEqualTo(y);
        }
    }

    [Test]
    public async Task SnapPlacesASubtreeAtOnceAndAnimateInsideBringsMotionBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        float height = 50;
        var app = new SceneApp(ui =>
        {
            ui.Box().Key(1).Height(height).Role(Role.Group).Label("Above");
            using (ui.Column().Key(2).Snap().Begin())
            {
                ui.Box().Key(1).Height(10).Role(Role.Group).Label("Snapped");
                ui.Box().Key(2).Height(10).Animate(SpringSpec.Snappy).Role(Role.Group).Label("Animated");
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        float snappedBefore = Presented(host, "Snapped", Role.Group).Y;
        float animatedBefore = Presented(host, "Animated", Role.Group).Y;
        height = 100;
        app.Rerender();
        host.Advance(0.03);

        // The box above grows on its spring; the snapped column's child is at its new place at once; the child
        // marked Animate moves on a spring of its own.
        float above = Presented(host, "Above", Role.Group).Height;
        float snapped = Presented(host, "Snapped", Role.Group).Y;
        float animated = Presented(host, "Animated", Role.Group).Y;
        string seen = $"above {above}, snapped {snappedBefore} to {snapped}, animated {animatedBefore} to {animated}";
        await Assert.That(above).IsGreaterThan(50).And.IsLessThan(100).Because(seen);
        await Assert.That(snapped).IsEqualTo(snappedBefore + 50).Because(seen);
        await Assert.That(animated).IsGreaterThan(animatedBefore).And.IsLessThan(animatedBefore + 50).Because(seen);
    }

    [Test]
    public async Task ColoursChangeOnTheQuickSpringAndLayoutOnTheThemes()
    {
        var (tree, ui, sink) = Make();
        var theme = new Theme { Spring = new SpringSpec(0.5, 0.2) };
        CompositorCommand last = default;
        var spy = new SpySink(sink, c => { if (c.Kind == CommandKind.SetProperty && c.SpringDuration > 0) last = c; });
        tree = new ElementTree<Msg>(spy);
        void Render(ColorF fill, float h)
        {
            ui.Reset(400, 400);
            ui.Theme = theme;
            ui.Box().Key(1).Height(h).Fill(fill);
        }
        Render(ColorF.White, 10);
        tree.Update(ui, 0);
        Render(ColorF.Black, 10);
        tree.Update(ui, 0);
        await Assert.That((double)last.SpringDuration).IsEqualTo(ElementTree<Msg>.InteractionSpring.Duration).Within(1e-6);
        Render(ColorF.Black, 20);
        tree.Update(ui, 0);
        await Assert.That(last.Property).IsEqualTo(VisualProperty.Bounds);
        await Assert.That((double)last.SpringDuration).IsEqualTo(0.5).Within(1e-6);
    }

    private sealed class SpySink(CompositorSink inner, Action<CompositorCommand> spy) : ICompositorSink
    {
        public void Send(in CompositorCommand c)
        {
            spy(c);
            inner.Send(c);
        }
    }

    [Test]
    public async Task AVirtualisedListsRowsDoNotSlideWhenItScrolls()
    {
        var (tree, ui, sink) = Make();
        const int count = 1000;
        const float row = 40;
        void Describe()
        {
            ui.Reset(400, 600);
            using (var rows = ui.Column().Key(1).Height(400).Virtualize(count, row).Begin())
                for (int i = rows.First; i < rows.End; i++) ui.Text($"Row {i}").Fill(ColorF.White); // unkeyed: matched by slot
        }
        void Pass(double t)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                Describe();
                tree.Update(ui, t);
                if (!tree.VirtualWindowsStale) break;
            }
        }
        tree.Shaper = new FakeShaper();
        tree.Attach(ui);
        Pass(0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double t = 0;
        tree.Wheel(list, 0, 30 * row, t);
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (sink.Compositor.Tick(t) || i < 2); i++) { sink.Compositor.BuildScene(scene, t); t += 1 / 240.0; }
        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, t);
        tree.SyncScrollOffsets(snapshot);
        await Assert.That(tree.VirtualWindowsStale).IsTrue();
        sink.ResetCounts();
        Pass(t);
        await Assert.That(tree.RealisedRows(list).First).IsGreaterThan(0);
        await Assert.That(sink.Animates).IsEqualTo(0);
    }

    [Test]
    public async Task WhatThePointerDragsFollowsItWithoutASpring()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Page.Drag);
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

    private sealed class NotesApp : UiApp<SMsg>
    {
        public readonly TextEditor Notes = new(2048) { Multiline = true };
        protected override void Render(Ui<SMsg> ui)
        {
            using (ui.Column().Key(1).Width(320).Padding(16).Gap(12).Begin())
            {
                ui.TextField(Notes, "Notes").Key(1);
                ui.Text("Below").Key(2);
            }
        }
        protected override void Update(UiContext ui, SMsg m) { }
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
        await Assert.That(Presented(host, "Below", Role.Text).Y).IsGreaterThan(before + 10); // it wrapped, and the label moved down at once
    }
}

public class DragMotionTests
{
    private static RectF Presented(HeadlessHost host, SemanticNode node)
    {
        host.Compositor.TryGetBounds(node.VisualId, host.Now, out RectF r);
        return r;
    }

    [Test]
    public async Task ABucketGrowsOnASpringAsACardIsDraggedOverIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Page.Board);
        using HeadlessHost host = GalleryTests.Open(app, fonts);
        host.Settle();
        SemanticNode card = host.Find("Sketch the launch page", Role.Button), done = host.Find("Done", Role.Group);
        float before = done.Bounds.Height;
        float x0 = card.Bounds.X + card.Bounds.Width / 2, y0 = card.Bounds.Y + 20;
        float x1 = done.Bounds.X + done.Bounds.Width / 2, y1 = done.Bounds.Y + 60;
        host.DragTo(x0, y0, x1, y1, steps: 8, release: false);
        // The gap opened in Done: the bucket's border grows to hold it over a spring, not in one frame.
        host.Advance(1 / 60.0);
        float mid = Presented(host, done).Height;
        host.Settle();
        float after = Presented(host, done).Height;
        host.PointerUp(x1, y1);
        await Assert.That(after).IsGreaterThan(before + 40);
        await Assert.That(mid).IsLessThan(after - 5);
    }
}

public class AppearMotionTests
{
    private sealed class ToggleApp : UiApp<SMsg>
    {
        public bool Shown;
        protected override void Render(Ui<SMsg> ui)
        {
            using (ui.Column().Key(1).Width(300).Padding(16).Gap(8).Begin())
            {
                ui.Button(new SMsg(Act.Save), "Toggle").Key(1);
                if (Shown)
                    using (ui.Column().Key(2).Padding(8).Fill(ui.Theme.Accent).Role(Role.Group).Label("Extra").Begin())
                        ui.Text("More options").Key(1);
                ui.Text("Below").Key(3);
            }
        }
        protected override void Update(UiContext ui, SMsg m) => Shown = !Shown;
    }

    private static float Opacity(HeadlessHost host, string name, Role role)
    {
        host.Compositor.TryGetOnScreen(host.Find(name, role).VisualId, host.Now, out _, out float o);
        return o;
    }

    [Test]
    public async Task WhatComesInFadesInAndWhatGoesFadesOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool off in new[] { false, true })
        {
            var app = new ToggleApp();
            if (off) app.Motion = MotionMode.Off;
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
            host.Settle();
            host.Click("Toggle", Role.Button);
            host.Advance(1 / 60.0);
            float group = Opacity(host, "Extra", Role.Group), text = Opacity(host, "More options", Role.Text);
            if (off)
            {
                await Assert.That(group).IsEqualTo(1f);
                await Assert.That(text).IsEqualTo(1f);
            }
            else
            {
                // It and what it holds come in together, part way there one frame in.
                await Assert.That(group).IsGreaterThan(0f).And.IsLessThan(0.9f);
                await Assert.That(text).IsEqualTo(group).Within(0.001f);
            }
            host.Settle();
            await Assert.That(Opacity(host, "More options", Role.Text)).IsEqualTo(1f);

            host.Click("Toggle", Role.Button);
            host.Advance(1 / 60.0);
            await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(off ? 0 : 2); // the group and its text
            host.Settle();
            await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        }
    }
}

public class VirtualRowMotionTests
{
    private sealed class MailApp : UiApp<SMsg>
    {
        public readonly List<int> Ids = Enumerable.Range(0, 200).ToList();
        private static readonly string[] Names = Enumerable.Range(0, 200).Select(i => $"Mail {i}").ToArray();
        protected override void Render(Ui<SMsg> ui)
        {
            using (ui.Column().Key(1).Width(300).Height(260).Padding(8).Begin())
            {
                ui.Button(new SMsg(Act.Save), "Archive").Key(1);
                using (var rows = ui.Column().Key(2).Grow().Virtualize(Ids.Count, 40).Role(Role.List).Label("Mail").Begin())
                    for (int i = rows.First; i < rows.End; i++)
                        ui.Text(Names[Ids[i]]).Key(Ids[i]).Height(40).Role(Role.ListItem).Label(Names[Ids[i]]);
            }
        }
        protected override void Update(UiContext ui, SMsg m) => Ids.RemoveAt(1);
    }

    [Test]
    public async Task RowsOfAVirtualisedListCloseUpOnASpringWithoutAnimate()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        float before = host.Find("Mail 3", Role.ListItem).Bounds.Y;
        host.Click("Archive", Role.Button);
        host.Advance(1 / 60.0);
        host.Compositor.TryGetBounds(host.Find("Mail 3", Role.ListItem).VisualId, host.Now, out RectF mid);
        host.Settle();
        float after = host.Find("Mail 3", Role.ListItem).Bounds.Y;
        await Assert.That(after).IsEqualTo(before - 40).Within(0.5f);
        await Assert.That(mid.Y).IsGreaterThan(after + 2).And.IsLessThan(before);
    }
}
