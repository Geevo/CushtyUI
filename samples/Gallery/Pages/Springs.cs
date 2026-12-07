// Springs: a spring lab. Pick a spring or make one, see the path it takes, then click on the stage to send the puck
// there, or hold and drag and it chases the pointer. Click again before it lands and it turns without a jolt, as
// every spring in gpu-cs does. A trail of dots follows on slower springs; the tiles under the stage take their hover
// colour on the same spring.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class SpringsPage(GalleryApp app) : GalleryView
{
    private static readonly string[] Presets = ["Smooth", "Snappy", "Bouncy", "Your own"];
    private static readonly SpringSpec[] PresetSpecs = [SpringSpec.Smooth, SpringSpec.Snappy, SpringSpec.Bouncy];
    private const int CurvePoints = 120;
    private const int Trail = 4;
    private const int Tiles = 6;
    private const double CurveSeconds = 1.5;

    private readonly GalleryApp _app = app;
    private int _preset = 2;
    private readonly SliderState _duration = new(0.1f, 1.5f, (float)SpringSpec.Bouncy.Duration, step: 0.05f);
    private readonly SliderState _bounce = new(-0.8f, 0.8f, (float)SpringSpec.Bouncy.Bounce, step: 0.05f);
    private readonly PlotSeries _curve = new(CurvePoints);
    private readonly float[] _values = new float[CurvePoints];
    private readonly PointerDrag _drag = new();
    // The puck's target from the stage's centre.
    private float _targetX;
    private float _targetY;
    private int _sends;
    private double _settle;
    private double _overshoot;
    private bool _curveMade;

    private SpringSpec Spec => new(_duration.Value, _bounce.Value);

    // The path from 0 to 1 over a second and a half, how long it takes to stay within 0.5% and how far past it goes.
    private void MakeCurve()
    {
        SpringSpec spec = Spec;
        double high = 0;
        _settle = 0;
        for (int i = 0; i < CurvePoints; i++)
        {
            Spring.Evaluate(spec, -1, 0, CurveSeconds * i / (CurvePoints - 1), out double x, out _);
            _values[i] = (float)(1 + x);
            high = Math.Max(high, 1 + x);
        }

        // The last time in the first 4 s, in steps of 5 ms, that it is still more than 0.5% away.
        for (double time = 0; time < 4; time += 0.005)
        {
            Spring.Evaluate(spec, -1, 0, time, out double x, out _);
            if (Math.Abs(x) > 0.005)
            {
                _settle = time + 0.005;
            }
        }

        _overshoot = Math.Max(0, high - 1);
        _curve.Set(_values);
        _curve.SetRange(-0.05f, Math.Max(1.15f, (float)high + 0.05f));
        _curveMade = true;
    }

    protected override void Render()
    {
        if (!_curveMade)
        {
            MakeCurve();
        }

        Header(
            "SHOWCASE",
            "Springs",
            "A spring lab. Pick a spring or make your own and see the path it takes. Click on the stage to send the " +
            "puck there, or hold and drag and it chases the pointer; click again before it lands and it turns " +
            "without a jolt.");

        SpringSpec spec = Spec;
        bool narrow = Below(GalleryApp.Wide);
        ColorF cardShadow = new(0, 0, 0, Colors.IsDark ? 0.25f : 0.04f);
        using (Row()
            .Height(560).FillWidth()
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border)
            .Shadow(new BoxShadow(0, 1, 2, cardShadow)).Clip())
        {
            // The spring.
            using (Column()
                .Width(narrow ? 270 : 320).FillHeight().Pad(22).Gap(16)
                .Border(new Edges(0, 0, 1, 0), Colors.Border))
            {
                Text("The spring").FontSize(Look.Lead).Bold();
                using (Segmented(label: "Spring").FillWidth())
                {
                    for (int i = 0; i < Presets.Length; i++)
                    {
                        Segment(_preset == i, PickPresetCommand(i), Presets[i], id: i + 1).Grow();
                    }
                }

                SpecSlider(3, "Duration", _duration, seconds: true);
                SpecSlider(4, "Bounce", _bounce, seconds: false);

                // Its path: from where it was (0) to where it's going (1) over a second and a half.
                using (Column()
                    .Height(150).FillWidth().Pad(0, 12, 0, 8)
                    .Fill(Colors.Background).Radius(Look.ControlRadius).Border(1, Colors.Border).Clip())
                {
                    // A line at the target, 1, on the 130 px plot under the 12 px padding.
                    float top = _curve.YOf(1);
                    Box(role: Role.Decoration)
                        .Height(1).FillWidth().Absolute(0, 12 + ((1 - top) * 130))
                        .Fill(Colors.Border);
                    float fillAlpha = Colors.IsDark ? 0.28f : 0.18f;
                    Plot(
                        _curve, 2.25f, fillAlpha,
                        label: "The spring's path from start to target over 1.5 seconds")
                        .Height(130).FillWidth()
                        .Animate(Colors.Spring).TextColor(Colors.Accent);
                }

                using (Row().Gap(24))
                {
                    Fact(1, "Settles in", Format($"{_settle:0.00} s"));
                    Fact(2, "Goes past by", Format($"{_overshoot * 100:0}%"));
                }

                Text(Format($"new SpringSpec({_duration.Value:0.00}, {_bounce.Value:0.00})"))
                    .Pad(10, 6)
                    .Fill(Colors.Hover).Radius(8).FontSize(Look.Small).TextColor(Colors.MutedText);
            }

            // The stage.
            using (Column().FillHeight().Grow())
            {
                using (Column(role: Role.Group, label: "Stage: click or drag to send the puck")
                    .FillWidth().Grow()
                    .Clip().OnDrag(_drag, MovePuckCommand))
                {
                    // A three by three grid of dots round the centre, to see the motion against.
                    for (int i = 0; i < 9; i++)
                    {
                        int column = (i % 3) - 1;
                        int row = (i / 3) - 1;
                        Box(id: 100 + i, role: Role.Decoration)
                            .Size(6)
                            .Fill(Colors.Border).Radius(3).Pin(Align.Center, Align.Center, column * 140, row * 110);
                    }

                    // Where it's going.
                    Box(role: Role.Decoration)
                        .Size(64)
                        .Radius(32).Border(2, Colors.Accent.WithAlpha(0.45f))
                        .Pin(Align.Center, Align.Center, _targetX, _targetY);
                    // The trail, each smaller, fainter and on a slower spring than the one before.
                    for (int i = Trail; i >= 1; i--)
                    {
                        float size = 40 - (i * 6);
                        ColorF fill = Look.Partner(_app.Accent).WithAlpha(0.55f - (i * 0.1f));
                        SpringSpec slower = new(spec.Duration * (1 + (0.35 * i)), spec.Bounce);
                        Box(id: 10 + i, role: Role.Decoration)
                            .Size(size)
                            .Fill(fill).Radius(size / 2).Animate(slower)
                            .Pin(Align.Center, Align.Center, _targetX, _targetY);
                    }

                    Box(role: Role.Decoration).Size(48).Radius(24)
                        .Pin(Align.Center, Align.Center, _targetX, _targetY)
                        .LinearGradient(Colors.Accent, Look.Partner(_app.Accent), 135)
                        .Shadow(0, 6, 18, Colors.Accent.WithAlpha(0.4f))
                        .Animate(spec);
                    Text(Format($"{_sends} sent"), role: Role.Decoration)
                        .FontSize(Look.Small).TextColor(Colors.MutedText).Pin(Align.Start, Align.Start, 16, 14);
                }

                // Hover colour on the same spring.
                using (Row()
                    .FillWidth().Pad(16).Gap(10).ItemsCenter()
                    .Border(new Edges(0, 1, 0, 0), Colors.Border))
                {
                    Text("Hover").Width(52).FontSize(Look.Small).TextColor(Colors.MutedText);
                    for (int i = 0; i < Tiles; i++)
                    {
                        Box(id: 10 + i, role: Role.Decoration)
                            .Height(40).Share()
                            .Fill(Colors.Hover).HoverFill(Look.Accents[i % Look.Accents.Length])
                            .Radius(Look.ControlRadius).PaintSpring(spec);
                    }
                }
            }
        }
    }

    private void SpecSlider(int key, string label, SliderState state, bool seconds)
    {
        using (Column(id: key).FillWidth().Gap(6))
        {
            using (Row())
            {
                Text(label, role: Role.Decoration).Grow().FontSize(Look.Small).Bold();
                ReadOnlySpan<char> value = seconds
                    ? Format($"{state.Value:0.00} s")
                    : Format($"{state.Value:0.00}");
                Text(value).FontSize(Look.Small).TextColor(Colors.MutedText);
            }

            Slider(state, TuneCommand, label: label).FillWidth();
        }
    }

    private void Fact(int key, string name, ReadOnlySpan<char> value)
    {
        using (Column(id: key).Gap(2))
        {
            Text(name).FontSize(Look.Caption).TextColor(Colors.MutedText);
            Text(value).FontSize(Look.Heading).Bold();
        }
    }

    [Command]
    private void PickPreset(int preset)
    {
        _preset = preset;
        if (preset < PresetSpecs.Length)
        {
            _duration.Value = (float)PresetSpecs[preset].Duration;
            _bounce.Value = (float)PresetSpecs[preset].Bounce;
        }

        MakeCurve();
    }

    // A slider moved: the spring is the user's own now.
    [Command]
    private void Tune()
    {
        _preset = Presets.Length - 1;
        MakeCurve();
    }

    [Command]
    private void MovePuck()
    {
        if (_drag.Phase == DragPhase.Up)
        {
            return;
        }

        Vector2Clamp(_drag.Point, _drag.Size, out _targetX, out _targetY);
        if (_drag.Phase == DragPhase.Down)
        {
            _sends++;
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
