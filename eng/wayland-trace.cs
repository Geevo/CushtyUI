// What the compositor made of an app's frames, read from its WAYLAND_DEBUG=client log, for eng/wayland-resize.sh:
//   dotnet run eng/wayland-trace.cs resize app.log [-v]
//     "18 commits with a buffer, 0 stretched (0%)": frames whose buffer isn't the size their viewport shows it at
//     "11 sizes: median 24.1 ms, worst 31.0 ms": from the compositor's configure to a frame of that size, a configure
//       overtaken by a later one before its frame not counted
//     "18 commits with a buffer, 0 misplaced or stretched": frames whose buffer doesn't fit the window geometry they
//       carry, drawn with one shadow margin or size and placed by another, which jumps the window's content for a frame
//   dotnet run eng/wayland-trace.cs first-frame app.log
//     "3 windows configured, 0 drawn to before it": a buffer committed between get_xdg_surface and the first configure
//       is a protocol error that ends the app's connection, and one before that a frame nobody sees
// Each has up to 8 examples, and -v every frame's sizes and every lag. At a compositor scale of 1, as a nested KWin is,
// buffer pixels and logical pixels are the same numbers.
using System.Globalization;
using System.Text.RegularExpressions;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
bool isVerbose = args.Contains("-v");
switch (args[0])
{
    case "resize":
        ReadResize(args[1]);
        break;
    case "first-frame":
        ReadFirstFrame(args[1]);
        break;
    default:
        throw new ArgumentException($"There is no report {args[0]}: resize or first-frame.");
}

void ReadResize(string log)
{
    // A size the drag came back to long after isn't one frame's lag.
    const double LongestLag = 500;

    // A buffer made of a dmabuf, or of shared memory.
    const string BufferMade =
        @"create_(?:immed\(new id wl_buffer#(\d+)|buffer\(new id wl_buffer#(\d+), -?\d+), (\d+), (\d+)";

    // The ids of the app's first window, its surface and its viewport, as the log gives them.
    string? windowId = null;
    string? surface = null;
    string? viewport = null;
    var buffers = new Dictionary<string, Size>();
    string buffer = "";
    Size? shownAt = null;
    Geometry? geometry = null;
    bool hasShown = false;
    var waiting = new List<(double Time, Size Size)>();
    var lags = new List<double>();
    int shown = 0;
    int placed = 0;
    var stretched = new List<string>();
    var misplaced = new List<string>();

    foreach (string line in File.ReadLines(log))
    {
        // CushtyUI's own Wayland window names no interface for its new ids, so the trace shows them as [unknown]#N.
        if (Find(line, @"get_xdg_surface\(new id (?:xdg_surface|\[unknown\])#(\d+), wl_surface#(\d+)\)") is { } made)
        {
            windowId ??= made[1].Value;
            surface ??= made[2].Value;
        }
        else if (Find(line, @"get_viewport\(new id (?:wp_viewport|\[unknown\])#(\d+), wl_surface#\d+\)") is { } view)
        {
            viewport ??= view[1].Value;
        }
        else if (Find(line, BufferMade) is { } created)
        {
            buffers[created[1].Value + created[2].Value] = new Size(Number(created[3]), Number(created[4]));
        }
        else if (Find(line, @"xdg_toplevel#\d+\.configure\((\d+), (\d+),") is { } configured)
        {
            // The window's first size, before it shows, isn't counted.
            int width = Number(configured[1]);
            if (hasShown && width > 0)
            {
                waiting.Add((Milliseconds(line), new Size(width, Number(configured[2]))));
            }
        }
        else if (Find(line, $@"-> xdg_surface#{windowId}\.set_window_geometry\((-?\d+), (-?\d+), (-?\d+), (-?\d+)\)")
            is { } set)
        {
            geometry = new Geometry(Number(set[1]), Number(set[2]), Number(set[3]), Number(set[4]));
        }
        else if (Find(line, $@"wp_viewport#{viewport}\.set_destination\((-?\d+), (-?\d+)\)") is { } destination)
        {
            shownAt = new Size(Number(destination[1]), Number(destination[2]));
        }
        else if (Find(line, $@"wl_surface#{surface}\.attach\((?:wl_buffer#(\d+)|nil)") is { } attached)
        {
            buffer = attached[1].Value;
        }
        else if (line.Contains($"-> wl_surface#{surface}.commit()") && buffer != "")
        {
            Commit(line);
        }
    }

    double percent = 100.0 * stretched.Count / Math.Max(shown, 1);
    Report($"{shown} commits with a buffer, {stretched.Count} stretched ({percent:F0}%)", stretched);
    lags = [.. lags.Where(lag => lag < LongestLag)];
    if (isVerbose)
    {
        Console.WriteLine(string.Join(" ", lags.Select(lag => $"{lag:F0}")));
    }

    lags.Sort();
    Console.WriteLine(lags.Count == 0
        ? "no sizes reached the screen"
        : $"{lags.Count} sizes: median {lags[lags.Count / 2]:F1} ms, worst {lags[^1]:F1} ms");
    Report($"{placed} commits with a buffer, {misplaced.Count} misplaced or stretched", misplaced);

    void Commit(string line)
    {
        bool hasSize = buffers.TryGetValue(buffer, out Size size);
        Size shownSize = shownAt is { Width: > 0 } destination ? destination : size;
        if (shownAt is { Width: > 0 })
        {
            shown++;
        }

        if (!hasSize)
        {
            return;
        }

        string time = line[1..Math.Min(16, line.Length)];
        if (shownSize != size)
        {
            stretched.Add($"{time} buffer {size} shown at {shownSize}");
        }

        if (geometry is { } placement)
        {
            placed++;
            bool fits = shownSize == size && size == placement.Surface;
            if (isVerbose)
            {
                string mark = fits ? "" : "  <-- wrong";
                Console.WriteLine($"{time} buffer {size} shown {shownSize} geometry {placement}{mark}");
            }

            if (!fits)
            {
                misplaced.Add($"{time} buffer {size} shown at {shownSize} with geometry {placement}");
            }
        }

        hasShown = true;
        // The shadow drawn round the window is in the buffer and not in the configured size.
        Size window = new(size.Width - (2 * (geometry?.X ?? 0)), size.Height - (2 * (geometry?.Y ?? 0)));
        int configured = waiting.FindIndex(configure => configure.Size == window);
        if (configured >= 0)
        {
            lags.Add(Milliseconds(line) - waiting[configured].Time);
            waiting.RemoveRange(0, configured + 1);
        }
    }
}

static void ReadFirstFrame(string log)
{
    var surfaces = new Dictionary<string, string>();
    var configured = new HashSet<string>();
    var early = new HashSet<string>();
    bool hasEnded = false;
    foreach (string line in File.ReadLines(log))
    {
        if (Find(line, @"-> .*?wl_surface#(\d+)\.attach\(wl_buffer#") is { } attached)
        {
            if (!configured.Contains(attached[1].Value))
            {
                early.Add(attached[1].Value);
            }
        }
        else if (Find(line, @"-> .*get_xdg_surface\(new id (?:xdg_surface|\[unknown\])#(\d+), wl_surface#(\d+)\)")
            is { } made)
        {
            surfaces[made[1].Value] = made[2].Value;
        }
        else if (Find(line, @"-> .*?xdg_surface#(\d+)\.ack_configure") is { } acknowledged)
        {
            if (surfaces.TryGetValue(acknowledged[1].Value, out string? surface))
            {
                configured.Add(surface);
            }
        }
        else if (Regex.IsMatch(line, @"^(?:xdg_\w+|wl_\w+)#\d+: error "))
        {
            hasEnded = true;
        }
    }

    // Cursors and the like are surfaces too, with no configure to wait for.
    early.IntersectWith(surfaces.Values);
    Console.WriteLine($"{configured.Count} windows configured, {early.Count} drawn to before it");
    if (hasEnded)
    {
        Console.WriteLine("the compositor ended the app's connection");
    }
}

static void Report(string summary, List<string> examples)
{
    Console.WriteLine(summary);
    foreach (string example in examples.Take(8))
    {
        Console.WriteLine($"  {example}");
    }
}

static GroupCollection? Find(string line, string pattern) =>
    Regex.Match(line, pattern) is { Success: true } match ? match.Groups : null;

static int Number(Group group) => int.Parse(group.Value);

// The time a line of the log starts with, [hours:minutes:seconds].
static double Milliseconds(string line)
{
    Match time = Regex.Match(line, @"^\[ *(\d+):(\d+):([\d.]+)\]");
    return time.Success
        ? ((((Number(time.Groups[1]) * 60) + Number(time.Groups[2])) * 60) + double.Parse(time.Groups[3].Value)) * 1000
        : throw new InvalidDataException($"No time in: {line}");
}

internal readonly record struct Size(int Width, int Height)
{
    public override string ToString() => $"{Width}x{Height}";
}

// Where the window is in its surface: what is left round it on each side is its shadow.
internal readonly record struct Geometry(int X, int Y, int Width, int Height)
{
    public Size Surface => new(Width + (2 * X), Height + (2 * Y));

    public override string ToString() => $"({X}, {Y}, {Width}, {Height})";
}
