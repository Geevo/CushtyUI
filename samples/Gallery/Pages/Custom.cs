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
using static Parts;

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
        int rounded = (int)Math.Round(Math.Clamp(value, 0, 100));
        if (rounded == Value)
        {
            return false;
        }

        Value = rounded;
        return true;
    }

    // Up or right turns it up: 200 px for the whole way round.
    private sealed class Turn(KnobState knob) : PointerDrag
    {
        private int _start;

        protected override bool OnDrag()
        {
            if (Phase == DragPhase.Down)
            {
                _start = knob.Value;
            }

            if (Phase != DragPhase.Move)
            {
                return true; // the press and the release redraw: the cursor closes and opens the hand
            }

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
    public const int Stars = 5;
    public const int StarSize = 30;
    public const int Gap = 4;
    public const int Inset = 4;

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
            int value = rating.Value;
            if (Modifiers != KeyModifiers.None)
            {
                return false;
            }

            if (Key is >= '1' and <= '5')
            {
                value = Key - '0';
            }
            else if (Key is GpuCs.Platform.Keys.Right or GpuCs.Platform.Keys.Up)
            {
                value = Math.Min(Stars, value + 1);
            }
            else if (Key is GpuCs.Platform.Keys.Left or GpuCs.Platform.Keys.Down)
            {
                value = Math.Max(1, value - 1);
            }
            else if (Key == GpuCs.Platform.Keys.Home)
            {
                value = 1;
            }
            else if (Key == GpuCs.Platform.Keys.End)
            {
                value = Stars;
            }
            else
            {
                return false; // not ours: Tab and the rest go on
            }

            rating.Value = value;
            return true;
        }
    }

    private sealed class Over(RatingState rating) : PointerState
    {
        protected override bool OnPointerMove()
        {
            int star = 0;
            if (Inside)
            {
                int index = (int)((Point.X - Inset) / (StarSize + Gap));
                star = Math.Clamp(index + 1, 1, Stars);
            }

            if (star == rating.Hovered)
            {
                return false;
            }

            rating.Hovered = star;
            return true;
        }
    }
}

/// <summary>
/// A list the page scrolls itself, for a scrollbar of its own: how far down it is and the hooks that move it. The
/// wheel over the list, a press or a drag on the bar's track, and the arrows, Page keys, Home and End on the bar
/// all set <see cref="Offset"/>, and the page lays the rows out that far up.
/// </summary>
public sealed class OwnScrollState
{
    /// <summary>The shortest a thumb gets, so a long list's stays easy to take.</summary>
    public const float MinThumb = 28;

    /// <summary>How far a wheel notch, an arrow key or a stepper moves the list.</summary>
    public const float Line = 40;

    /// <param name="content">How tall the rows are together.</param>
    /// <param name="view">How much of them the list shows.</param>
    /// <param name="thumb">A thumb this long whatever the list's length, a knob; 0 for one as long as the share in
    /// view.</param>
    public OwnScrollState(float content, float view, float thumb = 0)
    {
        Content = content;
        View = view;
        _thumb = thumb;
        Track = new TrackDrag(this);
        Wheel = new Roll(this);
        Steps = new Step(this);
        Hover = new Over(this);
    }

    /// <summary>How tall the rows are together, and how much of them the list shows.</summary>
    public float Content { get; }
    public float View { get; }

    /// <summary>How far down the list is, from 0 to <see cref="Max"/>.</summary>
    public float Offset { get; private set; }
    public float Max => MathF.Max(0, Content - View);
    public float Fraction => Max > 0 ? Offset / Max : 0;

    /// <summary>Whether the pointer is over the bar, which a bar may widen or light for.</summary>
    public bool Hovered { get; private set; }

    public PointerDrag Track { get; }
    public WheelState Wheel { get; }
    public StepState Steps { get; }
    public PointerState Hover { get; }

    private readonly float _thumb;

    /// <summary>The thumb's length on a track this long: the share of the list in view, or the knob's.</summary>
    public float ThumbLength(float track)
    {
        if (_thumb > 0)
        {
            return _thumb;
        }

        return MathF.Min(track, MathF.Max(MinThumb, track * View / Content));
    }

    /// <summary>Where the thumb starts on a track this long.</summary>
    public float ThumbTop(float track) => (track - ThumbLength(track)) * Fraction;

    public bool ScrollTo(float offset)
    {
        float clamped = Math.Clamp(offset, 0, Max);
        if (clamped == Offset)
        {
            return false;
        }

        Offset = clamped;
        return true;
    }

    public bool ScrollBy(float distance) => ScrollTo(Offset + distance);

    // A press on the thumb takes it where it was pressed; a press on the track brings the thumb's middle there.
    // Either way the thumb then follows the pointer.
    private sealed class TrackDrag(OwnScrollState scroll) : PointerDrag
    {
        private float _grab;

        protected override bool OnDrag()
        {
            float track = Size.Y;
            float thumb = scroll.ThumbLength(track);
            if (Phase == DragPhase.Down)
            {
                float top = scroll.ThumbTop(track);
                bool onThumb = Point.Y >= top && Point.Y <= top + thumb;
                _grab = onThumb ? Point.Y - top : thumb / 2;
            }

            if (Phase == DragPhase.Up)
            {
                return true; // the release redraws: the thumb lets go
            }

            float room = track - thumb;
            bool moved = room > 0 && scroll.ScrollTo((Point.Y - _grab) / room * scroll.Max);
            return moved || Phase == DragPhase.Down;
        }
    }

    // A wheel notch is 20: two of them a line.
    private sealed class Roll(OwnScrollState scroll) : WheelState
    {
        protected override bool OnWheel() => scroll.ScrollBy(Delta.Y);
    }

    // The arrows a line, Page Up and Down ten, Home and End to either end.
    private sealed class Step(OwnScrollState scroll) : StepState
    {
        protected override bool OnStep() => scroll.ScrollTo((float)Apply(scroll.Offset, 0, scroll.Max, Line));
    }

    private sealed class Over(OwnScrollState scroll) : PointerState
    {
        protected override bool OnPointerMove()
        {
            if (Inside == scroll.Hovered)
            {
                return false;
            }

            scroll.Hovered = Inside;
            return true;
        }
    }
}

/// <summary>An A to Z rail: a press or a drag on it goes to the names under the letter there.</summary>
public sealed class LetterRail(OwnScrollState scroll, float[] letterTops) : PointerDrag
{
    /// <summary>The letter under the pointer while the rail is held, 0 to 25.</summary>
    public int Letter { get; private set; }

    protected override bool OnDrag()
    {
        if (Phase == DragPhase.Up)
        {
            return true; // the bubble goes
        }

        int letter = Math.Clamp((int)(Point.Y / Size.Y * letterTops.Length), 0, letterTops.Length - 1);
        bool changed = letter != Letter || Phase == DragPhase.Down;
        Letter = letter;
        return scroll.ScrollTo(letterTops[letter]) || changed;
    }
}

public sealed partial class CustomPage(GalleryApp gallery)
{
    private static readonly string[] Percents = MakePercents();
    private static readonly string[] StarWords =
        ["No rating", "1 star", "2 stars", "3 stars", "4 stars", "5 stars"];
    private static readonly string[] KnobNames = ["Bass", "Middle", "Treble", "Locked"];
    private static readonly string[] Fetched =
    [
        "Write the release notes",
        "Fix the flaky test",
        "Review the design",
        "Book the venue",
        "Order the hardware",
        "Plan the demo",
    ];

    private const float PaneWidth = 196;
    private const float PaneHeight = 300;
    private const float BarWidth = 24;
    private const float RailKnob = 16;
    private const float NameHeight = 34;
    private const float LetterHeight = 26;

    private static readonly string[] Names =
    [
        "Ada", "Alan", "Barbara", "Bjarne", "Claude", "Cleve", "Dennis", "Donald", "Edsger", "Ellen",
        "Frances", "Fred", "Grace", "Guido", "Hedy", "Herb", "Ivan", "Irene", "Jean", "John",
        "Ken", "Katherine", "Linus", "Lynn", "Margaret", "Mary", "Niklaus", "Nancy", "Ole", "Olga",
        "Peter", "Radia", "Rasmus", "Rob", "Sophie", "Steve", "Tim", "Tony", "Ursula", "Udi",
        "Vint", "Valerie", "Ward", "Whitfield", "Xavier", "Xiao", "Yukihiro", "Yvonne", "Zed", "Zoe",
    ];

    private static readonly string[] Letters = MakeLetters();
    private static readonly float[] LetterTops = MakeLetterTops();

    // The names under each letter's heading, A to Z, with each heading's place in the list.
    private static string[] MakeLetters()
    {
        var letters = new string[26];
        for (int i = 0; i < 26; i++)
        {
            letters[i] = ((char)('A' + i)).ToString();
        }

        return letters;
    }

    private static float[] MakeLetterTops()
    {
        var tops = new float[26];
        float top = 0;
        for (int letter = 0; letter < 26; letter++)
        {
            tops[letter] = top;
            top += LetterHeight + NamesUnder(letter) * NameHeight;
        }

        return tops;
    }

    private static int NamesUnder(int letter)
    {
        int count = 0;
        foreach (string name in Names)
        {
            if (name[0] == 'A' + letter)
            {
                count++;
            }
        }

        return count;
    }

    private static readonly float PlainHeight = Names.Length * NameHeight;
    private static readonly float LetteredHeight = 26 * LetterHeight + Names.Length * NameHeight;

    private readonly OwnScrollState _pillScroll = new(PlainHeight, PaneHeight);
    private readonly OwnScrollState _railScroll = new(PlainHeight, PaneHeight, thumb: RailKnob);
    private readonly OwnScrollState _stepperScroll = new(PlainHeight, PaneHeight);
    private readonly OwnScrollState _letterScroll = new(LetteredHeight, PaneHeight);
    private LetterRail? _letterRailMade;

    // Made on first use: a field's initialiser can't read another field.
    private LetterRail LetterRailOf => _letterRailMade ??= new LetterRail(_letterScroll, LetterTops);
    private readonly KnobState[] _knobs = [new(62), new(40), new(75), new(30)];
    private readonly RatingState _rating = new(3);
    private readonly RatingState _ratingOff = new(2);
    private readonly SliderState _padX = new(0, 100, 35, step: 1);
    private readonly SliderState _padY = new(0, 100, 70, step: 1);
    private readonly PointerDrag _pad = new();
    private readonly KeyState _padKey = new();
    private bool _night;
    private bool _alarm = true;
    private int _loadState; // 0 nothing yet, 1 loading, 2 loaded, 3 failed
    private string[]? _fetched;
    private string? _loadError;

    private static string[] MakePercents()
    {
        var percents = new string[101];
        for (int i = 0; i <= 100; i++)
        {
            percents[i] = $"{i} %";
        }

        return percents;
    }

    public void Render(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Make your own",
            "Controls gpu-cs doesn't ship, made from boxes and five input hooks: OnDrag, OnStep, OnWheel, OnKey " +
            "and OnPointerMove. Give one a role, a name and a value and screen readers read it like a built-in " +
            "control; the slider and the splitter are built the same way.");
        KnobCard(ui, 2);
        RatingCard(ui, 3);
        PadCard(ui, 4);
        SwitchCard(ui, 5);
        ScrollbarsCard(ui, 7);
        LoadCard(ui, 6);
    }

    // Four scrollbars over lists the page scrolls itself: ScrollsItself says so, OnWheel takes the wheel, and the
    // rows are laid out Offset up. Each bar is a box with OnDrag for its track and OnStep for the keys, and reads as a
    // slider of the list's place.
    private void ScrollbarsCard(Ui<Command> ui, int key)
    {
        using (Card(ui, key, "Scrollbars",
            "A list the page scrolls itself can have any bar: OnWheel moves the rows, OnDrag on the track takes the " +
            "thumb or jumps to a press, OnStep takes the keys. A pill that widens under the pointer, a rail with a " +
            "knob, steppers either side of a thumb, and an A to Z index."))
        using (ui.Row(key: 1).FillWidth().Gap(20).WrapItems(balance: true))
        {
            PillPane(ui, 1);
            RailPane(ui, 2);
            StepperPane(ui, 3);
            LetterPane(ui, 4);
        }
    }

    // A list of names the page scrolls itself, opened for the caller to draw its bar in: ScrollsItself clips it and
    // keeps the native scrolling out, OnWheel moves it, and the rows are laid out Offset up. Motion springs a wheel's
    // move and snaps while the pointer drags, so the rows keep up with a thumb.
    private static Element<Command> NameList(
        Ui<Command> ui, string caption, OwnScrollState scroll, float rowsWidth, bool lettered = false)
    {
        Theme theme = ui.Theme;
        Element<Command> list = ui.Column(key: 2, role: Role.List, label: caption)
            .Size(PaneWidth, PaneHeight)
            .ScrollsItself()
            .Fill(StageFill(theme)).Radius(Look.ControlRadius).Border(1, theme.Border)
            .OnWheel(scroll.Wheel, default);
        using (ui.Column(key: 1).Width(rowsWidth).Absolute(0, -scroll.Offset))
        {
            int name = 0;
            for (int letter = 0; letter < 26; letter++)
            {
                if (lettered)
                {
                    ui.Text(Letters[letter], key: 100 + letter, role: Role.Heading)
                        .FillWidth().Height(LetterHeight).Padding(14, 0)
                        .FontSize(Look.Small).Bold().TextColor(theme.AccentText).Fill(theme.Hover);
                }

                for (int count = NamesUnder(letter); count > 0; count--)
                {
                    ui.Text(Names[name], key: name + 1).FillWidth().Height(NameHeight).Padding(14, 0);
                    name++;
                }
            }
        }

        return list;
    }

    // What every bar is to a screen reader and the keyboard: a slider of the list's place, with the arrows, Page
    // keys, Home and End, and the pointer's press and drag on its track.
    private static Element<Command> Bar(Ui<Command> ui, int key, string caption, OwnScrollState scroll) =>
        ui.Column(key: key, role: Role.Slider, label: caption)
            .OnDrag(scroll.Track, default)
            .OnStep(scroll.Steps, default, Axis.Column)
            .OnPointerMove(scroll.Hover, default)
            .Value(scroll.Offset, 0, scroll.Max, OwnScrollState.Line);

    // A pill over the list's edge, as the built-in bar is: 4 px at rest, 8 px and brighter under the pointer.
    private void PillPane(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        OwnScrollState scroll = _pillScroll;
        bool lit = scroll.Hovered || scroll.Track.Held;
        float width = lit ? 8 : 4;
        ColorF color = lit ? theme.ScrollbarActive : theme.Scrollbar;
        float track = PaneHeight - 8;
        using (ui.Column(key: key).Gap(8))
        {
            ui.Text("Overlay pill", key: 1).FontSize(Look.Small).Bold();
            using (NameList(ui, "Names, overlay pill", scroll, PaneWidth))
            using (Bar(ui, 2, "Place, overlay pill", scroll)
                .Absolute(PaneWidth - BarWidth, 4).Size(BarWidth, track))
            {
                ui.Box(key: 1, role: Role.Decoration)
                    .Absolute(BarWidth - width - 4, scroll.ThumbTop(track))
                    .Size(width, scroll.ThumbLength(track))
                    .Fill(color).Radius(width / 2);
            }
        }
    }

    // A thin rail with a knob: lit with the accent down to the knob, and while it's held a bubble saying how far.
    private void RailPane(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        OwnScrollState scroll = _railScroll;
        float track = PaneHeight - 24;
        float knobTop = scroll.ThumbTop(track);
        float middle = BarWidth / 2;
        using (ui.Column(key: key).Gap(8))
        {
            ui.Text("Rail and knob", key: 1).FontSize(Look.Small).Bold();
            using (NameList(ui, "Names, rail and knob", scroll, PaneWidth - BarWidth))
            using (Bar(ui, 2, "Place, rail and knob", scroll)
                .Absolute(PaneWidth - BarWidth - 4, 12).Size(BarWidth, track))
            {
                ui.Box(key: 1, role: Role.Decoration)
                    .Absolute(middle - 1.5f, 0).Size(3, track).Fill(theme.Track).Radius(1.5f);
                ui.Box(key: 2, role: Role.Decoration)
                    .Absolute(middle - 1.5f, 0).Size(3, knobTop + RailKnob / 2).Fill(theme.Accent).Radius(1.5f);
                ui.Box(key: 3, role: Role.Decoration)
                    .Absolute(middle - RailKnob / 2, knobTop).Size(RailKnob)
                    .Fill(theme.RaisedSurface).Border(3, theme.Accent).Radius(RailKnob / 2)
                    .Scale(scroll.Hovered || scroll.Track.Held ? 1.2f : 1);
                if (scroll.Track.Held)
                {
                    int percent = (int)MathF.Round(scroll.Fraction * 100);
                    ui.Text(Percents[percent], key: 4, role: Role.Decoration)
                        .Absolute(-58, knobTop - 4).Width(52).Height(24)
                        .TextAlign(TextAlign.Center).FontSize(Look.Small).Bold()
                        .Fill(theme.Accent).TextColor(theme.OnAccent).Radius(12);
                }
            }
        }
    }

    // A gutter with a stepper at each end and a thumb with a grip between them.
    private void StepperPane(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        OwnScrollState scroll = _stepperScroll;
        float track = PaneHeight - 2 * BarWidth - 4;
        bool held = scroll.Track.Held;
        ColorF thumbColor = held ? theme.ScrollbarActive : theme.Scrollbar;
        using (ui.Column(key: key).Gap(8))
        {
            ui.Text("Steppers and grip", key: 1).FontSize(Look.Small).Bold();
            using (NameList(ui, "Names, steppers and grip", scroll, PaneWidth - BarWidth))
            using (ui.Column(key: 2)
                .Absolute(PaneWidth - BarWidth - 1, 1).Size(BarWidth, PaneHeight - 2).Padding(0, 2)
                .Fill(theme.Hover))
            {
                Stepper(ui, 1, "Up", -90, StepNamesCommand(-1));
                using (Bar(ui, 2, "Place, steppers and grip", scroll).Width(BarWidth).Height(track))
                {
                    using (ui.Column(key: 1, role: Role.Decoration)
                        .Absolute(6, scroll.ThumbTop(track)).Size(BarWidth - 12, scroll.ThumbLength(track))
                        .Gap(3).Center()
                        .Fill(thumbColor).Radius((BarWidth - 12) / 2))
                    {
                        for (int line = 0; line < 3; line++)
                        {
                            ui.Box(key: line).Size(6, 1.5f).Fill(theme.Surface);
                        }
                    }
                }

                Stepper(ui, 3, "Down", 90, StepNamesCommand(1));
            }
        }
    }

    private static void Stepper(Ui<Command> ui, int key, string label, float turn, Command step)
    {
        Theme theme = ui.Theme;
        using (ui.Column(key: key, role: Role.Button, label: label)
            .Size(BarWidth).Center().Radius(6)
            .HoverFill(theme.Track).PressedFill(theme.Border)
            .OnClick(step).Cursor(PointerCursor.Pointer))
        {
            ui.Icon(Look.Chevron, key: 1, role: Role.Decoration).Size(14).Rotate(turn).TextColor(theme.MutedText);
        }
    }

    [Command]
    private void StepNames(int lines) => _stepperScroll.ScrollBy(lines * OwnScrollState.Line);

    // An A to Z index beside a list under letter headings: a press or a drag on a letter goes there, the letter in
    // view is lit, and while it's held a bubble shows the letter under the pointer.
    private void LetterPane(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        OwnScrollState scroll = _letterScroll;
        float rail = PaneHeight - 12;
        float letterStep = rail / 26;
        int inView = 0;
        while (inView < 25 && LetterTops[inView + 1] <= scroll.Offset + 1)
        {
            inView++;
        }

        using (ui.Column(key: key).Gap(8))
        {
            ui.Text("A to Z index", key: 1).FontSize(Look.Small).Bold();
            using (NameList(ui, "Names, A to Z", scroll, PaneWidth - BarWidth, lettered: true))
            using (ui.Column(key: 2, role: Role.Slider, label: "Place, A to Z")
                .Absolute(PaneWidth - BarWidth - 2, 6).Size(BarWidth, rail)
                .OnDrag(LetterRailOf, default)
                .OnStep(scroll.Steps, default, Axis.Column)
                .Value(scroll.Offset, 0, scroll.Max, OwnScrollState.Line)
                .ValueText(Letters[inView]))
            {
                // Every other letter, as a phone's index does where all 26 won't fit: a press between two still goes
                // to the letter under it, and the bubble names it.
                for (int slot = 0; slot < 13; slot++)
                {
                    bool lit = slot == inView / 2;
                    ui.Text(Letters[slot * 2], key: slot + 1, role: Role.Decoration)
                        .Absolute(0, slot * 2 * letterStep).Width(BarWidth).Height(2 * letterStep)
                        .TextAlign(TextAlign.Center).FontSize(Look.Small).Bold(lit)
                        .TextColor(lit ? theme.AccentText : theme.MutedText);
                }

                if (LetterRailOf.Held)
                {
                    float bubbleTop = Math.Clamp(LetterRailOf.Letter * letterStep - 18, 0, rail - 40);
                    ui.Text(Letters[LetterRailOf.Letter], key: 30, role: Role.Decoration)
                        .Absolute(-52, bubbleTop).Size(40)
                        .TextAlign(TextAlign.Center).FontSize(Look.Heading).Bold()
                        .Fill(theme.Accent).TextColor(theme.OnAccent).Radius(20);
                }
            }
        }
    }


    // Four knobs: three to turn, one disabled. The knob is the slider, so its pointer space isn't turned; only
    // the indicator inside it is.
    private void KnobCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "A rotary knob",
            "OnDrag turns it as the pointer goes up or right, OnWheel a step a notch, and OnStep takes the arrows, " +
            "Page keys, Home and End. Value and ValueText make it a slider to a screen reader."))
        using (ui.Row(key: 1)
            .FillWidth().Padding(new Edges(24, 22, 24, 18)).Gap(28).AlignItems(Align.Center).WrapItems()
            .Fill(StageFill(theme)).Radius(Look.ControlRadius).Border(1, theme.Border))
        {
            for (int i = 0; i < _knobs.Length; i++)
            {
                Knob(ui, theme, i);
            }

            ui.Text(
                "Drag up or right, scroll, or focus one and use the arrows. Locked is disabled: it dims and "
                    + "takes nothing.",
                key: 10)
                .Width(220)
                .FontSize(Look.Small).TextColor(theme.MutedText).Wrap().LineHeight(1.4f);
        }
    }

    private const float KnobSize = 92;
    private const float KnobInset = 14;
    private const int Ticks = 21;

    private void Knob(Ui<Command> ui, Theme theme, int index)
    {
        KnobState knob = _knobs[index];
        bool off = index == 3;
        PointerCursor cursor = PointerCursor.Grab;
        if (off)
        {
            cursor = PointerCursor.NotAllowed;
        }
        else if (knob.Drag.Held)
        {
            cursor = PointerCursor.Grabbing;
        }

        using (ui.Column(key: 1 + index).Gap(10).AlignItems(Align.Center).Disabled(off))
        {
            using (ui.Column(key: 1, label: KnobNames[index]).Size(KnobSize).Radius(KnobSize / 2).Cursor(cursor)
                // The knob's state moves itself, so its hooks need no command: the window renders again.
                .OnDrag(knob.Drag, default)
                .OnStep(knob.Steps, default)
                .OnWheel(knob.Wheel, default)
                .Value(knob.Value, 0, 100, 1)
                .ValueText(Percents[knob.Value]))
            {
                // The scale: ticks round the dial from -135° to 135°, lit up to the value, every fifth one longer.
                int lit = (int)MathF.Round(knob.Value / 100f * (Ticks - 1));
                for (int tick = 0; tick < Ticks; tick++)
                {
                    float angle = -135 + tick * 270f / (Ticks - 1);
                    float tickLength = tick % 5 == 0 ? 9 : 6;
                    ColorF tickColor = tick <= lit ? theme.Accent : theme.Track;
                    using (ui.Column(key: 10 + tick, role: Role.Decoration)
                        .Size(KnobSize).Absolute(0, 0).Rotate(angle).TransformOrigin(0.5f, 0.5f))
                    {
                        ui.Box(key: 1)
                            .Width(3).Height(tickLength).Absolute(KnobSize / 2 - 1.5f, 1)
                            .Fill(tickColor).Radius(1.5f).Animate(theme.Spring);
                    }
                }

                // The dial, and the indicator on it that turns. It lifts while it's held.
                float dial = KnobSize - 2 * KnobInset;
                float shadowY = knob.Drag.Held ? 6 : 3;
                float shadowBlur = knob.Drag.Held ? 14 : 8;
                var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.45f : 0.18f);
                using (ui.Column(key: 1, role: Role.Decoration)
                    .Size(dial).Absolute(KnobInset, KnobInset)
                    .Fill(theme.RaisedSurface).Radius(dial / 2).Border(1, theme.Border)
                    .Shadow(new BoxShadow(0, shadowY, shadowBlur, shadow)).Animate(theme.Spring))
                using (ui.Column(key: 1, role: Role.Decoration)
                    .Size(dial).Absolute(0, 0)
                    .Animate(theme.Spring).Rotate(knob.Angle).TransformOrigin(0.5f, 0.5f))
                {
                    ui.Box(key: 1).Width(6).Height(14).Absolute(dial / 2 - 3, 7).Fill(theme.Accent).Radius(3);
                }
            }

            using (ui.Column(key: 2, role: Role.Decoration).Gap(1).AlignItems(Align.Center))
            {
                ui.Text(Percents[knob.Value], key: 1).Bold();
                ui.Text(KnobNames[index], key: 2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }
    }

    // Stars: one focus stop for the group, the stars themselves only clicked. Hovering lights the stars up to the
    // pointer; the arrows, Home, End and 1 to 5 set it from the keyboard.
    private void RatingCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "A star rating",
            "A radio group drawn as stars. OnPointerMove lights the stars up to the pointer, OnKey takes the arrows " +
            "and 1 to 5, and each star is a radio button that is clicked, not tabbed to."))
        using (ui.Row(key: 1)
            .FillWidth().Padding(22).Gap(40).AlignItems(Align.Center).WrapItems()
            .Fill(StageFill(theme)).Radius(Look.ControlRadius).Border(1, theme.Border))
        {
            using (ui.Column(key: 1).Gap(8))
            {
                ui.Text("Your rating", key: 1).FontSize(Look.Small).Bold().TextColor(theme.MutedText);
                StarRow(ui, theme, 2, _rating, "Your rating", false);
                int shown = _rating.Hovered > 0 ? _rating.Hovered : _rating.Value;
                ui.Text(StarWords[shown], key: 3, role: Role.Decoration)
                    .FontSize(Look.Small).TextColor(theme.MutedText);
            }

            using (ui.Column(key: 2).Gap(8))
            {
                ui.Text("Disabled", key: 1).FontSize(Look.Small).Bold().TextColor(theme.MutedText);
                StarRow(ui, theme, 2, _ratingOff, "Rating, disabled", true);
                ui.Text(StarWords[_ratingOff.Value], key: 3, role: Role.Decoration)
                    .FontSize(Look.Small).TextColor(theme.MutedText);
            }

            using (ui.Column(key: 3).Gap(8))
            {
                ui.Text("Shown only", key: 1).FontSize(Look.Small).Bold().TextColor(theme.MutedText);
                using (ui.Row(key: 2, role: Role.Image, label: "4 out of 5 stars").Gap(2).AlignItems(Align.Center))
                {
                    for (int i = 1; i <= 5; i++)
                    {
                        ColorF color = i <= 4 ? theme.Warning : theme.Track;
                        ui.Icon(Look.StarFill, key: i, role: Role.Decoration).Size(18).TextColor(color);
                    }
                }

                ui.Text("An image with a name", key: 3).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }
    }

    private void StarRow(Ui<Command> ui, Theme theme, int key, RatingState rating, string label, bool off)
    {
        int lit = rating.Hovered > 0 ? rating.Hovered : rating.Value;
        PointerCursor cursor = off ? PointerCursor.NotAllowed : PointerCursor.Pointer;
        using (Element<Command> row = ui.Row(key: key, role: Role.RadioGroup, label: label)
            .Width(RatingState.Width).Padding(RatingState.Inset).Gap(RatingState.Gap)
            .Radius(8)
            .Disabled(off))
        {
            if (!off)
            {
                row.Focusable().OnKey(rating.Keys, default).OnPointerMove(rating.Hover, default);
            }

            for (int i = 1; i <= RatingState.Stars; i++)
            {
                // An empty star still reads 3:1, as check asks of an icon.
                ColorF color = i <= lit ? theme.Warning : theme.MutedText;
                float scale = rating.Hovered == i ? 1.15f : 1;
                ui.Icon(Look.StarFill, key: i, role: Role.RadioButton, label: StarWords[i])
                    .Size(RatingState.StarSize)
                    .Animate(theme.Spring).TextColor(color)
                    .OnClick(RateCommand(i)).Cursor(cursor).Checked(i == rating.Value).Scale(scale).TabIndex(-1);
            }
        }
    }

    // A pad that sets two values at once. The pad reads the pointer where it is, not how far it went; two
    // built-in sliders over the same state follow it, and set it.
    private const float PadSize = 240;
    private const float PuckSize = 26;
    private const float PadInset = 18; // the dot stays whole at the edges

    private void PadCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "A pad for two values",
            "OnDrag's Point is where the pointer is in the pad, so a press jumps the dot there and a drag carries " +
            "it. OnKey moves it with the arrows. The sliders share its state: move either and the other follows."))
        using (ui.Row(key: 1)
            .FillWidth().Padding(22).Gap(36).AlignItems(Align.Center).WrapItems()
            .Fill(StageFill(theme)).Radius(Look.ControlRadius).Border(1, theme.Border))
        {
            // The dot's centre: warmth left to right, brightness bottom to top, inside the inset.
            float travel = PadSize - 2 * PadInset;
            float x = PadInset + _padX.Value / 100 * travel;
            float y = PadInset + (1 - _padY.Value / 100) * travel;
            ColorF from = theme.Accent.WithAlpha(0.85f);
            ColorF to = Look.Partner(gallery.Accent).WithAlpha(0.85f);
            PointerCursor cursor = _pad.Held ? PointerCursor.Grabbing : PointerCursor.Crosshair;
            using (ui.Column(key: 1, role: Role.Group, label: "Mix pad").Size(PadSize).Radius(14)
                .Description("Arrows move the dot; the sliders beside it read its values")
                .LinearGradient(from, to, 45)
                .Border(1, theme.Border)
                .Clip()
                .OnDrag(_pad, PadMovedCommand)
                .Focusable()
                .OnKey(_padKey, PadKeyCommand)
                .Cursor(cursor))
            {
                // A grid in quarters, then the crosshair through the dot, then the dot.
                var gridLine = new ColorF(1, 1, 1, 0.22f);
                for (int line = 1; line < 4; line++)
                {
                    ui.Box(key: 10 + line, role: Role.Decoration)
                        .Width(1).Height(PadSize).Absolute(line * PadSize / 4, 0)
                        .Fill(gridLine);
                    ui.Box(key: 20 + line, role: Role.Decoration)
                        .Width(PadSize).Height(1).Absolute(0, line * PadSize / 4)
                        .Fill(gridLine);
                }

                var crosshair = new ColorF(1, 1, 1, 0.75f);
                ui.Box(key: 30, role: Role.Decoration)
                    .Width(1.5f).Height(PadSize).Absolute(x - 0.5f, 0)
                    .Fill(crosshair).Animate(theme.Spring);
                ui.Box(key: 31, role: Role.Decoration)
                    .Width(PadSize).Height(1.5f).Absolute(0, y - 0.5f)
                    .Fill(crosshair).Animate(theme.Spring);
                float puck = _pad.Held ? PuckSize + 6 : PuckSize;
                ui.Box(key: 32, role: Role.Decoration)
                    .Size(puck).Absolute(x - puck / 2, y - puck / 2)
                    .Fill(ColorF.White).Radius(puck / 2).Border(3, theme.Accent)
                    .Shadow(new BoxShadow(0, 4, 12, new ColorF(0, 0, 0, 0.35f))).Animate(theme.Spring);
            }

            using (ui.Column(key: 2).Width(300).Gap(14))
            {
                PadSlider(ui, theme, 1, "Warmth", _padX);
                PadSlider(ui, theme, 2, "Brightness", _padY);
                ui.Text(
                    "Warmth runs left to right and brightness bottom to top. The dot springs when a key or a "
                        + "slider moves it, and follows the pointer exactly while it's held.",
                    key: 3)
                    .FontSize(Look.Small).TextColor(theme.MutedText).Wrap().LineHeight(1.4f);
            }
        }
    }

    private static void PadSlider(Ui<Command> ui, Theme theme, int key, string name, SliderState state)
    {
        using (ui.Column(key: key).FillWidth().Gap(6))
        {
            using (ui.Row(key: 1, role: Role.Decoration).FillWidth())
            {
                ui.Text(name, key: 1).Grow().FontSize(Look.Small).Bold();
                ui.Text(Percents[(int)state.Value], key: 2).FontSize(Look.Small).TextColor(theme.MutedText);
            }

            ui.Slider(state, key: 2, label: name).FillWidth();
        }
    }

    // Switches with a look of their own: OnClick and Role.Switch, with Checked for the state. A click or Space
    // flips one; the pieces inside slide and fade on springs.
    private void SwitchCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "A switch with a look of its own",
            "OnClick with Role.Switch and Checked is a switch to the keyboard and to a screen reader, whatever it " +
            "looks like. Space and Enter flip it when it has the focus."))
        using (ui.Row(key: 1)
            .FillWidth().Padding(22).Gap(40).AlignItems(Align.Center).WrapItems()
            .Fill(StageFill(theme)).Radius(Look.ControlRadius).Border(1, theme.Border))
        {
            SkySwitch(ui, theme);
            AlarmSwitch(ui, theme);
            ui.Text(
                "Both are read as switches, on or off, with their names. The built-in Switch is these same "
                    + "few lines.",
                key: 3)
                .Width(240)
                .FontSize(Look.Small).TextColor(theme.MutedText).Wrap().LineHeight(1.4f);
        }
    }

    // Day and night: the sky darkens, the sun crosses to become the moon, and stars come out.
    private void SkySwitch(Ui<Command> ui, Theme theme)
    {
        ColorF sky = _night ? ColorF.FromRgb(0x1D2140) : ColorF.FromRgb(0x7CC4F5);
        ColorF body = _night ? ColorF.FromRgb(0xE8E6F0) : ColorF.FromRgb(0xFFC93C); // the moon, or the sun
        float bodyX = _night ? 48 : 4;
        float craterX = _night ? 13 : 40;
        float nightOpacity = _night ? 1 : 0;
        float starScale = _night ? 1 : 0.2f;
        using (ui.Row(key: 1).Gap(14).AlignItems(Align.Center))
        {
            using (ui.Column(key: 1, role: Role.Switch, label: "Night sky")
                .Width(84).Height(40)
                .Fill(sky).Radius(20).Clip().Animate(theme.Spring)
                .OnClick(ToggleSkyCommand).Cursor(PointerCursor.Pointer).Checked(_night).Focusable())
            {
                for (int star = 0; star < 3; star++)
                {
                    float starY = star == 1 ? 10 : 22;
                    ui.Box(key: 10 + star, role: Role.Decoration)
                        .Size(3).Absolute(16 + star * 13, starY)
                        .Fill(ColorF.White).Radius(1.5f).Opacity(nightOpacity).Animate(theme.Spring).Scale(starScale);
                }

                using (ui.Column(key: 1, role: Role.Decoration)
                    .Size(32).Absolute(bodyX, 4)
                    .Fill(body).Radius(16).Shadow(new BoxShadow(0, 2, 6, new ColorF(0, 0, 0, 0.25f)))
                    .Animate(theme.Spring))
                {
                    // The moon's crater, faded out by day.
                    ui.Box(key: 1, role: Role.Decoration)
                        .Size(10).Absolute(craterX, 6)
                        .Fill(ColorF.FromRgb(0xC9C5D6)).Radius(5).Opacity(nightOpacity).Animate(theme.Spring);
                }
            }

            ui.Text(_night ? "Night" : "Day", key: 2, role: Role.Decoration).Bold();
        }
    }

    // A bell that rings when it's on, and is struck through when it's off.
    private void AlarmSwitch(Ui<Command> ui, Theme theme)
    {
        ColorF fill = _alarm ? theme.Accent : theme.Track;
        ColorF bell = _alarm ? theme.OnAccent : theme.MutedText;
        float tilt = _alarm ? 0 : -14;
        float strike = _alarm ? 0 : 28;
        using (ui.Row(key: 2).Gap(14).AlignItems(Align.Center))
        {
            using (ui.Column(key: 1, role: Role.Switch, label: "Alarm")
                .Size(48).Center()
                .Fill(fill).Radius(14).Animate(theme.Spring)
                .OnClick(ToggleAlarmCommand).Cursor(PointerCursor.Pointer).Checked(_alarm).Focusable())
            {
                ui.Icon(Look.Bell, key: 1, role: Role.Decoration)
                    .Size(24)
                    .Animate(theme.Spring).TextColor(bell).Rotate(tilt);
                ui.Box(key: 2, role: Role.Decoration)
                    .Width(strike).Height(2.5f).Absolute(10, 23)
                    .Fill(theme.MutedText).Radius(1.25f).Animate(theme.Spring).Rotate(45).TransformOrigin(0.5f, 0.5f);
            }

            using (ui.Column(key: 2, role: Role.Decoration).Gap(2))
            {
                ui.Text("Alarm", key: 1).Bold();
                ui.Text(_alarm ? "7:30 tomorrow" : "Off", key: 2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }
    }

    // Work off the UI thread: Run starts it on the thread pool, and its answer, or its exception, comes back
    // as a message. The window sleeps while it waits, apart from the spinner.
    private void LoadCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        bool loading = _loadState == 1;
        using (Card(ui, key, "Work in the background",
            "Run(work, done, failed) runs work on the thread pool and posts done's message, or failed's, back to " +
            "Update. Nothing waits on the UI thread, and the exception never reaches the renderer."))
        using (ui.Column(key: 1)
            .FillWidth().Padding(22).Gap(14)
            .Fill(StageFill(theme)).Radius(Look.ControlRadius).Border(1, theme.Border))
        {
            using (ui.Row(key: 1).Gap(12).AlignItems(Align.Center).WrapItems())
            {
                ui.Button(LoadCommand(false), "Load tasks", key: 1).Disabled(loading);
                ui.Button(LoadCommand(true), "Load, and fail", key: 2).Disabled(loading);
                if (_loadState is 2 or 3)
                {
                    ui.Button(ClearLoadCommand, "Clear", key: 3);
                }

                if (loading)
                {
                    ui.Spinner(key: 4, label: "Loading");
                }

                string status = _loadState switch
                {
                    1 => "Loading on the thread pool…",
                    2 => "Loaded. The list came back as a message.",
                    3 => _loadError ?? "Couldn't load.",
                    _ => "Nothing loaded yet.",
                };
                ColorF statusColor = _loadState == 3 ? theme.Error : theme.MutedText;
                ui.Text(status, key: 5).FontSize(Look.Small).TextColor(statusColor);
            }

            if (_loadState == 2 && _fetched != null)
            {
                using (ui.Column(key: 2, role: Role.List, label: "Fetched tasks").FillWidth().Gap(2))
                {
                    for (int i = 0; i < _fetched.Length; i++)
                    {
                        using (ui.Row(key: 1 + i, role: Role.ListItem, label: _fetched[i])
                            .Height(36).FillWidth().Padding(10, 0).Gap(10).AlignItems(Align.Center)
                            .HoverFill(theme.Hover).Radius(8).Transition(Transition.Slide(TransitionEdge.Bottom)))
                        {
                            ui.Icon(Look.Check, key: 1, role: Role.Decoration).Size(16).TextColor(theme.Success);
                            ui.Text(_fetched[i], key: 2, role: Role.Decoration);
                        }
                    }
                }
            }
        }
    }

    [Command]
    private void Load(bool fail)
    {
        _loadState = 1;
        gallery.Run(
            async () =>
            {
                await System.Threading.Tasks.Task.Delay(LoadDelay).ConfigureAwait(false);
                if (fail)
                {
                    throw new TimeoutException("The server didn't answer in time.");
                }

                return Fetched;
            },
            names =>
            {
                _fetched = names;
                return LoadedCommand;
            },
            error =>
            {
                _loadError = error.Message;
                return LoadFailedCommand;
            });
    }

    /// <summary>How long the pretend fetch takes, in ms (the probe uses less).</summary>
    public int LoadDelay { get; set; } = 1200;

    /// <summary>The star under the pointer, 0 for none.</summary>
    public int RatingHovered => _rating.Hovered;

    [Command]
    private void PadKey()
    {
        KeyState key = _padKey;
        float step = key.Modifiers == KeyModifiers.Shift ? 10 : 2; // Shift takes bigger steps
        if (key.Is(Keys.Left) || key.Is(Keys.Left, KeyModifiers.Shift))
        {
            _padX.Value = Math.Max(0, _padX.Value - step);
        }
        else if (key.Is(Keys.Right) || key.Is(Keys.Right, KeyModifiers.Shift))
        {
            _padX.Value = Math.Min(100, _padX.Value + step);
        }
        else if (key.Is(Keys.Up) || key.Is(Keys.Up, KeyModifiers.Shift))
        {
            _padY.Value = Math.Min(100, _padY.Value + step);
        }
        else if (key.Is(Keys.Down) || key.Is(Keys.Down, KeyModifiers.Shift))
        {
            _padY.Value = Math.Max(0, _padY.Value - step);
        }
        else
        {
            key.Handled = false;
        }
    }

    [Command]
    private void PadMoved()
    {
        PointerDrag drag = _pad;
        if (drag.Phase == DragPhase.Up)
        {
            return;
        }

        float travel = PadSize - 2 * PadInset;
        _padX.Value = MathF.Round(Math.Clamp((drag.Point.X - PadInset) / travel, 0, 1) * 100);
        _padY.Value = MathF.Round(Math.Clamp(1 - (drag.Point.Y - PadInset) / travel, 0, 1) * 100);
    }

    [Command]
    private void Rate(int stars) => _rating.Value = stars;

    [Command]
    private void ToggleSky() => _night = !_night;

    [Command]
    private void ToggleAlarm() => _alarm = !_alarm;

    [Command]
    private void Loaded() => _loadState = 2;

    [Command]
    private void LoadFailed() => _loadState = 3;

    [Command]
    private void ClearLoad()
    {
        _loadState = 0;
        _fetched = null;
        _loadError = null;
    }
}
