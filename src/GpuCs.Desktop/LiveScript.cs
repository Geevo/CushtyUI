using System.Diagnostics;
using System.Globalization;
using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Desktop;

/// <summary>
/// Drives a real window with input at a real pace, to measure it: <c>MyApp --live "click \"Lists and data\";
/// wait 1; measure; wheel \"People\" 10; quit"</c>, or <c>GPUCS_LIVE=script.txt</c>. Each input goes through the
/// window's own event path, stamped as it's posted, so the session summary's input-to-present times are what a
/// person's would be. <c>measure</c> starts the frame times, present intervals and allocation counts over, so the
/// summary printed on quit covers only what came after it. Every app built on <see cref="DesktopHost"/> takes it.
/// </summary>
internal sealed class LiveScript
{
    public const string Help = """
        Live script commands (a real window, real time; names as the headless script finds them):
          wait <seconds>                    let it run
          click "name" [role]               move there and click its middle
          key <combo>                       press and release, e.g. end, ctrl+a, alt+down
          wheel "name" <seconds> [dy=60] [hz=60] [flip=1.5]
                                            wheel ticks over its middle, dy each, turning round every flip seconds
          type "text" <seconds> [cps=30]    type the text over and over into what has focus (\b is Backspace)
          drag "name" <dx> <dy> <seconds> [hz=1000]
                                            hold its middle and move there and back once a second, a move each 1/hz s
          thumb "name" <seconds> [hz=1000]  hold a scroller's vertical thumb (at the top) and drag it to the end and
                                            back once a second; counts presented frames with a gap of over 3 px where
                                            no row was hit
          measure                           start the summary's frame times and counts over, and this script's own
          report                            what the app's thread allocated since measure, keystrokes that allocated,
                                            and gaps
          quit                              report (if measuring) and close the window
        """;

    private readonly List<List<string>> _lines = [];
    private int _next;
    private string _cmd = "";
    private List<string> _t = [];
    private double _start, _end, _step, _due;
    private SemanticNode? _node;
    private double _findUntil = double.NaN;
    // A timed command's state.
    private float _x, _y, _dx, _dy, _amount, _flip, _lastX, _lastY;
    private string _text = "";
    private int _ticks;
    private bool _held;
    // Measured since measure.
    private bool _measuring;
    private long _alloc0, _tickAlloc;
    private double _measured0;
    private int _keystrokes, _allocatingKeystrokes;
    private long _keystrokeBytes;
    private long _sampledFrame = -1;
    private int _frames, _gapFrames;
    private float _worstGap;

    /// <summary>Failed: the script stopped on an error (printed), and the run should exit with 1.</summary>
    public bool Failed { get; private set; }

    /// <summary>When the next step is due, on the window's clock.</summary>
    public double Due => _due;

    public static LiveScript? FromCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        string? source = null;
        for (int i = 1; i + 1 < args.Length; i++)
            if (args[i] == "--live") { source = args[i + 1]; break; }
        if (source == null && Environment.GetEnvironmentVariable("GPUCS_LIVE") is { Length: > 0 } file) source = File.ReadAllText(file);
        if (source == null) return null;
        if (source is "help" or "-h")
        {
            Console.Write(Help);
            source = "quit";
        }
        return Parse(source);
    }

    /// <summary>A script from its commands, one a line or separated by <c>;</c>.</summary>
    public static LiveScript Parse(string source)
    {
        var lines = new List<List<string>>();
        foreach (string raw in HeadlessScript.Lines(source).Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            lines.Add(HeadlessScript.Tokenize(line));
        }
        return new LiveScript(lines);
    }

    private LiveScript(List<List<string>> lines) => _lines = lines;

    /// <summary>Milliseconds until the next step for the loop's wait, or 0 if it's due, or -1 when the script is done.</summary>
    public int TimeoutMs(double now)
    {
        if (double.IsPositiveInfinity(_due)) return -1;
        return _due <= now ? 0 : (int)Math.Min(int.MaxValue, Math.Ceiling((_due - now) * 1000));
    }

    private ISemanticTree? _tree;
    private Func<double> _firstPresent = () => 0;
    private Action _resetStats = () => { };
    private Func<int, float, bool>? _reveal;
    private Role _role;
    private bool _retrying, _revealed;
    private long _ownBytes; // what the script's own lookups allocated while measuring, left out of the report

    /// <summary>Where it finds elements, when the window was first shown, how to start the frame stats over and how to scroll an element into view.</summary>
    public LiveScript Bind(ISemanticTree? tree, Func<double> firstPresent, Action resetStats, Func<int, float, bool>? reveal)
    {
        _tree = tree;
        _firstPresent = firstPresent;
        _resetStats = resetStats;
        _reveal = reveal;
        return this;
    }

    internal LiveScript Bind(DesktopApp app, RenderLoop render) =>
        Bind(app.SemanticTree, () => render.FirstPresentTime, render.RequestStatsReset, app is IInspected i ? i.Reveal : null);

    private sealed class RevealPending : Exception;

    /// <summary>Runs what is due: the next tick of a timed command, or the commands up to the next timed one.</summary>
    public void Step(UiContext ui)
    {
        double now = ui.Now;
        if (now < _due) return;
        if (_next == 0 && _cmd.Length == 0)
        {
            // Start once the window is on screen and has settled a moment, as a person would.
            double shown = _firstPresent();
            if (double.IsNaN(shown) || now < shown + 0.5) { _due = double.IsNaN(shown) ? now + 0.05 : shown + 0.5; return; }
        }
        if (_cmd.Length > 0 && !Tick(ui, now)) return;
        while (_next < _lines.Count)
        {
            long before = GC.GetAllocatedBytesForCurrentThread(); // the line's copy and parse are the script's too
            _t = new List<string>(_lines[_next++]);
            _cmd = _t[0];
            _start = now;
            _ticks = 0;
            _held = false;
            if (!_retrying) { _revealed = false; _findUntil = double.NaN; }
            _retrying = false;
            // A role after the name narrows it, and the numbers after it keep their places.
            _role = Role.None;
            if (_cmd is "click" or "wheel" or "drag" or "thumb" && _t.Count > 2 && Semantics.TryParseRole(_t[2], out Role role))
            {
                _role = role;
                _t.RemoveAt(2);
            }
            try
            {
                if (Begin(ui, now)) return; // a timed command: its ticks follow
            }
            catch (RevealPending)
            {
                // Scrolled into view: let the scroll land, then start the command again.
                Again(now + 0.4);
                return;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or IndexOutOfRangeException)
            {
                if (e is InvalidOperationException && _cmd is "click" or "wheel" or "drag" or "thumb")
                {
                    // Not there yet (a page still coming in): look again for up to two seconds.
                    if (double.IsNaN(_findUntil)) _findUntil = now + 2;
                    if (now < _findUntil) { Again(now + 0.05); return; }
                }
                Console.Error.WriteLine($"[live] {string.Join(' ', _lines[_next - 1])}: {e.Message.Split('\n')[0]}");
                Failed = true;
                ui.Quit();
                _cmd = "";
                _due = double.PositiveInfinity;
                return;
            }
            finally
            {
                if (_measuring && _cmd != "measure") _ownBytes += GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }
        _cmd = "";
        _due = double.PositiveInfinity; // done: the window stays open until it's closed
    }

    private void Again(double at)
    {
        _next--;
        _cmd = "";
        _retrying = true;
        _due = at;
    }

    // Starts a command. True if it runs over time (and Tick carries it on).
    private bool Begin(UiContext ui, double now)
    {
        List<string> t = _t;
        switch (_cmd)
        {
            case "wait":
                _due = now + HeadlessScript.Num(t[HeadlessScript.Arg(t, 1)]);
                _cmd = "";
                return true;
            case "click":
            {
                Middle(Find(t, 1), out float x, out float y);
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y });
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = x, Y = y, Clicks = 1 });
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = x, Y = y, Clicks = 1 });
                return Pause(now);
            }
            case "key":
            {
                (int key, KeyModifiers mods) = HeadlessScript.ParseKey(t[HeadlessScript.Arg(t, 1)]);
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = mods });
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.KeyUp, Key = key, Modifiers = mods });
                return Pause(now);
            }
            case "wheel":
                Middle(Find(t, 1), out _x, out _y);
                Timed(now, 2, Option(t, "hz", 60));
                _amount = Option(t, "dy", 60);
                _flip = Option(t, "flip", 1.5f);
                return true;
            case "type":
                _text = t[HeadlessScript.Arg(t, 1)].Replace("\\b", "\b");
                if (_text.Length == 0) throw new ArgumentException("nothing to type");
                Timed(now, 2, Option(t, "cps", 30));
                _tickAlloc = GC.GetAllocatedBytesForCurrentThread();
                return true;
            case "drag":
                Middle(Find(t, 1), out _x, out _y);
                _dx = HeadlessScript.Num(t[HeadlessScript.Arg(t, 2)]);
                _dy = HeadlessScript.Num(t[HeadlessScript.Arg(t, 3)]);
                Timed(now, 4, Option(t, "hz", 1000));
                return true;
            case "thumb":
            {
                SemanticNode n = Find(t, 1);
                _node = n;
                _x = n.Bounds.Right - 5;
                _y = n.Bounds.Y + 10;
                _dy = n.Bounds.Height - 40;
                Timed(now, 2, Option(t, "hz", 1000));
                return true;
            }
            case "measure":
                _resetStats();
                _measuring = true;
                _measured0 = now;
                _keystrokes = _allocatingKeystrokes = 0;
                _keystrokeBytes = 0;
                _frames = _gapFrames = 0;
                _worstGap = 0;
                _ownBytes = 0;
                _alloc0 = GC.GetAllocatedBytesForCurrentThread(); // last, so nothing above counts
                return false;
            case "report": Report(now); return false;
            case "quit":
                if (_measuring) Report(now);
                ui.Quit();
                _due = double.PositiveInfinity;
                _cmd = "";
                _next = _lines.Count;
                return true;
            default: throw new ArgumentException($"unknown command \"{_cmd}\" (try --live help)");
        }
    }

    // A tick of the timed command; true when it has finished.
    private bool Tick(UiContext ui, double now)
    {
        if (now >= _end)
        {
            if (_held) ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = _lastX, Y = _lastY, Clicks = 1 });
            _held = false;
            _cmd = "";
            return true;
        }
        double phase = now - _start;
        switch (_cmd)
        {
            case "wheel":
            {
                float dir = (int)(phase / _flip) % 2 == 0 ? 1 : -1;
                ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.Wheel, X = _x, Y = _y, DeltaY = dir * _amount });
                break;
            }
            case "type":
            {
                // What the thread allocated since the last keystroke is what handling that one cost.
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                if (_measuring && _ticks > 0)
                {
                    _keystrokes++;
                    if (bytes != _tickAlloc) { _allocatingKeystrokes++; _keystrokeBytes += bytes - _tickAlloc; }
                }
                char c = _text[_ticks % _text.Length];
                if (c == '\b') ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Backspace });
                else
                {
                    var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
                    ev.SetText(_text.AsSpan(_ticks % _text.Length, 1));
                    ui.PostEvent(ev);
                }
                break;
            }
            case "drag" or "thumb":
            {
                float u = 0.5f - 0.5f * MathF.Cos((float)(phase * 2 * Math.PI)); // there and back once a second
                float x = _cmd == "thumb" ? _x : _x + u * _dx, y = _y + u * _dy;
                if (!_held)
                {
                    ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = _x, Y = _y });
                    ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = _x, Y = _y, Clicks = 1 });
                    _held = true;
                }
                else ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y, Timestamp = Stopwatch.GetTimestamp() });
                (_lastX, _lastY) = _held ? (x, y) : (_x, _y);
                if (_cmd == "thumb" && _node is { } n && ui.PresentedFrame != _sampledFrame) SampleGap(ui, n);
                break;
            }
        }
        if (_cmd == "type") _tickAlloc = GC.GetAllocatedBytesForCurrentThread();
        _ticks++;
        _due = Math.Max(_due + _step, now); // keep the pace without catching up in a burst
        return false;
    }

    // On each newly presented frame: the longest run down the scroller's left side where it was hit and no row was.
    private void SampleGap(UiContext ui, SemanticNode list)
    {
        _sampledFrame = ui.PresentedFrame;
        if (!_measuring) return;
        float run = 0, worst = 0, x = list.Bounds.X + 30;
        for (float y = list.Bounds.Y + 8; y < list.Bounds.Bottom - 8; y++)
        {
            if (ui.HitTest(x, y) == list.VisualId) { run++; worst = MathF.Max(worst, run); }
            else run = 0;
        }
        _frames++;
        if (worst > 3) { _gapFrames++; _worstGap = MathF.Max(_worstGap, worst); }
    }

    private void Report(double now)
    {
        long bytes = GC.GetAllocatedBytesForCurrentThread() - _alloc0 - _ownBytes; // before anything here is formatted
        Console.WriteLine($"[live] measured {now - _measured0:F1} s: the app's thread allocated {bytes} bytes (the script's own lookups, {_ownBytes} bytes, left out)");
        if (_keystrokes > 0)
            Console.WriteLine($"[live] typing: {_allocatingKeystrokes} of {_keystrokes} keystrokes allocated ({_keystrokeBytes} bytes)");
        if (_frames > 0)
            Console.WriteLine($"[live] thumb drag: {_gapFrames} of {_frames} presented frames showed a gap in the list; largest {_worstGap:F0} px");
    }

    // The element named at t[at], in view: one scrolled out of it is scrolled in first (once), as a person would.
    private SemanticNode Find(List<string> t, int at)
    {
        if (_tree == null) throw new ArgumentException("the app has no semantic tree to find elements in");
        SemanticNode n = Semantics.Find(_tree.GetSemantics(), t[HeadlessScript.Arg(t, at)], _role);
        if (!n.Is(SemanticState.Visible) || n.Bounds.Width <= 0)
        {
            if (!_revealed && _reveal != null && _reveal(n.VisualId, 8)) { _revealed = true; throw new RevealPending(); }
            throw new InvalidOperationException($"{t[at]} isn't in view");
        }
        return n;
    }

    private static void Middle(SemanticNode n, out float x, out float y)
    {
        x = n.Bounds.X + n.Bounds.Width / 2;
        y = n.Bounds.Y + n.Bounds.Height / 2;
    }

    // A command over t[secondsAt] seconds, a tick each 1/hz s, the first now.
    private void Timed(double now, int secondsAt, float hz)
    {
        if (hz <= 0) throw new ArgumentException("the rate must be above 0");
        _end = now + HeadlessScript.Num(_t[HeadlessScript.Arg(_t, secondsAt)]);
        _step = 1 / hz;
        _due = now;
    }

    // After a click or key: a frame's breath before the next command, so the input lands first.
    private bool Pause(double now)
    {
        _due = now + 0.02;
        _cmd = "";
        return true;
    }

    private static float Option(List<string> t, string name, float fallback)
    {
        string prefix = name + "=";
        foreach (string s in t)
            if (s.StartsWith(prefix, StringComparison.Ordinal))
                return float.Parse(s.AsSpan(prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture);
        return fallback;
    }
}
