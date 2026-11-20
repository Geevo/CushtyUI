using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Controls: popups, sliders, checkboxes and switches, tooltips.</summary>
public class ControlsTests
{
    private static int Child(ElementTree<Msg> tree, params int[] keys)
    {
        int id = ElementTree<Msg>.RootVisualId;
        foreach (int k in keys) id = tree.FindChild(id, k);
        return id;
    }

    // Root padding 10. A 100 px scroll container holds a 50 px spacer, the anchor (120 x 30) with an
    // open popup (an 80 px item inside 4 px padding), then 300 px of content.
    private static void DescribeMenu(Ui<Msg> ui, bool open = true)
    {
        ui.Reset(400, 300);
        ui.Root.Padding(10);
        using (ui.Column().Key(1).Height(100).Scroll().Begin())
        {
            ui.Box().Key(9).Height(50);
            using (ui.Box().Key(2).Width(120).Height(30).Begin())
                if (open)
                    using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                        ui.Box().Key(4).Height(80).OnClick(Msg.Inner);
            ui.Box().Key(5).Height(300).OnClick(Msg.Toggle);
        }
    }

    [Test]
    public async Task APopupOpensBelowItsAnchorAtLeastAsWideAndAboveLaterContent()
    {
        var sink = new CompositorSink();
        var tree = new ElementTree<Msg>(sink);
        var ui = new Ui<Msg>();
        DescribeMenu(ui);
        tree.Update(ui, 0);

        int popup = Child(tree, 1, 2, 3), item = Child(tree, 1, 2, 3, 4), later = Child(tree, 1, 5);
        await Assert.That(tree.LayoutRect(popup)).IsEqualTo(new RectF(10, 94, 120, 88));
        await Assert.That(tree.LayoutRect(item)).IsEqualTo(new RectF(14, 98, 112, 80));

        // It paints over the content described after it, and is not clipped by the 100 px scroller
        // (which ends at y = 110): its item can be hit at y = 170.
        var snapshot = new PresentationSnapshot();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        sink.Compositor.Tick(0);
        sink.Compositor.WriteSnapshot(snapshot, 0);
        await Assert.That(snapshot.HitTest(50, 100)).IsEqualTo(item);
        await Assert.That(snapshot.HitTest(50, 170)).IsEqualTo(item);

        // It still moves with the container's scrolling, like its anchor.
        int scroller = Child(tree, 1);
        sink.Compositor.Apply(CompositorCommand.ScrollTo(scroller, 0, 20, ScrollToMode.Snap, 0));
        sink.Compositor.Tick(0);
        await Assert.That(sink.Compositor.TryGetPresented(popup, 0, out RectF rect, out RectF clip)).IsTrue();
        await Assert.That(rect.Y).IsEqualTo(74f);
        await Assert.That(clip).IsEqualTo(RectF.Infinite);
    }

    [Test]
    public async Task APopupFlipsAboveWhenThereIsNoRoomBelowAndStaysInTheWindow()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        ui.Reset(400, 300);
        ui.Root.Padding(10).AlignItems(Align.End);
        ui.Spacer();
        using (ui.Box().Key(2).Width(60).Height(30).Begin())
            using (ui.Popup().Key(3).Width(200).Begin())
                ui.Box().Height(80);
        tree.Update(ui, 0);

        RectF anchor = tree.LayoutRect(Child(tree, 2));
        await Assert.That(anchor).IsEqualTo(new RectF(330, 260, 60, 30));
        // 88 px tall doesn't fit below (2 px left), so above; 200 px wide is shifted left to stay 4 px inside.
        await Assert.That(tree.LayoutRect(Child(tree, 2, 3))).IsEqualTo(new RectF(196, 168, 200, 88));
    }

    [Test]
    public async Task APressOutsideTheTopPopupOrEscapeDismissesIt()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        DescribeMenu(ui);
        tree.Update(ui, 0);

        await Assert.That(tree.TopPopupVisualId).IsEqualTo(Child(tree, 1, 2, 3));
        await Assert.That(tree.TryDismissOutside(Child(tree, 1, 2, 3, 4), out _)).IsFalse();
        await Assert.That(tree.TryDismissOutside(Child(tree, 1, 5), out Msg message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Remove);
        await Assert.That(tree.TryDismissOutside(-1, out _)).IsTrue();
        await Assert.That(tree.TryDismissTop(out message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Remove);

        DescribeMenu(ui, open: false);
        tree.Update(ui, 0);
        await Assert.That(tree.TopPopupVisualId).IsEqualTo(-1);
        await Assert.That(tree.TryDismissOutside(Child(tree, 1, 5), out _)).IsFalse();
    }

    [Test]
    public async Task ASliderFollowsThePointerAndKeysAndSnapsToItsStep()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        var volume = new SliderState(0, 100, 50, step: 1);
        void Describe()
        {
            ui.Reset(400, 300);
            ui.Root.Padding(10).AlignItems(Align.Start);
            ui.Slider(volume, Msg.Toggle).Key(1).Width(216);
        }
        Describe();
        tree.Update(ui, 0);
        int slider = Child(tree, 1);
        // The knob's centre travels 200 px, from x = 18 to x = 218.
        await Assert.That(tree.LayoutRect(tree.ChildAt(slider, 1)).X).IsEqualTo(110f);

        await Assert.That(tree.SliderPointerDown(tree.ChildAt(slider, 2), 118, 0, out bool changed, out Msg message)).IsTrue();
        await Assert.That(changed).IsFalse(); // already 50
        await Assert.That(tree.FocusedVisualId).IsEqualTo(slider);
        await Assert.That(tree.SliderPointerMove(68.4f, out changed, out message)).IsTrue();
        await Assert.That(changed).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Toggle);
        await Assert.That(volume.Value).IsEqualTo(25f);
        Describe();
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(tree.ChildAt(slider, 1)).X).IsEqualTo(60f);

        tree.SliderPointerMove(500, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(100f);
        tree.SliderPointerMove(-500, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(0f);
        await Assert.That(tree.SliderPointerUp()).IsTrue();
        await Assert.That(tree.SliderPointerMove(100, out _, out _)).IsFalse();

        await Assert.That(tree.SliderKey(Keys.Right, out changed, out _)).IsTrue();
        await Assert.That(volume.Value).IsEqualTo(1f);
        tree.SliderKey(Keys.PageUp, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(11f);
        tree.SliderKey(Keys.End, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(100f);
        await Assert.That(tree.SliderKey(Keys.Right, out changed, out _)).IsTrue();
        await Assert.That(changed).IsFalse(); // already at the end
        await Assert.That(tree.SliderKey(Keys.Tab, out _, out _)).IsFalse();

        // Dragging allocates nothing.
        tree.SliderPointerDown(slider, 20, 0, out _, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) tree.SliderPointerMove(18 + i % 200, out _, out _);
        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    public async Task CheckboxesAndSwitchesAreFocusableAndAnimateToTheirNewState()
    {
        var sink = new CompositorSink();
        var tree = new ElementTree<Msg>(sink);
        var ui = new Ui<Msg>();
        void Describe(bool on)
        {
            ui.Reset(400, 300);
            ui.Checkbox(on, Msg.Toggle, "Wrap").Key(1);
            ui.Switch(on, Msg.Inner, "Dark").Key(2);
        }
        Describe(false);
        tree.Update(ui, 0);
        await Assert.That(tree.FocusNext(backward: false, 0)).IsTrue();
        await Assert.That(tree.TryActivateFocused(out Msg message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Toggle);
        tree.FocusNext(backward: false, 0);
        tree.TryActivateFocused(out message);
        await Assert.That(message).IsEqualTo(Msg.Inner);

        int knob = tree.ChildAt(tree.ChildAt(Child(tree, 2), 0), 0);
        float off = tree.LayoutRect(knob).X;
        sink.ResetCounts();
        Describe(true);
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(knob).X).IsEqualTo(off + 16);
        await Assert.That(sink.Animates).IsGreaterThan(0);
        await Assert.That(sink.Creates).IsEqualTo(0);
    }

    // A real UiApp, driven the way DesktopHost drives it.
    private sealed class ControlsApp : UiApp<Msg>
    {
        public readonly SliderState Volume = new(0, 100, 0, step: 1);
        public readonly int[] Received = new int[4];
        public bool Open;
        public ElementTree<Msg> T => Tree;

        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(10).Gap(10).AlignItems(Align.Start);
            ui.Slider(Volume, Msg.None).Key(1).Width(216);
            using (ui.Box().Key(2).Width(120).Height(30).OnClick(Msg.Inner).Tooltip("Opens the menu").Begin())
                if (Open)
                    using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                        ui.Box().Key(4).Height(80);
            ui.Box().Key(5).Width(300).Height(40).OnClick(Msg.Toggle);
        }

        protected override void Update(UiContext ui, Msg message)
        {
            Received[(int)message]++;
            if (message == Msg.Inner) Open = true;
            if (message == Msg.Remove) Open = false;
        }
    }

    private sealed class Host
    {
        public readonly CommandQueue Queue = new();
        public readonly PresentationSnapshot Snapshot = new();
        public readonly ManualAnimationClock Clock = new();
        public readonly Compositor Compositor = new();
        public readonly SceneT Scene = new();
        public readonly UiContext Ui;
        public Host()
        {
            Ui = new UiContext(Queue, Snapshot, Clock) { Shaper = new FakeShaper(), Width = 400, Height = 300 };
            Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        }

        public void Frame()
        {
            Queue.Commit();
            while (Queue.TryDequeue(out CompositorCommand c)) Compositor.Apply(c);
            Compositor.Tick(Clock.Now);
            Compositor.BuildScene(Scene, Clock.Now);
            Compositor.WriteSnapshot(Snapshot, Clock.Now);
            Clock.Advance(1 / 240.0);
        }

        public void Send(UiApp<Msg> app, PlatformEventKind kind, float x, float y, int key = 0)
        {
            app.OnEvent(Ui, new PlatformEvent { Kind = kind, Button = PointerButton.Left, X = x, Y = y, Clicks = 1, Key = key });
            app.OnEventsHandled(Ui);
        }
    }

    private static (Host, ControlsApp) Start()
    {
        var host = new Host();
        var app = new ControlsApp();
        app.OnStart(host.Ui);
        host.Frame();
        return (host, app);
    }

    [Test]
    public async Task SliderMovesAreDeliveredAtMostOncePerPresentedFrameAndOnRelease()
    {
        var (host, app) = Start();
        RectF slider = app.T.LayoutRect(Child(app.T, 1));
        float y = slider.Y + slider.Height / 2;

        host.Send(app, PlatformEventKind.PointerDown, 18, y); // at 0 already: no message
        host.Frame();
        await Assert.That(app.T.DraggingSlider).IsTrue();
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(0);

        // Eight moves in one batch: one message and one render, for the last position.
        int renders = app.RenderStats.RenderCount;
        for (int k = 1; k <= 8; k++)
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = 18 + k * 10, Y = y });
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(1);
        await Assert.That(app.Volume.Value).IsEqualTo(40f);

        // More moves before the next present: held back, and a wake-up is requested.
        host.Send(app, PlatformEventKind.PointerMove, 118, y);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsTrue();
        host.Frame();
        app.OnEventsHandled(host.Ui); // the wake-up
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 2);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(2);

        // A move then the release in the same frame: the release delivers the final value at once.
        app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = 168, Y = y });
        app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = 168, Y = y });
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(3);
        await Assert.That(app.Volume.Value).IsEqualTo(75f);
        await Assert.That(app.T.DraggingSlider).IsFalse();
    }

    [Test]
    public async Task AHeldBackSliderMoveGoesOutWhenTheRenderThreadIsIdleInsteadOfPresenting()
    {
        // A flush that changes nothing on screen produces no present. The held-back move must still go
        // out once the render thread says it is idle; waiting for a present left the two threads waking
        // each other ~120,000 times a second with the move never applied (seen after a display-scale change).
        var (host, app) = Start();
        RectF slider = app.T.LayoutRect(Child(app.T, 1));
        float y = slider.Y + slider.Height / 2;
        host.Send(app, PlatformEventKind.PointerDown, 18, y);
        host.Frame();
        host.Send(app, PlatformEventKind.PointerMove, 68, y);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(1);

        host.Send(app, PlatformEventKind.PointerMove, 118, y); // no present since the last flush: held back
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(1);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsTrue();
        host.Snapshot.MarkCaughtUp(); // the render thread's answer when it has nothing to present
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(2);
        await Assert.That(app.Volume.Value).IsEqualTo(50f);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsFalse(); // flushed, not re-requested
    }

    [Test]
    public async Task APressOutsideAnOpenPopupClosesItWithoutClickingWhatIsUnderIt()
    {
        var (host, app) = Start();
        RectF button = app.T.LayoutRect(Child(app.T, 2)), below = app.T.LayoutRect(Child(app.T, 5));
        host.Send(app, PlatformEventKind.PointerDown, button.X + 5, button.Y + 5);
        host.Send(app, PlatformEventKind.PointerUp, button.X + 5, button.Y + 5);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        await Assert.That(app.T.TopPopupVisualId).IsEqualTo(Child(app.T, 2, 3));

        // The popup covers the top of the next box; a press on the box's uncovered right end closes it.
        float x = below.Right - 10, y = below.Y + 20;
        await Assert.That(host.Snapshot.HitTest(x, y)).IsEqualTo(Child(app.T, 5));
        host.Send(app, PlatformEventKind.PointerDown, x, y);
        host.Send(app, PlatformEventKind.PointerUp, x, y);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.Received[(int)Msg.Remove]).IsEqualTo(1);
        await Assert.That(app.Received[(int)Msg.Toggle]).IsEqualTo(0);

        // Escape closes it too.
        host.Frame();
        host.Send(app, PlatformEventKind.PointerDown, button.X + 5, button.Y + 5);
        host.Send(app, PlatformEventKind.PointerUp, button.X + 5, button.Y + 5);
        await Assert.That(app.Open).IsTrue();
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        await Assert.That(app.Open).IsFalse();
    }

    [Test]
    public async Task ATooltipShowsAfterTheDelayBelowItsElementAndHidesWhenThePointerLeaves()
    {
        var (host, app) = Start();
        int button = Child(app.T, 2);
        RectF b = app.T.LayoutRect(button);
        double now = host.Clock.Now;
        host.Send(app, PlatformEventKind.PointerMove, b.X + 5, b.Y + 5);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(now + app.TooltipDelay).Within(1e-9);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);

        host.Clock.Advance(app.TooltipDelay);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);
        int bubble = app.T.ChildAt(ElementTree<Msg>.RootVisualId, 3);
        RectF r = app.T.LayoutRect(bubble);
        await Assert.That(r.X).IsEqualTo(b.X);
        await Assert.That(r.Y).IsEqualTo(b.Bottom + ElementTree<Msg>.PopupGap);
        await Assert.That(app.T.GetTextLayout(app.T.ChildAt(bubble, 0))).IsNotNull();
        host.Frame();

        // Off the element: hidden at once. Back on it soon after: shown again almost immediately.
        host.Send(app, PlatformEventKind.PointerMove, 390, 290);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.T.ChildAt(ElementTree<Msg>.RootVisualId, 3)).IsEqualTo(-1);
        host.Frame();
        now = host.Clock.Now;
        host.Send(app, PlatformEventKind.PointerMove, b.X + 6, b.Y + 6);
        await Assert.That(app.NextTimer(host.Ui)).IsLessThan(now + 0.1);

        // A press hides it and it stays hidden while the pointer stays on the element.
        host.Clock.Advance(0.1);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
        host.Frame();
        host.Send(app, PlatformEventKind.PointerDown, b.X + 6, b.Y + 6);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);
    }

    [Test]
    public async Task TheTooltipOfTheButtonThatOpenedAMenuDoesNotShowOverTheMenu()
    {
        var (host, app) = Start();
        int button = Child(app.T, 2);
        RectF b = app.T.LayoutRect(button);
        host.Send(app, PlatformEventKind.PointerMove, b.X + 5, b.Y + 5);
        host.Send(app, PlatformEventKind.PointerDown, b.X + 5, b.Y + 5);
        host.Send(app, PlatformEventKind.PointerUp, b.X + 5, b.Y + 5);
        host.Frame();
        await Assert.That(app.Open).IsTrue();

        // The pointer rests on the button, and moves a little on it: no tooltip while its menu is open.
        host.Send(app, PlatformEventKind.PointerMove, b.X + 7, b.Y + 6);
        host.Clock.Advance(1);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);

        // Once the menu closes, it comes back.
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        await Assert.That(app.Open).IsFalse();
        host.Frame();
        host.Send(app, PlatformEventKind.PointerMove, b.X + 8, b.Y + 6);
        host.Clock.Advance(app.TooltipDelay);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
    }

    private sealed class MenuApp : UiApp<Msg>
    {
        public static readonly ColorF Hover = new(0.3f, 0.3f, 0.4f);
        public ElementTree<Msg> T => Tree;
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(20).Gap(8).AlignItems(Align.Start);
            using (ui.Row().Key(2).Width(200).Height(30).Padding(10, 0).HoverFill(new ColorF(0.2f, 0.2f, 0.2f)).OnClick(Msg.Inner).Tooltip("Font").Begin())
            {
                ui.Text("Fira Sans").Grow();
                using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                    for (int i = 0; i < 5; i++)
                        ui.Text("Item").Key(i).Padding(8, 6).Radius(5).HoverFill(Hover).OnClick(Msg.Toggle);
            }
            ui.Text("Reset").Key(5).Padding(14, 7).HoverFill(new ColorF(0.5f, 0.2f, 0.2f)).OnClick(Msg.Toggle);
        }
        protected override void Update(UiContext ui, Msg message) { }
    }

    [Test]
    public async Task AHoverFillFadesInAndOutWithoutDarkening()
    {
        // Moving between menu items crossfades their hover fills. Transparent is (0, 0, 0, 0): animated as
        // straight RGBA the fading items went darker than the menu behind them, which flickered.
        var host = new Host();
        var app = new MenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF first = app.T.LayoutRect(Child(app.T, 2, 3, 0)), second = app.T.LayoutRect(Child(app.T, 2, 3, 1));
        void MoveTo(float y)
        {
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = first.X + 30, Y = y });
            app.OnEventsHandled(host.Ui);
        }
        MoveTo(first.Y + 10);
        for (int i = 0; i < 60; i++) host.Frame();
        MoveTo(second.Y + 10);

        int partial = 0;
        float worst = 0;
        for (int i = 0; i < 60; i++)
        {
            host.Frame();
            foreach (ref readonly QuadPrimitive q in host.Scene.Quads)
            {
                if (q.Kind != QuadPrimitive.KindRect || q.Background.W <= 0.01f || q.Background.W >= 0.99f) continue;
                if (q.Bounds.X != first.X || (q.Bounds.Y != first.Y && q.Bounds.Y != second.Y)) continue;
                partial++;
                worst = MathF.Max(worst, MathF.Abs(q.Background.X - MenuApp.Hover.R) + MathF.Abs(q.Background.Z - MenuApp.Hover.B));
            }
        }
        await Assert.That(partial).IsGreaterThan(10); // both items were caught mid-fade
        await Assert.That(worst).IsLessThan(0.002f);  // in colour: only coverage changed
    }

    private sealed class KeyMenuApp : UiApp<Msg>
    {
        public bool Open;
        public int Picked;
        public ElementTree<Msg> T => Tree;
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(20).Gap(8).AlignItems(Align.Start);
            using (ui.Row().Key(2).Width(200).Height(30).OnClick(Msg.Toggle).Begin())
            {
                ui.Text("Font").Grow();
                if (Open)
                    using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                        for (int i = 0; i < 5; i++)
                            ui.Text("Item").Key(i).Padding(8, 6).OnClick(Msg.Inner);
            }
            ui.Text("Reset").Key(5).Padding(14, 7).OnClick(Msg.None);
        }
        protected override void Update(UiContext ui, Msg message)
        {
            switch (message)
            {
                case Msg.Toggle: Open = !Open; break;
                case Msg.Remove: Open = false; break;
                case Msg.Inner: Picked++; Open = false; break;
            }
        }
    }

    [Test]
    public async Task AMenuOpenedFromTheKeyboardIsNavigatedWithArrowsAndTabAndGivesFocusBack()
    {
        var host = new Host();
        var app = new KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        void Key(int key, KeyModifiers mods = KeyModifiers.None)
        {
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = mods });
            app.OnEventsHandled(host.Ui);
            host.Frame();
        }
        int opener = Child(app.T, 2);
        int Item(int i) => Child(app.T, 2, 3, i);

        Key(Keys.Tab);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(opener);
        Key(Keys.Enter);
        await Assert.That(app.Open).IsTrue();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(0)); // opened by keyboard: first item focused

        Key(Keys.Down);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(1));
        Key(Keys.Up);
        Key(Keys.Up); // wraps
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Home);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(0));
        Key(Keys.End);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Tab); // Tab stays inside the menu
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(0));
        Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Up);
        Key(Keys.Enter); // picks item 3, which closes the menu
        await Assert.That(app.Picked).IsEqualTo(1);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(opener); // focus goes back to the opener

        Key(Keys.Enter);
        Key(Keys.Escape);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(opener);
    }

    [Test]
    public async Task AMenuOpenedWithThePointerTakesFocusOnTheFirstArrowKey()
    {
        var host = new Host();
        var app = new KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.T.LayoutRect(Child(app.T, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        int openerId = Child(app.T, 2);
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(openerId); // the press focused the opener, quietly: no ring

        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Down);
        host.Frame();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Child(app.T, 2, 3, 0));
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Up);
        host.Frame();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Child(app.T, 2, 3, 4));

        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        host.Frame();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(openerId); // back on the opener the press focused
    }

    // A chat app's composer menus: a pick with the pointer put the focus back on the opener with the ring round it, which a
    // browser shows only when the menu was used from the keyboard.
    [Test]
    public async Task AMenuPickedFromWithThePointerGivesTheFocusBackWithoutTheRing()
    {
        var host = new Host();
        var app = new KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.T.LayoutRect(Child(app.T, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        RectF item = app.T.LayoutRect(Child(app.T, 2, 3, 1));
        host.Send(app, PlatformEventKind.PointerDown, item.X + 4, item.Y + 4);
        host.Send(app, PlatformEventKind.PointerUp, item.X + 4, item.Y + 4);
        host.Frame();
        await Assert.That(app.Picked).IsEqualTo(1);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.T.FocusedVisualId).IsEqualTo(Child(app.T, 2)); // back on the opener
        await Assert.That(app.T.FocusRingShown).IsFalse();
    }

    [Test]
    public async Task APopupFadesInWhenItOpensAndOutWhenItClosesWithoutBlockingClicks()
    {
        var host = new Host();
        var app = new KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.T.LayoutRect(Child(app.T, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        RectF item = app.T.LayoutRect(Child(app.T, 2, 3, 0));

        // It starts transparent but takes clicks from its first frame.
        await Assert.That(host.Snapshot.HitTest(item.X + 4, item.Y + 4)).IsEqualTo(Child(app.T, 2, 3, 0));
        host.Frame();
        await Assert.That(LowestOpacity(host)).IsGreaterThan(0f).And.IsLessThan(0.5f);
        for (int i = 0; i < 120 && host.Compositor.IsAnimating; i++) host.Frame();
        await Assert.That(host.Compositor.IsAnimating).IsFalse();
        await Assert.That(LowestOpacity(host)).IsEqualTo(1f);

        // Escape closes it: the tree forgets it at once, the compositor keeps painting it while it fades.
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        host.Frame();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(6); // the popup and its 5 items
        host.Frame(); // the fade starts from fully opaque at the moment it closed
        float fading = LowestOpacity(host);
        await Assert.That(fading).IsGreaterThan(0f).And.IsLessThan(1f);
        // Clicks go through a closing popup to what is under it.
        await Assert.That(host.Snapshot.HitTest(item.X + 4, item.Y + 4)).IsNotEqualTo(Child(app.T, 2, 3, 0));

        // Reopening straight away reuses the ids while the old one is still fading.
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        for (int i = 0; i < 120 && host.Compositor.IsAnimating; i++) host.Frame();
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        await Assert.That(host.Compositor.TryGetPresented(Child(app.T, 2, 3), host.Clock.Now, out _, out _)).IsTrue();
        await Assert.That(LowestOpacity(host)).IsEqualTo(1f);
    }

    /// <summary>Lowest opacity drawn: everything but a fading popup is opaque in this app.</summary>
    private static float LowestOpacity(Host host)
    {
        float min = 1;
        foreach (ref readonly var q in host.Scene.Quads) min = MathF.Min(min, q.Opacity);
        return min;
    }
}
