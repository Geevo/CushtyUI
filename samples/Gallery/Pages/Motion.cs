// Motion: springs, morphs, transitions, liquid, glass, and reduced motion. Everything here moves on the render
// thread; the app only says where things go.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.UI;

public sealed partial class MotionPage(GalleryApp app) : GalleryView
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
    private static readonly ColorF[] LaneColors =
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

    protected override void Render()
    {
        Header(
            "COMPONENTS",
            "Motion",
            "Springs move everything: size, place, corners, colour and opacity. They run on the render thread, so " +
            "motion stays smooth while the app works, and a spring caught mid-flight turns without a jolt.");

        Springs();
        Morphs();
        Transitions();
        Liquid();
        Glass();
        LessMotion();
    }

    private void Springs()
    {
        using (Card(
            2,
            "Springs",
            "A spring is a duration and a bounce. Press a pill to send it to the other end, again before it lands " +
            "to turn it mid-flight. Each lane has its own spring."))
        {
            using (Row().Gap(16).WrapItems(balance: true))
            {
                for (int i = 0; i < LaneSprings.Length; i++)
                {
                    Lane(i);
                }
            }

            Button(SendAllPillsCommand, "Send them all").SelfStart();
            using (Row().Pad(12, 0, 0, 0).Gap(32).ItemsCenter().WrapItems())
            {
                var spec = new SpringSpec(_springDuration.Value, _springBounce.Value);
                using (Column().Gap(12))
                {
                    Text("Your own spring").Bold();
                    // The ball, 48 px, 8 px in from either end of the 420 px track.
                    float ballX = _ballRight ? 420 - 56 : 8;
                    using (Column().Width(420).Height(64).Fill(Colors.Hover).Radius(32))
                    {
                        Box(role: Role.Decoration).Size(48).Absolute(ballX, 8).Radius(24)
                            .LinearGradient(Colors.Accent, Look.Partner(_app.Accent), 135)
                            .Animate(spec);
                    }

                    Button(SendBallCommand, "Send it", ButtonKind.Primary).SelfStart();
                }

                using (Column().Gap(10))
                {
                    SpringSlider(1, "Duration", _springDuration);
                    SpringSlider(2, "Bounce", _springBounce);
                    Text(
                        $"new SpringSpec({_springDuration.Value:0.00}, {_springBounce.Value:0.00}): "
                            + $"stiffness {spec.Stiffness:0}, damping {spec.Damping:0.0}.")
                        .FontSize(Look.Small).TextColor(Colors.MutedText);
                }
            }
        }
    }

    private void Morphs()
    {
        using (Card(
            3,
            "Morphs",
            "Give two elements the same Morph key and let one replace the other: the new one starts where the old " +
            "one was, with its size, corners and colour, and springs to its own. Their contents cross-fade."))
        using (Row().Gap(48).WrapItems())
        {
            using (Column().Width(260).Gap(14))
            {
                using (Row().Height(48).ItemsCenter())
                {
                    SaveButton();
                }

                Text(
                    "A button becomes its own spinner while it works, then a check. It goes back by itself.")
                    .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap();
            }

            using (Column().Gap(14))
            using (Column().Width(380).Height(170))
            {
                if (!_panel)
                {
                    Text("A round button opens into a panel and closes back into it.")
                        .Width(260).Absolute(0, 72)
                        .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap();
                    using (Column(role: Role.Button, label: "Open the note")
                        .Size(56).Center().Absolute(0, 0)
                        .Fill(Colors.Accent).Radius(28).Shadow(new BoxShadow(0, 6, 16, Colors.Accent.WithAlpha(0.35f)))
                        .Morph(7002)
                        .Tooltip("Open the note").OnClick(TogglePanelCommand))
                    {
                        Icon(Look.Plus).Size(24).TextColor(Colors.OnAccent);
                    }
                }
                else
                {
                    ColorF shadow = new(0, 0, 0, Colors.IsDark ? 0.45f : 0.14f);
                    using (Column()
                        .Width(380).Height(170).Pad(20).Gap(10).Absolute(0, 0)
                        .Fill(Colors.RaisedSurface).Radius(24).Border(1, Colors.Border)
                        .Shadow(new BoxShadow(0, 12, 32, shadow)).Clip().Morph(7002))
                    {
                        using (Row().ItemsCenter())
                        {
                            Text("A quick note").Grow().FontSize(Look.Lead).Bold();
                            Button(TogglePanelCommand, "Close");
                        }

                        Text(
                            "The round button opened into this panel. Close it and the panel shrinks back into "
                                + "the button, its text fading as it goes.")
                            .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap().LineHeight(1.4f);
                    }
                }
            }
        }
    }

    // The button, the spinner and the check share a Morph key, so each grows out of the last.
    private void SaveButton()
    {
        if (_save == Saving)
        {
            using (Column().Size(44).Center().Fill(Colors.Accent).Radius(22).Morph(7001))
            {
                Spinner(label: "Saving").TextColor(Colors.OnAccent);
            }
        }
        else if (_save == Saved)
        {
            using (Row(role: Role.Button, label: "Saved")
                .Height(44).Pad(18, 0).Gap(8).ItemsCenter()
                .Fill(Colors.Success).Radius(22).Morph(7001)
                .OnClick(ResetSaveCommand))
            {
                Icon(Look.Check).Size(18).TextColor(new ColorF(1, 1, 1));
                Text("Saved").Bold().TextColor(new ColorF(1, 1, 1));
            }
        }
        else
        {
            Button(SaveCommand, "Save changes", ButtonKind.Primary).Morph(7001);
        }
    }

    private void Transitions()
    {
        using (Card(
            4,
            "Transitions",
            "When the replacing element has a Transition, the change can fade, slide, push or zoom instead of " +
            "morphing. The gallery's pages change this way."))
        {
            using (Row().Gap(16).ItemsCenter().WrapItems())
            {
                using (Segmented(label: "Transition"))
                {
                    for (int i = 0; i < TransitionNames.Length; i++)
                    {
                        Segment(_transition == i, PickTransitionCommand(i), TransitionNames[i], id: i + 1);
                    }
                }

                Button(PreviousSlideCommand, "Previous");
                Button(NextSlideCommand, "Next", ButtonKind.Primary);
            }

            using (Column().Width(644).Height(210).Fill(Colors.Hover).Radius(18).Clip())
            {
                RectF rect = SlideRects[_slide];
                bool circle = _slide == CircleSlide;
                // Each slide a gradient between two of the lane colours, deep enough for white text.
                ColorF from = LaneColors[_slide * 2 % LaneColors.Length].ReadableOn(ColorF.White, 5.5f);
                ColorF to = LaneColors[((_slide * 2) + 3) % LaneColors.Length].ReadableOn(ColorF.White, 5.5f);
                using (Column(id: 10 + _slide)
                    .Width(rect.Width).Height(rect.Height).Pad(20).Gap(6)
                    .AlignItems(circle ? Align.Center : Align.Start).Justify(circle ? Justify.Center : Justify.End)
                    .Absolute(rect.X, rect.Y)
                    .Radius(circle ? 75 : 20).LinearGradient(from, to, 135).Morph(7003).Transition(SlideTransition()))
                {
                    Text(SlideTitles[_slide]).FontSize(Look.Lead).Bold().TextColor(new ColorF(1, 1, 1));
                    if (!circle)
                    {
                        Text(SlideTexts[_slide])
                            .FontSize(Look.Small).TextColor(new ColorF(1, 1, 1, 0.92f)).Wrap();
                    }
                }
            }
        }
    }

    private void Liquid()
    {
        using (Card(
            5,
            "Liquid",
            "Shapes in a Liquid group are drawn as one. Near each other they grow a neck and run together; pulled " +
            "apart they break into drops. The blend is how far apart they start to join."))
        using (Row().Gap(40).WrapItems())
        {
            using (Column().Gap(14))
            {
                using (Column().Width(440).Height(180).Fill(Colors.Hover).Radius(18).Clip())
                using (Column().Width(440).Height(180).Absolute(0, 0).Liquid(_blend.Value))
                {
                    // A big drop and a small one, the small one's centre "Apart" px past the big one's edge.
                    float smallX = 160 + _apart.Value - 35;
                    Box(role: Role.Decoration).Size(120).Absolute(40, 30).Fill(Colors.Accent).Radius(60);
                    Box(role: Role.Decoration).Size(70).Absolute(smallX, 55).Fill(Colors.Accent).Radius(35);
                }

                SpringSlider(2, "Apart", _apart);
                SpringSlider(3, "Blend", _blend);
            }

            using (Column().Gap(14))
            {
                using (Column().Width(260).Height(220).Liquid(28))
                {
                    ActionCluster();
                }

                if (_clusterPicked < 0)
                {
                    Text("Press + and the actions run out of it.")
                        .FontSize(Look.Small).TextColor(Colors.MutedText);
                }
                else
                {
                    Text($"You picked {ClusterNames[_clusterPicked]}.")
                        .FontSize(Look.Small).TextColor(Colors.MutedText);
                }
            }
        }
    }

    // Three actions that run out of a + in one liquid drop, and back into it.
    private void ActionCluster()
    {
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
            using (Element<Command> action = Column(id: i + 1)
                .Size(48).Center().Absolute(x, y)
                .Fill(Colors.Accent).Radius(24).Animate(new SpringSpec(0.5 + (0.08 * i), 0.2)))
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
                Icon(ClusterIcons[i])
                    .Size(20)
                    .Opacity(iconOpacity).Animate(Colors.Spring).TextColor(Colors.OnAccent).Scale(iconScale);
            }
        }

        string name = _cluster ? "Close the actions" : "More actions";
        using (Column(role: Role.Button, label: name)
            .Size(64).Center().Absolute(CentreX - 32, CentreY - 32)
            .Fill(Colors.Accent).Radius(32)
            .OnClick(ToggleClusterCommand))
        {
            Icon(Look.Plus)
                .Size(26)
                .Animate(Colors.Spring).TextColor(Colors.OnAccent).Rotate(_cluster ? 45 : 0);
        }
    }

    private void Glass()
    {
        using (Card(
            6,
            "Glass",
            "Glass shows what is behind it, blurred and bent at its edge. It follows what moves under it; over " +
            "still content it costs nothing more. The Glass page has much more."))
        {
            using (Column().Width(644).Height(200).Fill(Colors.Hover).Radius(18).Clip())
            {
                for (int i = 0; i < LaneColors.Length; i++)
                {
                    // A row of shapes 110 px apart, zigzagging, that runs left to right or back again.
                    float x = _glassShift ? 520 - (i * 110) : 30 + (i * 110);
                    float y = i % 2 == 0 ? 30 : 100;
                    Box(id: i + 1, role: Role.Decoration)
                        .Size(84).Absolute(x, y)
                        .Fill(LaneColors[i]).Radius(i == 2 ? 20 : 42).Animate(LaneSprings[i]);
                }

                using (Column()
                    .Width(320).Height(108).Pad(20).Gap(6).Justify(Justify.Center).Absolute(162, 46)
                    .Radius(26).Glass())
                {
                    Text("Glass").FontSize(Look.Lead).Bold();
                    Text("Its tint, blur and lens come from the theme.")
                        .FontSize(Look.Small).TextColor(Colors.MutedText);
                }
            }

            Button(MoveShapesCommand, "Move the shapes").SelfStart();
        }
    }

    private void LessMotion()
    {
        using (Card(
            7,
            "Less motion",
            "Reduce motion snaps every change to its end, for people who find motion hard; it changes the whole " +
            "gallery. Motion Off moves only what asks for it with Animate. Snap places one element at once."))
        {
            using (Row().Gap(28).ItemsCenter().WrapItems())
            {
                Switch(_app.ReducedMotion, ToggleReducedMotionCommand, "Reduce motion");
                using (Segmented(label: "Motion"))
                {
                    Segment(_app.Motion == MotionMode.Full, PickMotionCommand(MotionMode.Full), "Full");
                    Segment(_app.Motion == MotionMode.Off, PickMotionCommand(MotionMode.Off), "Off");
                }

                Button(MoveChipsCommand, "Move them", ButtonKind.Primary);
            }

            using (Column().Gap(10))
            {
                for (int i = 0; i < MoveNames.Length; i++)
                {
                    using (Row(id: i + 1).Gap(16).ItemsCenter())
                    {
                        Text(MoveNames[i]).Width(130).FontSize(Look.Small);
                        using (Column().Width(420).Height(40).Fill(Colors.Hover).Radius(20))
                        {
                            // A 100 px chip, 4 px in from either end of the 420 px track.
                            float chipX = _moved ? 420 - 104 : 4;
                            Element<Command> chip = Box(role: Role.Decoration)
                                .Width(100).Height(32).Absolute(chipX, 4)
                                .Fill(LaneColors[i]).Radius(16);
                            // The first moves by default, the second snaps, the third has its own spring.
                            if (i == 1)
                            {
                                chip.Snap();
                            }
                            else if (i == 2)
                            {
                                chip.Animate(SpringSpec.Bouncy);
                            }
                        }
                    }
                }
            }

            Text(LessMotionNote()).FontSize(Look.Small).TextColor(Colors.MutedText).Wrap();
        }
    }

    private void Lane(int lane)
    {
        using (Column(id: lane + 1).Width(150).Gap(6))
        {
            // The pill, 64 px, 10 px in from the top or the bottom of its 200 px lane.
            float pillY = _laneUp[lane] ? 10 : 200 - 74;
            using (Column().Width(150).Height(200).Fill(Colors.Hover).Radius(20))
            using (Column(role: Role.Button, label: LaneNames[lane])
                .Width(130).Height(64).Absolute(10, pillY)
                .Fill(LaneColors[lane]).HoverFill(LaneColors[lane].WithAlpha(0.8f)).Radius(16)
                .Animate(LaneSprings[lane])
                .OnClick(SendPillCommand(lane)))
            {
            }

            Text(LaneNames[lane]).FontSize(Look.Small).Bold();
            Text(LaneNotes[lane]).FontSize(Look.Caption).TextColor(Colors.MutedText);
        }
    }

    private void SpringSlider(int key, string label, SliderState state)
    {
        using (Row(id: key).Gap(12).ItemsCenter())
        {
            Text(label).Width(64).FontSize(Look.Small);
            Slider(state, label: label).Width(240);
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
        {
            return;
        }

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
        {
            _laneUp[i] = up;
        }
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
