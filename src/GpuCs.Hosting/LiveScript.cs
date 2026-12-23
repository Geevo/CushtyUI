using System.Diagnostics;
using System.Globalization;
using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Hosting;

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
          click "name" [role] [dx=0] [dy=0] move there and click its middle, or dx and dy px from it
          menu "name" [role] [dx=0] [dy=0]  the same with the right button, as for a context menu
          key <combo> [hold|release]        press and release, e.g. end, ctrl+a, alt+down; or only one of the two
          wheel "name" <seconds> [dy=60] [hz=60] [flip=1.5]
                                            wheel ticks over its middle, dy each, turning round every flip seconds
          type "text" [seconds] [cps=30]    type the text once, or over and over for the seconds (\b is Backspace)
          drag "name" <dx> <dy> <seconds> [hz=1000]
                                            hold its middle and move there and back once a second, a move each 1/hz s
          thumb "name" <seconds> [hz=1000]  hold a scroller's vertical thumb (at the top) and drag it to the end and
                                            back once a second; counts presented frames with a gap of over 3 px where
                                            no row was hit
          window [state|bounds x y w h|top on|off|attention|close]
                                            ask the window for a state (normal, minimized, maximized, fullscreen),
                                            bounds, to be kept on top, the user's attention or to close (asking the
                                            app); with nothing, print what it is: state, bounds, scale and screen
          measure                           start the summary's frame times and counts over, and this script's own
          report                            what the app's thread allocated since measure, keystrokes that allocated,
                                            gaps, and the slowest command and Render, named
          quit                              report (if measuring) and close the window
        """;

    private readonly List<List<string>> _lines = [];
    private int _next;
    private string _command = "";
    private List<string> _words = [];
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
        {
            if (args[i] == "--live")
            {
                source = args[i + 1];
                break;
            }
        }

        if (source == null && Environment.GetEnvironmentVariable("GPUCS_LIVE") is { Length: > 0 } file)
        {
            source = File.ReadAllText(file);
        }

        if (source == null)
        {
            return null;
        }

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
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            lines.Add(HeadlessScript.Tokenize(line, textIsLast: false));
        }

        return new LiveScript(lines);
    }

    private LiveScript(List<List<string>> lines) => _lines = lines;

    /// <summary>
    /// Milliseconds until the next step for the loop's wait, or 0 if it's due, or -1 when the script is done.
    /// </summary>
    public int TimeoutMs(double now)
    {
        if (double.IsPositiveInfinity(_due))
        {
            return -1;
        }

        return _due <= now ? 0 : (int)Math.Min(int.MaxValue, Math.Ceiling((_due - now) * 1000));
    }

    private ISemanticTree? _tree;
    private Func<double> _firstPresent = () => 0;
    private Action _resetStats = () => { };
    private Func<int, float, bool>? _reveal;
    private Role _role;
    private bool _retrying, _revealed;
    private long _ownBytes; // what the script's own lookups allocated while measuring, left out of the report

    /// <summary>
    /// Where it finds elements, when the window was first shown, how to start the frame stats over and how to scroll an
    /// element into view.
    /// </summary>
    public LiveScript Bind(
        ISemanticTree? tree,
        Func<double> firstPresent,
        Action resetStats,
        Func<int, float, bool>? reveal,
        IInspected? app = null)
    {
        _tree = tree;
        _firstPresent = firstPresent;
        _resetStats = resetStats;
        _reveal = reveal;
        _app = app;
        return this;
    }

    private IInspected? _app; // the app, whose slowest command and render the report names

    /// <summary>Where the report goes; the console's output unless a test reads it.</summary>
    public TextWriter Output { get; set; } = Console.Out;

    internal LiveScript Bind(AppBase app, RenderLoop render)
    {
        IInspected? inspected = app as IInspected;
        Func<int, float, bool>? reveal = inspected != null ? inspected.Reveal : null;
        return Bind(app.SemanticTree, () => render.FirstPresentTime, render.RequestStatsReset, reveal, inspected);
    }

    private sealed class RevealPending : Exception;

    /// <summary>Runs what is due: the next tick of a timed command, or the commands up to the next timed one.</summary>
    public void Step(UiContext ui)
    {
        double now = ui.Now;
        if (now < _due)
        {
            return;
        }

        if (_next == 0 && _command.Length == 0)
        {
            // Start once the window is on screen and has settled a moment, as a person would.
            double shown = _firstPresent();
            if (double.IsNaN(shown) || now < shown + 0.5)
            {
                _due = double.IsNaN(shown) ? now + 0.05 : shown + 0.5;
                return;
            }
        }

        if (_command.Length > 0 && !Tick(ui, now))
        {
            return;
        }

        while (_next < _lines.Count)
        {
            long before = GC.GetAllocatedBytesForCurrentThread(); // the line's copy and parse are the script's too
            _words = [.. _lines[_next++]];
            _command = _words[0];
            _start = now;
            _ticks = 0;
            _held = false;
            if (!_retrying)
            {
                _revealed = false;
                _findUntil = double.NaN;
            }

            _retrying = false;
            // A role after the name narrows it, and the numbers after it keep their places.
            _role = Role.None;
            bool findsElement = _command is "click" or "menu" or "middleclick" or "wheel" or "drag" or "thumb";
            if (findsElement && _words.Count > 2 && Semantics.TryParseRole(_words[2], out Role role))
            {
                _role = role;
                _words.RemoveAt(2);
            }

            try
            {
                if (Begin(ui, now))
                {
                    return; // a timed command: its ticks follow
                }
            }
            catch (RevealPending)
            {
                // Scrolled into view: let the scroll land, then start the command again.
                Again(now + 0.4);
                return;
            }
            catch (Exception error) when (error
                is ArgumentException
                or InvalidOperationException
                or FormatException
                or IndexOutOfRangeException)
            {
                if (error is InvalidOperationException && findsElement)
                {
                    // Not there yet (a page still coming in): look again for up to two seconds.
                    if (double.IsNaN(_findUntil))
                    {
                        _findUntil = now + 2;
                    }

                    if (now < _findUntil)
                    {
                        Again(now + 0.05);
                        return;
                    }
                }

                string line = string.Join(' ', _lines[_next - 1]);
                Console.Error.WriteLine($"[live] {line}: {error.Message.Split('\n')[0]}");
                Failed = true;
                ui.Quit();
                _command = "";
                _due = double.PositiveInfinity;
                return;
            }
            finally
            {
                if (_measuring && _command != "measure")
                {
                    _ownBytes += GC.GetAllocatedBytesForCurrentThread() - before;
                }
            }
        }

        _command = "";
        _due = double.PositiveInfinity; // done: the window stays open until it's closed
    }

    private void Again(double at)
    {
        _next--;
        _command = "";
        _retrying = true;
        _due = at;
    }

    // Starts a command. True if it runs over time (and Tick carries it on).
    private bool Begin(UiContext ui, double now)
    {
        List<string> words = _words;
        switch (_command)
        {
            case "wait":
                _due = now + HeadlessScript.Num(words[HeadlessScript.Arg(words, 1)]);
                _command = "";
                return true;
            case "click" or "menu" or "middleclick":
                {
                    Middle(Find(words, 1), out float x, out float y);
                    x += Option(words, "dx", 0);
                    y += Option(words, "dy", 0);
                    PointerButton button = _command switch
                    {
                        "menu" => PointerButton.Right,
                        "middleclick" => PointerButton.Middle,
                        _ => PointerButton.Left,
                    };
                    ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y });
                    ui.PostEvent(new PlatformEvent
                    {
                        Kind = PlatformEventKind.PointerDown,
                        Button = button,
                        X = x,
                        Y = y,
                        Clicks = 1,
                    });
                    ui.PostEvent(new PlatformEvent
                    {
                        Kind = PlatformEventKind.PointerUp,
                        Button = button,
                        X = x,
                        Y = y,
                        Clicks = 1,
                    });
                    return Pause(now);
                }
            case "key":
                {
                    (int key, KeyModifiers mods) = HeadlessScript.ParseKey(words[HeadlessScript.Arg(words, 1)]);
                    string part = words.Count > 2 ? words[2] : "";
                    if (part is not ("" or "hold" or "release"))
                    {
                        throw new ArgumentException($"key {words[1]} takes hold or release after it, not \"{part}\"");
                    }

                    if (part != "release")
                    {
                        ui.PostEvent(new PlatformEvent
                        {
                            Kind = PlatformEventKind.KeyDown,
                            Key = key,
                            Modifiers = mods | Keys.ModifierOf(key), // down as its own press arrives, up as it's let go
                        });
                    }

                    if (part != "hold")
                    {
                        ui.PostEvent(new PlatformEvent
                        {
                            Kind = PlatformEventKind.KeyUp,
                            Key = key,
                            Modifiers = mods,
                        });
                    }

                    return Pause(now);
                }
            case "wheel":
                Middle(Find(words, 1), out _x, out _y);
                Timed(now, 2, Option(words, "hz", 60));
                _amount = Option(words, "dy", 60);
                _flip = Option(words, "flip", 1.5f);
                return true;
            case "type":
                _text = words[HeadlessScript.Arg(words, 1)].Replace("\\b", "\b");
                if (_text.Length == 0)
                {
                    throw new ArgumentException("nothing to type");
                }

                float rate = Option(words, "cps", 30);
                bool once = words.Count < 3 || words[2].Contains('=', StringComparison.Ordinal);
                // With no seconds it has no end on the clock: it ends on its last character, however slow the frames.
                Timed(now, once ? double.PositiveInfinity : HeadlessScript.Num(words[2]), rate);

                _tickAlloc = GC.GetAllocatedBytesForCurrentThread();
                return true;
            case "drag":
                Middle(Find(words, 1), out _x, out _y);
                _dx = HeadlessScript.Num(words[HeadlessScript.Arg(words, 2)]);
                _dy = HeadlessScript.Num(words[HeadlessScript.Arg(words, 3)]);
                Timed(now, 4, Option(words, "hz", 1000));
                return true;
            case "thumb":
                {
                    SemanticNode node = Find(words, 1);
                    _node = node;
                    _x = node.Bounds.Right - 5;
                    _y = node.Bounds.Y + 10;
                    _dy = node.Bounds.Height - 40;
                    Timed(now, 2, Option(words, "hz", 1000));
                    return true;
                }
            case "window":
                AskWindow(ui, words);
                return false;
            case "measure":
                _resetStats();
                _measuring = true;
                _measured0 = now;
                _keystrokes = _allocatingKeystrokes = 0;
                _keystrokeBytes = 0;
                _frames = _gapFrames = 0;
                _worstGap = 0;
                _ownBytes = 0;
                _app?.StartWorkTimesOver();
                _alloc0 = GC.GetAllocatedBytesForCurrentThread(); // last, so nothing above counts
                return false;
            case "report":
                Report(now);
                return false;
            case "quit":
                if (_measuring)
                {
                    Report(now);
                }

                ui.Quit();
                _due = double.PositiveInfinity;
                _command = "";
                _next = _lines.Count;
                return true;
            default:
                throw new ArgumentException($"unknown command \"{_command}\" (try --live help)");
        }
    }

    // A tick of the timed command; true when it has finished.
    private bool Tick(UiContext ui, double now)
    {
        if (now >= _end)
        {
            if (_held)
            {
                ui.PostEvent(new PlatformEvent
                {
                    Kind = PlatformEventKind.PointerUp,
                    Button = PointerButton.Left,
                    X = _lastX,
                    Y = _lastY,
                    Clicks = 1,
                });
            }

            _held = false;
            _command = "";
            return true;
        }

        double phase = now - _start;
        switch (_command)
        {
            case "wheel":
                {
                    float direction = (int)(phase / _flip) % 2 == 0 ? 1 : -1;
                    ui.PostEvent(new PlatformEvent
                    {
                        Kind = PlatformEventKind.Wheel,
                        X = _x,
                        Y = _y,
                        DeltaY = direction * _amount,
                    });
                    break;
                }
            case "type":
                {
                    // What the thread allocated since the last keystroke is what handling that one cost.
                    long bytes = GC.GetAllocatedBytesForCurrentThread();
                    if (_measuring && _ticks > 0)
                    {
                        _keystrokes++;
                        if (bytes != _tickAlloc)
                        {
                            _allocatingKeystrokes++;
                            _keystrokeBytes += bytes - _tickAlloc;
                        }
                    }

                    char character = _text[_ticks % _text.Length];
                    if (character == '\b')
                    {
                        ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = Keys.Backspace });
                    }
                    else
                    {
                        var platformEvent = new PlatformEvent { Kind = PlatformEventKind.TextInput };
                        platformEvent.SetText(_text.AsSpan(_ticks % _text.Length, 1));
                        ui.PostEvent(platformEvent);
                    }

                    break;
                }
            case "drag" or "thumb":
                {
                    // there and back once a second
                    float travel = 0.5f - (0.5f * MathF.Cos((float)(phase * 2 * Math.PI)));
                    float x = _command == "thumb" ? _x : _x + (travel * _dx);
                    float y = _y + (travel * _dy);
                    if (!_held)
                    {
                        ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = _x, Y = _y });
                        ui.PostEvent(new PlatformEvent
                        {
                            Kind = PlatformEventKind.PointerDown,
                            Button = PointerButton.Left,
                            X = _x,
                            Y = _y,
                            Clicks = 1,
                        });
                        _held = true;
                    }
                    else
                    {
                        ui.PostEvent(new PlatformEvent
                        {
                            Kind = PlatformEventKind.PointerMove,
                            X = x,
                            Y = y,
                            Timestamp = Stopwatch.GetTimestamp(),
                        });
                    }

                    (_lastX, _lastY) = _held ? (x, y) : (_x, _y);
                    if (_command == "thumb" && _node is { } node && ui.PresentedFrame != _sampledFrame)
                    {
                        SampleGap(ui, node);
                    }

                    break;
                }
        }

        if (_command == "type")
        {
            _tickAlloc = GC.GetAllocatedBytesForCurrentThread();
        }

        _ticks++;
        if (_command == "type" && double.IsPositiveInfinity(_end) && _ticks >= _text.Length)
        {
            _command = "";
            return true;
        }

        _due = Math.Max(_due + _step, now); // keep the pace without catching up in a burst
        return false;
    }

    // On each newly presented frame: the longest run down the scroller's left side where it was hit and no row was.
    private void SampleGap(UiContext ui, SemanticNode list)
    {
        _sampledFrame = ui.PresentedFrame;
        if (!_measuring)
        {
            return;
        }

        float run = 0;
        float worst = 0;
        float x = list.Bounds.X + 30;
        for (float y = list.Bounds.Y + 8; y < list.Bounds.Bottom - 8; y++)
        {
            if (ui.HitTest(x, y) == list.VisualId)
            {
                run++;
                worst = MathF.Max(worst, run);
            }
            else
            {
                run = 0;
            }
        }

        _frames++;
        if (worst > 3)
        {
            _gapFrames++;
            _worstGap = MathF.Max(_worstGap, worst);
        }
    }

    private void Report(double now)
    {
        long bytes = GC.GetAllocatedBytesForCurrentThread() - _alloc0 - _ownBytes; // before anything here is formatted
        Output.WriteLine(
            $"[live] measured {now - _measured0:F1} s: the app's thread allocated {bytes} bytes "
                + $"(the script's own lookups, {_ownBytes} bytes, left out)");
        if (_keystrokes > 0)
        {
            Output.WriteLine(
                $"[live] typing: {_allocatingKeystrokes} of {_keystrokes} keystrokes allocated "
                    + $"({_keystrokeBytes} bytes)");
        }

        if (_frames > 0)
        {
            Output.WriteLine(
                $"[live] thumb drag: {_gapFrames} of {_frames} presented frames showed a gap in the list; "
                    + $"largest {_worstGap:F0} px");
        }

        if (_app is { } app)
        {
            WorkTimes slowest = app.SlowestWork;
            if (slowest.Command != null)
            {
                Output.WriteLine($"[live] slowest command: {slowest.Command}, {slowest.CommandSeconds * 1000:F1} ms");
            }

            if (slowest.RenderSeconds > 0)
            {
                string after = slowest.RenderAfter != null ? $", after {slowest.RenderAfter}" : "";
                Output.WriteLine($"[live] slowest Render: {slowest.RenderSeconds * 1000:F1} ms{after}");
            }
        }
    }

    // The element named at t[at], in view: one scrolled out of it is scrolled in first (once), as a person would.
    private SemanticNode Find(List<string> words, int at)
    {
        if (_tree == null)
        {
            throw new ArgumentException("the app has no semantic tree to find elements in");
        }

        SemanticNode node = Semantics.Find(_tree.GetSemantics(), words[HeadlessScript.Arg(words, at)], _role);
        if (!node.Is(SemanticState.Visible) || node.Bounds.Width <= 0)
        {
            if (!_revealed && _reveal != null && _reveal(node.VisualId, 8))
            {
                _revealed = true;
                throw new RevealPending();
            }

            throw new InvalidOperationException($"{words[at]} isn't in view");
        }

        return node;
    }

    private static void Middle(SemanticNode node, out float x, out float y)
    {
        x = node.Bounds.X + (node.Bounds.Width / 2);
        y = node.Bounds.Y + (node.Bounds.Height / 2);
    }

    // A command over t[secondsAt] seconds, a tick each 1/hz s, the first now.
    private void Timed(double now, int secondsAt, float hz) =>
        Timed(now, HeadlessScript.Num(_words[HeadlessScript.Arg(_words, secondsAt)]), hz);

    // A command over the seconds given, a tick each 1/hz s, the first now.
    private void Timed(double now, double seconds, float hz)
    {
        if (hz <= 0)
        {
            throw new ArgumentException("the rate must be above 0");
        }

        _end = now + seconds;
        _step = 1 / hz;
        _due = now;
    }

    // After a click or key: a frame's breath before the next command, so the input lands first.
    private bool Pause(double now)
    {
        _due = now + 0.02;
        _command = "";
        return true;
    }

    // What the app's Window does, asked from the script: a real window's platform answers.
    private void AskWindow(UiContext ui, List<string> words)
    {
        AppWindow window = ui.Window ?? throw new InvalidOperationException("no window");
        int first = 1; // the word after "window"
        string what = words.Count > first ? words[first].ToLowerInvariant() : "";
        switch (what)
        {
            case "":
                ScreenInfo screen = window.Screen;
                Output.WriteLine(
                    $"[live] window {window.State} {window.Bounds} restored {window.RestoredBounds} "
                    + $"scale {window.Scale} top {window.TopMost} active {window.IsActive} "
                    + $"can {window.Capabilities} screen {screen.Name} {screen.Bounds} work {screen.WorkArea}");
                break;
            case "normal" or "minimized" or "maximized" or "fullscreen":
                window.State = Enum.Parse<WindowState>(what, ignoreCase: true);
                break;
            case "bounds":
                int x = (int)HeadlessScript.Num(words[first + 1]);
                int y = (int)HeadlessScript.Num(words[first + 2]);
                int width = (int)HeadlessScript.Num(words[first + 3]);
                int height = (int)HeadlessScript.Num(words[first + 4]);
                window.Bounds = new WindowBounds(x, y, width, height);
                break;
            case "top":
                window.TopMost = words.Count > first + 1 && words[first + 1] == "on";
                break;
            case "attention":
                window.RequestAttention();
                break;
            case "close":
                window.RequestClose();
                break;
            default:
                throw new ArgumentException($"window: \"{what}\" is no state or request (try --live help)");
        }
    }

    private static float Option(List<string> words, string name, float fallback)
    {
        string prefix = name + "=";
        foreach (string word in words)
        {
            if (word.StartsWith(prefix, StringComparison.Ordinal))
            {
                return float.Parse(word.AsSpan(prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        return fallback;
    }
}
