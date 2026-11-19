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
    private static readonly string[] SpPresets = ["Smooth", "Snappy", "Bouncy", "Your own"];
    private static readonly SpringSpec[] SpPresetSpecs = [SpringSpec.Smooth, SpringSpec.Snappy, SpringSpec.Bouncy];
    private const int SpCurvePoints = 120;
    private const int SpTrail = 4;
    private const int SpTiles = 6;
    private const double SpCurveSeconds = 1.5;

    private int _spPreset = 2;
    private readonly SliderState _spDuration = new(0.1f, 1.5f, (float)SpringSpec.Bouncy.Duration, step: 0.05f);
    private readonly SliderState _spBounce = new(-0.8f, 0.8f, (float)SpringSpec.Bouncy.Bounce, step: 0.05f);
    private readonly PlotSeries _spCurve = new(SpCurvePoints);
    private readonly float[] _spValues = new float[SpCurvePoints];
    private readonly PointerDrag _spDrag = new();
    // The puck's target from the stage's centre.
    private float _spX;
    private float _spY;
    private int _spSends;
    private double _spSettle;
    private double _spOvershoot;
    private bool _spCurveMade;

    private SpringSpec SpSpec => new(_spDuration.Value, _spBounce.Value);

    // The path from 0 to 1 over a second and a half, how long it takes to stay within 0.5% and how far past it goes.
    private void SpMakeCurve()
    {
        SpringSpec spec = SpSpec;
        double high = 0;
        _spSettle = 0;
        for (int i = 0; i < SpCurvePoints; i++)
        {
            Spring.Evaluate(spec, -1, 0, SpCurveSeconds * i / (SpCurvePoints - 1), out double x, out _);
            _spValues[i] = (float)(1 + x);
            high = Math.Max(high, 1 + x);
        }
        // The last time in the first 4 s, in steps of 5 ms, that it is still more than 0.5% away.
        for (double time = 0; time < 4; time += 0.005)
        {
            Spring.Evaluate(spec, -1, 0, time, out double x, out _);
            if (Math.Abs(x) > 0.005)
                _spSettle = time + 0.005;
        }
        _spOvershoot = Math.Max(0, high - 1);
        _spCurve.Set(_spValues);
        _spCurve.SetRange(-0.05f, Math.Max(1.15f, (float)high + 0.05f));
        _spCurveMade = true;
    }

    private void SpringsPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        if (!_spCurveMade)
            SpMakeCurve();
        Header(
            ui,
            "SHOWCASE",
            "Springs",
            "A spring lab. Pick a spring or make your own and see the path it takes. Click on the stage to send the " +
            "puck there, or hold and drag and it chases the pointer; click again before it lands and it turns " +
            "without a jolt.");

        SpringSpec spec = SpSpec;
        bool narrow = ui.Below(Wide);
        ColorF cardShadow = new(0, 0, 0, t.IsDark ? 0.25f : 0.04f);
        using (ui.Row().Key(2)
            .FillWidth().Height(560)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip().Shadow(0, 1, 2, cardShadow)
            .Begin())
        {
            // The spring.
            using (ui.Column().Key(1)
                .Width(narrow ? 270 : 320).FillHeight().Padding(22).Gap(16)
                .Border(new Edges(0, 0, 1, 0), t.Border)
                .Begin())
            {
                ui.Text("The spring").Key(1).FontSize(Look.Lead).Bold();
                using (ui.Segmented().Key(2).Label("Spring").FillWidth().Begin())
                {
                    for (int i = 0; i < SpPresets.Length; i++)
                        ui.Segment(_spPreset == i, new Msg(Act.SpPreset, i), SpPresets[i]).Key(i + 1).Grow();
                }
                SpSlider(ui, 3, "Duration", _spDuration, seconds: true);
                SpSlider(ui, 4, "Bounce", _spBounce, seconds: false);

                // Its path: from where it was (0) to where it's going (1) over a second and a half.
                using (ui.Box().Key(5)
                    .FillWidth().Height(150).Padding(new Edges(0, 12, 0, 8))
                    .Radius(Look.ControlRadius).Fill(t.Background).Border(1, t.Border).Clip()
                    .Begin())
                {
                    // A line at the target, 1, on the 130 px plot under the 12 px padding.
                    float top = _spCurve.YOf(1);
                    ui.Box().Key(1).Role(Role.Decoration)
                        .Absolute(0, 12 + ((1 - top) * 130)).FillWidth().Height(1)
                        .Fill(t.Border);
                    float fillAlpha = t.IsDark ? 0.28f : 0.18f;
                    ui.Plot(_spCurve, 2.25f, fillAlpha).Key(2)
                        .Label("The spring's path from start to target over 1.5 seconds")
                        .FillWidth().Height(130)
                        .TextColor(t.Accent).Animate(t.Spring);
                }
                using (ui.Row().Key(6).Gap(24).Begin())
                {
                    SpFact(ui, 1, "Settles in", ui.Format($"{_spSettle:0.00} s"));
                    SpFact(ui, 2, "Goes past by", ui.Format($"{_spOvershoot * 100:0}%"));
                }
                ui.Text(ui.Format($"new SpringSpec({_spDuration.Value:0.00}, {_spBounce.Value:0.00})")).Key(7)
                    .FontSize(Look.Small).TextColor(t.MutedText).Padding(10, 6).Radius(8).Fill(t.Hover);
            }

            // The stage.
            using (ui.Column().Key(2).Grow().FillHeight().Begin())
            {
                using (ui.Box().Key(1).Role(Role.Group).Label("Stage: click or drag to send the puck")
                    .Grow().FillWidth()
                    .Clip()
                    .OnDrag(_spDrag, new Msg(Act.SpStage))
                    .Begin())
                {
                    // A three by three grid of dots round the centre, to see the motion against.
                    for (int i = 0; i < 9; i++)
                    {
                        int column = (i % 3) - 1;
                        int row = (i / 3) - 1;
                        ui.Box().Key(100 + i).Role(Role.Decoration)
                            .Pin(Align.Center, Align.Center, column * 140, row * 110).Size(6, 6)
                            .Radius(3).Fill(t.Border);
                    }
                    // Where it's going.
                    ui.Box().Key(1).Role(Role.Decoration)
                        .Pin(Align.Center, Align.Center, _spX, _spY).Size(64, 64)
                        .Radius(32).Border(2, t.Accent.WithAlpha(0.45f));
                    // The trail, each smaller, fainter and on a slower spring than the one before.
                    for (int i = SpTrail; i >= 1; i--)
                    {
                        float size = 40 - (i * 6);
                        ColorF fill = Look.Partner(_accent).WithAlpha(0.55f - (i * 0.1f));
                        SpringSpec slower = new(spec.Duration * (1 + (0.35 * i)), spec.Bounce);
                        ui.Box().Key(10 + i).Role(Role.Decoration)
                            .Pin(Align.Center, Align.Center, _spX, _spY).Size(size, size)
                            .Radius(size / 2).Fill(fill)
                            .Animate(slower);
                    }
                    ui.Box().Key(2).Role(Role.Decoration)
                        .Pin(Align.Center, Align.Center, _spX, _spY).Size(48, 48)
                        .Radius(24).LinearGradient(t.Accent, Look.Partner(_accent), 135)
                        .Shadow(0, 6, 18, t.Accent.WithAlpha(0.4f))
                        .Animate(spec);
                    ui.Text(ui.Format($"{_spSends} sent")).Key(3).Role(Role.Decoration)
                        .Pin(Align.Start, Align.Start, 16, 14)
                        .FontSize(Look.Small).TextColor(t.MutedText);
                }

                // Hover colour on the same spring.
                using (ui.Row().Key(2)
                    .FillWidth().Gap(10).Padding(16).AlignItems(Align.Center)
                    .Border(new Edges(0, 1, 0, 0), t.Border)
                    .Begin())
                {
                    ui.Text("Hover").Key(1).Width(52).FontSize(Look.Small).TextColor(t.MutedText);
                    for (int i = 0; i < SpTiles; i++)
                    {
                        ui.Box().Key(10 + i).Role(Role.Decoration)
                            .Share().Height(40)
                            .Radius(Look.ControlRadius).Fill(t.Hover).HoverFill(Look.Accents[i % Look.Accents.Length])
                            .PaintSpring(spec);
                    }
                }
            }
        }
    }

    private static void SpSlider(Ui<Msg> ui, int key, string label, SliderState state, bool seconds)
    {
        Theme t = ui.Theme;
        using (ui.Column().Key(key).Gap(6).FillWidth().Begin())
        {
            using (ui.Row().Key(1).Begin())
            {
                ui.Text(label).Key(1).Grow().FontSize(Look.Small).Bold().Role(Role.Decoration);
                ReadOnlySpan<char> value = seconds
                    ? ui.Format($"{state.Value:0.00} s")
                    : ui.Format($"{state.Value:0.00}");
                ui.Text(value).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
            ui.Slider(state, new Msg(Act.SpSlide)).Key(2).FillWidth().Label(label);
        }
    }

    private static void SpFact(Ui<Msg> ui, int key, string name, ReadOnlySpan<char> value)
    {
        Theme t = ui.Theme;
        using (ui.Column().Key(key).Gap(2).Begin())
        {
            ui.Text(name).Key(1).FontSize(Look.Caption).TextColor(t.MutedText);
            ui.Text(value).Key(2).FontSize(Look.Heading).Bold();
        }
    }

    private void UpdateSprings(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.SpPreset:
                _spPreset = msg.Id;
                if (msg.Id < SpPresetSpecs.Length)
                {
                    _spDuration.Value = (float)SpPresetSpecs[msg.Id].Duration;
                    _spBounce.Value = (float)SpPresetSpecs[msg.Id].Bounce;
                }
                SpMakeCurve();
                break;
            case Act.SpSlide:
                _spPreset = SpPresets.Length - 1;
                SpMakeCurve();
                break;
            case Act.SpStage:
                if (_spDrag.Phase == DragPhase.Up)
                    break;
                Vector2Clamp(_spDrag.Point, _spDrag.Size, out _spX, out _spY);
                if (_spDrag.Phase == DragPhase.Down)
                    _spSends++;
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
