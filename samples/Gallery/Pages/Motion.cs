// Motion: springs, morphs, transitions, liquid, glass, and reduced motion. Everything here moves on the render
// thread; the app only says where things go.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.UI;
using static Parts;

public sealed partial class MotionPage(GalleryApp app)
{
    private static readonly SpringSpec[] LaneSprings =
        [new(0.45, 0), new(0.30, 0.15), new(0.50, 0.35), new(0.80, -0.4), new(0.60, 0.6)];
    private static readonly string[] LaneNames = ["Smooth", "Snappy", "Bouncy", "Heavy", "Very bouncy"];
    private static readonly string[] LaneNotes =
    [
        "0.45 s, no bounce",
        "0.30 s, bounce 0.15",
        "0.50 s, bounce 0.35",
        "0.80 s, bounce −0.4",
        "0.60 s, bounce 0.6",
    ];
    internal static readonly ColorF[] LaneColors =
    [
        ColorF.FromRgb(0x4F8CFF),
        ColorF.FromRgb(0x2BB894),
        ColorF.FromRgb(0xF2A516),
        ColorF.FromRgb(0x9B6BFF),
        ColorF.FromRgb(0xF2506A),
    ];
    private static readonly string[] TransitionNames = ["Morph", "Fade", "Slide", "Push", "Zoom"];
    private static readonly string[] SlideTitles = ["A card", "A wide panel", "A circle"];
    private static readonly string[] SlideTexts =
        ["Small and to the left.", "Larger, with more room to say something.", "Round."];
    private static readonly RectF[] SlideRects =
        [new(24, 40, 250, 130), new(170, 16, 420, 178), new(470, 30, 150, 150)];
    // The third slide is the circle.
    private const int CircleSlide = 2;
    private static readonly string[] ClusterNames = ["Share", "Copy", "Delete"];
    private static readonly VectorPath[] ClusterIcons = [Look.Open, Look.Copy, Look.Trash];
    private static readonly string[] MoveNames = ["Default", ".Snap()", ".Animate(Bouncy)"];

    private readonly GalleryApp _app = app;
    private readonly bool[] _laneUp = new bool[5];
    private readonly SliderState _springDuration = new(0.1f, 1.5f, 0.6f, step: 0.05f);
    private readonly SliderState _springBounce = new(-0.8f, 0.8f, 0.4f, step: 0.05f);
    private bool _ballRight;
    private int _save; // 0 the button, 1 saving, 2 saved
    private const int Saving = 1;
    private const int Saved = 2;
    private double _saveDue = double.PositiveInfinity;
    private bool _panel;
    private int _transition;
    private int _slide;
    private bool _forward = true;
    private readonly SliderState _apart = new(0, 200, 20, step: 1);
    private readonly SliderState _blend = new(4, 60, 24, step: 1);
    private bool _cluster;
    private int _clusterPicked = -1;
    private bool _glassShift;
    private bool _moved;

    // When the save button next changes by itself, for the shell's timer.
    public double SaveDue => _saveDue;

    public void Render(Ui<Command> ui)
    {
        Header(
            ui,
            "COMPONENTS",
            "Motion",
            "Springs move everything: size, place, corners, colour and opacity. They run on the render thread, so " +
            "motion stays smooth while the app works, and a spring caught mid-flight turns without a jolt.");

        Springs(ui);
        Morphs(ui);
        Transitions(ui);
        Liquid(ui);
        Glass(ui);
        LessMotion(ui);
    }

    private void Springs(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            2,
            "Springs",
            "A spring is a duration and a bounce. Press a pill to send it to the other end, again before it lands " +
            "to turn it mid-flight. Each lane has its own spring."))
        {
            using (ui.Row(key: 1, gap: 16).WrapItems(balance: true))
            {
                for (int i = 0; i < LaneSprings.Length; i++)
                    Lane(ui, i);
            }
            ui.Button(SendAllPillsCommand, "Send them all", key: 2, alignSelf: Align.Start);
            using (ui.Row(key: 3, gap: 32, wrapItems: true, alignItems: Align.Center, padding: new Edges(12, 0, 0, 0)))
            {
                var spec = new SpringSpec(_springDuration.Value, _springBounce.Value);
                using (ui.Column(key: 1, gap: 12))
                {
                    ui.Text("Your own spring", key: 1, bold: true);
                    // The ball, 48 px, 8 px in from either end of the 420 px track.
                    float ballX = _ballRight ? 420 - 56 : 8;
                    using (ui.Column(key: 2, width: 420, height: 64, radius: 32, fill: theme.Hover))
                    {
                        ui.Box(
                            key: 1,
                            role: Role.Decoration,
                            size: 48,
                            radius: 24,
                            absolute: (ballX, 8))
                            .LinearGradient(theme.Accent, Look.Partner(_app.Accent), 135)
                            .Animate(spec);
                    }
                    ui.Button(SendBallCommand, "Send it", ButtonKind.Primary, key: 3, alignSelf: Align.Start);
                }
                using (ui.Column(key: 2, gap: 10))
                {
                    SpringSlider(ui, 1, "Duration", _springDuration);
                    SpringSlider(ui, 2, "Bounce", _springBounce);
                    ui.Text(
                        $"new SpringSpec({_springDuration.Value:0.00}, {_springBounce.Value:0.00}): " +
                        $"stiffness {spec.Stiffness:0}, damping {spec.Damping:0.0}.",
                        key: 3,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }
        }
    }

    private void Morphs(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            3,
            "Morphs",
            "Give two elements the same Morph key and let one replace the other: the new one starts where the old " +
            "one was, with its size, corners and colour, and springs to its own. Their contents cross-fade."))
        using (ui.Row(key: 1, gap: 48, wrapItems: true))
        {
            using (ui.Column(key: 1, gap: 14, width: 260))
            {
                using (ui.Row(key: 1, height: 48, alignItems: Align.Center))
                    SaveButton(ui);
                ui.Text(
                    "A button becomes its own spinner while it works, then a check. It goes back by itself.",
                    key: 2,
                    wrap: true,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
            using (ui.Column(key: 2, gap: 14))
            using (ui.Column(key: 1, width: 380, height: 170))
            {
                if (!_panel)
                {
                    ui.Text(
                        "A round button opens into a panel and closes back into it.",
                        key: 3,
                        width: 260,
                        wrap: true,
                        fontSize: Look.Small,
                        textColor: theme.MutedText,
                        absolute: (0, 72));
                    using (ui.Column(
                        key: 1,
                        role: Role.Button,
                        label: "Open the note",
                        tooltip: "Open the note",
                        size: 56,
                        center: true,
                        radius: 28,
                        fill: theme.Accent,
                        onClick: TogglePanelCommand,
                        absolute: (0, 0),
                        shadow: new BoxShadow(0, 6, 16, theme.Accent.WithAlpha(0.35f)),
                        morph: 7002))
                        ui.Icon(Look.Plus, key: 1, size: 24, textColor: theme.OnAccent);
                }
                else
                {
                    ColorF shadow = new(0, 0, 0, theme.IsDark ? 0.45f : 0.14f);
                    using (ui.Column(
                        key: 2,
                        width: 380,
                        height: 170,
                        padding: 20,
                        gap: 10,
                        radius: 24,
                        fill: theme.RaisedSurface,
                        border: (1, theme.Border),
                        clip: true,
                        absolute: (0, 0),
                        shadow: new BoxShadow(0, 12, 32, shadow),
                        morph: 7002))
                    {
                        using (ui.Row(key: 1, alignItems: Align.Center))
                        {
                            ui.Text("A quick note", key: 1, grow: true, fontSize: Look.Lead, bold: true);
                            ui.Button(TogglePanelCommand, "Close", key: 2);
                        }
                        ui.Text(
                            "The round button opened into this panel. Close it and the panel shrinks back into " +
                            "the button, its text fading as it goes.",
                            key: 2,
                            fontSize: Look.Small,
                            textColor: theme.MutedText,
                            wrap: true,
                            lineHeight: 1.4f);
                    }
                }
            }
        }
    }

    // The button, the spinner and the check share a Morph key, so each grows out of the last.
    private void SaveButton(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        if (_save == Saving)
        {
            using (ui.Column(key: 2, size: 44, center: true, radius: 22, fill: theme.Accent, morph: 7001))
                ui.Spinner(key: 1, label: "Saving", textColor: theme.OnAccent);
        }
        else if (_save == Saved)
        {
            using (ui.Row(
                key: 3,
                role: Role.Button,
                label: "Saved",
                height: 44,
                padding: (18, 0),
                gap: 8,
                alignItems: Align.Center,
                radius: 22,
                fill: theme.Success,
                onClick: ResetSaveCommand,
                morph: 7001))
            {
                ui.Icon(Look.Check, key: 1, size: 18, textColor: new ColorF(1, 1, 1));
                ui.Text("Saved", key: 2, bold: true, textColor: new ColorF(1, 1, 1));
            }
        }
        else
        {
            ui.Button(SaveCommand, "Save changes", ButtonKind.Primary, key: 1, morph: 7001);
        }
    }

    private void Transitions(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            4,
            "Transitions",
            "When the replacing element has a Transition, the change can fade, slide, push or zoom instead of " +
            "morphing. The gallery's pages change this way."))
        {
            using (ui.Row(key: 1, gap: 16, wrapItems: true, alignItems: Align.Center))
            {
                using (ui.Segmented(key: 1, label: "Transition"))
                {
                    for (int i = 0; i < TransitionNames.Length; i++)
                        ui.Segment(_transition == i, PickTransitionCommand(i), TransitionNames[i], key: i + 1);
                }
                ui.Button(PreviousSlideCommand, "Previous", key: 2);
                ui.Button(NextSlideCommand, "Next", ButtonKind.Primary, key: 3);
            }
            using (ui.Column(key: 2, width: 644, height: 210, radius: 18, fill: theme.Hover, clip: true))
            {
                RectF rect = SlideRects[_slide];
                bool circle = _slide == CircleSlide;
                // Each slide a gradient between two of the lane colours, deep enough for white text.
                ColorF from = LaneColors[_slide * 2 % LaneColors.Length].ReadableOn(ColorF.White, 5.5f);
                ColorF to = LaneColors[((_slide * 2) + 3) % LaneColors.Length].ReadableOn(ColorF.White, 5.5f);
                using (ui.Column(
                    key: 10 + _slide,
                    width: rect.Width,
                    height: rect.Height,
                    padding: 20,
                    gap: 6,
                    justify: circle ? Justify.Center : Justify.End,
                    alignItems: circle ? Align.Center : Align.Start,
                    radius: circle ? 75 : 20,
                    absolute: (rect.X, rect.Y)).LinearGradient(from, to, 135).Morph(7003).Transition(SlideTransition()))
                {
                    ui.Text(
                        SlideTitles[_slide],
                        key: 1,
                        fontSize: Look.Lead,
                        bold: true,
                        textColor: new ColorF(1, 1, 1));
                    if (!circle)
                    {
                        ui.Text(
                            SlideTexts[_slide],
                            key: 2,
                            wrap: true,
                            fontSize: Look.Small,
                            textColor: new ColorF(1, 1, 1, 0.92f));
                    }
                }
            }
        }
    }

    private void Liquid(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            5,
            "Liquid",
            "Shapes in a Liquid group are drawn as one. Near each other they grow a neck and run together; pulled " +
            "apart they break into drops. The blend is how far apart they start to join."))
        using (ui.Row(key: 1, gap: 40, wrapItems: true))
        {
            using (ui.Column(key: 1, gap: 14))
            {
                using (ui.Column(key: 1, width: 440, height: 180, radius: 18, fill: theme.Hover, clip: true))
                using (ui.Column(key: 1, width: 440, height: 180, absolute: (0, 0)).Liquid(_blend.Value))
                {
                    // A big drop and a small one, the small one's centre "Apart" px past the big one's edge.
                    float smallX = 160 + _apart.Value - 35;
                    ui.Box(
                        key: 1,
                        role: Role.Decoration,
                        size: 120,
                        radius: 60,
                        fill: theme.Accent,
                        absolute: (40, 30));
                    ui.Box(
                        key: 2,
                        role: Role.Decoration,
                        size: 70,
                        radius: 35,
                        fill: theme.Accent,
                        absolute: (smallX, 55));
                }
                SpringSlider(ui, 2, "Apart", _apart);
                SpringSlider(ui, 3, "Blend", _blend);
            }
            using (ui.Column(key: 2, gap: 14))
            {
                using (ui.Column(key: 1, width: 260, height: 220).Liquid(28))
                    ActionCluster(ui);
                if (_clusterPicked < 0)
                {
                    ui.Text(
                        "Press + and the actions run out of it.",
                        key: 2,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
                else
                {
                    ui.Text(
                        $"You picked {ClusterNames[_clusterPicked]}.",
                        key: 2,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }
        }
    }

    // Three actions that run out of a + in one liquid drop, and back into it.
    private void ActionCluster(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        // The +'s centre in the 260 by 220 box, and how far out the actions go.
        const float CentreX = 196;
        const float CentreY = 156;
        const float Reach = 100;
        for (int i = 0; i < 3; i++)
        {
            double angle = Math.PI * (0.5 + (0.25 * i)); // up, up and left, left
            float reach = _cluster ? Reach : 0;
            // An action is 48 px, so its corner is 24 px up and to the left of its centre.
            float x = CentreX - 24 + (reach * (float)Math.Cos(angle));
            float y = CentreY - 24 - (reach * (float)Math.Sin(angle));
            // Closed, the actions sit under the + as part of its drop, out of reach of clicks and Tab.
            using (Element<Command> action = ui.Column(
                key: i + 1,
                size: 48,
                center: true,
                radius: 24,
                fill: theme.Accent,
                animate: new SpringSpec(0.5 + (0.08 * i), 0.2),
                absolute: (x, y)))
            {
                if (_cluster)
                {
                    action.OnClick(PickActionCommand(i))
                        .Role(Role.Button).Label(ClusterNames[i]).Tooltip(ClusterNames[i]);
                }
                else
                {
                    action.Role(Role.Decoration);
                }
                float iconOpacity = _cluster ? 1 : 0;
                float iconScale = _cluster ? 1 : 0.4f;
                ui.Icon(
                    ClusterIcons[i],
                    key: 1,
                    size: 20,
                    textColor: theme.OnAccent,
                    opacity: iconOpacity,
                    animate: theme.Spring).Scale(iconScale);
            }
        }
        string name = _cluster ? "Close the actions" : "More actions";
        using (ui.Column(
            key: 4,
            role: Role.Button,
            label: name,
            size: 64,
            center: true,
            radius: 32,
            fill: theme.Accent,
            onClick: ToggleClusterCommand,
            absolute: (CentreX - 32, CentreY - 32)))
            ui.Icon(
                Look.Plus,
                key: 1,
                size: 26,
                textColor: theme.OnAccent,
                animate: theme.Spring).Rotate(_cluster ? 45 : 0);
    }

    private void Glass(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            6,
            "Glass",
            "Glass shows what is behind it, blurred and bent at its edge. It follows what moves under it; over " +
            "still content it costs nothing more. The Glass page has much more."))
        {
            using (ui.Column(key: 1, width: 644, height: 200, radius: 18, fill: theme.Hover, clip: true))
            {
                for (int i = 0; i < LaneColors.Length; i++)
                {
                    // A row of shapes 110 px apart, zigzagging, that runs left to right or back again.
                    float x = _glassShift ? 520 - (i * 110) : 30 + (i * 110);
                    float y = i % 2 == 0 ? 30 : 100;
                    ui.Box(
                        key: i + 1,
                        role: Role.Decoration,
                        size: 84,
                        radius: i == 2 ? 20 : 42,
                        fill: LaneColors[i],
                        animate: LaneSprings[i],
                        absolute: (x, y));
                }
                using (ui.Column(
                    key: 10,
                    width: 320,
                    height: 108,
                    padding: 20,
                    gap: 6,
                    justify: Justify.Center,
                    radius: 26,
                    absolute: (162, 46)).Glass())
                {
                    ui.Text("Glass", key: 1, fontSize: Look.Lead, bold: true);
                    ui.Text(
                        "Its tint, blur and lens come from the theme.",
                        key: 2,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }
            ui.Button(MoveShapesCommand, "Move the shapes", key: 2, alignSelf: Align.Start);
        }
    }

    private void LessMotion(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            7,
            "Less motion",
            "Reduce motion snaps every change to its end, for people who find motion hard; it changes the whole " +
            "gallery. Motion Off moves only what asks for it with Animate. Snap places one element at once."))
        {
            using (ui.Row(key: 1, gap: 28, wrapItems: true, alignItems: Align.Center))
            {
                ui.Switch(_app.ReducedMotion, ToggleReducedMotionCommand, "Reduce motion", key: 1);
                using (ui.Segmented(key: 2, label: "Motion"))
                {
                    ui.Segment(_app.Motion == MotionMode.Full, PickMotionCommand(MotionMode.Full), "Full", key: 1);
                    ui.Segment(_app.Motion == MotionMode.Off, PickMotionCommand(MotionMode.Off), "Off", key: 2);
                }
                ui.Button(MoveChipsCommand, "Move them", ButtonKind.Primary, key: 3);
            }
            using (ui.Column(key: 2, gap: 10))
            {
                for (int i = 0; i < MoveNames.Length; i++)
                {
                    using (ui.Row(key: i + 1, gap: 16, alignItems: Align.Center))
                    {
                        ui.Text(MoveNames[i], key: 1, width: 130, fontSize: Look.Small);
                        using (ui.Column(key: 2, width: 420, height: 40, radius: 20, fill: theme.Hover))
                        {
                            // A 100 px chip, 4 px in from either end of the 420 px track.
                            float chipX = _moved ? 420 - 104 : 4;
                            Element<Command> chip = ui.Box(
                                key: 1,
                                role: Role.Decoration,
                                width: 100,
                                height: 32,
                                radius: 16,
                                fill: LaneColors[i],
                                absolute: (chipX, 4));
                            // The first moves by default, the second snaps, the third has its own spring.
                            if (i == 1)
                                chip.Snap();
                            else if (i == 2)
                                chip.Animate(SpringSpec.Bouncy);
                        }
                    }
                }
            }
            ui.Text(LessMotionNote(), key: 3, wrap: true, fontSize: Look.Small, textColor: theme.MutedText);
        }
    }

    private void Lane(Ui<Command> ui, int lane)
    {
        Theme theme = ui.Theme;
        using (ui.Column(key: lane + 1, width: 150, gap: 6))
        {
            // The pill, 64 px, 10 px in from the top or the bottom of its 200 px lane.
            float pillY = _laneUp[lane] ? 10 : 200 - 74;
            using (ui.Column(key: 1, width: 150, height: 200, radius: 20, fill: theme.Hover))
            using (ui.Column(
                key: 1,
                role: Role.Button,
                label: LaneNames[lane],
                width: 130,
                height: 64,
                radius: 16,
                fill: LaneColors[lane],
                hoverFill: LaneColors[lane].WithAlpha(0.8f),
                animate: LaneSprings[lane],
                onClick: SendPillCommand(lane),
                absolute: (10, pillY)))
            {
            }
            ui.Text(LaneNames[lane], key: 2, fontSize: Look.Small, bold: true);
            ui.Text(LaneNotes[lane], key: 3, fontSize: Look.Caption, textColor: theme.MutedText);
        }
    }

    private static void SpringSlider(Ui<Command> ui, int key, string label, SliderState state)
    {
        using (ui.Row(key: key, gap: 12, alignItems: Align.Center))
        {
            ui.Text(label, key: 1, fontSize: Look.Small, width: 64);
            ui.Slider(state, key: 2, width: 240, label: label);
        }
    }

    private Transition SlideTransition()
    {
        TransitionEdge from = _forward ? TransitionEdge.Right : TransitionEdge.Left;
        return _transition switch
        {
            1 => Transition.Fade(),
            2 => Transition.Slide(from),
            3 => Transition.Push(from),
            4 => Transition.Zoom(_forward),
            _ => Transition.Morph,
        };
    }

    private string LessMotionNote() => (_app.ReducedMotion, _app.Motion) switch
    {
        (true, _) => "Reduce motion is on: all three snap, Animate or not.",
        (false, MotionMode.Off) => "Motion is Off: only the one with Animate moves; the others snap.",
        _ => "Motion is Full: the default springs, Snap jumps, and Animate picks its own spring.",
    };

    public void Tick(double now)
    {
        if (now < _saveDue)
            return;
        if (_save == Saving)
        {
            _save = Saved;
            _saveDue = now + 2.5;
        }
        else
        {
            _save = 0;
            _saveDue = double.PositiveInfinity;
        }
    }

    [Command]
    private void SendPill(int lane) => _laneUp[lane] = !_laneUp[lane];

    [Command]
    private void SendAllPills()
    {
        bool up = !_laneUp[0];
        for (int i = 0; i < _laneUp.Length; i++)
            _laneUp[i] = up;
    }

    [Command]
    private void SendBall() => _ballRight = !_ballRight;

    [Command]
    private void Save(UiContext ui)
    {
        _save = Saving;
        _saveDue = ui.Now + 1.4;
    }

    [Command]
    private void ResetSave()
    {
        _save = 0;
        _saveDue = double.PositiveInfinity;
    }

    [Command]
    private void TogglePanel() => _panel = !_panel;

    [Command]
    private void PickTransition(int transition) => _transition = transition;

    [Command]
    private void NextSlide()
    {
        _forward = true;
        _slide = (_slide + 1) % SlideTitles.Length;
    }

    [Command]
    private void PreviousSlide()
    {
        _forward = false;
        _slide = (_slide + SlideTitles.Length - 1) % SlideTitles.Length;
    }

    [Command]
    private void ToggleCluster() => _cluster = !_cluster;

    [Command]
    private void PickAction(int action)
    {
        _clusterPicked = action;
        _cluster = false;
    }

    [Command]
    private void MoveShapes() => _glassShift = !_glassShift;

    [Command]
    private void ToggleReducedMotion() => _app.ReducedMotion = !_app.ReducedMotion;

    [Command]
    private void PickMotion(MotionMode mode) => _app.Motion = mode;

    [Command]
    private void MoveChips() => _moved = !_moved;
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private MotionPage? _motionPage;

    // Drag and drop's notices take their colours from the lanes.
    internal static ColorF[] LaneColors => MotionPage.LaneColors;

    // Named as the field it was, which the shell's timer in Dialogs.cs reads.
#pragma warning disable IDE1006
    private double _saveDue => _motionPage?.SaveDue ?? double.PositiveInfinity;
#pragma warning restore IDE1006

    private void ShowMotion(Ui<Command> ui) => (_motionPage ??= new(this)).Render(ui);

    private void MotionTick(double now) => _motionPage?.Tick(now);

    private static void UpdateMotion(UiContext ctx, Msg msg)
    {
    }
}
