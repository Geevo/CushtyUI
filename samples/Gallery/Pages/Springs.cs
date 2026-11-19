// Springs: a spring lab. Pick a spring or make one, see the path it takes, then click on the stage to send the puck
// there, or hold and drag and it chases the pointer. Click again before it lands and it turns without a jolt, as
// every spring in gpu-cs does. A trail of dots follows on slower springs; the tiles under the stage take their hover
// colour on the same spring.

using GpuCs;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly string[] LabPresets = ["Smooth", "Snappy", "Bouncy", "Your own"];
    private static readonly SpringSpec[] LabPresetSpecs = [SpringSpec.Smooth, SpringSpec.Snappy, SpringSpec.Bouncy];
    private const int LabCurvePoints = 120;
    private const int LabTrail = 4;
    private const int LabTiles = 6;
    private const double LabCurveSeconds = 1.5;

    private int _labPreset = 2;
    private readonly SliderState _labDuration = new(0.1f, 1.5f, (float)SpringSpec.Bouncy.Duration, step: 0.05f);
    private readonly SliderState _labBounce = new(-0.8f, 0.8f, (float)SpringSpec.Bouncy.Bounce, step: 0.05f);
    private readonly PlotSeries _labCurve = new(LabCurvePoints);
    private readonly float[] _labValues = new float[LabCurvePoints];
    private readonly PointerDrag _labDrag = new();
    // The puck's target from the stage's centre.
    private float _labX;
    private float _labY;
    private int _labSends;
    private double _labSettle;
    private double _labOvershoot;
    private bool _labCurveMade;

    private SpringSpec LabSpec => new(_labDuration.Value, _labBounce.Value);

    // The path from 0 to 1 over a second and a half, how long it takes to stay within 0.5% and how far past it goes.
    private void LabMakeCurve()
    {
        SpringSpec spec = LabSpec;
        double high = 0;
        _labSettle = 0;
        for (int i = 0; i < LabCurvePoints; i++)
        {
            Spring.Evaluate(spec, -1, 0, LabCurveSeconds * i / (LabCurvePoints - 1), out double x, out _);
            _labValues[i] = (float)(1 + x);
            high = Math.Max(high, 1 + x);
        }
        // The last time in the first 4 s, in steps of 5 ms, that it is still more than 0.5% away.
        for (double time = 0; time < 4; time += 0.005)
        {
            Spring.Evaluate(spec, -1, 0, time, out double x, out _);
            if (Math.Abs(x) > 0.005)
                _labSettle = time + 0.005;
        }
        _labOvershoot = Math.Max(0, high - 1);
        _labCurve.Set(_labValues);
        _labCurve.SetRange(-0.05f, Math.Max(1.15f, (float)high + 0.05f));
        _labCurveMade = true;
    }

    private void SpringsPage(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        if (!_labCurveMade)
            LabMakeCurve();
        Header(
            ui,
            "SHOWCASE",
            "Springs",
            "A spring lab. Pick a spring or make your own and see the path it takes. Click on the stage to send the " +
            "puck there, or hold and drag and it chases the pointer; click again before it lands and it turns " +
            "without a jolt.");

        SpringSpec spec = LabSpec;
        bool narrow = ui.Below(Wide);
        ColorF cardShadow = new(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Row().Key(2)
            .FillWidth().Height(560)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border).Clip().Shadow(0, 1, 2, cardShadow)
            .Begin())
        {
            // The spring.
            using (ui.Column().Key(1)
                .Width(narrow ? 270 : 320).FillHeight().Padding(22).Gap(16)
                .Border(new Edges(0, 0, 1, 0), theme.Border)
                .Begin())
            {
                ui.Text("The spring").Key(1).FontSize(Look.Lead).Bold();
                using (ui.Segmented().Key(2).Label("Spring").FillWidth().Begin())
                {
                    for (int i = 0; i < LabPresets.Length; i++)
                        ui.Segment(_labPreset == i, new Msg(Act.LabPreset, i), LabPresets[i]).Key(i + 1).Grow();
                }
                LabSlider(ui, 3, "Duration", _labDuration, seconds: true);
                LabSlider(ui, 4, "Bounce", _labBounce, seconds: false);

                // Its path: from where it was (0) to where it's going (1) over a second and a half.
                using (ui.Box().Key(5)
                    .FillWidth().Height(150).Padding(new Edges(0, 12, 0, 8))
                    .Radius(Look.ControlRadius).Fill(theme.Background).Border(1, theme.Border).Clip()
                    .Begin())
                {
                    // A line at the target, 1, on the 130 px plot under the 12 px padding.
                    float top = _labCurve.YOf(1);
                    ui.Box().Key(1).Role(Role.Decoration)
                        .Absolute(0, 12 + ((1 - top) * 130)).FillWidth().Height(1)
                        .Fill(theme.Border);
                    float fillAlpha = theme.IsDark ? 0.28f : 0.18f;
                    ui.Plot(_labCurve, 2.25f, fillAlpha).Key(2)
                        .Label("The spring's path from start to target over 1.5 seconds")
                        .FillWidth().Height(130)
                        .TextColor(theme.Accent).Animate(theme.Spring);
                }
                using (ui.Row().Key(6).Gap(24).Begin())
                {
                    LabFact(ui, 1, "Settles in", ui.Format($"{_labSettle:0.00} s"));
                    LabFact(ui, 2, "Goes past by", ui.Format($"{_labOvershoot * 100:0}%"));
                }
                ui.Text(ui.Format($"new SpringSpec({_labDuration.Value:0.00}, {_labBounce.Value:0.00})")).Key(7)
                    .FontSize(Look.Small).TextColor(theme.MutedText).Padding(10, 6).Radius(8).Fill(theme.Hover);
            }

            // The stage.
            using (ui.Column().Key(2).Grow().FillHeight().Begin())
            {
                using (ui.Box().Key(1).Role(Role.Group).Label("Stage: click or drag to send the puck")
                    .Grow().FillWidth()
                    .Clip()
                    .OnDrag(_labDrag, new Msg(Act.LabStage))
                    .Begin())
                {
                    // A three by three grid of dots round the centre, to see the motion against.
                    for (int i = 0; i < 9; i++)
                    {
                        int column = (i % 3) - 1;
                        int row = (i / 3) - 1;
                        ui.Box().Key(100 + i).Role(Role.Decoration)
                            .Pin(Align.Center, Align.Center, column * 140, row * 110).Size(6, 6)
                            .Radius(3).Fill(theme.Border);
                    }
                    // Where it's going.
                    ui.Box().Key(1).Role(Role.Decoration)
                        .Pin(Align.Center, Align.Center, _labX, _labY).Size(64, 64)
                        .Radius(32).Border(2, theme.Accent.WithAlpha(0.45f));
                    // The trail, each smaller, fainter and on a slower spring than the one before.
                    for (int i = LabTrail; i >= 1; i--)
                    {
                        float size = 40 - (i * 6);
                        ColorF fill = Look.Partner(_accent).WithAlpha(0.55f - (i * 0.1f));
                        SpringSpec slower = new(spec.Duration * (1 + (0.35 * i)), spec.Bounce);
                        ui.Box().Key(10 + i).Role(Role.Decoration)
                            .Pin(Align.Center, Align.Center, _labX, _labY).Size(size, size)
                            .Radius(size / 2).Fill(fill)
                            .Animate(slower);
                    }
                    ui.Box().Key(2).Role(Role.Decoration)
                        .Pin(Align.Center, Align.Center, _labX, _labY).Size(48, 48)
                        .Radius(24).LinearGradient(theme.Accent, Look.Partner(_accent), 135)
                        .Shadow(0, 6, 18, theme.Accent.WithAlpha(0.4f))
                        .Animate(spec);
                    ui.Text(ui.Format($"{_labSends} sent")).Key(3).Role(Role.Decoration)
                        .Pin(Align.Start, Align.Start, 16, 14)
                        .FontSize(Look.Small).TextColor(theme.MutedText);
                }

                // Hover colour on the same spring.
                using (ui.Row().Key(2)
                    .FillWidth().Gap(10).Padding(16).AlignItems(Align.Center)
                    .Border(new Edges(0, 1, 0, 0), theme.Border)
                    .Begin())
                {
                    ui.Text("Hover").Key(1).Width(52).FontSize(Look.Small).TextColor(theme.MutedText);
                    for (int i = 0; i < LabTiles; i++)
                    {
                        ui.Box().Key(10 + i).Role(Role.Decoration)
                            .Share().Height(40)
                            .Radius(Look.ControlRadius).Fill(theme.Hover)
                            .HoverFill(Look.Accents[i % Look.Accents.Length])
                            .PaintSpring(spec);
                    }
                }
            }
        }
    }

    private static void LabSlider(Ui<Command> ui, int key, string label, SliderState state, bool seconds)
    {
        Theme theme = ui.Theme;
        using (ui.Column().Key(key).Gap(6).FillWidth().Begin())
        {
            using (ui.Row().Key(1).Begin())
            {
                ui.Text(label).Key(1).Grow().FontSize(Look.Small).Bold().Role(Role.Decoration);
                ReadOnlySpan<char> value = seconds
                    ? ui.Format($"{state.Value:0.00} s")
                    : ui.Format($"{state.Value:0.00}");
                ui.Text(value).Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            ui.Slider(state, new Msg(Act.LabSlide)).Key(2).FillWidth().Label(label);
        }
    }

    private static void LabFact(Ui<Command> ui, int key, string name, ReadOnlySpan<char> value)
    {
        Theme theme = ui.Theme;
        using (ui.Column().Key(key).Gap(2).Begin())
        {
            ui.Text(name).Key(1).FontSize(Look.Caption).TextColor(theme.MutedText);
            ui.Text(value).Key(2).FontSize(Look.Heading).Bold();
        }
    }

    private void UpdateSprings(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.LabPreset:
                _labPreset = msg.Id;
                if (msg.Id < LabPresetSpecs.Length)
                {
                    _labDuration.Value = (float)LabPresetSpecs[msg.Id].Duration;
                    _labBounce.Value = (float)LabPresetSpecs[msg.Id].Bounce;
                }
                LabMakeCurve();
                break;
            case Act.LabSlide:
                _labPreset = LabPresets.Length - 1;
                LabMakeCurve();
                break;
            case Act.LabStage:
                if (_labDrag.Phase == DragPhase.Up)
                    break;
                Vector2Clamp(_labDrag.Point, _labDrag.Size, out _labX, out _labY);
                if (_labDrag.Phase == DragPhase.Down)
                    _labSends++;
                break;
        }
    }

    // The target from the stage's centre, kept 32 px inside its edges.
    private static void Vector2Clamp(
        System.Numerics.Vector2 point, System.Numerics.Vector2 size, out float x, out float y)
    {
        x = Math.Clamp(point.X, 32, Math.Max(32, size.X - 32)) - (size.X / 2);
        y = Math.Clamp(point.Y, 32, Math.Max(32, size.Y - 32)) - (size.Y / 2);
    }
}
