// Motion: springs, morphs, transitions, liquid, glass, and reduced motion. Everything here moves on the render
// thread; the app only says where things go.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly SpringSpec[] LaneSprings = [new(0.45, 0), new(0.30, 0.15), new(0.50, 0.35), new(0.80, -0.4), new(0.60, 0.6)];
    private static readonly string[] LaneNames = ["Smooth", "Snappy", "Bouncy", "Heavy", "Very bouncy"];
    private static readonly string[] LaneNotes = ["0.45 s, no bounce", "0.30 s, bounce 0.15", "0.50 s, bounce 0.35", "0.80 s, bounce −0.4", "0.60 s, bounce 0.6"];
    private static readonly ColorF[] LaneColors =
    [
        ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0x2BB894), ColorF.FromRgb(0xF2A516), ColorF.FromRgb(0x9B6BFF), ColorF.FromRgb(0xF2506A),
    ];
    private static readonly string[] TransitionNames = ["Morph", "Fade", "Slide", "Push", "Zoom"];
    private static readonly string[] SlideTitles = ["A card", "A wide panel", "A circle"];
    private static readonly string[] SlideTexts = ["Small and to the left.", "Larger, with more room to say something.", "Round."];
    private static readonly RectF[] SlideRects = [new(24, 40, 250, 130), new(170, 16, 420, 178), new(470, 30, 150, 150)];
    private static readonly string[] ClusterNames = ["Share", "Copy", "Delete"];
    private static readonly VectorPath[] ClusterIcons = [Look.Open, Look.Copy, Look.Trash];
    private static readonly string[] MoveNames = ["Default", ".Snap()", ".Animate(Bouncy)"];

    private readonly bool[] _laneUp = new bool[5];
    private readonly SliderState _springDuration = new(0.1f, 1.5f, 0.6f, step: 0.05f);
    private readonly SliderState _springBounce = new(-0.8f, 0.8f, 0.4f, step: 0.05f);
    private bool _ballRight;
    private int _save; // 0 the button, 1 saving, 2 saved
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

    private void MotionPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        Header(ui, "COMPONENTS", "Motion",
            "Springs move everything: size, place, corners, colour and opacity. They run on the render thread, so motion stays smooth while the app works, and a spring caught mid-flight turns without a jolt.");

        using (Card(ui, 2, "Springs", "A spring is a duration and a bounce. Press a pill to send it to the other end, again before it lands to turn it mid-flight. Each lane has its own spring."))
        {
            using (ui.Row().Key(1).Gap(16).WrapItems(balance: true).Begin())
                for (int i = 0; i < LaneSprings.Length; i++) Lane(ui, i);
            ui.Button(new Msg(Act.MoAllPills), "Send them all").Key(2).AlignSelf(Align.Start);
            using (ui.Row().Key(3).Gap(32).WrapItems().AlignItems(Align.Center).Padding(new Edges(12, 0, 0, 0)).Begin())
            {
                using (ui.Column().Key(1).Gap(12).Begin())
                {
                    ui.Text("Your own spring").Key(1).Bold();
                    using (ui.Box().Key(2).Size(420, 64).Radius(32).Fill(t.Hover).Begin())
                        ui.Box().Key(1).Absolute(_ballRight ? 420 - 56 : 8, 8).Size(48, 48).Radius(24).LinearGradient(t.Accent, Look.Partner(_accent), 135)
                            .Animate(new SpringSpec(_springDuration.Value, _springBounce.Value)).Role(Role.Decoration);
                    ui.Button(new Msg(Act.MoSend), "Send it", ButtonKind.Primary).Key(3).AlignSelf(Align.Start);
                }
                using (ui.Column().Key(2).Gap(10).Begin())
                {
                    SpringSlider(ui, 1, "Duration", _springDuration);
                    SpringSlider(ui, 2, "Bounce", _springBounce);
                    var spec = new SpringSpec(_springDuration.Value, _springBounce.Value);
                    ui.Text($"new SpringSpec({_springDuration.Value:0.00}, {_springBounce.Value:0.00}): stiffness {spec.Stiffness:0}, damping {spec.Damping:0.0}.")
                        .Key(3).FontSize(Look.Small).TextColor(t.MutedText);
                }
            }
        }

        using (Card(ui, 3, "Morphs", "Give two elements the same Morph key and let one replace the other: the new one starts where the old one was, with its size, corners and colour, and springs to its own. Their contents cross-fade."))
        using (ui.Row().Key(1).Gap(48).WrapItems().Begin())
        {
            using (ui.Column().Key(1).Gap(14).Width(260).Begin())
            {
                using (ui.Row().Key(1).Height(48).AlignItems(Align.Center).Begin())
                {
                    if (_save == 0)
                        ui.Button(new Msg(Act.MoSave), "Save changes", ButtonKind.Primary).Key(1).Morph(7001);
                    else if (_save == 1)
                        using (ui.Box().Key(2).Size(44, 44).Radius(22).Fill(t.Accent).Center().Morph(7001).Begin())
                            ui.Spinner().Key(1).TextColor(t.OnAccent).Label("Saving");
                    else
                        using (ui.Row().Key(3).Height(44).Padding(18, 0).Gap(8).Radius(22).Fill(t.Success).AlignItems(Align.Center).Morph(7001)
                            .OnClick(new Msg(Act.MoSaveReset)).Role(Role.Button).Label("Saved").Begin())
                        {
                            ui.Icon(Look.Check).Key(1).Size(18, 18).TextColor(new ColorF(1, 1, 1));
                            ui.Text("Saved").Key(2).Bold().TextColor(new ColorF(1, 1, 1));
                        }
                }
                ui.Text("A button becomes its own spinner while it works, then a check. It goes back by itself.")
                    .Key(2).FontSize(Look.Small).TextColor(t.MutedText).Wrap();
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                using (ui.Box().Key(1).Size(380, 170).Begin())
                {
                    if (!_panel)
                        ui.Text("A round button opens into a panel and closes back into it.")
                            .Key(3).Absolute(0, 72).Width(260).FontSize(Look.Small).TextColor(t.MutedText).Wrap();
                    if (!_panel)
                        using (ui.Box().Key(1).Absolute(0, 0).Size(56, 56).Radius(28).Fill(t.Accent).Center().Morph(7002)
                            .Shadow(0, 6, 16, t.Accent.WithAlpha(0.35f)).OnClick(new Msg(Act.MoPanel)).Role(Role.Button).Label("Open the note")
                            .Tooltip("Open the note").Begin())
                            ui.Icon(Look.Plus).Key(1).Size(24, 24).TextColor(t.OnAccent);
                    else
                        using (ui.Column().Key(2).Absolute(0, 0).Size(380, 170).Padding(20).Gap(10).Radius(24).Fill(t.RaisedSurface).Border(1, t.Border)
                            .Shadow(0, 12, 32, new ColorF(0, 0, 0, t.IsDark ? 0.45f : 0.14f)).Clip().Morph(7002).Begin())
                        {
                            using (ui.Row().Key(1).AlignItems(Align.Center).Begin())
                            {
                                ui.Text("A quick note").Key(1).FontSize(Look.Lead).Bold().Grow();
                                ui.Button(new Msg(Act.MoPanel), "Close").Key(2);
                            }
                            ui.Text("The round button opened into this panel. Close it and the panel shrinks back into the button, its text fading as it goes.")
                                .Key(2).FontSize(Look.Small).TextColor(t.MutedText).Wrap().LineHeight(1.4f);
                        }
                }
            }
        }

        using (Card(ui, 4, "Transitions", "When the replacing element has a Transition, the change can fade, slide, push or zoom instead of morphing. The gallery's pages change this way."))
        {
            using (ui.Row().Key(1).Gap(16).WrapItems().AlignItems(Align.Center).Begin())
            {
                using (ui.Segmented().Key(1).Label("Transition").Begin())
                    for (int i = 0; i < TransitionNames.Length; i++)
                        ui.Segment(_transition == i, new Msg(Act.MoKind, i), TransitionNames[i]).Key(i + 1);
                ui.Button(new Msg(Act.MoPrev), "Previous").Key(2);
                ui.Button(new Msg(Act.MoNext), "Next", ButtonKind.Primary).Key(3);
            }
            using (ui.Box().Key(2).Size(644, 210).Radius(18).Fill(t.Hover).Clip().Begin())
            {
                RectF r = SlideRects[_slide];
                using (ui.Column().Key(10 + _slide).Absolute(r.X, r.Y).Size(r.Width, r.Height).Padding(20).Gap(6).Radius(_slide == 2 ? 75 : 20)
                    .LinearGradient(LaneColors[_slide * 2 % LaneColors.Length].ReadableOn(ColorF.White, 5.5f),
                        LaneColors[(_slide * 2 + 3) % LaneColors.Length].ReadableOn(ColorF.White, 5.5f), 135)
                    .Justify(_slide == 2 ? Justify.Center : Justify.End).AlignItems(_slide == 2 ? Align.Center : Align.Start)
                    .Morph(7003).Transition(SlideTransition()).Begin())
                {
                    ui.Text(SlideTitles[_slide]).Key(1).FontSize(Look.Lead).Bold().TextColor(new ColorF(1, 1, 1));
                    if (_slide != 2) ui.Text(SlideTexts[_slide]).Key(2).FontSize(Look.Small).TextColor(new ColorF(1, 1, 1, 0.92f)).Wrap();
                }
            }
        }

        using (Card(ui, 5, "Liquid", "Shapes in a Liquid group are drawn as one. Near each other they grow a neck and run together; pulled apart they break into drops. The blend is how far apart they start to join."))
        using (ui.Row().Key(1).Gap(40).WrapItems().Begin())
        {
            using (ui.Column().Key(1).Gap(14).Begin())
            {
                using (ui.Box().Key(1).Size(440, 180).Radius(18).Fill(t.Hover).Clip().Begin())
                using (ui.Box().Key(1).Absolute(0, 0).Size(440, 180).Liquid(_blend.Value).Begin())
                {
                    ui.Box().Key(1).Absolute(40, 30).Size(120, 120).Radius(60).Fill(t.Accent).Role(Role.Decoration);
                    ui.Box().Key(2).Absolute(160 + _apart.Value - 35, 55).Size(70, 70).Radius(35).Fill(t.Accent).Role(Role.Decoration);
                }
                SpringSlider(ui, 2, "Apart", _apart);
                SpringSlider(ui, 3, "Blend", _blend);
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                using (ui.Box().Key(1).Size(260, 220).Liquid(28).Begin())
                {
                    for (int i = 0; i < 3; i++)
                    {
                        double angle = Math.PI * (0.5 + 0.25 * i); // up, up and left, left
                        float d = _cluster ? 100 : 0;
                        float x = 196 - 24 + d * (float)Math.Cos(angle), y = 156 - 24 - d * (float)Math.Sin(angle);
                        // Closed, the actions sit under the + as part of its drop, out of reach of clicks and Tab.
                        var action = ui.Box().Key(i + 1).Absolute(x, y).Size(48, 48).Radius(24).Fill(t.Accent).Center()
                            .Animate(new SpringSpec(0.5 + 0.08 * i, 0.2));
                        if (_cluster) action.OnClick(new Msg(Act.MoClusterPick, i)).Role(Role.Button).Label(ClusterNames[i]).Tooltip(ClusterNames[i]);
                        else action.Role(Role.Decoration);
                        using (action.Begin())
                            ui.Icon(ClusterIcons[i]).Key(1).Size(20, 20).TextColor(t.OnAccent).Opacity(_cluster ? 1 : 0).Scale(_cluster ? 1 : 0.4f).Animate(t.Spring);
                    }
                    using (ui.Box().Key(4).Absolute(196 - 32, 156 - 32).Size(64, 64).Radius(32).Fill(t.Accent).Center()
                        .OnClick(new Msg(Act.MoCluster)).Role(Role.Button).Label(_cluster ? "Close the actions" : "More actions").Begin())
                        ui.Icon(Look.Plus).Key(1).Size(26, 26).TextColor(t.OnAccent).Rotate(_cluster ? 45 : 0).Animate(t.Spring);
                }
                if (_clusterPicked < 0)
                    ui.Text("Press + and the actions run out of it.").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                else
                    ui.Text($"You picked {ClusterNames[_clusterPicked]}.").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }

        using (Card(ui, 6, "Glass", "Glass shows what is behind it, blurred and bent at its edge. It follows what moves under it; over still content it costs nothing more. The Glass page has much more."))
        {
            using (ui.Box().Key(1).Size(644, 200).Radius(18).Fill(t.Hover).Clip().Begin())
            {
                for (int i = 0; i < LaneColors.Length; i++)
                {
                    float x = _glassShift ? 520 - i * 110 : 30 + i * 110;
                    float y = i % 2 == 0 ? 30 : 100;
                    ui.Box().Key(i + 1).Absolute(x, y).Size(84, 84).Radius(i == 2 ? 20 : 42).Fill(LaneColors[i])
                        .Animate(LaneSprings[i]).Role(Role.Decoration);
                }
                using (ui.Column().Key(10).Absolute(162, 46).Size(320, 108).Padding(20).Gap(6).Radius(26).Glass().Justify(Justify.Center).Begin())
                {
                    ui.Text("Glass").Key(1).FontSize(Look.Lead).Bold();
                    ui.Text("Its tint, blur and lens come from the theme.").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                }
            }
            ui.Button(new Msg(Act.MoGlass), "Move the shapes").Key(2).AlignSelf(Align.Start);
        }

        using (Card(ui, 7, "Less motion", "Reduce motion snaps every change to its end, for people who find motion hard; it changes the whole gallery. Motion Off moves only what asks for it with Animate. Snap places one element at once."))
        {
            using (ui.Row().Key(1).Gap(28).WrapItems().AlignItems(Align.Center).Begin())
            {
                ui.Switch(ReducedMotion, new Msg(Act.MoReduce), "Reduce motion").Key(1);
                using (ui.Segmented().Key(2).Label("Motion").Begin())
                {
                    ui.Segment(Motion == MotionMode.Full, new Msg(Act.MoMode, 0), "Full").Key(1);
                    ui.Segment(Motion == MotionMode.Off, new Msg(Act.MoMode, 1), "Off").Key(2);
                }
                ui.Button(new Msg(Act.MoMove), "Move them", ButtonKind.Primary).Key(3);
            }
            using (ui.Column().Key(2).Gap(10).Begin())
                for (int i = 0; i < MoveNames.Length; i++)
                    using (ui.Row().Key(i + 1).Gap(16).AlignItems(Align.Center).Begin())
                    {
                        ui.Text(MoveNames[i]).Key(1).FontSize(Look.Small).Width(130);
                        using (ui.Box().Key(2).Size(420, 40).Radius(20).Fill(t.Hover).Begin())
                        {
                            Element<Msg> chip = ui.Box().Key(1).Absolute(_moved ? 420 - 104 : 4, 4).Size(100, 32).Radius(16).Fill(LaneColors[i]).Role(Role.Decoration);
                            if (i == 1) chip.Snap();
                            else if (i == 2) chip.Animate(SpringSpec.Bouncy);
                        }
                    }
            ui.Text(MotionNote()).Key(3).FontSize(Look.Small).TextColor(t.MutedText).Wrap();
        }
    }

    private void Lane(Ui<Msg> ui, int i)
    {
        Theme t = ui.Theme;
        using (ui.Column().Key(i + 1).Width(150).Gap(6).Begin())
        {
            using (ui.Box().Key(1).Size(150, 200).Radius(20).Fill(t.Hover).Begin())
                using (ui.Box().Key(1).Absolute(10, _laneUp[i] ? 10 : 200 - 74).Size(130, 64).Radius(16).Fill(LaneColors[i]).HoverFill(LaneColors[i].WithAlpha(0.8f))
                    .Animate(LaneSprings[i]).OnClick(new Msg(Act.MoPill, i)).Role(Role.Button).Label(LaneNames[i]).Begin())
                { }
            ui.Text(LaneNames[i]).Key(2).FontSize(Look.Small).Bold();
            ui.Text(LaneNotes[i]).Key(3).FontSize(Look.Caption).TextColor(t.MutedText);
        }
    }

    private static void SpringSlider(Ui<Msg> ui, int key, string label, SliderState state)
    {
        using (ui.Row().Key(key).Gap(12).AlignItems(Align.Center).Begin())
        {
            ui.Text(label).Key(1).FontSize(Look.Small).Width(64);
            ui.Slider(state, new Msg(Act.MoSlide)).Key(2).Width(240).Label(label);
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
        if (now < _saveDue) return;
        if (_save == 1) { _save = 2; _saveDue = now + 2.5; }
        else { _save = 0; _saveDue = double.PositiveInfinity; }
    }

    private void UpdateMotion(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.MoPill: _laneUp[msg.Id] = !_laneUp[msg.Id]; break;
            case Act.MoAllPills:
                bool up = !_laneUp[0];
                for (int i = 0; i < _laneUp.Length; i++) _laneUp[i] = up;
                break;
            case Act.MoSend: _ballRight = !_ballRight; break;
            case Act.MoSave: _save = 1; _saveDue = ctx.Now + 1.4; break;
            case Act.MoSaveReset: _save = 0; _saveDue = double.PositiveInfinity; break;
            case Act.MoPanel: _panel = !_panel; break;
            case Act.MoKind: _transition = msg.Id; break;
            case Act.MoNext: _forward = true; _slide = (_slide + 1) % SlideTitles.Length; break;
            case Act.MoPrev: _forward = false; _slide = (_slide + SlideTitles.Length - 1) % SlideTitles.Length; break;
            case Act.MoCluster: _cluster = !_cluster; break;
            case Act.MoClusterPick: _clusterPicked = msg.Id; _cluster = false; break;
            case Act.MoGlass: _glassShift = !_glassShift; break;
            case Act.MoReduce: ReducedMotion = !ReducedMotion; break;
            case Act.MoMode: Motion = msg.Id == 1 ? MotionMode.Off : MotionMode.Full; break;
            case Act.MoMove: _moved = !_moved; break;
        }
    }
}
