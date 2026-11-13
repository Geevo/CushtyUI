using System.Numerics;
using GpuCs;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Graphics.WebGpu;
using GpuCs.Motion;
using GpuCs.Platform;

// SpringShapes: several independently animated shapes driven by springs on the render thread.
//   click a pill        -> toggles it between lanes (retarget mid-flight to see continuity)
//   click empty space   -> the puck springs to the cursor (click repeatedly to retarget)
//   hover               -> colour springs
//   space               -> toggle every pill;  R -> reduced motion;  Esc -> quit
//   --bench <seconds>   -> scripted continuous retargeting, then exit with a summary
//   --mailbox | --immediate  -> alternative present modes (default FIFO/vsync)

double bench = 0;
var pacing = PresentPacing.Fifo;
bool reduced = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--bench": bench = i + 1 < args.Length ? double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture) : 5; break;
        case "--mailbox": pacing = PresentPacing.Mailbox; break;
        case "--immediate": pacing = PresentPacing.Immediate; break;
        case "--reduced-motion": reduced = true; break;
    }
}

return DesktopHost.Run(new SpringShapesApp(bench, reduced), new DesktopOptions { Title = "gpu-cs · SpringShapes", Pacing = pacing });

sealed class SpringShapesApp(double benchSeconds, bool reducedMotion) : DesktopApp
{
    private const int PuckId = 1;
    private const int LaneBase = 100;
    private const int PillBase = 200;
    private const float PuckSize = 44;

    private static readonly SpringSpec[] Springs =
    [
        new(0.45, 0),      // smooth (critically damped)
        new(0.30, 0.15),   // snappy
        new(0.50, 0.35),   // bouncy
        new(0.80, -0.4),   // heavy, over-damped
        new(0.60, 0.6),    // very bouncy
    ];

    private static readonly ColorF[] Colors =
    [
        ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0x2BD4A4), ColorF.FromRgb(0xFFB020),
        ColorF.FromRgb(0xB07CFF), ColorF.FromRgb(0xFF5A6E),
    ];

    private readonly bool[] _up = new bool[Springs.Length];
    private int _hovered = -1;
    private double _benchEnd;
    private double _nextBenchStep;
    private int _benchStep;
    private Vector2 _puck;

    public override void OnStart(UiContext ui)
    {
        ui.ReducedMotion = reducedMotion;
        for (int i = 0; i < Springs.Length; i++)
        {
            ui.CreateVisual(LaneBase + i);
            ui.SetFill(LaneBase + i, new ColorF(1, 1, 1, 0.05f));
            ui.Set(LaneBase + i, VisualProperty.CornerRadius, new Vector4(18));
        }
        for (int i = 0; i < Springs.Length; i++)
        {
            int id = PillBase + i;
            ui.CreateVisual(id);
            ui.SetFill(id, Colors[i]);
            ui.Set(id, VisualProperty.CornerRadius, new Vector4(14));
            ui.Set(id, VisualProperty.BorderWidth, new Vector4(1));
            ui.Set(id, VisualProperty.BorderColor, new Vector4(1, 1, 1, 0.25f));
        }
        ui.CreateVisual(PuckId);
        ui.SetFill(PuckId, ColorF.FromRgb(0xF2F2F7));
        ui.Set(PuckId, VisualProperty.CornerRadius, new Vector4(PuckSize / 2));
        ui.Set(PuckId, VisualProperty.BorderWidth, new Vector4(3));
        ui.Set(PuckId, VisualProperty.BorderColor, ColorF.FromRgb(0x4F8CFF).ToVector4());
        _puck = new Vector2(ui.Width * 0.5f, 60);

        Layout(ui, animate: false);
        if (benchSeconds > 0)
        {
            _benchEnd = ui.Now + benchSeconds;
            _nextBenchStep = ui.Now + 0.2;
            Console.WriteLine($"[bench] scripted retargeting for {benchSeconds:F1}s");
        }
    }

    public override void OnResize(UiContext ui) => Layout(ui, animate: false);

    private RectF Lane(UiContext ui, int i)
    {
        const float margin = 32, gap = 20;
        float laneW = MathF.Min(140, (ui.Width - 2 * margin - gap * (Springs.Length - 1)) / Springs.Length);
        float total = laneW * Springs.Length + gap * (Springs.Length - 1);
        float x = (ui.Width - total) * 0.5f + i * (laneW + gap);
        return new RectF(x, 110, laneW, MathF.Max(120, ui.Height - 140));
    }

    private RectF Pill(UiContext ui, int i)
    {
        RectF lane = Lane(ui, i);
        const float inset = 8, h = 64;
        float y = _up[i] ? lane.Y + inset : lane.Bottom - inset - h;
        return new RectF(lane.X + inset, y, lane.Width - inset * 2, h);
    }

    private void Layout(UiContext ui, bool animate)
    {
        for (int i = 0; i < Springs.Length; i++)
        {
            ui.SetBounds(LaneBase + i, Lane(ui, i));
            if (animate) ui.AnimateBounds(PillBase + i, Pill(ui, i), Springs[i]);
            else ui.SetBounds(PillBase + i, Pill(ui, i));
        }
        _puck = Vector2.Clamp(_puck, new Vector2(PuckSize / 2), new Vector2(ui.Width, ui.Height) - new Vector2(PuckSize / 2));
        ui.SetBounds(PuckId, RectF.FromCenter(_puck.X, _puck.Y, PuckSize, PuckSize));
    }

    private void TogglePill(UiContext ui, int i)
    {
        _up[i] = !_up[i];
        ui.AnimateBounds(PillBase + i, Pill(ui, i), Springs[i]);
    }

    private void MovePuck(UiContext ui, float x, float y)
    {
        _puck = new Vector2(x, y);
        ui.AnimateBounds(PuckId, RectF.FromCenter(x, y, PuckSize, PuckSize), SpringSpec.Snappy);
    }

    public override void OnEvent(UiContext ui, in PlatformEvent ev)
    {
        switch (ev.Kind)
        {
            case PlatformEventKind.PointerDown when ev.Button == PointerButton.Left:
            {
                int hit = ui.HitTest(ev.X, ev.Y);
                if (hit >= PillBase && hit < PillBase + Springs.Length) TogglePill(ui, hit - PillBase);
                else MovePuck(ui, ev.X, ev.Y);
                break;
            }
            case PlatformEventKind.PointerMove:
            case PlatformEventKind.PointerLeave:
            {
                int hit = ev.Kind == PlatformEventKind.PointerLeave ? -1 : ui.HitTest(ev.X, ev.Y);
                int pill = hit >= PillBase && hit < PillBase + Springs.Length ? hit - PillBase : -1;
                if (pill != _hovered)
                {
                    if (_hovered >= 0) ui.AnimateFill(PillBase + _hovered, Colors[_hovered], SpringSpec.Smooth);
                    if (pill >= 0) ui.AnimateFill(PillBase + pill, Lighten(Colors[pill]), new SpringSpec(0.2));
                    _hovered = pill;
                }
                break;
            }
            case PlatformEventKind.KeyDown when !ev.Repeat:
                if (ev.Key == Keys.Escape) ui.Quit();
                else if (ev.Key == Keys.Space) for (int i = 0; i < Springs.Length; i++) TogglePill(ui, i);
                else if (ev.Key == 'r')
                {
                    ui.ReducedMotion = !ui.ReducedMotion;
                    Console.WriteLine($"[app] reduced motion {(ui.ReducedMotion ? "on" : "off")}");
                }
                break;
        }
    }

    private const double IdleTail = 6; // the over-damped lane (bounce -0.4) needs ~3.5 s to settle

    public override double NextTimer(UiContext ui) => benchSeconds > 0
        ? Math.Min(_nextBenchStep, ui.Now < _benchEnd ? _benchEnd : _benchEnd + IdleTail)
        : double.PositiveInfinity;

    public override void OnTimer(UiContext ui)
    {
        if (ui.Now >= _benchEnd + IdleTail)
        {
            ui.Quit();
            return;
        }
        if (ui.Now >= _benchEnd)
        {
            // Stop retargeting; springs settle, then the render thread should go fully idle.
            Console.WriteLine($"[bench] retargeting stopped; observing {IdleTail:F0}s idle tail (expect no further frames once settled)");
            _nextBenchStep = double.PositiveInfinity;
            return;
        }
        // Retarget a pill every step, often mid-flight, and fling the puck around.
        TogglePill(ui, _benchStep % Springs.Length);
        float t = _benchStep * 0.7f;
        MovePuck(ui, ui.Width * (0.5f + 0.4f * MathF.Sin(t)), ui.Height * (0.5f + 0.35f * MathF.Cos(t * 1.3f)));
        _benchStep++;
        _nextBenchStep = ui.Now + 0.15;
    }

    private static ColorF Lighten(ColorF c) => new(c.R + (1 - c.R) * 0.35f, c.G + (1 - c.G) * 0.35f, c.B + (1 - c.B) * 0.35f, c.A);
}
