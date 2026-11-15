using System.Numerics;
using Custom;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public enum In : byte { Inner, Outer, Drag, Toggle, Step, Posted, Wheel, Twice }

public readonly record struct InMsg(In Kind, string? Text = null);

// The input hooks on plain boxes: tab order, key bubbling, a drag, steps and an expandable element.
internal sealed class InputApp : UiApp<InMsg>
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

    protected override void Render(Ui<InMsg> ui)
    {
        ui.Root.Fill(ui.Theme.Background).Padding(16);
        using (ui.Column().Key(1).Gap(8).Begin())
        {
            using (ui.Row().Key(1).Gap(8).Begin())
            {
                Stop(ui, "Three").TabIndex(3);
                Stop(ui, "One").TabIndex(1);
                Stop(ui, "Plain").Focusable();
                Stop(ui, "Skipped").TabIndex(-1);
                Stop(ui, "Plain two").Focusable();
            }
            using (ui.Column().Key(2).Padding(8).OnKey(OuterKeys, new InMsg(In.Outer)).Begin())
                Stop(ui, "Inner").Focusable().OnKey(InnerKeys, new InMsg(In.Inner));
            ui.Box().Key(3).Size(120, 60).Fill(ui.Theme.Surface).Label("Pad").Role(Role.Group).OnDrag(Pad, new InMsg(In.Drag))
                .OnWheel(Wheel, new InMsg(In.Wheel)).OnDoubleClick(new InMsg(In.Twice)).Cursor(PointerCursor.Crosshair);
            Stop(ui, "More").Role(Role.Button).Expanded(Open).OnClick(new InMsg(In.Toggle));
            ui.Box().Key(5).Size(120, 20).Label("Level").OnStep(Steps, new InMsg(In.Step)).Value(Level, 0, 10, 1);
        }
    }

    private static Element<InMsg> Stop(Ui<InMsg> ui, string name) =>
        ui.Box().Key(name).Size(60, 24).Fill(ui.Theme.Surface).Label(name).Role(Role.Group);

    protected override void Update(UiContext ctx, InMsg msg)
    {
        switch (msg.Kind)
        {
            case In.Inner:
                Log.Add($"inner {InnerKeys.Key}");
                if (InnerPassesOn) InnerKeys.Handled = false;
                break;
            case In.Outer: Log.Add($"outer {OuterKeys.Key}"); break;
            case In.Drag: Drags.Add((Pad.Phase, Pad.Point, Pad.Cancelled)); break;
            case In.Toggle: Open = !Open; Toggles++; break;
            case In.Step:
                Stepped.Add((Steps.Steps, Steps.ToStart, Steps.ToEnd, Steps.Target));
                Level = (int)Steps.Apply(Level, 0, 10, 1);
                break;
            case In.Posted: Posted++; break;
            case In.Twice: Doubles++; break;
        }
    }
}

public class CustomInputTests
{
    private static HeadlessHost Open(DesktopApp app, int width, int height, FontLibrary fonts, float scale = 1) =>
        new(app, new HeadlessOptions { Width = width, Height = height, Scale = scale, Fonts = fonts });

    private static string? FocusedName(HeadlessHost host)
    {
        foreach (SemanticNode n in host.Semantics())
            if (n.Is(SemanticState.Focused)) return n.Name;
        return null;
    }

    private static Vector2 Centre(SemanticNode n) => new(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);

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
        await Assert.That(string.Join(", ", app.Log)).IsEqualTo($"inner {(int)'x'}"); // handled: the outer one never sees it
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
        SemanticNode pad = host.Find("Pad");
        Vector2 at = Centre(pad);
        host.PointerDown(at.X, at.Y);
        await Assert.That(app.Drags.Count).IsEqualTo(1);
        await Assert.That(app.Drags[0].Phase).IsEqualTo(DragPhase.Down);
        await Assert.That(app.Drags[0].Point).IsEqualTo(new Vector2(pad.Bounds.Width / 2, pad.Bounds.Height / 2));
        await Assert.That(app.Pad.Size).IsEqualTo(new Vector2(pad.Bounds.Width, pad.Bounds.Height));
        // Five moves in one batch, the last well outside the element and over another: one Move, for the last point.
        for (int k = 1; k <= 5; k++) host.Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = at.X + k * 60, Y = at.Y - k * 30 });
        host.Pump();
        await Assert.That(app.Drags.Count).IsEqualTo(2);
        await Assert.That(app.Drags[1].Phase).IsEqualTo(DragPhase.Move);
        await Assert.That(app.Drags[1].Point).IsEqualTo(new Vector2(pad.Bounds.Width / 2 + 300, pad.Bounds.Height / 2 - 150));
        await Assert.That(app.Pad.Travel).IsEqualTo(new Vector2(300, -150));
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Crosshair); // the held element's, wherever the pointer is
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

        // The wheel and a double click on the same element.
        host.Wheel(at.X, at.Y, 0, 40);
        await Assert.That(app.Wheel.Delta).IsEqualTo(new Vector2(0, 40));
        host.Click(at.X, at.Y);
        host.Click(at.X, at.Y, clicks: 2);
        await Assert.That(app.Doubles).IsEqualTo(1);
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
        string steps = string.Join(" ", app.Stepped.Select(s => s.ToStart ? "start" : s.ToEnd ? "end" : s.Steps.ToString()));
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
                for (int i = 0; i < times; i++) app.Post(new InMsg(In.Posted, "from a worker"));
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
        for (int i = 0; i < 20; i++) { PostFromAnotherThread(8); host.Settle(); }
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

    // The sample ----------------------------------------------------------------------------------------

    private static HeadlessHost OpenCustom(CustomApp app, FontLibrary fonts, float scale = 1) =>
        Open(app, CustomApp.Width, CustomApp.Height, fonts, scale);

    [Test]
    public async Task TheSampleIsIdleFocusedHoveredAndMidDrag()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CustomApp();
        using HeadlessHost host = OpenCustom(app, fonts);
        host.Settle();
        int Idle()
        {
            host.Settle();
            int frames = host.FramesRendered;
            host.Advance(2);
            return host.FramesRendered - frames;
        }
        await Assert.That(Idle()).IsEqualTo(0);
        host.Focus("Gain", Role.Slider);
        host.Key(Keys.Right);
        Vector2 star = Centre(host.Find("4 stars", Role.RadioButton));
        host.PointerMove(star.X, star.Y);
        await Assert.That(Idle()).IsEqualTo(0);
        Vector2 row = Centre(host.Find("Email the team", Role.ListItem));
        host.PointerDown(row.X, row.Y);
        for (int i = 1; i <= 6; i++) { host.PointerMove(row.X, row.Y + i * 10); host.Settle(); }
        await Assert.That(Idle()).IsEqualTo(0); // held still mid-drag, the ghost and the line showing
        host.PointerUp(row.X, row.Y + 60);
        await Assert.That(Idle()).IsEqualTo(0);
    }

    [Test]
    public async Task TheKnobTurnsByDragWheelKeysAndScreenReader()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CustomApp();
        using HeadlessHost host = OpenCustom(app, fonts);
        host.Settle();
        SemanticNode knob = host.Find("Gain", Role.Slider);
        await Assert.That(knob.Value).IsEqualTo("60 %");
        Vector2 at = Centre(knob);
        host.PointerDown(at.X, at.Y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Grabbing);
        host.PointerMove(at.X, at.Y - 40); // up 40 px: 20 more
        host.Settle();
        host.PointerUp(at.X, at.Y - 40);
        await Assert.That(app.Knob.Value).IsEqualTo(80);
        await Assert.That(host.Find("Gain", Role.Slider).Is(SemanticState.Focused)).IsTrue();
        host.Wheel(at.X, at.Y, 0, -40); // up two notches
        await Assert.That(app.Knob.Value).IsEqualTo(82);
        host.Key(Keys.PageUp);
        await Assert.That(app.Knob.Value).IsEqualTo(92);
        host.Key(Keys.Home);
        await Assert.That(app.Knob.Value).IsEqualTo(0);
        var actions = (ISemanticActions)app;
        await Assert.That(actions.SetValue(knob.VisualId, 35)).IsTrue();
        await Assert.That(actions.Step(knob.VisualId, 1)).IsTrue();
        host.Settle();
        await Assert.That(app.Knob.Value).IsEqualTo(36);
        knob = host.Find("Gain", Role.Slider);
        await Assert.That(knob.Value).IsEqualTo("36 %");
        await Assert.That(knob.Number).IsEqualTo(36.0);
    }

    [Test]
    public async Task TheStarsAreARadioGroupWithKeysAndHover()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CustomApp();
        using HeadlessHost host = OpenCustom(app, fonts);
        host.Settle();
        SemanticNode group = host.Find("Rating", Role.RadioGroup);
        await Assert.That(host.Find("3 stars", Role.RadioButton).Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Find("4 stars", Role.RadioButton).Is(SemanticState.Checked)).IsFalse();
        host.Click("5 stars", Role.RadioButton);
        await Assert.That(app.Rating.Value).IsEqualTo(5);
        await Assert.That(app.Status).IsEqualTo("5 stars");
        host.Focus("Rating", Role.RadioGroup); // one stop: the stars themselves have TabIndex -1
        host.Key(Keys.Left);
        await Assert.That(app.Rating.Value).IsEqualTo(4);
        host.Key('2');
        await Assert.That(app.Rating.Value).IsEqualTo(2);
        host.Key(Keys.Tab); // not the stars' key: Tab moves on
        await Assert.That(FocusedName(host)).IsEqualTo("Load tasks");
        // Hover lights the stars up to the pointer, and leaving puts them back.
        host.PointerMove(group.Bounds.X + RatingState.Inset + 3.5f * (RatingState.StarSize + RatingState.Gap), Centre(group).Y);
        host.Settle();
        await Assert.That(app.Rating.Hovered).IsEqualTo(4);
        host.PointerMove(4, 4);
        host.Settle();
        await Assert.That(app.Rating.Hovered).IsEqualTo(0);
    }

    [Test]
    public async Task RowsReorderByDragWithADropLineByAltArrowsAndEscapeGivesUp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CustomApp();
        using HeadlessHost host = OpenCustom(app, fonts);
        host.Settle();
        string Order() => string.Join(", ", app.Tasks.Select(t => t.Id));
        SemanticNode email = host.Find("Email the team", Role.ListItem);
        Vector2 at = Centre(email);
        // Down past the next row's middle: the line shows below it, and the release moves the row there.
        host.PointerDown(at.X, at.Y);
        host.PointerMove(at.X, at.Y + 30);
        host.Settle();
        host.PointerMove(at.X, at.Y + 50);
        host.Settle();
        await Assert.That(app.DropAt).IsEqualTo(3);
        await Assert.That(host.Find("Email the team", Role.ListItem).Is(SemanticState.Selected)).IsTrue();
        host.PointerUp(at.X, at.Y + 50);
        host.Settle();
        await Assert.That(Order()).IsEqualTo("1, 3, 2, 4");
        await Assert.That(app.DropAt).IsEqualTo(-1);

        // Escape gives up: the order stays.
        at = Centre(host.Find("Email the team", Role.ListItem));
        host.PointerDown(at.X, at.Y);
        host.PointerMove(at.X, at.Y - 90);
        host.Settle();
        await Assert.That(app.DropAt).IsEqualTo(0);
        host.Key(Keys.Escape);
        host.PointerUp(at.X, at.Y - 90);
        host.Settle();
        await Assert.That(Order()).IsEqualTo("1, 3, 2, 4");

        // Alt+Up and Alt+Down move the focused row, which keeps the focus.
        host.Key(Keys.Up, KeyModifiers.Alt);
        await Assert.That(Order()).IsEqualTo("1, 2, 3, 4");
        host.Key(Keys.Up, KeyModifiers.Alt);
        host.Key(Keys.Up, KeyModifiers.Alt); // at the top: passed on, nothing moves
        await Assert.That(Order()).IsEqualTo("2, 1, 3, 4");
        host.Key(Keys.Down, KeyModifiers.Alt);
        host.Settle();
        await Assert.That(Order()).IsEqualTo("1, 2, 3, 4");
        await Assert.That(FocusedName(host)).IsEqualTo("Email the team");
    }

    [Test]
    public async Task LoadRunsOnThePoolAndPostsItsAnswer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CustomApp { LoadDelay = 300 }; // long enough that the click returns before the answer, even on a busy machine
        using HeadlessHost host = OpenCustom(app, fonts);
        host.Settle();
        host.Click("Load tasks", Role.Button);
        await Assert.That(app.Loading).IsTrue();
        await Assert.That(host.Find("Loading", Role.ProgressBar).Name).IsEqualTo("Loading");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (app.Loading && clock.Elapsed.TotalSeconds < 10)
        {
            Thread.Sleep(1);
            host.Pump();
        }
        await Assert.That(app.Loading).IsFalse();
        await Assert.That(app.Tasks.Count).IsEqualTo(6);
        await Assert.That(app.Status).IsEqualTo("Loaded.");
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task MakeYourOwnMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CustomApp { Theme = dark ? Theme.Dark : Theme.Light };
        using HeadlessHost host = OpenCustom(app, fonts, scale);
        CustomPose.Apply(host, "dragging");
        ImageDiff diff = Headless.CheckGolden(host, $"custom-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersTurnTheKnobPickAStarAndReadTheRows()
    {
        if (!OperatingSystem.IsLinux()) Skip.Test("AT-SPI is Linux only");
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new CustomApp(), new HeadlessOptions
        {
            Width = CustomApp.Width, Height = CustomApp.Height, Fonts = fonts, Render = false, Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "custom");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task CustomControlsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CustomApp();
        using HeadlessHost host = OpenCustom(app, fonts);
        host.Settle();
        var actions = (ISemanticActions)app;
        // Places found once: finding reads the whole tree.
        SemanticNode knob = host.Find("Gain", Role.Slider), five = host.Find("5 stars", Role.RadioButton);
        SemanticNode two = host.Find("2 stars", Role.RadioButton), first = host.Find("Draft the proposal", Role.ListItem);
        Vector2 k = Centre(knob), s5 = Centre(five), s2 = Centre(two), row = Centre(first);
        void Round()
        {
            // The knob: a drag, keys and a screen reader's steps and value.
            host.PointerDown(k.X, k.Y);
            for (int i = 1; i <= 8; i++) { host.PointerMove(k.X + i, k.Y - i * 4); host.Settle(); }
            host.PointerUp(k.X + 8, k.Y - 32);
            host.Key(Keys.Right);
            host.Key(Keys.PageDown);
            actions.Step(knob.VisualId, 1);
            actions.SetValue(knob.VisualId, 40);
            host.Settle();
            // A click with a string message.
            host.Click(s5.X, s5.Y);
            host.Click(s2.X, s2.Y);
            host.Settle();
            // The first row down below the second, and back with Alt+Up.
            host.PointerDown(row.X, row.Y);
            for (int i = 1; i <= 6; i++) { host.PointerMove(row.X, row.Y + i * 10); host.Settle(); }
            host.PointerUp(row.X, row.Y + 60);
            host.Settle();
            host.Key(Keys.Up, KeyModifiers.Alt);
            host.Settle();
        }
        for (int i = 0; i < 10; i++) Round();
        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++) Round();
            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        await Assert.That(string.Join(", ", app.Tasks.Select(t => t.Id))).IsEqualTo("1, 2, 3, 4");
        await Assert.That(app.Knob.Value).IsEqualTo(40);
        await Assert.That(app.Rating.Value).IsEqualTo(2);
        await Allocations.AssertNone(bytes);
    }
}
