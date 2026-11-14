// Make your own: a sample. Three controls gpu-cs doesn't ship, built from boxes and the public input hooks,
// and a button that loads in the background:
//
//   a rotary knob: drag up or right to turn it, the wheel, arrows, Page keys, Home and End; read as a slider.
//   a star rating: click a star, or focus the stars and use the arrows or 1 to 5; read as a radio group.
//   a list to reorder: drag a row (a line shows where it will land, Escape gives up), or Alt+Up and Alt+Down.
//   Load: fetches the list on the thread pool with Run, a spinner showing until the answer is posted back.
//
// Each control keeps its logic with its state, in a small class deriving from the hook's state (PointerDrag,
// StepState, WheelState, KeyState, PointerState), as the built-in slider and splitter do.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.UI;
using GpuCs.Desktop;

namespace Custom;

public enum Act : byte { Gain, Rate, StarKey, StarHover, RowDrag, RowKey, Load, Loaded, LoadFailed }

/// <summary>The app's message: a managed struct, so it can carry a string or an array.</summary>
public readonly record struct Msg(Act Action, int Arg = 0, string? Text = null, string[]? Names = null);

/// <summary>A knob turning from 0 to 100: dragged, wheeled or stepped.</summary>
public sealed class KnobState
{
    public KnobState(int value)
    {
        Value = value;
        Drag = new Turn(this);
        Steps = new Step(this);
        Wheel = new Spin(this);
    }

    public int Value { get; private set; }
    public PointerDrag Drag { get; }
    public StepState Steps { get; }
    public WheelState Wheel { get; }

    /// <summary>The indicator's angle: -135° at 0, 135° at 100.</summary>
    public float Angle => -135 + Value * 2.7f;

    private bool Set(double value)
    {
        int v = (int)Math.Round(Math.Clamp(value, 0, 100));
        if (v == Value) return false;
        Value = v;
        return true;
    }

    // Up or right turns it up: 200 px for the whole way round.
    private sealed class Turn(KnobState knob) : PointerDrag
    {
        private int _start;

        protected override bool OnDrag()
        {
            if (Phase == DragPhase.Down) _start = knob.Value;
            if (Phase != DragPhase.Move) return false;
            return knob.Set(_start + (Travel.X - Travel.Y) * 0.5);
        }
    }

    private sealed class Step(KnobState knob) : StepState
    {
        protected override bool OnStep() => knob.Set(Apply(knob.Value, 0, 100, 1));
    }

    // A wheel notch (or 20 px of touchpad) is one step.
    private sealed class Spin(KnobState knob) : WheelState
    {
        private float _pending;

        protected override bool OnWheel()
        {
            _pending -= Delta.Y / 20;
            int whole = (int)_pending;
            _pending -= whole;
            return whole != 0 && knob.Set(knob.Value + whole);
        }
    }
}

/// <summary>A one-to-five star rating, with the stars under the pointer lit.</summary>
public sealed class RatingState
{
    public const int Stars = 5, StarSize = 28, Gap = 4, Inset = 4;

    /// <summary>The row of stars' width, its inset included.</summary>
    public const float Width = Stars * (StarSize + Gap) - Gap + 2 * Inset;

    public RatingState()
    {
        Keys = new Key(this);
        Hover = new Over(this);
    }

    public int Value { get; set; }

    /// <summary>The star under the pointer (1 to 5), or 0.</summary>
    public int Hovered { get; private set; }

    public KeyState Keys { get; }
    public PointerState Hover { get; }

    private sealed class Key(RatingState rating) : KeyState
    {
        protected override bool OnKey()
        {
            int v = rating.Value;
            if (Modifiers != KeyModifiers.None) return false;
            if (Key is >= '1' and <= '5') v = Key - '0';
            else if (Key is GpuCs.Platform.Keys.Right or GpuCs.Platform.Keys.Up) v = Math.Min(Stars, v + 1);
            else if (Key is GpuCs.Platform.Keys.Left or GpuCs.Platform.Keys.Down) v = Math.Max(1, v - 1);
            else if (Key == GpuCs.Platform.Keys.Home) v = 1;
            else if (Key == GpuCs.Platform.Keys.End) v = Stars;
            else return false; // not ours: Tab and the rest go on
            rating.Value = v;
            return true;
        }
    }

    private sealed class Over(RatingState rating) : PointerState
    {
        protected override bool OnPointerMove()
        {
            int star = Inside ? Math.Clamp((int)((Point.X - Inset) / (StarSize + Gap)) + 1, 1, Stars) : 0;
            if (star == rating.Hovered) return false;
            rating.Hovered = star;
            return true;
        }
    }
}

public sealed class TaskItem(int id, string name)
{
    public int Id { get; } = id;
    public string Name { get; } = name;
}

public sealed class CustomApp : UiApp<Msg>
{
    public const int Width = 760, Height = 600, RowHeight = 40, ListWidth = 680;

    private static readonly VectorPath s_star = VectorPath.Parse(
        "M12 2.5l2.94 5.96 6.56.95-4.75 4.63 1.12 6.54L12 17.5l-5.87 3.08 1.12-6.54L2.5 9.41l6.56-.95z");
    private static readonly VectorPath s_grip = VectorPath.Parse("M9 6h.01M15 6h.01M9 12h.01M15 12h.01M9 18h.01M15 18h.01")
        .WithStroke(3, LineCap.Round, LineJoin.Round);

    // Text that changes as things move, made once so a drag or a step builds no strings.
    private static readonly string[] s_percent = Percentages();
    private static readonly string[] s_stars = ["No rating", "1 star", "2 stars", "3 stars", "4 stars", "5 stars"];

    private static readonly string[] s_fetched =
        ["Write the release notes", "Fix the flaky test", "Review the design", "Book the venue", "Order the hardware", "Plan the demo"];

    public readonly KnobState Knob = new(60);
    public readonly RatingState Rating = new() { Value = 3 };
    public readonly List<TaskItem> Tasks =
    [
        new(1, "Draft the proposal"), new(2, "Email the team"), new(3, "Update the roadmap"), new(4, "Prepare the slides"),
    ];

    private readonly PointerDrag _rowDrag = new();
    private readonly KeyState _rowKeys = new RowKeys();
    private int _dragging = -1; // the row being dragged
    private int _dropAt = -1;   // the gap it would land in (0 to Tasks.Count)
    private int _selected = 1;
    private bool _loading;
    private string _status = "Drag a row, or Alt+Up and Alt+Down.";

    /// <summary>How long Load's pretend fetch takes (tests use 0).</summary>
    public int LoadDelay { get; set; } = 700;

    public bool Loading => _loading;
    public string Status => _status;
    public int DropAt => _dropAt;

    // The keys a row uses; the rest (Tab, say) aren't sent at all.
    private sealed class RowKeys : KeyState
    {
        protected override bool OnKey() => Is(GpuCs.Platform.Keys.Up, KeyModifiers.Alt) || Is(GpuCs.Platform.Keys.Down, KeyModifiers.Alt)
            || Is(GpuCs.Platform.Keys.Space) || Is(GpuCs.Platform.Keys.Enter);
    }

    private static string[] Percentages()
    {
        var p = new string[101];
        for (int i = 0; i <= 100; i++) p[i] = $"{i} %";
        return p;
    }

    protected override void Render(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        ui.Root.Fill(t.Background).Padding(24);
        using (ui.Column().Key(1).Gap(16).FillWidth().Begin())
        {
            ui.Text("Make your own").Key(1).FontSize(t.FontSize + 8);
            using (ui.Row().Key(2).Gap(16).Begin())
            {
                using (Card(ui, 1, "Gain").Width(332).Begin()) KnobControl(ui);
                using (Card(ui, 2, "Rating").Grow().Begin()) StarsControl(ui);
            }
            using (Card(ui, 3, "Tasks").Begin())
            {
                using (ui.Row().Key(1).Gap(12).AlignItems(Align.Center).Begin())
                {
                    ui.Button(new Msg(Act.Load), "Load tasks").Key(1).Disabled(_loading);
                    if (_loading) ui.Spinner().Key(2).Label("Loading");
                    ui.Text(_status).Key(3).TextColor(t.MutedText).FontSize(t.FontSize - 1);
                }
                TaskList(ui);
            }
        }
    }

    private static Element<Msg> Card(Ui<Msg> ui, int key, string title)
    {
        Theme t = ui.Theme;
        Element<Msg> card = ui.Column().Key(key).Gap(12).Padding(16).Radius(12).Fill(t.Surface).Border(1, t.Border);
        using (card.Begin()) ui.Text(title).Key(0).Bold().TextColor(t.MutedText);
        return card;
    }

    // A dial whose indicator turns; the element itself is the slider, so its pointer space isn't turned.
    private void KnobControl(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        const float Size = 96;
        var gain = new Msg(Act.Gain);
        using (ui.Row().Key(1).Gap(20).AlignItems(Align.Center).Begin())
        {
            using (ui.Box().Key(1).Size(Size, Size).Radius(Size / 2).Fill(t.RaisedSurface).Border(1, t.Border)
                .Shadow(0, 2, 6, ColorF.Black with { A = 0.25f })
                .OnDrag(Knob.Drag, gain).OnStep(Knob.Steps, gain).OnWheel(Knob.Wheel, gain)
                .Value(Knob.Value, 0, 100, 1).ValueText(s_percent[Knob.Value]).Label("Gain")
                .Cursor(Knob.Drag.Held ? PointerCursor.Grabbing : PointerCursor.Grab).Begin())
            {
                // The indicator: a box the knob's size, turned about its centre, with a dot at the top.
                using (ui.Box().Key(1).Absolute(0, 0).Size(Size, Size).Rotate(Knob.Angle).TransformOrigin(0.5f, 0.5f)
                    .Role(Role.Decoration).Begin())
                    ui.Box().Key(1).Absolute(Size / 2 - 5, 10).Size(10, 10).Radius(5).Fill(t.Accent);
            }
            using (ui.Column().Key(2).Gap(4).Begin())
            {
                ui.Text(s_percent[Knob.Value]).Key(1).FontSize(t.FontSize + 10).Role(Role.Decoration);
                ui.Text("Drag, wheel or arrows").Key(2).TextColor(t.MutedText).FontSize(t.FontSize - 2).Role(Role.Decoration);
            }
        }
    }

    // A radio group drawn as stars: one focus stop, the stars themselves only clicked (TabIndex -1).
    private void StarsControl(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        int lit = Rating.Hovered > 0 ? Rating.Hovered : Rating.Value;
        using (ui.Row().Key(1).Width(RatingState.Width).Gap(RatingState.Gap).Padding(RatingState.Inset).Radius(6).Role(Role.RadioGroup).Label("Rating")
            .Focusable().OnKey(Rating.Keys, new Msg(Act.StarKey)).OnPointerMove(Rating.Hover, new Msg(Act.StarHover)).Begin())
        {
            for (int i = 1; i <= RatingState.Stars; i++)
                ui.Icon(s_star).Key(i).Size(RatingState.StarSize, RatingState.StarSize)
                    .TextColor(i <= lit ? t.Warning : t.Track).Animate(t.Spring)
                    .OnClick(new Msg(Act.Rate, i, s_stars[i])).TabIndex(-1)
                    .Role(Role.RadioButton).Checked(i == Rating.Value).Label(s_stars[i]).Cursor(PointerCursor.Pointer);
        }
        ui.Text(s_stars[Rating.Value]).Key(2).TextColor(t.MutedText).Role(Role.Decoration);
    }

    private void TaskList(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        using (ui.Column().Key("tasks").Width(ListWidth).Role(Role.List).Label("Tasks").Begin())
        {
            for (int i = 0; i < Tasks.Count; i++)
            {
                TaskItem task = Tasks[i];
                bool dragged = i == _dragging;
                Element<Msg> row = ui.Row().Key(task.Id).Height(RowHeight).Gap(10).Padding(12, 0).Radius(8)
                    .AlignItems(Align.Center).HoverFill(t.Hover)
                    .OnDrag(_rowDrag, new Msg(Act.RowDrag, i)).Focusable().OnKey(_rowKeys, new Msg(Act.RowKey, i))
                    .Cursor(_dragging >= 0 ? PointerCursor.Grabbing : PointerCursor.Grab)
                    .Role(Role.ListItem).Label(task.Name).Selected(task.Id == _selected);
                if (task.Id == _selected) row.Fill(t.Selection);
                if (dragged) row.Opacity(0.35f);
                else row.Animate(t.Spring); // the others slide to their new places
                using (row.Begin()) RowContent(ui, task);
            }
            if (_dragging >= 0)
            {
                // The row under the pointer, lifted and drawn after the others so it is above them, and the line where
                // it would land, above it.
                float y = _dragging * RowHeight + _rowDrag.Travel.Y;
                using (ui.Row().Key("ghost").Absolute(16, y).Size(ListWidth - 16, RowHeight).Gap(10).Padding(12, 0).Radius(8)
                    .AlignItems(Align.Center).Fill(t.RaisedSurface).Border(1, t.Border).Opacity(0.94f)
                    .Shadow(0, 4, 12, ColorF.Black with { A = 0.3f }).Role(Role.Decoration).Begin())
                    RowContent(ui, Tasks[_dragging]);
                if (_dropAt >= 0 && _dropAt != _dragging && _dropAt != _dragging + 1)
                    ui.Box().Key("drop").Absolute(0, _dropAt * RowHeight - 1).Size(ListWidth, 2).Radius(1).Fill(t.Accent).Role(Role.Decoration);
            }
        }
    }

    private static void RowContent(Ui<Msg> ui, TaskItem task)
    {
        ui.Icon(s_grip).Key(1).Size(16, 16).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
        ui.Text(task.Name).Key(2).Role(Role.Decoration);
    }

    protected override void Update(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.Rate:
                Rating.Value = msg.Arg;
                _status = msg.Text!; // the star's own name: no string is built
                break;
            case Act.RowDrag:
                RowDragged(msg.Arg);
                break;
            case Act.RowKey:
                RowKey(msg.Arg);
                break;
            case Act.Load:
                Load();
                break;
            case Act.Loaded:
                _loading = false;
                Tasks.Clear();
                for (int i = 0; i < msg.Names!.Length; i++) Tasks.Add(new TaskItem(100 + i, msg.Names[i]));
                _selected = 100;
                _status = "Loaded.";
                break;
            case Act.LoadFailed:
                _loading = false;
                _status = msg.Text ?? "Couldn't load.";
                break;
        }
    }

    // In a method of its own: a lambda's captures in a switch would be allocated on every message, not just this one.
    private void Load()
    {
        _loading = true;
        _status = "Loading…";
        int delay = LoadDelay;
        Run(async () =>
        {
            if (delay > 0) await System.Threading.Tasks.Task.Delay(delay).ConfigureAwait(false);
            return s_fetched;
        }, names => new Msg(Act.Loaded, Names: names), e => new Msg(Act.LoadFailed, Text: e.Message));
    }

    // Down picks the row and starts the drag; moves find the gap under the pointer; the release moves it there.
    private void RowDragged(int index)
    {
        PointerDrag drag = _rowDrag;
        switch (drag.Phase)
        {
            case DragPhase.Down:
                _selected = Tasks[index].Id;
                break;
            case DragPhase.Move when _dragging < 0 && MathF.Abs(drag.Travel.Y) < 4:
                break; // not a drag yet
            case DragPhase.Move:
                _dragging = index;
                RectF list = BoundsOf("tasks");
                float centre = drag.WindowPoint.Y - drag.StartPoint.Y + RowHeight / 2f;
                _dropAt = Math.Clamp((int)MathF.Round((centre - list.Y) / RowHeight), 0, Tasks.Count);
                break;
            case DragPhase.Up:
                if (_dragging >= 0 && !drag.Cancelled) Move(_dragging, _dropAt);
                _dragging = _dropAt = -1;
                break;
        }
    }

    private void RowKey(int index)
    {
        KeyState key = _rowKeys;
        if (key.Is(GpuCs.Platform.Keys.Up, KeyModifiers.Alt) && index > 0) Move(index, index - 1);
        else if (key.Is(GpuCs.Platform.Keys.Down, KeyModifiers.Alt) && index < Tasks.Count - 1) Move(index, index + 2);
        else if (key.Is(GpuCs.Platform.Keys.Space) || key.Is(GpuCs.Platform.Keys.Enter)) _selected = Tasks[index].Id;
        else key.Handled = false; // Alt+Up on the first row: let it go on
    }

    // Moves a row into the gap before the row at gap (Tasks.Count: the end). The row keeps its key, so it keeps the focus.
    private void Move(int from, int gap)
    {
        if (gap == from || gap == from + 1) return;
        TaskItem task = Tasks[from];
        Tasks.RemoveAt(from);
        Tasks.Insert(gap > from ? gap - 1 : gap, task);
        _selected = task.Id;
    }
}

/// <summary>Poses the app for a screenshot (the sample's --shot and the tests' goldens).</summary>
public static class CustomPose
{
    /// <summary>The shot's state: the knob focused from the keyboard, the stars hovered, and a row dragged or a load running.</summary>
    public static void Apply(HeadlessHost host, string mode)
    {
        host.Settle();
        host.Focus("Gain", Role.Slider);
        host.Key(GpuCs.Platform.Keys.Right);
        SemanticNode stars = host.Find("Rating", Role.RadioGroup);
        host.PointerMove(stars.Bounds.X + stars.Bounds.Width * 0.75f, stars.Bounds.Y + stars.Bounds.Height / 2);
        if (mode == "loading") host.Click("Load tasks", Role.Button);
        if (mode == "dragging")
        {
            SemanticNode row = host.Find("Email the team", Role.ListItem);
            float x = row.Bounds.X + 200, y = row.Bounds.Y + row.Bounds.Height / 2;
            host.PointerDown(x, y);
            for (int i = 1; i <= 6; i++)
            {
                host.PointerMove(x, y + i * 10);
                host.Settle();
            }
        }
        host.Settle(2);
    }
}
