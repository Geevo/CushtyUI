// Motion: springs, morphs, transitions, liquid, glass, and reduced motion. Everything here moves on the render
// thread; the app only says where things go.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.UI;

public sealed partial class GalleryApp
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

    private void MotionPage(Ui<Command> ui)
    {
        Header(
            ui,
            "COMPONENTS",
            "Motion",
            "Springs move everything: size, place, corners, colour and opacity. They run on the render thread, so " +
            "motion stays smooth while the app works, and a spring caught mid-flight turns without a jolt.");

        MotionSprings(ui);
        MotionMorphs(ui);
        MotionTransitions(ui);
        MotionLiquid(ui);
        MotionGlass(ui);
        MotionLess(ui);
    }

    private void MotionSprings(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            2,
            "Springs",
            "A spring is a duration and a bounce. Press a pill to send it to the other end, again before it lands " +
            "to turn it mid-flight. Each lane has its own spring."))
        {
            using (ui.Row().Key(1).Gap(16).WrapItems(balance: true).Begin())
            {
                for (int i = 0; i < LaneSprings.Length; i++)
                    Lane(ui, i);
            }
            ui.Button(new Msg(Act.MotionAllPills), "Send them all").Key(2).AlignSelf(Align.Start);
            using (ui.Row().Key(3).Gap(32).WrapItems().AlignItems(Align.Center).Padding(new Edges(12, 0, 0, 0)).Begin())
            {
                var spec = new SpringSpec(_springDuration.Value, _springBounce.Value);
                using (ui.Column().Key(1).Gap(12).Begin())
                {
                    ui.Text("Your own spring").Key(1).Bold();
                    // The ball, 48 px, 8 px in from either end of the 420 px track.
                    float ballX = _ballRight ? 420 - 56 : 8;
                    using (ui.Box().Key(2).Size(420, 64).Radius(32).Fill(theme.Hover).Begin())
                    {
                        ui.Box().Key(1).Role(Role.Decoration)
                            .Absolute(ballX, 8).Size(48, 48)
                            .Radius(24).LinearGradient(theme.Accent, Look.Partner(_accent), 135)
                            .Animate(spec);
                    }
                    ui.Button(new Msg(Act.MotionSend), "Send it", ButtonKind.Primary).Key(3).AlignSelf(Align.Start);
                }
                using (ui.Column().Key(2).Gap(10).Begin())
                {
                    SpringSlider(ui, 1, "Duration", _springDuration);
                    SpringSlider(ui, 2, "Bounce", _springBounce);
                    ui.Text($"new SpringSpec({_springDuration.Value:0.00}, {_springBounce.Value:0.00}): " +
                            $"stiffness {spec.Stiffness:0}, damping {spec.Damping:0.0}.").Key(3)
                        .FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
        }
    }

    private void MotionMorphs(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            3,
            "Morphs",
            "Give two elements the same Morph key and let one replace the other: the new one starts where the old " +
            "one was, with its size, corners and colour, and springs to its own. Their contents cross-fade."))
        using (ui.Row().Key(1).Gap(48).WrapItems().Begin())
        {
            using (ui.Column().Key(1).Gap(14).Width(260).Begin())
            {
                using (ui.Row().Key(1).Height(48).AlignItems(Align.Center).Begin())
                    SaveButton(ui);
                ui.Text("A button becomes its own spinner while it works, then a check. It goes back by itself.").Key(2)
                    .Wrap()
                    .FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            using (ui.Box().Key(1).Size(380, 170).Begin())
            {
                if (!_panel)
                {
                    ui.Text("A round button opens into a panel and closes back into it.").Key(3)
                        .Absolute(0, 72).Width(260).Wrap()
                        .FontSize(Look.Small).TextColor(theme.MutedText);
                    using (ui.Box().Key(1).Role(Role.Button).Label("Open the note").Tooltip("Open the note")
                        .Absolute(0, 0).Size(56, 56).Center()
                        .Radius(28).Fill(theme.Accent).Shadow(0, 6, 16, theme.Accent.WithAlpha(0.35f))
                        .Morph(7002).OnClick(new Msg(Act.MotionPanel))
                        .Begin())
                        ui.Icon(Look.Plus).Key(1).Size(24, 24).TextColor(theme.OnAccent);
                }
                else
                {
                    ColorF shadow = new(0, 0, 0, theme.IsDark ? 0.45f : 0.14f);
                    using (ui.Column().Key(2)
                        .Absolute(0, 0).Size(380, 170).Padding(20).Gap(10)
                        .Radius(24).Fill(theme.RaisedSurface).Border(1, theme.Border).Shadow(0, 12, 32, shadow).Clip()
                        .Morph(7002)
                        .Begin())
                    {
                        using (ui.Row().Key(1).AlignItems(Align.Center).Begin())
                        {
                            ui.Text("A quick note").Key(1).Grow().FontSize(Look.Lead).Bold();
                            ui.Button(new Msg(Act.MotionPanel), "Close").Key(2);
                        }
                        ui.Text("The round button opened into this panel. Close it and the panel shrinks back into " +
                                "the button, its text fading as it goes.").Key(2)
                            .Wrap()
                            .FontSize(Look.Small).TextColor(theme.MutedText).LineHeight(1.4f);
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
            using (ui.Box().Key(2).Size(44, 44).Center().Radius(22).Fill(theme.Accent).Morph(7001).Begin())
                ui.Spinner().Key(1).Label("Saving").TextColor(theme.OnAccent);
        }
        else if (_save == Saved)
        {
            using (ui.Row().Key(3).Role(Role.Button).Label("Saved")
                .Height(44).Padding(18, 0).Gap(8).AlignItems(Align.Center)
                .Radius(22).Fill(theme.Success)
                .Morph(7001).OnClick(new Msg(Act.MotionSaveReset))
                .Begin())
            {
                ui.Icon(Look.Check).Key(1).Size(18, 18).TextColor(new ColorF(1, 1, 1));
                ui.Text("Saved").Key(2).Bold().TextColor(new ColorF(1, 1, 1));
            }
        }
        else
        {
            ui.Button(new Msg(Act.MotionSave), "Save changes", ButtonKind.Primary).Key(1).Morph(7001);
        }
    }

    private void MotionTransitions(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            4,
            "Transitions",
            "When the replacing element has a Transition, the change can fade, slide, push or zoom instead of " +
            "morphing. The gallery's pages change this way."))
        {
            using (ui.Row().Key(1).Gap(16).WrapItems().AlignItems(Align.Center).Begin())
            {
                using (ui.Segmented().Key(1).Label("Transition").Begin())
                {
                    for (int i = 0; i < TransitionNames.Length; i++)
                        ui.Segment(_transition == i, new Msg(Act.MotionKind, i), TransitionNames[i]).Key(i + 1);
                }
                ui.Button(new Msg(Act.MotionPrev), "Previous").Key(2);
                ui.Button(new Msg(Act.MotionNext), "Next", ButtonKind.Primary).Key(3);
            }
            using (ui.Box().Key(2).Size(644, 210).Radius(18).Fill(theme.Hover).Clip().Begin())
            {
                RectF rect = SlideRects[_slide];
                bool circle = _slide == CircleSlide;
                // Each slide a gradient between two of the lane colours, deep enough for white text.
                ColorF from = LaneColors[_slide * 2 % LaneColors.Length].ReadableOn(ColorF.White, 5.5f);
                ColorF to = LaneColors[((_slide * 2) + 3) % LaneColors.Length].ReadableOn(ColorF.White, 5.5f);
                using (ui.Column().Key(10 + _slide)
                    .Absolute(rect.X, rect.Y).Size(rect.Width, rect.Height).Padding(20).Gap(6)
                    .Justify(circle ? Justify.Center : Justify.End).AlignItems(circle ? Align.Center : Align.Start)
                    .Radius(circle ? 75 : 20).LinearGradient(from, to, 135)
                    .Morph(7003).Transition(SlideTransition())
                    .Begin())
                {
                    ui.Text(SlideTitles[_slide]).Key(1).FontSize(Look.Lead).Bold().TextColor(new ColorF(1, 1, 1));
                    if (!circle)
                    {
                        ui.Text(SlideTexts[_slide]).Key(2)
                            .Wrap()
                            .FontSize(Look.Small).TextColor(new ColorF(1, 1, 1, 0.92f));
                    }
                }
            }
        }
    }

    private void MotionLiquid(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            5,
            "Liquid",
            "Shapes in a Liquid group are drawn as one. Near each other they grow a neck and run together; pulled " +
            "apart they break into drops. The blend is how far apart they start to join."))
        using (ui.Row().Key(1).Gap(40).WrapItems().Begin())
        {
            using (ui.Column().Key(1).Gap(14).Begin())
            {
                using (ui.Box().Key(1).Size(440, 180).Radius(18).Fill(theme.Hover).Clip().Begin())
                using (ui.Box().Key(1).Absolute(0, 0).Size(440, 180).Liquid(_blend.Value).Begin())
                {
                    // A big drop and a small one, the small one's centre "Apart" px past the big one's edge.
                    float smallX = 160 + _apart.Value - 35;
                    ui.Box().Key(1).Role(Role.Decoration).Absolute(40, 30).Size(120, 120).Radius(60).Fill(theme.Accent);
                    ui.Box().Key(2).Role(Role.Decoration).Absolute(smallX, 55).Size(70, 70).Radius(35)
                        .Fill(theme.Accent);
                }
                SpringSlider(ui, 2, "Apart", _apart);
                SpringSlider(ui, 3, "Blend", _blend);
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                using (ui.Box().Key(1).Size(260, 220).Liquid(28).Begin())
                    ActionCluster(ui);
                if (_clusterPicked < 0)
                {
                    ui.Text("Press + and the actions run out of it.").Key(2)
                        .FontSize(Look.Small).TextColor(theme.MutedText);
                }
                else
                {
                    ui.Text($"You picked {ClusterNames[_clusterPicked]}.").Key(2)
                        .FontSize(Look.Small).TextColor(theme.MutedText);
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
            var action = ui.Box().Key(i + 1)
                .Absolute(x, y).Size(48, 48).Center()
                .Radius(24).Fill(theme.Accent)
                .Animate(new SpringSpec(0.5 + (0.08 * i), 0.2));
            if (_cluster)
            {
                action.OnClick(new Msg(Act.MotionClusterPick, i))
                    .Role(Role.Button).Label(ClusterNames[i]).Tooltip(ClusterNames[i]);
            }
            else
            {
                action.Role(Role.Decoration);
            }
            float iconOpacity = _cluster ? 1 : 0;
            float iconScale = _cluster ? 1 : 0.4f;
            using (action.Begin())
            {
                ui.Icon(ClusterIcons[i]).Key(1)
                    .Size(20, 20)
                    .TextColor(theme.OnAccent).Opacity(iconOpacity).Scale(iconScale).Animate(theme.Spring);
            }
        }
        string name = _cluster ? "Close the actions" : "More actions";
        using (ui.Box().Key(4).Role(Role.Button).Label(name)
            .Absolute(CentreX - 32, CentreY - 32).Size(64, 64).Center()
            .Radius(32).Fill(theme.Accent)
            .OnClick(new Msg(Act.MotionCluster))
            .Begin())
            ui.Icon(Look.Plus).Key(1).Size(26, 26).TextColor(theme.OnAccent).Rotate(_cluster ? 45 : 0)
                .Animate(theme.Spring);
    }

    private void MotionGlass(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            6,
            "Glass",
            "Glass shows what is behind it, blurred and bent at its edge. It follows what moves under it; over " +
            "still content it costs nothing more. The Glass page has much more."))
        {
            using (ui.Box().Key(1).Size(644, 200).Radius(18).Fill(theme.Hover).Clip().Begin())
            {
                for (int i = 0; i < LaneColors.Length; i++)
                {
                    // A row of shapes 110 px apart, zigzagging, that runs left to right or back again.
                    float x = _glassShift ? 520 - (i * 110) : 30 + (i * 110);
                    float y = i % 2 == 0 ? 30 : 100;
                    ui.Box().Key(i + 1).Role(Role.Decoration)
                        .Absolute(x, y).Size(84, 84)
                        .Radius(i == 2 ? 20 : 42).Fill(LaneColors[i])
                        .Animate(LaneSprings[i]);
                }
                using (ui.Column().Key(10)
                    .Absolute(162, 46).Size(320, 108).Padding(20).Gap(6).Justify(Justify.Center)
                    .Radius(26).Glass()
                    .Begin())
                {
                    ui.Text("Glass").Key(1).FontSize(Look.Lead).Bold();
                    ui.Text("Its tint, blur and lens come from the theme.").Key(2)
                        .FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
            ui.Button(new Msg(Act.MotionGlass), "Move the shapes").Key(2).AlignSelf(Align.Start);
        }
    }

    private void MotionLess(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(
            ui,
            7,
            "Less motion",
            "Reduce motion snaps every change to its end, for people who find motion hard; it changes the whole " +
            "gallery. Motion Off moves only what asks for it with Animate. Snap places one element at once."))
        {
            using (ui.Row().Key(1).Gap(28).WrapItems().AlignItems(Align.Center).Begin())
            {
                ui.Switch(ReducedMotion, new Msg(Act.MotionReduce), "Reduce motion").Key(1);
                using (ui.Segmented().Key(2).Label("Motion").Begin())
                {
                    ui.Segment(Motion == MotionMode.Full, new Msg(Act.MotionMode, 0), "Full").Key(1);
                    ui.Segment(Motion == MotionMode.Off, new Msg(Act.MotionMode, 1), "Off").Key(2);
                }
                ui.Button(new Msg(Act.MotionMove), "Move them", ButtonKind.Primary).Key(3);
            }
            using (ui.Column().Key(2).Gap(10).Begin())
            {
                for (int i = 0; i < MoveNames.Length; i++)
                {
                    using (ui.Row().Key(i + 1).Gap(16).AlignItems(Align.Center).Begin())
                    {
                        ui.Text(MoveNames[i]).Key(1).Width(130).FontSize(Look.Small);
                        using (ui.Box().Key(2).Size(420, 40).Radius(20).Fill(theme.Hover).Begin())
                        {
                            // A 100 px chip, 4 px in from either end of the 420 px track.
                            float chipX = _moved ? 420 - 104 : 4;
                            Element<Command> chip = ui.Box().Key(1).Role(Role.Decoration)
                                .Absolute(chipX, 4).Size(100, 32)
                                .Radius(16).Fill(LaneColors[i]);
                            // The first moves by default, the second snaps, the third has its own spring.
                            if (i == 1)
                                chip.Snap();
                            else if (i == 2)
                                chip.Animate(SpringSpec.Bouncy);
                        }
                    }
                }
            }
            ui.Text(MotionNote()).Key(3).Wrap().FontSize(Look.Small).TextColor(theme.MutedText);
        }
    }

    private void Lane(Ui<Command> ui, int lane)
    {
        Theme theme = ui.Theme;
        using (ui.Column().Key(lane + 1).Width(150).Gap(6).Begin())
        {
            // The pill, 64 px, 10 px in from the top or the bottom of its 200 px lane.
            float pillY = _laneUp[lane] ? 10 : 200 - 74;
            using (ui.Box().Key(1).Size(150, 200).Radius(20).Fill(theme.Hover).Begin())
            using (ui.Box().Key(1).Role(Role.Button).Label(LaneNames[lane])
                .Absolute(10, pillY).Size(130, 64)
                .Radius(16).Fill(LaneColors[lane]).HoverFill(LaneColors[lane].WithAlpha(0.8f))
                .Animate(LaneSprings[lane]).OnClick(new Msg(Act.MotionPill, lane))
                .Begin())
            {
            }
            ui.Text(LaneNames[lane]).Key(2).FontSize(Look.Small).Bold();
            ui.Text(LaneNotes[lane]).Key(3).FontSize(Look.Caption).TextColor(theme.MutedText);
        }
    }

    private static void SpringSlider(Ui<Command> ui, int key, string label, SliderState state)
    {
        using (ui.Row().Key(key).Gap(12).AlignItems(Align.Center).Begin())
        {
            ui.Text(label).Key(1).FontSize(Look.Small).Width(64);
            ui.Slider(state, new Msg(Act.MotionSlide)).Key(2).Width(240).Label(label);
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

    private string MotionNote() => (ReducedMotion, Motion) switch
    {
        (true, _) => "Reduce motion is on: all three snap, Animate or not.",
        (false, MotionMode.Off) => "Motion is Off: only the one with Animate moves; the others snap.",
        _ => "Motion is Full: the default springs, Snap jumps, and Animate picks its own spring.",
    };

    private void MotionTick(double now)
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

    private void UpdateMotion(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.MotionPill:
                _laneUp[msg.Id] = !_laneUp[msg.Id];
                break;
            case Act.MotionAllPills:
                bool up = !_laneUp[0];
                for (int i = 0; i < _laneUp.Length; i++)
                    _laneUp[i] = up;
                break;
            case Act.MotionSend:
                _ballRight = !_ballRight;
                break;
            case Act.MotionSave:
                _save = Saving;
                _saveDue = ctx.Now + 1.4;
                break;
            case Act.MotionSaveReset:
                _save = 0;
                _saveDue = double.PositiveInfinity;
                break;
            case Act.MotionPanel:
                _panel = !_panel;
                break;
            case Act.MotionKind:
                _transition = msg.Id;
                break;
            case Act.MotionNext:
                _forward = true;
                _slide = (_slide + 1) % SlideTitles.Length;
                break;
            case Act.MotionPrev:
                _forward = false;
                _slide = (_slide + SlideTitles.Length - 1) % SlideTitles.Length;
                break;
            case Act.MotionCluster:
                _cluster = !_cluster;
                break;
            case Act.MotionClusterPick:
                _clusterPicked = msg.Id;
                _cluster = false;
                break;
            case Act.MotionGlass:
                _glassShift = !_glassShift;
                break;
            case Act.MotionReduce:
                ReducedMotion = !ReducedMotion;
                break;
            case Act.MotionMode:
                Motion = msg.Id == 1 ? MotionMode.Off : MotionMode.Full;
                break;
            case Act.MotionMove:
                _moved = !_moved;
                break;
        }
    }
}
