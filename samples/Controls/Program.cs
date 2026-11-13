// Controls: a sample. Checkboxes, switches, sliders, a dropdown, per-row popup menus inside a
// scrolling list (popups paint above everything and are not clipped by the list), and tooltips.
//
//   (no args)          interactive
//   --bench <seconds>  drive the real input path, print app-side counters and quit. One of:
//     --slide          hold the volume slider's knob and sweep it end to end and back once a second
//                      (1000 Hz pointer moves, one per event batch)
//     --menu           open the font dropdown with a click every 0.5 s, then close it 0.25 s later
//                      (alternately by a press outside it and by Escape)
//     --tooltip        rest the pointer on the help text for 1 s, then move it off for 1 s; counts
//                      frames presented while the tooltip is pending, and when it appears
//   --immediate        present without vsync (benchmarking)
//
// Keys: Tab / Shift+Tab move focus, Space / Enter toggle, arrows / Page / Home / End move a focused
// slider, Esc closes a popup, then quits.

using System.Diagnostics;
using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

double bench = 0;
var mode = BenchMode.None;
var pacing = GpuCs.Graphics.WebGpu.PresentPacing.Fifo;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--bench": bench = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--slide": mode = BenchMode.Slide; break;
        case "--menu": mode = BenchMode.Menu; break;
        case "--tooltip": mode = BenchMode.Tooltip; break;
        case "--immediate": pacing = GpuCs.Graphics.WebGpu.PresentPacing.Immediate; break;
    }
}
if (bench > 0 && mode == BenchMode.None) mode = BenchMode.Slide;

return DesktopHost.Run(new ControlsApp(bench, mode), new DesktopOptions { Title = "gpu-cs · Controls", Width = 900, Height = 640, Pacing = pacing });

public enum BenchMode : byte { None, Slide, Menu, Tooltip }

public enum Act : byte { None, Wrap, Numbers, Dark, Motion, Volume, Zoom, OpenFont, PickFont, CloseFont, Save, Reset, OpenRow, CloseRow, Rename, Duplicate, Delete }

public readonly record struct Msg(Act Action, int Id = 0);

public sealed class ControlsApp(double benchSeconds, BenchMode benchMode) : UiApp<Msg>
{
    private static readonly ColorF DarkCard = ColorF.FromRgb(0x1C1D24);
    private static readonly ColorF LightCard = ColorF.FromRgb(0x2B2E3A);
    private static readonly ColorF RowHover = ColorF.FromRgb(0x2A2C36);
    private static readonly ColorF Button = ColorF.FromRgb(0x2A2C36);
    private static readonly ColorF ButtonHover = ColorF.FromRgb(0x353845);
    private static readonly ColorF Muted = ColorF.FromRgb(0x8A8D9A);
    private static readonly ColorF Danger = ColorF.FromRgb(0xFF5C7A);

    private static readonly string[] Fonts = ["Noto Sans", "Inter", "Source Sans 3", "IBM Plex Sans", "Fira Sans"];
    private static readonly string[] Names = ["build.log", "release-notes.md", "layout.cs", "glyph-atlas.png", "spring.cs", "scroll.cs",
        "focus.cs", "render-thread.cs", "commit.cs", "frame-budget.md", "shader.wgsl", "cache.cs"];

    // App state.
    private bool _wrap = true, _numbers, _dark = true, _motion;
    private readonly SliderState _volume = new(0, 100, 40, step: 1);
    private readonly SliderState _zoom = new(50, 200, 100, step: 10);
    private int _font;
    private bool _fontOpen;
    private int _menuRow = -1;
    private readonly List<int> _rows = new(64);
    private int _nextRow;
    private int _saves;

    // Bench.
    private double _benchStart = double.PositiveInfinity, _benchEnd = double.PositiveInfinity, _nextStep = double.PositiveInfinity;
    private int _step;
    private bool _reported, _halfMarked;
    private int _rendersAtStart, _rendersAtHalf;
    private long _allocAtStart, _allocAtHalf, _renderAllocAtHalf;
    private readonly SampleWindow _updateMs = new();
    private long _maxUpdateAlloc;
    private int _received;                      // messages of the benched kind (volume changes, font opens/closes)
    private int _moves;
    private float _x0, _x1, _y;                  // slide: knob travel; menu: the dropdown's centre
    private long _sampledFrame = -1;
    private int _frames;
    // Tooltip bench.
    private double _hoverAt, _shownAt;
    private long _framesAtHover, _framesAtShow;
    private int _cycles, _framesWhilePending, _framesWhileShown;
    private readonly SampleWindow _showDelayMs = new();

    protected override void Started(UiContext ui)
    {
        _ = Danger; // run the palette's static constructor now (NativeAOT runs it lazily, allocating once)
        for (int i = 0; i < 40; i++) _rows.Add(_nextRow++);
        if (benchSeconds > 0)
        {
            _benchStart = ui.Now + 1.0;
            _benchEnd = _benchStart + benchSeconds;
            _nextStep = _benchStart;
            Console.WriteLine(benchMode switch
            {
                BenchMode.Slide => $"[bench] dragging the volume slider end to end and back once a second (1000 Hz moves) for {benchSeconds:F1}s",
                BenchMode.Menu => $"[bench] opening and closing the font dropdown twice a second for {benchSeconds:F1}s",
                _ => $"[bench] hovering the help text 1 s on, 1 s off for {benchSeconds:F1}s",
            });
        }
    }

    protected override void Render(Ui<Msg> ui)
    {
        ColorF card = _dark ? DarkCard : LightCard;
        ui.Root.Direction(Axis.Row).Padding(20).Gap(20);

        using (ui.Column().Key(1).Width(360).Padding(16).Gap(8).Fill(card).Radius(10).Begin())
        {
            ui.Text("Settings").Bold().FontSize(18);
            ui.Checkbox(_wrap, new Msg(Act.Wrap), "Wrap long lines").Key(10);
            ui.Checkbox(_numbers, new Msg(Act.Numbers), "Show line numbers").Key(11);
            ui.Switch(_dark, new Msg(Act.Dark), "Dark panels").Key(12);
            ui.Switch(_motion, new Msg(Act.Motion), "Reduce motion").Key(13);

            using (ui.Row().Key(14).Gap(10).AlignItems(Align.Center).Padding(4, 6).Begin())
            {
                ui.Text("Volume").Key("label").Width(64);
                ui.Slider(_volume, new Msg(Act.Volume)).Key(1).LabelledBy("label").Grow();
                ui.Text($"{_volume.Value:F0}").Width(36).TextAlign(TextAlign.End);
            }
            using (ui.Row().Key(15).Gap(10).AlignItems(Align.Center).Padding(4, 6).Begin())
            {
                ui.Text("Zoom").Key("label").Width(64);
                ui.Slider(_zoom, new Msg(Act.Zoom)).Key(1).LabelledBy("label").Grow();
                ui.Text($"{_zoom.Value:F0}%").Width(36).TextAlign(TextAlign.End);
            }

            using (ui.Row().Key(16).Gap(10).AlignItems(Align.Center).Padding(4, 6).Begin())
            {
                ui.Text("Font").Width(64);
                using (ui.Row().Key(2).Grow().Height(30).Padding(10, 0).AlignItems(Align.Center).Radius(6)
                    .Fill(Ui<Msg>.FieldFill).Border(1, Ui<Msg>.FieldBorder).HoverFill(Button)
                    .OnClick(new Msg(_fontOpen ? Act.CloseFont : Act.OpenFont)).Tooltip("Font used by the editor").Begin())
                {
                    ui.Text(Fonts[_font]).Grow().Ellipsis();
                    ui.Text("v").TextColor(Muted);
                    if (_fontOpen)
                        using (ui.Popup().Key(3).OnDismiss(new Msg(Act.CloseFont)).Begin())
                            for (int i = 0; i < Fonts.Length; i++)
                                ui.Text(Fonts[i]).Key(i).Padding(8, 6).Radius(5).HoverFill(RowHover)
                                    .TextColor(i == _font ? Ui<Msg>.AccentColor : Ui<Msg>.DefaultTextColor)
                                    .OnClick(new Msg(Act.PickFont, i));
                }
            }

            using (ui.Row().Key(17).Gap(8).Padding(4, 10).Begin())
            {
                ui.Text("Save").Padding(14, 7).Radius(6).Fill(Ui<Msg>.AccentColor).OnClick(new Msg(Act.Save)).Tooltip("Write the settings to disk");
                ui.Text("Reset").Padding(14, 7).Radius(6).Fill(Button).HoverFill(ButtonHover).OnClick(new Msg(Act.Reset))
                    .Tooltip("Put every setting back to its default. Rows in the list are kept.");
            }
            ui.Text(_saves == 0 ? "Not saved yet" : "Saved").Key(18).TextColor(Muted);
            ui.Spacer();
            ui.Text("What is this?").Key(19).TextColor(Muted).Padding(4)
                .Tooltip("Each row in the list has a menu. Menus and tooltips are popups: they paint above everything and are not clipped by the list.");
        }

        using (ui.Column().Key(2).Grow().Padding(8).Gap(2).Fill(card).Radius(10).Scroll().Scrollbars().Begin())
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                int id = _rows[i];
                using (ui.Row().Key(id).Height(36).Padding(10, 0).Gap(8).AlignItems(Align.Center).Radius(6).HoverFill(RowHover).Begin())
                {
                    ui.Text($"{Names[id % Names.Length]} ({id})").Grow().Ellipsis();
                    using (ui.Box().Key(-1).Size(28, 24).Center().Radius(5).HoverFill(ButtonHover)
                        .OnClick(new Msg(_menuRow == id ? Act.CloseRow : Act.OpenRow, id)).Tooltip("Actions").Begin())
                    {
                        ui.Text("...").TextColor(Muted);
                        if (_menuRow == id)
                            using (ui.Popup(PopupPlacement.Left).Key(-2).Width(140).OnDismiss(new Msg(Act.CloseRow)).Begin())
                            {
                                ui.Text("Rename").Key(1).Padding(8, 6).Radius(5).HoverFill(RowHover).OnClick(new Msg(Act.Rename, id));
                                ui.Text("Duplicate").Key(2).Padding(8, 6).Radius(5).HoverFill(RowHover).OnClick(new Msg(Act.Duplicate, id));
                                ui.Text("Delete").Key(3).Padding(8, 6).Radius(5).HoverFill(RowHover).TextColor(Danger).OnClick(new Msg(Act.Delete, id));
                            }
                    }
                }
            }
        }
    }

    protected override void Update(UiContext ui, Msg m)
    {
        switch (m.Action)
        {
            case Act.Wrap: _wrap = !_wrap; break;
            case Act.Numbers: _numbers = !_numbers; break;
            case Act.Dark: _dark = !_dark; break;
            case Act.Motion: _motion = !_motion; ui.ReducedMotion = _motion; break;
            case Act.Volume: if (benchMode == BenchMode.Slide) _received++; break; // the slider already set _volume.Value
            case Act.Zoom: break;
            case Act.OpenFont: _fontOpen = true; _menuRow = -1; if (benchMode == BenchMode.Menu) _received++; break;
            case Act.PickFont: _font = m.Id; _fontOpen = false; break;
            case Act.CloseFont: _fontOpen = false; if (benchMode == BenchMode.Menu) _received++; break;
            case Act.Save: _saves++; break;
            case Act.Reset:
                _wrap = true; _numbers = false; _dark = true; _motion = false; ui.ReducedMotion = false;
                _volume.Value = 40; _zoom.Value = 100; _font = 0;
                break;
            case Act.OpenRow: _menuRow = m.Id; _fontOpen = false; break;
            case Act.CloseRow: _menuRow = -1; break;
            case Act.Rename: _menuRow = -1; break;
            case Act.Duplicate: _rows.Insert(_rows.IndexOf(m.Id) + 1, _nextRow++); _menuRow = -1; break;
            case Act.Delete: _rows.Remove(m.Id); _menuRow = -1; break;
        }
        Invalidate();
    }

    protected override void OnKeyDown(UiContext ui, in PlatformEvent ev)
    {
        if (ev.Key == Keys.Escape && Tree.FocusedVisualId < 0 && benchSeconds == 0) ui.Quit();
    }

    // Bench -------------------------------------------------------------------------------------

    protected override double NextTick(UiContext ui) => Math.Min(_nextStep, _benchEnd);

    private int Find(params ReadOnlySpan<int> keys)
    {
        int id = ElementTree<Msg>.RootVisualId;
        foreach (int k in keys) id = Tree.FindChild(id, k);
        return id;
    }

    private static PlatformEvent Pointer(PlatformEventKind kind, float x, float y) =>
        new() { Kind = kind, Button = PointerButton.Left, X = x, Y = y, Clicks = 1, Timestamp = Stopwatch.GetTimestamp() };

    protected override void OnTick(UiContext ui)
    {
        if (_step == 0)
        {
            _rendersAtStart = RenderCount;
            _allocAtStart = GC.GetAllocatedBytesForCurrentThread();
        }
        if (!_halfMarked && ui.Now - _benchStart >= benchSeconds / 2)
        {
            _halfMarked = true;
            _allocAtHalf = GC.GetAllocatedBytesForCurrentThread();
            _renderAllocAtHalf = RenderAllocatedBytes;
            _rendersAtHalf = RenderCount;
        }
        if (ui.Now >= _benchEnd)
        {
            if (_reported) { ui.Quit(); return; }
            _reported = true;
            if (benchMode == BenchMode.Slide) ui.PostEvent(Pointer(PlatformEventKind.PointerUp, _x0, _y));
            long appNow = GC.GetAllocatedBytesForCurrentThread(); // before any report string is formatted
            Console.WriteLine($"[bench] app renders: {RenderCount - _rendersAtStart} | app thread allocated {appNow - _allocAtStart} bytes | nodes {Tree.NodeCount}");
            Console.WriteLine($"[bench] second half: {RenderCount - _rendersAtHalf} renders, app thread allocated {appNow - _allocAtHalf} bytes ({RenderAllocatedBytes - _renderAllocAtHalf} in renders)");
            switch (benchMode)
            {
                case BenchMode.Slide:
                    Console.WriteLine($"[bench] slide: {_moves} pointer moves -> {_received} volume messages over {_frames} presented frames (final value {_volume.Value:F0})");
                    break;
                case BenchMode.Menu:
                    Console.WriteLine($"[bench] menu: {_moves} clicks/keys -> {_received} open/close messages; {_frames} presented frames");
                    break;
                case BenchMode.Tooltip:
                    Console.WriteLine($"[bench] tooltip: {_cycles} hovers | shown after ms: {_showDelayMs.Compute()} | frames presented while pending: {_framesWhilePending} | while shown: {_framesWhileShown}");
                    break;
            }
            if (_updateMs.Count > 0)
                Console.WriteLine($"[bench] app update ms: {_updateMs.Compute()} | max bytes allocated by one update: {_maxUpdateAlloc}");
            _benchEnd = ui.Now + 1.0;
            _nextStep = double.PositiveInfinity;
            return;
        }

        if (ui.PresentedFrame != _sampledFrame)
        {
            if (_sampledFrame >= 0)
            {
                _frames++;
                _updateMs.Add(LastUpdateMs);
                _maxUpdateAlloc = Math.Max(_maxUpdateAlloc, LastUpdateAllocatedBytes);
            }
            _sampledFrame = ui.PresentedFrame;
        }

        switch (benchMode)
        {
            case BenchMode.Slide: SlideStep(ui); break;
            case BenchMode.Menu: MenuStep(ui); break;
            case BenchMode.Tooltip: TooltipStep(ui); break;
        }
        _step++;
    }

    // A 1000 Hz mouse: one move per millisecond, each its own event batch.
    private void SlideStep(UiContext ui)
    {
        if (_step == 0)
        {
            RectF track = Tree.LayoutRect(Find(1, 14, 1));
            _x0 = track.X + Ui<Msg>.SliderKnob / 2;
            _x1 = track.Right - Ui<Msg>.SliderKnob / 2;
            _y = track.Y + track.Height / 2;
            float at = _x0 + _volume.Fraction * (_x1 - _x0);
            ui.PostEvent(Pointer(PlatformEventKind.PointerMove, at, _y));
            ui.PostEvent(Pointer(PlatformEventKind.PointerDown, at, _y));
        }
        else
        {
            double phase = ui.Now - _benchStart;
            float u = 0.5f - 0.5f * MathF.Cos((float)(phase * 2 * Math.PI));
            ui.PostEvent(Pointer(PlatformEventKind.PointerMove, _x0 + u * (_x1 - _x0), _y));
            _moves++;
        }
        _nextStep = ui.Now + 0.001;
    }

    // Every 0.25 s: a click on the dropdown (opens it), then a press in the list's padding or Escape (closes it).
    private void MenuStep(UiContext ui)
    {
        if (_step == 0)
        {
            RectF field = Tree.LayoutRect(Find(1, 16, 2));
            _x0 = field.X + 20;
            _y = field.Y + field.Height / 2;
            RectF list = Tree.LayoutRect(Find(2));
            _x1 = list.Right - 3;
            ui.PostEvent(Pointer(PlatformEventKind.PointerMove, _x0, _y));
        }
        else if (_step % 2 == 1)
        {
            ui.PostEvent(Pointer(PlatformEventKind.PointerDown, _x0, _y));
            ui.PostEvent(Pointer(PlatformEventKind.PointerUp, _x0, _y));
            _moves++;
        }
        else if (_step % 4 == 2)
        {
            ui.PostEvent(Pointer(PlatformEventKind.PointerDown, _x1, 40));
            ui.PostEvent(Pointer(PlatformEventKind.PointerUp, _x1, 40));
            _moves++;
        }
        else
        {
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Escape, Timestamp = Stopwatch.GetTimestamp() });
            _moves++;
        }
        _nextStep = ui.Now + 0.25;
    }

    // Rest on the help text 1 s, then off it 1 s (longer than the warm-up window, so every hover waits the full delay). The app is polled every 2 ms (polling draws nothing).
    private void TooltipStep(UiContext ui)
    {
        double t = (ui.Now - _benchStart) % 2.0;
        int cycle = (int)((ui.Now - _benchStart) / 2.0);
        if (cycle >= _cycles && t < 1.0)
        {
            _cycles = cycle + 1;
            RectF help = Tree.LayoutRect(Find(1, 19));
            ui.PostEvent(Pointer(PlatformEventKind.PointerMove, help.X + 10, help.Y + help.Height / 2));
            _hoverAt = ui.Now;
            _framesAtHover = ui.PresentedFrame;
            _shownAt = 0;
        }
        else if (_shownAt == 0 && TooltipShownFor >= 0 && _hoverAt > 0)
        {
            _shownAt = ui.Now;
            _showDelayMs.Add((_shownAt - _hoverAt) * 1000);
            _framesWhilePending += (int)(ui.PresentedFrame - _framesAtHover);
            _framesAtShow = ui.PresentedFrame;
        }
        else if (t >= 1.0 && _hoverAt > 0)
        {
            if (_shownAt > 0) _framesWhileShown += (int)(ui.PresentedFrame - _framesAtShow);
            _hoverAt = 0;
            ui.PostEvent(Pointer(PlatformEventKind.PointerMove, Tree.LayoutRect(Find(2)).Right - 3, 40));
        }
        _nextStep = ui.Now + 0.002;
    }
}
