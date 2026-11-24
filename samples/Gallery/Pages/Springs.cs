// Springs: a spring lab. Pick a spring or make one, see the path it takes, then click on the stage to send the puck
// there, or hold and drag and it chases the pointer. Click again before it lands and it turns without a jolt, as
// every spring in gpu-cs does. A trail of dots follows on slower springs; the tiles under the stage take their hover
// colour on the same spring.

using GpuCs;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class SpringsPage(GalleryApp app)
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
                _settle = time + 0.005;
        }
        _overshoot = Math.Max(0, high - 1);
        _curve.Set(_values);
        _curve.SetRange(-0.05f, Math.Max(1.15f, (float)high + 0.05f));
        _curveMade = true;
    }

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        if (!_curveMade)
            MakeCurve();
        Header(
            ui,
            "SHOWCASE",
            "Springs",
            "A spring lab. Pick a spring or make your own and see the path it takes. Click on the stage to send the " +
            "puck there, or hold and drag and it chases the pointer; click again before it lands and it turns " +
            "without a jolt.");

        SpringSpec spec = Spec;
        bool narrow = ui.Below(GalleryApp.Wide);
        ColorF cardShadow = new(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Row(
            key: 2,
            fillWidth: true,
            height: 560,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            clip: true,
            shadow: new BoxShadow(0, 1, 2, cardShadow)))
        {
            // The spring.
            using (ui.Column(
                key: 1,
                width: narrow ? 270 : 320,
                fillHeight: true,
                padding: 22,
                gap: 16,
                border: (new Edges(0, 0, 1, 0), theme.Border)))
            {
                ui.Text("The spring", key: 1, fontSize: Look.Lead, bold: true);
                using (ui.Segmented(key: 2, label: "Spring", fillWidth: true))
                {
                    for (int i = 0; i < Presets.Length; i++)
                        ui.Segment(_preset == i, PickPresetCommand(i), Presets[i], key: i + 1, grow: true);
                }
                SpecSlider(ui, 3, "Duration", _duration, seconds: true);
                SpecSlider(ui, 4, "Bounce", _bounce, seconds: false);

                // Its path: from where it was (0) to where it's going (1) over a second and a half.
                using (ui.Column(
                    key: 5,
                    fillWidth: true,
                    height: 150,
                    padding: new Edges(0, 12, 0, 8),
                    radius: Look.ControlRadius,
                    fill: theme.Background,
                    border: (1, theme.Border),
                    clip: true))
                {
                    // A line at the target, 1, on the 130 px plot under the 12 px padding.
                    float top = _curve.YOf(1);
                    ui.Box(
                        key: 1,
                        role: Role.Decoration,
                        fillWidth: true,
                        height: 1,
                        fill: theme.Border,
                        absolute: (0, 12 + ((1 - top) * 130)));
                    float fillAlpha = theme.IsDark ? 0.28f : 0.18f;
                    ui.Plot(
                        _curve,
                        2.25f,
                        fillAlpha,
                        key: 2,
                        label: "The spring's path from start to target over 1.5 seconds",
                        fillWidth: true,
                        height: 130,
                        textColor: theme.Accent,
                        animate: theme.Spring);
                }
                using (ui.Row(key: 6, gap: 24))
                {
                    Fact(ui, 1, "Settles in", ui.Format($"{_settle:0.00} s"));
                    Fact(ui, 2, "Goes past by", ui.Format($"{_overshoot * 100:0}%"));
                }
                ui.Text(
                    ui.Format($"new SpringSpec({_duration.Value:0.00}, {_bounce.Value:0.00})"),
                    key: 7,
                    fontSize: Look.Small,
                    textColor: theme.MutedText,
                    padding: (10, 6),
                    radius: 8,
                    fill: theme.Hover);
            }

            // The stage.
            using (ui.Column(key: 2, grow: true, fillHeight: true))
            {
                using (ui.Column(
                    key: 1,
                    role: Role.Group,
                    label: "Stage: click or drag to send the puck",
                    grow: true,
                    fillWidth: true,
                    clip: true).OnDrag(_drag, MovePuckCommand))
                {
                    // A three by three grid of dots round the centre, to see the motion against.
                    for (int i = 0; i < 9; i++)
                    {
                        int column = (i % 3) - 1;
                        int row = (i / 3) - 1;
                        ui.Box(
                            key: 100 + i,
                            role: Role.Decoration,
                            size: 6,
                            radius: 3,
                            fill: theme.Border).Pin(Align.Center, Align.Center, column * 140, row * 110);
                    }
                    // Where it's going.
                    ui.Box(
                        key: 1,
                        role: Role.Decoration,
                        size: 64,
                        radius: 32,
                        border: (2, theme.Accent.WithAlpha(0.45f))).Pin(Align.Center, Align.Center, _targetX, _targetY);
                    // The trail, each smaller, fainter and on a slower spring than the one before.
                    for (int i = Trail; i >= 1; i--)
                    {
                        float size = 40 - (i * 6);
                        ColorF fill = Look.Partner(_app.Accent).WithAlpha(0.55f - (i * 0.1f));
                        SpringSpec slower = new(spec.Duration * (1 + (0.35 * i)), spec.Bounce);
                        ui.Box(
                            key: 10 + i,
                            role: Role.Decoration,
                            size: size,
                            radius: size / 2,
                            fill: fill,
                            animate: slower).Pin(Align.Center, Align.Center, _targetX, _targetY);
                    }
                    ui.Box(
                        key: 2,
                        role: Role.Decoration,
                        size: 48,
                        radius: 24)
                        .Pin(Align.Center, Align.Center, _targetX, _targetY)
                        .LinearGradient(theme.Accent, Look.Partner(_app.Accent), 135)
                        .Shadow(0, 6, 18, theme.Accent.WithAlpha(0.4f))
                        .Animate(spec);
                    ui.Text(
                        ui.Format($"{_sends} sent"),
                        key: 3,
                        role: Role.Decoration,
                        fontSize: Look.Small,
                        textColor: theme.MutedText).Pin(Align.Start, Align.Start, 16, 14);
                }

                // Hover colour on the same spring.
                using (ui.Row(
                    key: 2,
                    fillWidth: true,
                    gap: 10,
                    padding: 16,
                    alignItems: Align.Center,
                    border: (new Edges(0, 1, 0, 0), theme.Border)))
                {
                    ui.Text("Hover", key: 1, width: 52, fontSize: Look.Small, textColor: theme.MutedText);
                    for (int i = 0; i < Tiles; i++)
                    {
                        ui.Box(
                            key: 10 + i,
                            role: Role.Decoration,
                            share: true,
                            height: 40,
                            radius: Look.ControlRadius,
                            fill: theme.Hover,
                            hoverFill: Look.Accents[i % Look.Accents.Length]).PaintSpring(spec);
                    }
                }
            }
        }
    }

    private void SpecSlider(Ui<Command> ui, int key, string label, SliderState state, bool seconds)
    {
        Theme theme = ui.Theme;
        using (ui.Column(key: key, gap: 6, fillWidth: true))
        {
            using (ui.Row(key: 1))
            {
                ui.Text(label, key: 1, grow: true, fontSize: Look.Small, bold: true, role: Role.Decoration);
                ReadOnlySpan<char> value = seconds
                    ? ui.Format($"{state.Value:0.00} s")
                    : ui.Format($"{state.Value:0.00}");
                ui.Text(value, key: 2, fontSize: Look.Small, textColor: theme.MutedText);
            }
            ui.Slider(state, TuneCommand, key: 2, fillWidth: true, label: label);
        }
    }

    private static void Fact(Ui<Command> ui, int key, string name, ReadOnlySpan<char> value)
    {
        Theme theme = ui.Theme;
        using (ui.Column(key: key, gap: 2))
        {
            ui.Text(name, key: 1, fontSize: Look.Caption, textColor: theme.MutedText);
            ui.Text(value, key: 2, fontSize: Look.Heading, bold: true);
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
            return;
        Vector2Clamp(_drag.Point, _drag.Size, out _targetX, out _targetY);
        if (_drag.Phase == DragPhase.Down)
            _sends++;
    }

    // The target from the stage's centre, kept 32 px inside its edges.
    private static void Vector2Clamp(
        System.Numerics.Vector2 point, System.Numerics.Vector2 size, out float x, out float y)
    {
        x = Math.Clamp(point.X, 32, Math.Max(32, size.X - 32)) - (size.X / 2);
        y = Math.Clamp(point.Y, 32, Math.Max(32, size.Y - 32)) - (size.Y / 2);
    }
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private SpringsPage? _springsPage;

    private void ShowSprings(Ui<Command> ui) => (_springsPage ??= new(this)).Render(ui);

    private static void UpdateSprings(Msg msg)
    {
    }
}
