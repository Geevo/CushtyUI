using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public enum In : byte { Inner, Outer, Drag, Toggle, Step, Posted, Wheel, Twice }

public readonly record struct InMsg(In Kind, string? Text = null);

// Input hooks on plain boxes: tab order, key bubbling, a drag, steps and an expandable element.
internal sealed class InputApp : ComponentApp<InMsg>
{
    public const int Width = 480, Height = 400;
    public readonly List<string> Log = [];
    public readonly KeyState OuterKeys = new(), InnerKeys = new NoF2();
    public readonly PointerDrag Pad = new();
    public readonly List<(DragPhase Phase, Vector2 Point, bool Cancelled)> Drags = [];
    public readonly StepState Steps = new();
    public readonly List<(int Steps, bool ToStart, bool ToEnd, double Target)> Stepped = [];
    public readonly WheelState Wheel = new();
    public bool Open;
    public bool InnerPassesOn;
    public int Level = 5, Posted, Toggles, Doubles;

    // F2 isn't the inner element's: it goes straight on, with no message.
    private sealed class NoF2 : KeyState
    {
        protected override bool OnKey() => Key != Keys.F2;
    }

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(16);
        using (Column().Id(1).Gap(8))
        {
            using (Row().Id(1).Gap(8))
            {
                Stop(CurrentUi, "Three").TabIndex(3);
                Stop(CurrentUi, "One").TabIndex(1);
                Stop(CurrentUi, "Plain").Focusable();
                Stop(CurrentUi, "Skipped").TabIndex(-1);
                Stop(CurrentUi, "Plain two").Focusable();
            }

            using (Column().Id(2).Pad(8).OnKey(OuterKeys, new InMsg(In.Outer)))
            {
                Stop(CurrentUi, "Inner").Focusable().OnKey(InnerKeys, new InMsg(In.Inner));
            }

            Box()
                .Id(3)
                .Size(120, 60)
                .Fill(Colors.Surface)
                .Label("Pad")
                .Role(Role.Group)
                .OnDrag(Pad, new InMsg(In.Drag))
                .OnWheel(Wheel, new InMsg(In.Wheel))
                .OnDoubleClick(new InMsg(In.Twice))
                .Cursor(PointerCursor.Crosshair);
            Stop(CurrentUi, "More").Role(Role.Button).Expanded(Open).OnClick(new InMsg(In.Toggle));
            Box().Id(5).Size(120, 20).Label("Level").OnStep(Steps, new InMsg(In.Step)).Value(Level, 0, 10, 1);
        }
    }

    private static Element<InMsg> Stop(Ui<InMsg> ui, string name) =>
        ui.Box().Id(name).Size(60, 24).Fill(ui.Theme.Surface).Label(name).Role(Role.Group);

    protected override void Update(UiContext ctx, InMsg msg)
    {
        switch (msg.Kind)
        {
            case In.Inner:
                Log.Add($"inner {InnerKeys.Key}");
                if (InnerPassesOn)
                {
                    InnerKeys.Handled = false;
                }

                break;
            case In.Outer:
                Log.Add($"outer {OuterKeys.Key}");
                break;
            case In.Drag:
                Drags.Add((Pad.Phase, Pad.Point, Pad.Cancelled));
                break;
            case In.Toggle:
                Open = !Open;
                Toggles++;
                break;
            case In.Step:
                Stepped.Add((Steps.Steps, Steps.ToStart, Steps.ToEnd, Steps.Target));
                Level = (int)Steps.Apply(Level, 0, 10, 1);
                break;
            case In.Posted:
                Posted++;
                break;
            case In.Twice:
                Doubles++;
                break;
        }
    }
}

public class CustomInputTests
{
    private static HeadlessHost Open(AppBase app, int width, int height, FontLibrary fonts, float scale = 1) =>
        new(app, new HeadlessOptions { Width = width, Height = height, Scale = scale, Fonts = fonts });

    private static string? FocusedName(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Is(SemanticState.Focused))
            {
                return node.Name;
            }
        }

        return null;
    }

    private static Vector2 Centre(SemanticNode node) =>
        new(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);

    [Test]
    public async Task TabVisitsPositiveTabIndexesFirstThenDocumentOrderAndSkipsNegativeOnes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InputApp();
        using HeadlessHost host = Open(app, InputApp.Width, InputApp.Height, fonts);
        host.Settle();
        var order = new List<string?>();
        for (int i = 0; i < 8; i++)
        {
            host.Key(Keys.Tab);
            order.Add(FocusedName(host));
        }

        await Assert.That(string.Join(", ", order)).IsEqualTo("One, Three, Plain, Plain two, Inner, More, Level, One");
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(FocusedName(host)).IsEqualTo("Level");
        // A negative TabIndex is still focused by a press.
        host.Click(Centre(host.Find("Skipped")).X, Centre(host.Find("Skipped")).Y);
        await Assert.That(FocusedName(host)).IsEqualTo("Skipped");
    }

    [Test]
    public async Task KeysBubbleOutFromTheFocusUntilOneIsHandled()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InputApp();
        using HeadlessHost host = Open(app, InputApp.Width, InputApp.Height, fonts);
        host.Settle();
        host.Focus("Inner");
        host.Key('x');
        // Handled: the outer one never sees it.
        await Assert.That(string.Join(", ", app.Log)).IsEqualTo($"inner {(int)'x'}");
        app.Log.Clear();
        app.InnerPassesOn = true;
        host.Key('y');
        await Assert.That(string.Join(", ", app.Log)).IsEqualTo($"inner {(int)'y'}, outer {(int)'y'}");
        app.Log.Clear();
        host.Key(Keys.F2); // the inner hook passes it on before any message
        await Assert.That(string.Join(", ", app.Log)).IsEqualTo($"outer {Keys.F2}");
        app.Log.Clear();
        // Tab is still Tab when a handler passes it on.
        host.Key(Keys.Tab);
        await Assert.That(FocusedName(host)).IsEqualTo("More");
        await Assert.That(app.Log.Count).IsEqualTo(0); // the focus left: no handler
    }

    [Test]
    public async Task ADragHoldsThePointerIsPacedAndCanBeCancelled()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InputApp();
        using HeadlessHost host = Open(app, InputApp.Width, InputApp.Height, fonts);
        host.Settle();
        // Not held before it's pressed: a control drawn from Held looks at rest on its first frame.
        await Assert.That(app.Pad.Held).IsFalse();
        await Assert.That(new PointerDrag().Phase).IsEqualTo(DragPhase.Up);
        SemanticNode pad = host.Find("Pad");
        Vector2 at = Centre(pad);
        host.PointerDown(at.X, at.Y);
        await Assert.That(app.Drags.Count).IsEqualTo(1);
        await Assert.That(app.Drags[0].Phase).IsEqualTo(DragPhase.Down);
        await Assert.That(app.Drags[0].Point).IsEqualTo(new Vector2(pad.Bounds.Width / 2, pad.Bounds.Height / 2));
        await Assert.That(app.Pad.Size).IsEqualTo(new Vector2(pad.Bounds.Width, pad.Bounds.Height));
        // Five moves in one batch, the last well outside the element and over another: one Move, for the last point.
        for (int step = 1; step <= 5; step++)
        {
            host.Post(new PlatformEvent
            {
                Kind = PlatformEventKind.PointerMove,
                X = at.X + step * 60,
                Y = at.Y - step * 30,
            });
        }

        host.Pump();
        await Assert.That(app.Drags.Count).IsEqualTo(2);
        await Assert.That(app.Drags[1].Phase).IsEqualTo(DragPhase.Move);
        await Assert.That(app.Drags[1].Point)
            .IsEqualTo(new Vector2(pad.Bounds.Width / 2 + 300, pad.Bounds.Height / 2 - 150));
        await Assert.That(app.Pad.Travel).IsEqualTo(new Vector2(300, -150));
        // The held element's, wherever the pointer is.
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Crosshair);
        host.PointerUp(at.X + 300, at.Y - 150);
        await Assert.That(app.Drags[^1].Phase).IsEqualTo(DragPhase.Up);
        await Assert.That(app.Drags[^1].Cancelled).IsFalse();
        await Assert.That(app.Pad.Held).IsFalse();

        // Escape gives the drag up: a cancelled Up, and later moves go nowhere.
        app.Drags.Clear();
        host.PointerDown(at.X, at.Y);
        host.PointerMove(at.X + 20, at.Y);
        host.Settle();
        host.Key(Keys.Escape);
        await Assert.That(app.Drags[^1].Phase).IsEqualTo(DragPhase.Up);
        await Assert.That(app.Drags[^1].Cancelled).IsTrue();
        int count = app.Drags.Count;
        host.PointerMove(at.X + 40, at.Y);
        host.PointerUp(at.X + 40, at.Y);
        await Assert.That(app.Drags.Count).IsEqualTo(count);

        // So does the window losing the focus, as to another app by Alt+Tab.
        app.Drags.Clear();
        host.PointerDown(at.X, at.Y);
        host.PointerMove(at.X + 20, at.Y);
        host.Settle();
        host.SetWindowActive(false);
        host.Settle();
        await Assert.That(app.Drags[^1].Phase).IsEqualTo(DragPhase.Up);
        await Assert.That(app.Drags[^1].Cancelled).IsTrue();
        host.SetWindowActive(true);
        host.PointerUp(at.X + 20, at.Y);

        // The wheel and a double click on the same element.
        host.Wheel(at.X, at.Y, 0, 40);
        await Assert.That(app.Wheel.Delta).IsEqualTo(new Vector2(0, 40));
        host.Click(at.X, at.Y);
        host.Click(at.X, at.Y, clicks: 2);
        await Assert.That(app.Doubles).IsEqualTo(1);
    }

    // A knob whose cursor says whether it's held, as a page draws one.
    internal sealed class GrabApp : ComponentApp<int>
    {
        public readonly PointerDrag Knob = new();

        protected override void Render()
        {
            PointerCursor cursor = Knob.Held ? PointerCursor.Grabbing : PointerCursor.Grab;
            Root.Fill(Colors.Background).Pad(40);
            Box(id: 1, role: Role.Slider, label: "Knob")
                .Size(80)
                .Fill(Colors.Accent)
                .OnDrag(Knob, 1).Cursor(cursor)
                .Value(0, 0, 10, 1);
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task ACursorTheRenderChangesShowsWithoutAMove()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GrabApp();
        using HeadlessHost host = Open(app, 200, 200, fonts);
        host.Settle();
        Vector2 at = Centre(host.Find("Knob"));
        host.PointerMove(at.X, at.Y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Grab);
        // The press's render asks for Grabbing: it shows with the pointer still.
        host.PointerDown(at.X, at.Y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Grabbing);
        host.PointerUp(at.X, at.Y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Grab);
    }

    // A click swaps the element under the pointer for another with a cursor of its own, in the same place.
    internal sealed class SwapApp : ComponentApp<int>
    {
        public bool Swapped;

        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(40);
            if (Swapped)
            {
                Box(id: 2, role: Role.Button, label: "After")
                    .Size(80)
                    .Fill(Colors.Accent)
                    .Cursor(PointerCursor.Text);
            }
            else
            {
                Box(id: 1, role: Role.Button, label: "Before")
                    .Size(80)
                    .Fill(Colors.Accent)
                    .OnClick(1)
                    .Cursor(PointerCursor.Pointer);
            }
        }

        protected override void Update(UiContext ui, int message) => Swapped = true;
    }

    [Test]
    public async Task AnElementPutUnderAStillPointerShowsItsCursor()
    {
        // The render after the click hit tested the frame still shown, where the old element was; the new one's
        // cursor showed only when the pointer moved.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SwapApp();
        using HeadlessHost host = Open(app, 200, 200, fonts);
        host.Settle();
        Vector2 at = Centre(host.Find("Before"));
        host.PointerMove(at.X, at.Y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Pointer);
        host.PointerDown(at.X, at.Y);
        host.PointerUp(at.X, at.Y);
        host.Settle();
        await Assert.That(app.Swapped).IsTrue();
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Text);
    }

    [Test]
    public async Task StepsComeFromKeysAndFromScreenReaders()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InputApp();
        using HeadlessHost host = Open(app, InputApp.Width, InputApp.Height, fonts);
        host.Settle();
        SemanticNode level = host.Focus("Level", Role.Slider); // OnStep makes it a focusable slider
        await Assert.That(level.Value).IsEqualTo("5");
        await Assert.That(level.Max).IsEqualTo(10f);
        host.Key(Keys.Right);
        host.Key(Keys.Up);
        host.Key(Keys.Left, KeyModifiers.Shift);
        host.Key(Keys.PageDown);
        host.Key(Keys.End);
        host.Key(Keys.Home);
        host.Key(Keys.Right, KeyModifiers.Ctrl); // not a step
        string steps = string.Join(" ", app.Stepped.Select(step => step switch
        {
            { ToStart: true } => "start",
            { ToEnd: true } => "end",
            _ => step.Steps.ToString(),
        }));
        await Assert.That(steps).IsEqualTo("1 1 -1 -10 end start");
        await Assert.That(app.Level).IsEqualTo(0);

        // A screen reader's increment, decrement and value, through the same hook.
        var actions = (ISemanticActions)app;
        app.Stepped.Clear();
        await Assert.That(actions.Step(level.VisualId, 1)).IsTrue();
        await Assert.That(actions.Step(level.VisualId, 1)).IsTrue();
        await Assert.That(actions.Step(level.VisualId, -1)).IsTrue();
        host.Settle();
        await Assert.That(app.Level).IsEqualTo(1);
        await Assert.That(actions.SetValue(level.VisualId, 7)).IsTrue();
        host.Settle();
        await Assert.That(app.Stepped[^1].Target).IsEqualTo(7.0);
        await Assert.That(app.Stepped[^1].Steps).IsEqualTo(6); // the same move in whole steps
        await Assert.That(app.Level).IsEqualTo(7);
        await Assert.That(host.Find("Level", Role.Slider).Value).IsEqualTo("7");
    }

    [Test]
    public async Task ExpandAndCollapseClickOnlyWhenTheStateDiffers()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InputApp();
        using HeadlessHost host = Open(app, InputApp.Width, InputApp.Height, fonts);
        host.Settle();
        var actions = (ISemanticActions)app;
        SemanticNode more = host.Find("More", Role.Button);
        await Assert.That(more.Is(SemanticState.Expandable)).IsTrue();
        await Assert.That(more.Is(SemanticState.Expanded)).IsFalse();
        await Assert.That(actions.Expand(more.VisualId, false)).IsTrue(); // already collapsed
        host.Settle();
        await Assert.That(app.Toggles).IsEqualTo(0);
        await Assert.That(actions.Expand(more.VisualId, true)).IsTrue();
        host.Settle();
        await Assert.That(app.Toggles).IsEqualTo(1);
        await Assert.That(host.Find("More", Role.Button).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(actions.Expand(more.VisualId, true)).IsTrue(); // already expanded
        host.Settle();
        await Assert.That(app.Toggles).IsEqualTo(1);
        await Assert.That(actions.Expand(more.VisualId, false)).IsTrue();
        host.Settle();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(actions.Expand(host.Find("Pad").VisualId, true)).IsFalse(); // nothing to expand
    }

    [Test, NotInParallel] // allocation counters
    public async Task APostFromAnotherThreadWakesAnIdleWindowWithoutAllocating()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InputApp();
        using HeadlessHost host = Open(app, InputApp.Width, InputApp.Height, fonts);
        host.Settle();
        int wakes = 0;
        host.Ui.ThreadWake = () => Interlocked.Increment(ref wakes);
        long posterBytes = 0;
        void PostFromAnotherThread(int times)
        {
            var thread = new Thread(() =>
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < times; i++)
                {
                    app.Post(new InMsg(In.Posted, "from a worker"));
                }

                posterBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            });
            thread.Start();
            thread.Join();
        }

        PostFromAnotherThread(1);
        await Assert.That(wakes).IsEqualTo(1);
        await Assert.That(app.Posted).IsEqualTo(0); // not until the app thread runs a batch
        int frames = host.FramesRendered;
        host.Settle(); // idle until now: the wake makes it pump
        await Assert.That(app.Posted).IsEqualTo(1);
        await Assert.That(host.FramesRendered).IsGreaterThan(frames - 1);

        // Warm: posting and delivering allocate nothing, on either thread.
        for (int i = 0; i < 20; i++)
        {
            PostFromAnotherThread(8);
            host.Settle();
        }

        long bytes;
        using (NoGc.Region())
        {
            PostFromAnotherThread(8);
            long before = GC.GetAllocatedBytesForCurrentThread();
            host.Settle();
            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(app.Posted).IsEqualTo(1 + 21 * 8);
        int settled = host.FramesRendered;
        host.Advance(2); // delivered and drawn: idle again
        await Assert.That(host.FramesRendered - settled).IsEqualTo(0);
        await Allocations.AssertNone(posterBytes);
        await Allocations.AssertNone(bytes);
    }

    [Test]
    public async Task AFocusedElementThatIsntAFieldGetsWhatsTyped()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypingApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Surface");
        host.Type("ls -l");
        await Assert.That(app.Received.ToString()).IsEqualTo("ls -l");
    }

    internal sealed class TypingApp : ComponentApp<TerminalTests.TermMsg>
    {
        public readonly TextState Typed = new();
        public readonly System.Text.StringBuilder Received = new();

        protected override void Render()
        {
            Box(id: "surface", label: "Surface").Width(200).Height(100)
                .Focusable()
                .OnText(Typed, new TerminalTests.TermMsg(1));
        }

        protected override void Update(UiContext ui, TerminalTests.TermMsg message)
        {
            if (message.Value == 1)
            {
                Received.Append(Typed.Text);
            }
        }
    }
}
