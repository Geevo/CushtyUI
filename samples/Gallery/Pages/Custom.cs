// Make your own: controls gpu-cs doesn't ship, built from boxes and the public input hooks (OnDrag, OnStep,
// OnWheel, OnKey and OnPointerMove), with a role, a name and a value so screen readers read them as they read
// the built-in ones. The built-in slider and splitter are made the same way. And work done off the UI thread
// with Run, its answer posted back as a message.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

/// <summary>A knob turning from 0 to 100: dragged, wheeled or stepped. Its logic lives with its state.</summary>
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

    public void Reset(int value) => Value = value;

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
            if (Phase != DragPhase.Move) return Phase == DragPhase.Up; // the release redraws: the cursor goes back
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
    public const int Stars = 5, StarSize = 30, Gap = 4, Inset = 4;

    /// <summary>The row of stars' width, its inset included.</summary>
    public const float Width = Stars * (StarSize + Gap) - Gap + 2 * Inset;

    public RatingState(int value)
    {
        Value = value;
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

public sealed partial class GalleryApp
{
    private static readonly string[] Percents = MakePercents();
    private static readonly string[] StarWords = ["No rating", "1 star", "2 stars", "3 stars", "4 stars", "5 stars"];
    private static readonly string[] KnobNames = ["Bass", "Middle", "Treble", "Locked"];
    private static readonly int[] KnobStart = [62, 40, 75, 30];
    private static readonly string[] Fetched =
    [
        "Write the release notes", "Fix the flaky test", "Review the design", "Book the venue", "Order the hardware", "Plan the demo",
    ];

    private readonly KnobState[] _knobs = [new(62), new(40), new(75), new(30)];
    private readonly RatingState _rating = new(3);
    private readonly RatingState _ratingOff = new(2);
    private readonly SliderState _padX = new(0, 100, 35, step: 1), _padY = new(0, 100, 70, step: 1);
    private readonly PointerDrag _pad = new();
    private readonly KeyState _padKey = new();
    private bool _night, _alarm = true;
    private int _loadState; // 0 nothing yet, 1 loading, 2 loaded, 3 failed
    private int _loads;
    private string[]? _fetched;
    private string? _loadError;

    private static string[] MakePercents()
    {
        var p = new string[101];
        for (int i = 0; i <= 100; i++) p[i] = $"{i} %";
        return p;
    }

    private void CustomPage(Ui<Msg> ui)
    {
        Header(ui, "COMPONENTS", "Make your own",
            "Controls gpu-cs doesn't ship, made from boxes and five input hooks: OnDrag, OnStep, OnWheel, OnKey and OnPointerMove. Give one a role, a name and a value and screen readers read it like a built-in control; the slider and the splitter are built the same way.");
        KnobCard(ui, 2);
        RatingCard(ui, 3);
        PadCard(ui, 4);
        SwitchCard(ui, 5);
        LoadCard(ui, 6);
    }

    // Four knobs: three to turn, one disabled. The knob is the slider, so its pointer space isn't turned; only
    // the indicator inside it is.
    private void KnobCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "A rotary knob", "OnDrag turns it as the pointer goes up or right, OnWheel a step a notch, and OnStep takes the arrows, Page keys, Home and End. Value and ValueText make it a slider to a screen reader."))
        using (ui.Row().Key(1).FillWidth().Gap(28).WrapItems().AlignItems(Align.Center).Padding(new Edges(24, 22, 24, 18))
            .Radius(Look.ControlRadius).Fill(StageFill(t)).Border(1, t.Border).Begin())
        {
            for (int i = 0; i < _knobs.Length; i++) Knob(ui, t, i);
            ui.Text("Drag up or right, scroll, or focus one and use the arrows. Locked is disabled: it dims and takes nothing.")
                .Key(10).FontSize(Look.Small).TextColor(t.MutedText).Wrap().LineHeight(1.4f).Width(220);
        }
    }

    private const float KnobSize = 92, KnobInset = 14;
    private const int Ticks = 21;

    private void Knob(Ui<Msg> ui, Theme t, int i)
    {
        KnobState knob = _knobs[i];
        bool off = i == 3;
        var msg = new Msg(Act.CuKnob, i);
        using (ui.Column().Key(1 + i).Gap(10).AlignItems(Align.Center).Disabled(off).Begin())
        {
            using (ui.Box().Key(1).Size(KnobSize, KnobSize).Radius(KnobSize / 2)
                .OnDrag(knob.Drag, msg).OnStep(knob.Steps, msg).OnWheel(knob.Wheel, msg)
                .Value(knob.Value, 0, 100, 1).ValueText(Percents[knob.Value]).Label(KnobNames[i])
                .Cursor(off ? PointerCursor.NotAllowed : knob.Drag.Held ? PointerCursor.Grabbing : PointerCursor.Grab).Begin())
            {
                // The scale: ticks round the dial, lit up to the value.
                int lit = (int)MathF.Round(knob.Value / 100f * (Ticks - 1));
                for (int k = 0; k < Ticks; k++)
                    using (ui.Box().Key(10 + k).Absolute(0, 0).Size(KnobSize, KnobSize).Rotate(-135 + k * 270f / (Ticks - 1))
                        .TransformOrigin(0.5f, 0.5f).Role(Role.Decoration).Begin())
                        ui.Box().Key(1).Absolute(KnobSize / 2 - 1.5f, 1).Size(3, k % 5 == 0 ? 9 : 6).Radius(1.5f)
                            .Fill(k <= lit ? t.Accent : t.Track).Animate(t.Spring);
                // The dial, and the indicator on it that turns.
                float d = KnobSize - 2 * KnobInset;
                using (ui.Box().Key(1).Absolute(KnobInset, KnobInset).Size(d, d).Radius(d / 2).Fill(t.RaisedSurface).Border(1, t.Border)
                    .Shadow(0, knob.Drag.Held ? 6 : 3, knob.Drag.Held ? 14 : 8, new ColorF(0, 0, 0, t.IsDark ? 0.45f : 0.18f)).Animate(t.Spring)
                    .Role(Role.Decoration).Begin())
                using (ui.Box().Key(1).Absolute(0, 0).Size(d, d).Rotate(knob.Angle).TransformOrigin(0.5f, 0.5f).Animate(t.Spring)
                    .Role(Role.Decoration).Begin())
                    ui.Box().Key(1).Absolute(d / 2 - 3, 7).Size(6, 14).Radius(3).Fill(t.Accent);
            }
            using (ui.Column().Key(2).Gap(1).AlignItems(Align.Center).Role(Role.Decoration).Begin())
            {
                ui.Text(Percents[knob.Value]).Key(1).Bold();
                ui.Text(KnobNames[i]).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }
    }

    // Stars: one focus stop for the group, the stars themselves only clicked. Hovering lights the stars up to the
    // pointer; the arrows, Home, End and 1 to 5 set it from the keyboard.
    private void RatingCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "A star rating", "A radio group drawn as stars. OnPointerMove lights the stars up to the pointer, OnKey takes the arrows and 1 to 5, and each star is a radio button that is clicked, not tabbed to."))
        using (ui.Row().Key(1).FillWidth().Gap(40).WrapItems().AlignItems(Align.Center).Padding(22)
            .Radius(Look.ControlRadius).Fill(StageFill(t)).Border(1, t.Border).Begin())
        {
            using (ui.Column().Key(1).Gap(8).Begin())
            {
                ui.Text("Your rating").Key(1).FontSize(Look.Small).Bold().TextColor(t.MutedText);
                StarRow(ui, t, 2, _rating, "Your rating", false);
                ui.Text(StarWords[_rating.Hovered > 0 ? _rating.Hovered : _rating.Value]).Key(3).FontSize(Look.Small).TextColor(t.MutedText)
                    .Role(Role.Decoration);
            }
            using (ui.Column().Key(2).Gap(8).Begin())
            {
                ui.Text("Disabled").Key(1).FontSize(Look.Small).Bold().TextColor(t.MutedText);
                StarRow(ui, t, 2, _ratingOff, "Rating, disabled", true);
                ui.Text(StarWords[_ratingOff.Value]).Key(3).FontSize(Look.Small).TextColor(t.MutedText).Role(Role.Decoration);
            }
            using (ui.Column().Key(3).Gap(8).Begin())
            {
                ui.Text("Shown only").Key(1).FontSize(Look.Small).Bold().TextColor(t.MutedText);
                using (ui.Row().Key(2).Gap(2).AlignItems(Align.Center).Role(Role.Image).Label("4 out of 5 stars").Begin())
                    for (int i = 1; i <= 5; i++)
                        ui.Icon(Look.StarFill).Key(i).Size(18, 18).TextColor(i <= 4 ? t.Warning : t.Track).Role(Role.Decoration);
                ui.Text("An image with a name").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }
    }

    private static void StarRow(Ui<Msg> ui, Theme t, int key, RatingState rating, string label, bool off)
    {
        bool mine = !off;
        int lit = rating.Hovered > 0 ? rating.Hovered : rating.Value;
        Element<Msg> row = ui.Row().Key(key).Width(RatingState.Width).Gap(RatingState.Gap).Padding(RatingState.Inset).Radius(8)
            .Role(Role.RadioGroup).Label(label).Disabled(off);
        if (mine) row.Focusable().OnKey(rating.Keys, new Msg(Act.CuStarKey)).OnPointerMove(rating.Hover, new Msg(Act.CuStarHover));
        using (row.Begin())
            for (int i = 1; i <= RatingState.Stars; i++)
                ui.Icon(Look.StarFill).Key(i).Size(RatingState.StarSize, RatingState.StarSize)
                    .TextColor(i <= lit ? t.Warning : t.MutedText) // an empty star still reads 3:1, as check asks of an icon.Scale(rating.Hovered == i ? 1.15f : 1).Animate(t.Spring)
                    .OnClick(new Msg(Act.CuRate, i)).TabIndex(-1)
                    .Role(Role.RadioButton).Checked(i == rating.Value).Label(StarWords[i]).Cursor(off ? PointerCursor.NotAllowed : PointerCursor.Pointer);
    }

    // A pad that sets two values at once. The pad reads the pointer where it is, not how far it went; two
    // built-in sliders over the same state follow it, and set it.
    private const float PadSize = 240, PuckSize = 26, PadInset = 18; // the dot stays whole at the edges

    private void PadCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "A pad for two values", "OnDrag's Point is where the pointer is in the pad, so a press jumps the dot there and a drag carries it. OnKey moves it with the arrows. The sliders share its state: move either and the other follows."))
        using (ui.Row().Key(1).FillWidth().Gap(36).WrapItems().AlignItems(Align.Center).Padding(22)
            .Radius(Look.ControlRadius).Fill(StageFill(t)).Border(1, t.Border).Begin())
        {
            float x = PadInset + _padX.Value / 100 * (PadSize - 2 * PadInset), y = PadInset + (1 - _padY.Value / 100) * (PadSize - 2 * PadInset);
            ColorF partner = Look.Partner(_accent);
            using (ui.Box().Key(1).Size(PadSize, PadSize).Radius(14).LinearGradient(t.Accent.WithAlpha(0.85f), partner.WithAlpha(0.85f), 45)
                .Border(1, t.Border).Clip().OnDrag(_pad, new Msg(Act.CuPad)).Focusable().OnKey(_padKey, new Msg(Act.CuPadKey))
                .Cursor(_pad.Held ? PointerCursor.Grabbing : PointerCursor.Crosshair)
                .Role(Role.Group).Label("Mix pad").Description("Arrows move the dot; the sliders beside it read its values").Begin())
            {
                for (int g = 1; g < 4; g++)
                {
                    ui.Box().Key(10 + g).Absolute(g * PadSize / 4, 0).Size(1, PadSize).Fill(new ColorF(1, 1, 1, 0.22f)).Role(Role.Decoration);
                    ui.Box().Key(20 + g).Absolute(0, g * PadSize / 4).Size(PadSize, 1).Fill(new ColorF(1, 1, 1, 0.22f)).Role(Role.Decoration);
                }
                ui.Box().Key(30).Absolute(x - 0.5f, 0).Size(1.5f, PadSize).Fill(new ColorF(1, 1, 1, 0.75f)).Animate(t.Spring).Role(Role.Decoration);
                ui.Box().Key(31).Absolute(0, y - 0.5f).Size(PadSize, 1.5f).Fill(new ColorF(1, 1, 1, 0.75f)).Animate(t.Spring).Role(Role.Decoration);
                float s = _pad.Held ? PuckSize + 6 : PuckSize;
                ui.Box().Key(32).Absolute(x - s / 2, y - s / 2).Size(s, s).Radius(s / 2).Fill(ColorF.White).Border(3, t.Accent)
                    .Shadow(0, 4, 12, new ColorF(0, 0, 0, 0.35f)).Animate(t.Spring).Role(Role.Decoration);
            }
            using (ui.Column().Key(2).Gap(14).Width(300).Begin())
            {
                PadSlider(ui, t, 1, "Warmth", _padX, new Msg(Act.CuPadX));
                PadSlider(ui, t, 2, "Brightness", _padY, new Msg(Act.CuPadY));
                ui.Text("Warmth runs left to right and brightness bottom to top. The dot springs when a key or a slider moves it, and follows the pointer exactly while it's held.")
                    .Key(3).FontSize(Look.Small).TextColor(t.MutedText).Wrap().LineHeight(1.4f);
            }
        }
    }

    private static void PadSlider(Ui<Msg> ui, Theme t, int key, string name, SliderState state, Msg msg)
    {
        using (ui.Column().Key(key).Gap(6).FillWidth().Begin())
        {
            using (ui.Row().Key(1).FillWidth().Role(Role.Decoration).Begin())
            {
                ui.Text(name).Key(1).FontSize(Look.Small).Bold().Grow();
                ui.Text(Percents[(int)state.Value]).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
            ui.Slider(state, msg).Key(2).FillWidth().Label(name);
        }
    }

    // Switches with a look of their own: OnClick and Role.Switch, with Checked for the state. A click or Space
    // flips one; the pieces inside slide and fade on springs.
    private void SwitchCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "A switch with a look of its own", "OnClick with Role.Switch and Checked is a switch to the keyboard and to a screen reader, whatever it looks like. Space and Enter flip it when it has the focus."))
        using (ui.Row().Key(1).FillWidth().Gap(40).WrapItems().AlignItems(Align.Center).Padding(22)
            .Radius(Look.ControlRadius).Fill(StageFill(t)).Border(1, t.Border).Begin())
        {
            // Day and night: the sky darkens, the sun crosses to become the moon, and stars come out.
            using (ui.Row().Key(1).Gap(14).AlignItems(Align.Center).Begin())
            {
                using (ui.Box().Key(1).Size(84, 40).Radius(20).Fill(_night ? ColorF.FromRgb(0x1D2140) : ColorF.FromRgb(0x7CC4F5)).Animate(t.Spring)
                    .Clip().OnClick(new Msg(Act.CuSky)).Focusable().Role(Role.Switch).Checked(_night).Label("Night sky").Cursor(PointerCursor.Pointer).Begin())
                {
                    for (int s = 0; s < 3; s++)
                        ui.Box().Key(10 + s).Absolute(16 + s * 13, s == 1 ? 10 : 22).Size(3, 3).Radius(1.5f).Fill(ColorF.White)
                            .Opacity(_night ? 1 : 0).Scale(_night ? 1 : 0.2f).Animate(t.Spring).Role(Role.Decoration);
                    using (ui.Box().Key(1).Absolute(_night ? 48 : 4, 4).Size(32, 32).Radius(16)
                        .Fill(_night ? ColorF.FromRgb(0xE8E6F0) : ColorF.FromRgb(0xFFC93C))
                        .Shadow(0, 2, 6, new ColorF(0, 0, 0, 0.25f)).Animate(t.Spring).Role(Role.Decoration).Begin())
                        ui.Box().Key(1).Absolute(_night ? 13 : 40, 6).Size(10, 10).Radius(5).Fill(ColorF.FromRgb(0xC9C5D6))
                            .Opacity(_night ? 1 : 0).Animate(t.Spring).Role(Role.Decoration);
                }
                ui.Text(_night ? "Night" : "Day").Key(2).Bold().Role(Role.Decoration);
            }
            // A bell that rings when it's on, and is struck through when it's off.
            using (ui.Row().Key(2).Gap(14).AlignItems(Align.Center).Begin())
            {
                using (ui.Box().Key(1).Size(48, 48).Radius(14).Center().Fill(_alarm ? t.Accent : t.Track).Animate(t.Spring)
                    .OnClick(new Msg(Act.CuAlarm)).Focusable().Role(Role.Switch).Checked(_alarm).Label("Alarm").Cursor(PointerCursor.Pointer).Begin())
                {
                    ui.Icon(Look.Bell).Key(1).Size(24, 24).TextColor(_alarm ? t.OnAccent : t.MutedText).Rotate(_alarm ? 0 : -14)
                        .Animate(t.Spring).Role(Role.Decoration);
                    ui.Box().Key(2).Absolute(10, 23).Size(_alarm ? 0 : 28, 2.5f).Radius(1.25f).Rotate(45).TransformOrigin(0.5f, 0.5f)
                        .Fill(t.MutedText).Animate(t.Spring).Role(Role.Decoration);
                }
                using (ui.Column().Key(2).Gap(2).Role(Role.Decoration).Begin())
                {
                    ui.Text("Alarm").Key(1).Bold();
                    ui.Text(_alarm ? "7:30 tomorrow" : "Off").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                }
            }
            ui.Text("Both are read as switches, on or off, with their names. The built-in Switch is these same few lines.")
                .Key(3).FontSize(Look.Small).TextColor(t.MutedText).Wrap().LineHeight(1.4f).Width(240);
        }
    }

    // Work off the UI thread: Run starts it on the thread pool, and its answer, or its exception, comes back
    // as a message. The window sleeps while it waits, apart from the spinner.
    private void LoadCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Work in the background", "Run(work, done, failed) runs work on the thread pool and posts done's message, or failed's, back to Update. Nothing waits on the UI thread, and the exception never reaches the renderer."))
        using (ui.Column().Key(1).FillWidth().Gap(14).Padding(22).Radius(Look.ControlRadius).Fill(StageFill(t)).Border(1, t.Border).Begin())
        {
            using (ui.Row().Key(1).Gap(12).WrapItems().AlignItems(Align.Center).Begin())
            {
                ui.Button(new Msg(Act.CuLoad), "Load tasks").Key(1).Disabled(_loadState == 1);
                ui.Button(new Msg(Act.CuLoad, 1), "Load, and fail").Key(2).Disabled(_loadState == 1);
                if (_loadState is 2 or 3) ui.Button(new Msg(Act.CuLoadClear), "Clear").Key(3);
                if (_loadState == 1) ui.Spinner().Key(4).Label("Loading");
                ui.Text(_loadState switch
                {
                    1 => "Loading on the thread pool…",
                    2 => "Loaded. The list came back as a message.",
                    3 => _loadError ?? "Couldn't load.",
                    _ => "Nothing loaded yet.",
                }).Key(5).FontSize(Look.Small).TextColor(_loadState == 3 ? t.Error : t.MutedText);
            }
            if (_loadState == 2 && _fetched != null)
                using (ui.Column().Key(2).FillWidth().Gap(2).Role(Role.List).Label("Fetched tasks").Begin())
                    for (int i = 0; i < _fetched.Length; i++)
                        using (ui.Row().Key(1 + i).FillWidth().Height(36).Padding(10, 0).Gap(10).AlignItems(Align.Center).Radius(8)
                            .HoverFill(t.Hover).Transition(Transition.Slide(TransitionEdge.Bottom)).Role(Role.ListItem).Label(_fetched[i]).Begin())
                        {
                            ui.Icon(Look.Check).Key(1).Size(16, 16).TextColor(t.Success).Role(Role.Decoration);
                            ui.Text(_fetched[i]).Key(2).Role(Role.Decoration);
                        }
        }
    }

    // In a method of its own: a lambda's captures in a switch would be allocated on every message, not just this one.
    private void Load(bool fail)
    {
        _loadState = 1;
        _loads++;
        Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(LoadDelay).ConfigureAwait(false);
            if (fail) throw new TimeoutException("The server didn't answer in time.");
            return Fetched;
        }, names => { _fetched = names; return new Msg(Act.CuLoaded); }, e => { _loadError = e.Message; return new Msg(Act.CuLoadFailed); });
    }

    /// <summary>How long the pretend fetch takes, in ms (the probe uses less).</summary>
    public int LoadDelay { get; set; } = 1200;

    /// <summary>The star under the pointer, 0 for none.</summary>
    public int RatingHovered => _rating.Hovered;

    private void PadKey()
    {
        KeyState k = _padKey;
        float step = k.Modifiers == KeyModifiers.Shift ? 10 : 2;
        if (k.Is(Keys.Left) || k.Is(Keys.Left, KeyModifiers.Shift)) _padX.Value = Math.Max(0, _padX.Value - step);
        else if (k.Is(Keys.Right) || k.Is(Keys.Right, KeyModifiers.Shift)) _padX.Value = Math.Min(100, _padX.Value + step);
        else if (k.Is(Keys.Up) || k.Is(Keys.Up, KeyModifiers.Shift)) _padY.Value = Math.Min(100, _padY.Value + step);
        else if (k.Is(Keys.Down) || k.Is(Keys.Down, KeyModifiers.Shift)) _padY.Value = Math.Max(0, _padY.Value - step);
        else k.Handled = false;
    }

    private void PadMoved()
    {
        PointerDrag d = _pad;
        if (d.Phase == DragPhase.Up) return;
        _padX.Value = MathF.Round(Math.Clamp((d.Point.X - PadInset) / (PadSize - 2 * PadInset), 0, 1) * 100);
        _padY.Value = MathF.Round(Math.Clamp(1 - (d.Point.Y - PadInset) / (PadSize - 2 * PadInset), 0, 1) * 100);
    }

    private void UpdateCustom(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.CuKnob: break; // the knob's state moved itself
            case Act.CuStarKey: case Act.CuStarHover: break;
            case Act.CuRate: _rating.Value = msg.Id; break;
            case Act.CuPad: PadMoved(); break;
            case Act.CuPadKey: PadKey(); break;
            case Act.CuPadX: case Act.CuPadY: break;
            case Act.CuSky: _night = !_night; break;
            case Act.CuAlarm: _alarm = !_alarm; break;
            case Act.CuLoad: Load(msg.Id == 1); break;
            case Act.CuLoaded: _loadState = 2; break;
            case Act.CuLoadFailed: _loadState = 3; break;
            case Act.CuLoadClear: _loadState = 0; _fetched = null; _loadError = null; break;
        }
    }
}
