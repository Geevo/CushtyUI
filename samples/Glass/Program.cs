// Glass: a sample. Glass controls over a moving picture: tabs whose underline stretches, settings with
// switches and sliders that change the glass, a round player button that morphs into a panel, a liquid cluster of
// buttons that run together and come apart, and notifications.
//
//   (no args)               interactive
//   --perf                  headless: GPU and CPU time per frame for 0, 1, 4 and 16 glass cards over the moving
//                           picture, at scale 1 and 2 (VK_DRIVER_FILES picks the GPU)
//   --shot <file.png> [light] [2x]
//                           headless: render the sample with everything open (after it settles) to a PNG
//
// Keys: Tab / Shift+Tab move focus, Space / Enter press, Esc quits.

using System.Diagnostics;
using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

if (args.Length > 0 && args[0] == "--perf") return GlassPerf.Run();
if (args.Length > 1 && args[0] == "--shot") return GlassPerf.Shot(args[1], Array.IndexOf(args, "light") > 1, Array.IndexOf(args, "2x") > 1 ? 2 : 1,
    Array.IndexOf(args, "frosted") > 1 ? 1 : Array.IndexOf(args, "clear") > 1 ? 2 : 0);
return DesktopHost.Run(new GlassApp(), new DesktopOptions { Title = "gpu-cs · Glass", Width = GlassApp.Width, Height = GlassApp.Height });

public enum Act : byte { None, Tab, Look, Dark, Solid, Motion, Blur, Bend, OpenPlayer, ClosePlayer, Volume, Cluster, Notify, Dismiss, Play }

public readonly record struct Msg(Act Action, int Id = 0);

public sealed class GlassApp(int perfCards = -1, bool light = false, int look = 0) : UiApp<Msg>
{
    public const int Width = 1100, Height = 720;
    private static readonly string[] TabNames = ["Listen now", "Browse", "Radio", "Library"];
    private static readonly string[] Notes = ["Download finished", "New episode out", "Synced 12 songs", "Back online", "Playlist updated"];

    private int _tab;
    private bool _dark = !light, _solid, _motion, _player, _cluster, _playing;
    // The sliders start at the theme's look.
    private static readonly string[] LookNames = ["Liquid", "Frosted", "Clear"];
    private int _look = look;
    private readonly SliderState _blur = new(0, 30, Look(Theme.Dark.Glass, look).Blur, step: 1);
    private readonly SliderState _bend = new(0, 60, Look(Theme.Dark.Glass, look).Depth, step: 1);
    private readonly SliderState _volume = new(0, 100, 60, step: 1);
    private readonly List<int> _notes = new(8);
    private int _nextNote;

    protected override void Started(UiContext ui) => Theme = _dark ? Theme.Dark : Theme.Light;

    protected override void Render(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        Picture(ui);
        if (perfCards >= 0)
        {
            PerfCards(ui, perfCards);
            return;
        }
        GlassStyle look = Look(t.Glass, _look) with { Blur = _blur.Value, Depth = _bend.Value };

        // Tabs on a glass bar along the top.
        using (ui.Row().Key(10).Absolute(24, 20).Width(Width - 48).Height(56).Padding(16, 0).Gap(16).AlignItems(Align.Center)
            .Radius(28).Glass(look).Begin())
        {
            ui.Text("Glass").Key(1).Bold().FontSize(20);
            using (ui.Tabs().Key(2).Grow().Label("Sections").Begin())
                for (int i = 0; i < TabNames.Length; i++)
                    ui.Tab(TabNames[i], i == _tab, new Msg(Act.Tab, i)).Key(i);
        }

        // Settings.
        using (ui.Column().Key(20).Absolute(24, 100).Width(320).Padding(18).Gap(10).Radius(22).Glass(look).Begin())
        {
            ui.Text("Appearance").Key(1).Bold().FontSize(17);
            ui.Switch(_dark, new Msg(Act.Dark), "Dark").Key(2);
            ui.Switch(_solid, new Msg(Act.Solid), "Reduce transparency").Key(3);
            ui.Switch(_motion, new Msg(Act.Motion), "Reduce motion").Key(4);
            using (ui.RadioGroup().Key(8).Label("Look").Direction(Axis.Row).Gap(12).Begin())
                for (int i = 0; i < LookNames.Length; i++)
                    ui.Radio(LookNames[i], i == _look, new Msg(Act.Look, i)).Key(i);
            Labelled(ui, 5, "Blur", _blur, new Msg(Act.Blur));
            Labelled(ui, 6, "Bend", _bend, new Msg(Act.Bend));
            ui.Text("Notify").Key(7).TextAlign(TextAlign.Center).Padding(14, 7).Radius(16).Fill(t.Accent).TextColor(t.OnAccent).OnClick(new Msg(Act.Notify));
        }

        // Notifications, newest on top.
        using (ui.Column().Key(30).Absolute(Width - 324, 100).Width(300).Gap(10).Animate(t.Spring).Begin())
            for (int i = _notes.Count - 1; i >= 0; i--)
            {
                int id = _notes[i];
                using (ui.Column().Key(id).Padding(14, 10).Gap(2).Radius(18).Glass(look).Animate(t.Spring)
                    .OnClick(new Msg(Act.Dismiss, id)).Tooltip("Click to dismiss").Begin())
                {
                    ui.Text(Notes[id % Notes.Length]).Key(1).Bold();
                    ui.Text("Just now").Key(2).FontSize(12).TextColor(t.MutedText);
                }
            }

        // The player: a round button that opens into a panel and closes back into it.
        if (!_player)
        {
            using (ui.Box().Key(40).Absolute(Width / 2 - 32, Height - 104).Size(64, 64).Radius(32).Glass(look).Center()
                .Morph("player").OnClick(new Msg(Act.OpenPlayer)).Tooltip("Now playing").Begin())
                ui.Text(_playing ? "❚❚" : "▶").Key(1).FontSize(22);
        }
        else
        {
            using (ui.Column().Key(41).Absolute(Width / 2 - 190, Height - 300).Size(380, 260).Padding(20).Gap(12).Radius(28)
                .Glass(look).Clip().Morph("player").Begin())
            {
                using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
                {
                    ui.Text("Now playing").Key(1).Bold().FontSize(18).Grow();
                    ui.Text("×").Key(2).FontSize(20).Padding(8, 0).Radius(14).HoverFill(t.Hover).OnClick(new Msg(Act.ClosePlayer));
                }
                ui.Text("Glass Hours").Key(2).FontSize(26).Bold();
                ui.Text("The Refractions").Key(3).TextColor(t.MutedText);
                ui.Progress(0.42f).Key(4).Label("Position");
                Labelled(ui, 5, "Volume", _volume, new Msg(Act.Volume));
                ui.Text(_playing ? "Pause" : "Play").Key(6).Padding(18, 8).Radius(18).Fill(t.Accent).TextColor(t.OnAccent)
                    .OnClick(new Msg(Act.Play));
            }
        }

        // A liquid cluster: three buttons slide out of the round one and run back into it.
        float cx = Width - 110, cy = Height - 110;
        Element<Msg> cluster = ui.Box().Key(50).Absolute(cx - 200, cy - 240).Size(260, 300).Liquid(30);
        using ((_solid ? cluster : cluster.Glass(look)).Begin())
        {
            ReadOnlySpan<string> labels = ["A", "B", "C"];
            for (int i = 0; i < 3; i++)
            {
                double angle = Math.PI * (0.5 + 0.25 * i); // up, up-left, left
                float r = _cluster ? 96 : 0;
                float x = 200 - 24 + r * (float)Math.Cos(angle), y = 240 - 24 - r * (float)Math.Sin(angle);
                using (ui.Box().Key(i + 1).Absolute(x, y).Size(48, 48).Radius(24).Fill(_solid ? t.RaisedSurface : look.Tint)
                    .Animate(new GpuCs.Motion.SpringSpec(0.5 + 0.08 * i, 0.15)).Center().Begin())
                    ui.Text(labels[i]).Key(1).Bold();
            }
            using (ui.Box().Key(4).Absolute(200 - 32, 240 - 32).Size(64, 64).Radius(32).Fill(_solid ? t.Accent : look.Tint)
                .Center().OnClick(new Msg(Act.Cluster)).Tooltip(_cluster ? "Close" : "More").Begin())
                ui.Text(_cluster ? "×" : "+").Key(1).FontSize(26);
        }
    }

    private static void Labelled(Ui<Msg> ui, int key, string label, SliderState state, Msg changed)
    {
        using (ui.Row().Key(key).Gap(10).AlignItems(Align.Center).Begin())
        {
            ui.Text(label).Key("label").Width(64);
            ui.Slider(state, changed).Key(1).LabelledBy("label").Grow();
            ui.Text($"{state.Value:F0}").Key(2).Width(30).TextAlign(TextAlign.End);
        }
    }

    // A picture that never stops moving: discs and words on two slowly turning layers.
    private static void Picture(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        ui.Root.LinearGradient(t.IsDark ? new ColorF(0.07f, 0.08f, 0.20f) : new ColorF(0.60f, 0.78f, 1f),
            t.IsDark ? new ColorF(0.28f, 0.06f, 0.24f) : new ColorF(1f, 0.82f, 0.72f), 135);
        using (ui.Box().Key(1).Absolute(-150, -340).Size(Width + 300, Width + 300).Spin(60).Role(Role.Decoration).Begin())
        {
            Disc(ui, 1, 260, 300, 260, new ColorF(1f, 0.50f, 0.10f));
            Disc(ui, 2, 820, 420, 300, new ColorF(0.10f, 0.75f, 0.95f));
            Disc(ui, 3, 560, 900, 280, new ColorF(0.40f, 0.90f, 0.35f));
            Disc(ui, 4, 980, 980, 220, new ColorF(0.95f, 0.25f, 0.55f));
        }
        using (ui.Box().Key(2).Absolute(-100, -290).Size(Width + 200, Width + 200).Spin(45).Role(Role.Decoration).Begin())
        {
            ui.Text("refraction").Key(1).Absolute(300, 420).FontSize(88).Bold().TextColor(new ColorF(1f, 1f, 1f, 0.75f));
            ui.Text("liquid").Key(2).Absolute(520, 640).FontSize(120).Bold().TextColor(new ColorF(1f, 0.92f, 0.3f, 0.8f));
            ui.Box().Key(3).Absolute(0, 820).Size(Width + 200, 22).Fill(new ColorF(1f, 1f, 1f, 0.6f));
            ui.Box().Key(4).Absolute(0, 870).Size(Width + 200, 8).Fill(new ColorF(0.05f, 0.05f, 0.05f, 0.8f));
        }
    }

    private static void Disc(Ui<Msg> ui, int key, float cx, float cy, float d, ColorF color) =>
        ui.Box().Key(key).Absolute(cx - d / 2, cy - d / 2).Size(d, d).Radius(d / 2).Fill(color);

    private static void PerfCards(Ui<Msg> ui, int n)
    {
        const int cols = 4;
        float w = 230, h = 130, gap = 24;
        float x0 = (Width - (cols * w + (cols - 1) * gap)) / 2, y0 = 40;
        for (int i = 0; i < n; i++)
        {
            float x = x0 + (i % cols) * (w + gap), y = y0 + (i / cols) * (h + gap);
            using (ui.Column().Key(100 + i).Absolute(x, y).Size(w, h).Padding(14).Radius(22).Glass().Begin())
                ui.Text("Glass card").Key(1).Bold();
        }
    }

    private static GlassStyle Look(in GlassStyle theme, int look) => look switch
    {
        1 => theme.Frosted(),
        2 => theme.Clear(),
        _ => theme,
    };

    protected override void Update(UiContext ui, Msg m)
    {
        switch (m.Action)
        {
            case Act.Tab: _tab = m.Id; break;
            case Act.Look:
                _look = m.Id;
                GlassStyle preset = Look(Theme.Glass, _look);
                _blur.Value = preset.Blur;
                _bend.Value = preset.Depth;
                break;
            case Act.Dark: _dark = !_dark; Theme = _dark ? Theme.Dark : Theme.Light; break;
            case Act.Solid: _solid = !_solid; ui.ReducedTransparency = _solid; break;
            case Act.Motion: _motion = !_motion; ui.ReducedMotion = _motion; break;
            case Act.OpenPlayer: _player = true; break;
            case Act.ClosePlayer: _player = false; break;
            case Act.Play: _playing = !_playing; break;
            case Act.Cluster: _cluster = !_cluster; break;
            case Act.Notify:
                _notes.Add(_nextNote++);
                if (_notes.Count > 4) _notes.RemoveAt(0);
                break;
            case Act.Dismiss: _notes.Remove(m.Id); break;
        }
        Invalidate();
    }

    protected override void OnKeyDown(UiContext ui, in PlatformEvent ev)
    {
        if (ev.Key == Keys.Escape && Tree.FocusedVisualId < 0) ui.Quit();
    }

    /// <summary>For --shot: open the player and the cluster and post two notifications.</summary>
    public void ShowEverything()
    {
        _player = _cluster = true;
        _notes.Add(_nextNote++);
        _notes.Add(_nextNote++);
        Invalidate();
    }
}

/// <summary>Headless runs: timing per glass count and scale, and a screenshot.</summary>
public static class GlassPerf
{
    public static int Run()
    {
        using FontLibrary fonts = FontLibrary.CreateDefault() ?? throw new InvalidOperationException("No fonts.");
        Console.WriteLine("glass  scale  gpu µs p50 / p95       cpu µs p50 / p95       blurs/frame");
        foreach (float scale in new[] { 1f, 2f })
            foreach (int n in new[] { 0, 1, 4, 16 })
            {
                var app = new GlassApp(n);
                using var host = new HeadlessHost(app, new HeadlessOptions { Width = GlassApp.Width, Height = GlassApp.Height, Scale = scale, Fonts = fonts });
                var gpu = new SampleWindow();
                var cpu = new SampleWindow();
                host.Advance(1); // warm up: atlases, pipelines, buffers
                host.GpuTimes = gpu;
                int blurs = 0;
                const int frames = 600;
                for (int i = 0; i < frames; i++)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    host.Advance(1.0 / 60);
                    cpu.Add(Stopwatch.GetElapsedTime(t0).TotalMicroseconds);
                    blurs += host.LastBackdropBlurs;
                }
                host.Advance(0.1);
                host.GpuTimes = null;
                Percentiles g = gpu.Compute(), c = cpu.Compute();
                Console.WriteLine($"{n,5}  {scale,5:0}  {(g.Count == 0 ? "unavailable" : $"{g.P50,8:F0} / {g.P95,-8:F0}"),-20}  {c.P50,8:F0} / {c.P95,-8:F0}  {blurs / (double)frames,6:F2}");
            }
        Console.WriteLine($"({GpuName()}; {GlassApp.Width} × {GlassApp.Height} logical px, the picture turning behind the glass)");
        return 0;
    }

    private static string GpuName()
    {
        using var host = new HeadlessHost(new GlassApp(0), new HeadlessOptions { Width = 64, Height = 64 });
        return host.RendererDescription;
    }

    public static int Shot(string path, bool light, float scale, int look = 0)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault() ?? throw new InvalidOperationException("No fonts.");
        var app = new GlassApp(light: light, look: look);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = GlassApp.Width, Height = GlassApp.Height, Scale = scale, Fonts = fonts });
        host.Advance(0.5);
        app.ShowEverything();
        host.Advance(1.5);
        Png.Save(host.Capture(), path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }
}
