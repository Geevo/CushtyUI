using System.Globalization;
using System.Text;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Desktop;

/// <summary>
/// Runs any app headless from a line-based script, so a person or an agent can drive it and look at it with
/// no window: <c>MyApp --headless script.txt</c>, <c>MyApp --headless -c "check; shot page.png"</c> for commands
/// on the command line (separated by <c>;</c>), or <c>--headless</c> alone (or <c>--headless -</c>) to read
/// commands from stdin one at a time. <c>GPUCS_HEADLESS=script.txt</c> does the same without the argument.
/// Every command prints its result and then <c>ok</c> or <c>error: ...</c>. A script file stops at the first
/// error with exit code 1; stdin carries on. <c>check</c> finding problems is not such an error: the script goes on
/// (to the <c>shot</c> after it, say) and exits with 1 at its end. Run <c>help</c> for the commands.
/// </summary>
public static class HeadlessScript
{
    public static readonly string Help = """
        Commands (names are matched exactly; quote them; a role narrows the match):
          dump [all]                    print the semantic tree (role "name" value state key #id [x,y wxh]);
                                        three or more hidden siblings fold to one line unless all
          find "name" [role]            print one element and the app's line that described it
          tree ["name" [role]] [depth=N] [parts] print the element tree (or that of each element so named) with bounds,
                                        flags and each element's key, method and file:line in the app
          tree :88 | tree Page.cs:88    the tree of what that line of the app made, unnamed boxes too (first three)
          check [code...] [-code...]    list what a person would trip on, each with file:line and a fix, and
                                        fail the script at its end (the rest still runs); name codes to check
                                        only those, -code to leave one out. Codes:
        {CODES}
          click "name" [role] [double] [nosettle]  click the middle of an element (scrolled into view), twice with double
          click <x> <y> [double]        click at a point (logical px)
          menu "name" [role]            right-click an element (opens its context menu)
          drag "from" "to" [hold] [nosettle]  drag one element onto another (the middle of each); with hold the
                                        button stays down over it, to look at or film the drag, until release
          drag <x0> <y0> <x1> <y1> [hold] [nosettle]  the same between two points (logical px)
          release                       let go of the button where the pointer is
          dropfile "name" <path>...     drop files from another app onto an element
          droptext "name" "text"        drop text from another app onto an element
          hover "name" [role]           move the pointer over an element; says the cursor it shows
          move <x> <y>                  move the pointer
          focus "name" [role]           press Tab until the element has focus
          key <combo>                   e.g. tab, shift+tab, enter, escape, space, down, ctrl+a, backspace, x, f5, shift+f10, menu
          type "text"                   type text into the focused element
          typeinto "name" "text"        focus a text field, select all, type over it
          scroll "name" [role] <dy>     wheel over an element (positive dy scrolls down)
          expect "name" [role] <check>  fail unless: checked, unchecked, focused, visible, hidden, selected, unselected,
                                        disabled, enabled, invalid, valid, present, gone (no such element), value=TEXT
          settle [max-seconds]          step frames until nothing moves (done after every input command)
          advance <seconds>             move the clock forward frame by frame (for tooltips, timers)
          windows                       list the open windows (the active one gets the commands)
          window "title"                send the commands to another window
          close                         press the active window's close button (the app may refuse)
          urls                          the links the app opened, oldest first
          dialog                        list the file dialogs waiting for an answer
          dialog <path>... | cancel     answer the oldest file dialog with paths, or cancel it
          size <w> <h>                  resize the window (logical px) and lay out again
          theme light | dark            change the system's light or dark setting (an error if the app keeps a
                                        theme of its own, which it would not follow)
          capture | shot <file.png> ["name" [role]] [pad=N]
                                        render the window and save it (needs a GPU; not with GPUCS_HEADLESS_GPU=0);
                                        with an element, scrolled into view and cut to it and 24 px (or N) around
          film <file.png> <seconds> ["name" [role]] [pad=N]
                                        render every frame of the next seconds into one sheet, left to right then
                                        down, cut to the element and 24 px (or N) around it; after click ... nosettle it
                                        shows a transition as it runs
          sweep [WxH...] [light|dark...] [shots=<dir>] [code... -code...]
                                        check at each size and theme (by default the smallest the window
                                        allows and its own size, light and dark), with a shot of each in <dir>,
                                        then go back; fails as check does, each problem with its size and theme;
                                        an app with a theme of its own is checked in it alone, and says so
          diff <a.png> [b.png] [out=<diff.png>] [tolerance=N]
                                        where two images differ (one: against the window now), as a box in
                                        logical px, with the difference in red in out=
          alloc <command...>            run a command and say what the app allocated in the frames it ran
                                        (alloc advance 2, alloc scroll "Inbox" 600); run it once before
          names                         fail if a control has no name a screen reader could say (lists them)
          gpu [frames]                  redraw the window unchanged (120 times by default) and say what the GPU took
                                        a frame, p50, p95, p99 and max in us, and the layers and passes it drew
          stats                         frames, clock time, renderer, layers and passes of the last frame
          help                          this text
          quit
        Lines starting with # are comments.
        """.Replace("{CODES}\n", Indent(ElementChecks.Codes, 34));

    private static string Indent(string lines, int by)
    {
        var sb = new StringBuilder();
        foreach (string line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.Append(' ', by).Append(line.TrimStart()).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// True if the command line or environment asks for a headless run; <paramref name="source"/> is a file, "-"
    /// for stdin, or with <paramref name="inline"/> the commands themselves (<c>--headless -c "..."</c>).
    /// </summary>
    public static bool Requested(out string source, out bool inline)
    {
        if (Requested(Environment.GetCommandLineArgs(), out source, out inline))
            return true;
        source = Environment.GetEnvironmentVariable("GPUCS_HEADLESS") ?? "";
        return source.Length > 0;
    }

    /// <summary>
    /// Reads <c>--headless</c> from <paramref name="args"/> (the program's path first): its <c>-c "..."</c> wherever
    /// it stands, the app's own options before, between or after them (<c>--headless --dark -c "..."</c>), or a script
    /// file straight after it.
    /// </summary>
    internal static bool Requested(string[] args, out string source, out bool inline)
    {
        inline = false;
        source = "";
        int headless = Array.IndexOf(args, "--headless", 1);
        if (headless < 0)
            return false;
        int script = Array.IndexOf(args, "-c", 1);
        if (script > 0 && script + 1 < args.Length)
        {
            inline = true;
            source = args[script + 1];
            return true;
        }
        bool file = headless + 1 < args.Length && !args[headless + 1].StartsWith('-');
        source = file ? args[headless + 1] : "-";
        return true;
    }

    public static int Run(DesktopApp app, DesktopOptions options, string source, bool inline = false)
    {
        bool interactive = source == "-" && !inline;
        TextReader input = inline ? new StringReader(Lines(source)) : interactive ? Console.In : File.OpenText(source);
        using FontLibrary? fonts = FontLibrary.CreateDefault(options.Fonts);
        if (fonts != null) options.AddFonts?.Invoke(fonts);
        bool gpu = Environment.GetEnvironmentVariable("GPUCS_HEADLESS_GPU") != "0";
        float scale = float.TryParse(Environment.GetEnvironmentVariable("GPUCS_HEADLESS_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out float s) ? s : 1;
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Title = options.Title, Width = options.Width, Height = options.Height, Scale = scale, Fonts = fonts, Render = gpu,
            MinWidth = options.MinWidth, MinHeight = options.MinHeight, Frame = options.Frame,
        });
        Console.WriteLine($"[gpu-cs] headless {options.Width}x{options.Height} at {scale:0.##}x, {host.ThemeDescription} | {host.RendererDescription}{(interactive ? " | type help" : "")}");
        // On the system's text libraries without SheenBidi, right-to-left text lays out left to right and nothing
        // else says so: a new worktree of gpu-cs has no native/out, and seven tests failed for it with no clue why.
        if (fonts != null && !FontLibrary.SupportsBidi)
            Console.WriteLine("[gpu-cs] no right-to-left text: SheenBidi isn't loaded, so this build is on the system's text libraries (gpu-cs's native/out missing?)");
        // Piped in (tail -f cmds.txt | app --headless, a session kept open), each command is echoed as a script's is,
        // so the log reads as one, and a failed line doesn't end it, as at a terminal.
        try { return Execute(host, input, Console.Out, interactive, echo: interactive && Console.IsInputRedirected); }
        finally { if (!interactive) input.Dispose(); }
    }

    /// <summary>Commands on one line separated by <c>;</c> (not inside quotes), one a line.</summary>
    internal static string Lines(string commands)
    {
        var sb = new StringBuilder(commands.Length);
        bool quoted = false;
        for (int i = 0; i < commands.Length; i++)
        {
            char c = commands[i];
            if (c == '"' && (i == 0 || commands[i - 1] != '\\')) quoted = !quoted;
            sb.Append(c == ';' && !quoted ? '\n' : c);
        }
        return sb.ToString();
    }

    /// <summary>Runs commands from <paramref name="input"/> against <paramref name="host"/>; 1 if a script line failed.</summary>
    public static int Execute(HeadlessHost host, TextReader input, TextWriter output, bool interactive, bool echo = false)
    {
        host.Settle();
        int lineNo = 0, result = 0;
        while (input.ReadLine() is { } line)
        {
            lineNo++;
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#') continue;
            if (!interactive || echo) output.WriteLine("> " + trimmed);
            try
            {
                List<string> t = Tokenize(trimmed);
                if (t[0] is "quit" or "exit") break;
                Execute(host, t, output);
                foreach (string note in host.TakeNotes()) output.WriteLine("note: " + note);
                output.WriteLine("ok");
            }
            catch (ProblemsFound e)
            {
                output.WriteLine($"{(interactive ? "" : $"line {lineNo}: ")}{e.Message}");
                result = 1; // the rest of the script still runs: the shot after a check is what shows the problem
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or IOException or TimeoutException)
            {
                output.WriteLine($"error: {(interactive ? "" : $"line {lineNo}: ")}{e.Message}");
                if (!interactive) return 1;
            }
            output.Flush();
            if (host.QuitRequested) break;
        }
        return result;
    }

    // What check found: reported, and the script fails at its end rather than here.
    private sealed class ProblemsFound(string message) : Exception(message);

    private static void Execute(HeadlessHost root, List<string> t, TextWriter output)
    {
        HeadlessHost host = root.Active; // commands go to the window a user would be looking at
        string cmd = t[0].ToLowerInvariant();
        switch (cmd)
        {
            case "windows":
                foreach (HeadlessHost w in root.Windows)
                {
                    string flags = (w == host ? " active" : "") + (w.Window.Options.Modal ? " modal" : "") + (w.Ui.Blocked ? " blocked" : "");
                    output.WriteLine($"window \"{w.Title}\"{flags} [{w.Ui.Width:0.#}x{w.Ui.Height:0.#}]");
                }
                break;
            case "window": root.Activate(t[Arg(t, 1)]); root.Settle(); break;
            case "close": host.RequestClose(); root.Settle(); break;
            case "dialog":
            {
                HeadlessFileDialogs dialogs = root.FileDialogs;
                if (t.Count == 1)
                {
                    foreach (FileDialog d in dialogs.Pending)
                        output.WriteLine($"{d.Kind.ToString().ToLowerInvariant()} dialog{(d.Title != null ? $" \"{d.Title}\"" : "")}{(d.AllowMany ? " many" : "")}"
                            + (d.Filters.Length > 0 ? " filters=" + string.Join(";", Array.ConvertAll(d.Filters, f => $"{f.Name}:{f.Pattern}")) : ""));
                    if (dialogs.Count == 0) output.WriteLine("no file dialog open");
                    break;
                }
                if (t[1] == "cancel") dialogs.Cancel();
                else dialogs.Answer(t.GetRange(1, t.Count - 1).ConvertAll(Path.GetFullPath).ToArray());
                root.Settle();
                break;
            }
            case "help": output.Write(Help); break;
            case "urls":
                foreach (string url in root.OpenedUrls) output.WriteLine(url);
                break;
            case "dump": output.Write(t.Count > 1 && t[1] == "all" ? host.Dump() : host.DumpFolded()); break;
            case "find":
            {
                SemanticNode n = host.Find(t[Arg(t, 1)], RoleAt(t, 2));
                output.Write(n.ToString());
                if (ElementInspection.SourceOf(host.Elements, n.VisualId - 1, out ElementInfo at) is { } where)
                    output.WriteLine($"  at {where}{(at.Id != n.VisualId - 1 ? $", inside {ElementInspection.Describe(in at)}" : "")}");
                break;
            }
            case "tree":
            {
                int depth = int.MaxValue, id = 0;
                bool parts = false;
                var rest = new List<string>();
                foreach (string a in t.GetRange(1, t.Count - 1))
                    if (a.StartsWith("depth=", StringComparison.Ordinal)) depth = Int(a.AsSpan(6));
                    else if (a == "parts") parts = true;
                    else rest.Add(a);
                if (rest.Count == 0)
                {
                    output.Write(host.ElementDump(id, depth, parts));
                    break;
                }
                // What a line of the app made: :88 or Billing.cs:88, the outermost elements from it.
                if (ByLine(host, rest[0]) is { } made)
                {
                    if (made.Count == 0) throw new InvalidOperationException($"Nothing on the page was made at {rest[0]}; `tree` shows each element's line.");
                    for (int i = 0; i < made.Count && i < 3; i++)
                    {
                        if (made.Count > 1) output.WriteLine($"-- {i + 1} of {made.Count}");
                        output.Write(host.ElementDump(made[i], depth, parts));
                    }
                    if (made.Count > 3) output.WriteLine($"-- {made.Count - 3} more from {rest[0]}");
                    break;
                }
                // Every element so named, one tree after another: a name the page uses twice shows both.
                Role role = rest.Count > 1 && Semantics.TryParseRole(rest[1], out Role r) ? r : Role.None;
                List<SemanticNode> all = Semantics.FindAll(host.Semantics(), rest[0], role);
                if (all.Count <= 1) all = [host.Find(rest[0], role)]; // none: fails with what there is
                // A card and its title both named alike: the card's tree holds the title, so show the card alone.
                all.RemoveAll(n => all.Exists(o => o.VisualId != n.VisualId && Inside(host, n.VisualId - 1, o.VisualId - 1)));
                for (int i = 0; i < all.Count; i++)
                {
                    if (all.Count > 1) output.WriteLine($"-- {i + 1} of {all.Count}: {all[i].ToString().Trim()}");
                    output.Write(host.ElementDump(all[i].VisualId - 1, depth, parts));
                }
                break;
            }
            case "check":
            {
                var only = new HashSet<string>();
                var skip = new HashSet<string>();
                foreach (string a in t.GetRange(1, t.Count - 1))
                    if (a.StartsWith('-')) skip.Add(a[1..]); else only.Add(a);
                List<string> lines = Report(host, only, skip);
                if (lines.Count > 0) throw new ProblemsFound($"{lines.Count} problem(s):\n" + string.Join('\n', lines));
                output.WriteLine("no problems");
                break;
            }
            case "sweep": Sweep(root, t, output); break;
            case "diff": Diff(host, t, output); break;
            case "alloc":
            {
                if (t.Count < 2) throw new ArgumentException("alloc needs a command to measure, e.g. alloc advance 2 (try help)");
                long bytes = root.AllocatedBytes, inRender = root.AppRenderAllocatedBytes;
                int pumps = root.Pumps, allocating = root.AllocatingPumps;
                Execute(root, t.GetRange(1, t.Count - 1), output);
                bytes = root.AllocatedBytes - bytes;
                inRender = root.AppRenderAllocatedBytes - inRender;
                pumps = root.Pumps - pumps;
                allocating = root.AllocatingPumps - allocating;
                output.WriteLine($"allocated {bytes:N0} B in {allocating} of {pumps} frame(s)"
                    + (pumps > 0 ? $", {bytes / (double)pumps:N0} B a frame" : "")
                    + (bytes > 0 ? $"; {inRender:N0} B of it in the app's Render, {bytes - inRender:N0} B in Update, the tree and the frame" : "")
                    + (bytes > 0 && !root.AllocCaveatSaid ? " (run it once before to leave out first-time work: caches, glyphs, layouts)" : "")
                    + (bytes > 0 && !root.AllocCaveatSaid && System.Runtime.JitInfo.GetCompiledMethodCount() > 0
                        ? "\n  under JIT, code run a few times a second can stay unoptimised, where $\"{n}\" into a span boxes n"
                          + " (24 B a hole): measure the published NativeAOT build before calling it a leak" : ""));
                if (bytes > 0) root.AllocCaveatSaid = true; // said once a run: an agent reads it every time it's printed
                break;
            }
            case "names":
            {
                List<SemanticNode> unnamed = Semantics.FindUnnamed(host.Semantics());
                if (unnamed.Count > 0)
                {
                    var sb = new System.Text.StringBuilder($"{unnamed.Count} control(s) with no name (give them text, Label() or LabelledBy()):");
                    foreach (SemanticNode n in unnamed) sb.Append("\n  ").Append(n.ToString().TrimEnd());
                    throw new InvalidOperationException(sb.ToString());
                }
                break;
            }
            case "stats":
                output.WriteLine($"frames {host.FramesRendered}, clock {host.Now:0.###} s, renderer {host.RendererDescription}, "
                    + $"layers {host.LastLayers}, passes {host.LastRenderPasses}");
                break;
            case "gpu":
            {
                int frames = t.Count > 1 ? Int(t[1]) : 120;
                var times = new SampleWindow();
                host.GpuTimes = times;
                try
                {
                    for (int i = 0; i < frames; i++)
                    {
                        host.Compositor.Invalidate();
                        host.Pump();
                    }
                    host.Pump();
                }
                finally { host.GpuTimes = null; }
                output.WriteLine(times.Count == 0
                    ? $"no GPU times (the adapter has no timestamp queries, or GPUCS_GPU_TIMING=0); layers {host.LastLayers}, passes {host.LastRenderPasses}"
                    : $"gpu {times.Compute()} us over {frames} redrawn frame(s), layers {host.LastLayers}, passes {host.LastRenderPasses}");
                break;
            }
            case "settle":
                double took = host.Settle(t.Count > 1 ? Num(t[1]) : 10);
                output.WriteLine($"settled after {took:0.###} s");
                break;
            case "advance": host.Advance(Num(t[Arg(t, 1)])); break;
            case "size":
            {
                float w = Num(t[Arg(t, 1)]), h = Num(t[Arg(t, 2)]);
                host.Resize(w, h);
                host.Settle();
                // Below the app's smallest window: laid out all the same, but no one will see it, so a problem
                // found there isn't one. Said, not refused, as a test may want it.
                var (_, _, minW, minH) = root.StartSize;
                if (w < minW || h < minH)
                    output.WriteLine($"note: {w:0}x{h:0} is smaller than the window can be ({minW}x{minH}, the app's MinWidth and MinHeight); check there finds what no one sees");
                break;
            }
            case "theme":
                if (!host.FollowsSystemTheme)
                    throw new ArgumentException("the app keeps a theme of its own, so the system's light or dark changes nothing; "
                        + "set UiApp.Theme to Theme.System or Theme.Follow(light, dark) to follow it, or switch the app's own way");
                host.SetSystemTheme(t[Arg(t, 1)].ToLowerInvariant() switch
                {
                    "light" => SystemTheme.Light,
                    "dark" => SystemTheme.Dark,
                    _ => throw new ArgumentException($"theme is light or dark, not \"{t[1]}\""),
                });
                root.Settle();
                break;
            case "click":
            {
                bool settle = t[^1] != "nosettle"; // to film what the click starts
                if (!settle) t.RemoveAt(t.Count - 1);
                bool twice = t.Count >= 3 && t[^1] == "double";
                if (twice) t.RemoveAt(t.Count - 1);
                if (t.Count >= 3 && IsNumber(t[1]) && IsNumber(t[2]))
                {
                    host.Click(Num(t[1]), Num(t[2]));
                    if (twice) host.Click(Num(t[1]), Num(t[2]), clicks: 2);
                }
                else if (twice) host.DoubleClick(t[Arg(t, 1)], RoleAt(t, 2));
                else host.Click(t[Arg(t, 1)], RoleAt(t, 2));
                if (settle) host.Settle();
                break;
            }
            case "film": Film(host, t, output); break;
            case "menu": host.ContextClick(t[Arg(t, 1)], RoleAt(t, 2)); break;
            case "drag":
            {
                bool settle = t[^1] != "nosettle";
                if (!settle) t.RemoveAt(t.Count - 1);
                bool hold = t[^1] == "hold";
                if (hold) t.RemoveAt(t.Count - 1);
                if (t.Count >= 5 && IsNumber(t[1]) && IsNumber(t[2]) && IsNumber(t[3]) && IsNumber(t[4]))
                {
                    host.DragTo(Num(t[1]), Num(t[2]), Num(t[3]), Num(t[4]), release: !hold);
                    if (settle) host.Settle();
                }
                else host.Drag(t[Arg(t, 1)], t[Arg(t, 2)], release: !hold, settle: settle);
                break;
            }
            case "release": host.PointerUp(host.Pointer.X, host.Pointer.Y); host.Settle(); break;
            case "dropfile" or "droptext":
            {
                SemanticNode n = host.Find(t[Arg(t, 1)]);
                float x = n.Bounds.X + n.Bounds.Width / 2, y = n.Bounds.Y + n.Bounds.Height / 2;
                if (cmd == "droptext") host.DropText(x, y, t[Arg(t, 2)]);
                else host.DropFiles(x, y, t.GetRange(2, Math.Max(1, t.Count - 2)).ConvertAll(Path.GetFullPath).ToArray());
                host.Settle();
                break;
            }
            case "hover":
            {
                SemanticNode n = host.Find(t[Arg(t, 1)], RoleAt(t, 2));
                host.PointerMove(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);
                host.Settle();
                output.WriteLine($"cursor {host.TextInput.Cursor}");
                break;
            }
            case "move": host.PointerMove(Num(t[Arg(t, 1)]), Num(t[Arg(t, 2)])); host.Settle(); break;
            case "focus": host.Focus(t[Arg(t, 1)], RoleAt(t, 2)); host.Settle(); break;
            case "key":
            {
                (int key, KeyModifiers mods) = ParseKey(t[Arg(t, 1)]);
                host.Key(key, mods);
                host.Settle();
                break;
            }
            case "type":
                if (host.Focused is null) throw new InvalidOperationException(NothingFocused(host));
                host.Type(t[Arg(t, 1)]); host.Settle(); break;
            case "typeinto": host.TypeInto(t[Arg(t, 1)], t[Arg(t, 2)]); host.Settle(); break;
            case "scroll":
            {
                // scroll "name" [role] <amount>, the role as click and find take it.
                Role role = RoleAt(t, 2);
                SemanticNode n = host.Find(t[Arg(t, 1)], role);
                host.Wheel(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2, 0, Num(t[Arg(t, role == Role.None ? 2 : 3)]));
                host.Settle();
                break;
            }
            case "expect": Expect(host, t); break;
            case "capture" or "shot":
            {
                float pad = TakePad(t);
                string path = Path.GetFullPath(t[Arg(t, 1)]);
                if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"shot writes a PNG: give a path ending .png, not {t[Arg(t, 1)]}");
                // With an element: scrolled into view and cut to it, so a part below the fold can be looked at.
                if (t.Count > 2) host.ScrollIntoView(host.Find(t[2], RoleAt(t, 3)), pad);
                RgbaImage image = host.Capture();
                if (t.Count > 2) image = Crop(image, host.Find(t[2], RoleAt(t, 3)).Bounds, pad, host.Ui.Scale);
                Png.Save(image, path);
                output.WriteLine($"saved {image.Width}x{image.Height} to {path}");
                break;
            }
            default: throw new ArgumentException($"unknown command \"{t[0]}\" (try help)");
        }
    }

    private static void Expect(HeadlessHost host, List<string> t)
    {
        Role role = RoleAt(t, 2);
        int checkAt = role == Role.None ? 2 : 3;
        string check = t[Arg(t, checkAt)];
        // gone: no element of that name (and role) at all, as after a dialog shuts or a row is removed.
        if (check is "gone")
        {
            List<SemanticNode> all = Semantics.FindAll(host.Semantics(), t[1], role);
            if (all.Count > 0) throw new InvalidOperationException($"expected gone, found: {all[0].ToString().TrimEnd()}");
            return;
        }
        SemanticNode n = host.Find(t[Arg(t, 1)], role);
        bool pass = check switch
        {
            "present" => true,
            "selected" => n.Is(SemanticState.Selected),
            "unselected" => !n.Is(SemanticState.Selected),
            "disabled" => n.Is(SemanticState.Disabled),
            "enabled" => !n.Is(SemanticState.Disabled),
            "invalid" => n.Is(SemanticState.Invalid),
            "valid" => !n.Is(SemanticState.Invalid),
            "checked" or "on" => n.Is(SemanticState.Checked),
            "unchecked" or "off" => !n.Is(SemanticState.Checked),
            "focused" => n.Is(SemanticState.Focused),
            "visible" => n.Is(SemanticState.Visible),
            "hidden" => !n.Is(SemanticState.Visible),
            _ when check.StartsWith("value=", StringComparison.Ordinal) => n.Value == check[6..],
            _ => throw new ArgumentException($"unknown check \"{check}\": checked unchecked on off focused visible hidden selected unselected disabled enabled invalid valid present gone value=<text>"),
        };
        if (!pass) throw new InvalidOperationException($"expected {check}, found: {n.ToString().TrimEnd()}");
    }

    // check's lines: the same line described many times (a list's rows) is one problem to fix.
    // type with nothing focused would send the text nowhere and say ok: the next step then fails far from the cause.
    private static string NothingFocused(HeadlessHost host)
    {
        var sb = new StringBuilder("Nothing has focus, so the text would go nowhere. Click or focus a field first, or use typeinto \"name\" \"text\"");
        int n = 0;
        foreach (SemanticNode f in host.Semantics())
            if (f.Role == Role.TextField && n++ < 5) sb.Append(n == 1 ? ":\n" : "\n").Append("  ").Append(f.ToString().Trim());
        if (n == 0) sb.Append(" (the page has no text field)");
        return sb.ToString();
    }

    // The outermost elements a line of the app made, for ":88" or "Billing.cs:88"; null when spec isn't a line.
    private static List<int>? ByLine(HeadlessHost host, string spec)
    {
        int colon = spec.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(spec.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int line)) return null;
        string file = spec[..colon];
        if (file.Length > 0 && !file.EndsWith(".cs", StringComparison.Ordinal)) return null;
        var found = new List<int>();
        Walk(0);
        return found;

        void Walk(int id)
        {
            if (!host.Elements.TryInspect(id, out ElementInfo e)) return;
            if (e.SourceLine == line && e.SourceFile is { } f
                && (file.Length == 0 || f.EndsWith(file, StringComparison.Ordinal) && (f.Length == file.Length || f[^(file.Length + 1)] is '/' or '\\')))
            {
                found.Add(id);
                return;
            }
            for (int c = host.Elements.InspectFirstChild(id); c >= 0; c = host.Elements.InspectNextSibling(c)) Walk(c);
        }
    }

    // Whether element id is inside outer (or is it).
    private static bool Inside(HeadlessHost host, int id, int outer)
    {
        for (int p = id; p >= 0 && host.Elements.TryInspect(p, out ElementInfo e); p = e.Parent)
            if (p == outer) return true;
        return false;
    }

    private static List<string> Report(HeadlessHost host, HashSet<string> only, HashSet<string> skip) =>
        Problems(host, only, skip).ConvertAll(p => p.Line + (p.Alike > 1 ? $" ({p.Alike} alike)" : ""));

    private static List<(string Key, string Line, int Alike)> Problems(HeadlessHost host, HashSet<string> only, HashSet<string> skip)
    {
        // One line per cause: a loop's rows that differ only in their text ("Maya", "Theo") are one problem at one line.
        var counts = new Dictionary<string, (string Line, int Count)>();
        var order = new List<string>();
        foreach (ElementProblem p in host.Check())
        {
            if (only.Count > 0 && !only.Contains(p.Code) || skip.Contains(p.Code)) continue;
            string key = p.SourceFile != null ? $"{p.Where}: {p.Code}" : p.ToString();
            if (counts.TryGetValue(key, out var c)) counts[key] = (c.Line, c.Count + 1);
            else { counts[key] = (p.ToString(), 1); order.Add(key); }
        }
        return order.ConvertAll(key => (key, counts[key].Line, counts[key].Count));
    }

    // check at each size and theme, a shot of each when asked, then back to where it was.
    private static void Sweep(HeadlessHost root, List<string> t, TextWriter output)
    {
        HeadlessHost host = root.Active;
        var sizes = new List<(float W, float H)>();
        var themes = new List<SystemTheme>();
        var only = new HashSet<string>();
        var skip = new HashSet<string>();
        string? shots = null;
        foreach (string a in t.GetRange(1, t.Count - 1))
        {
            int x = a.IndexOf('x');
            if (a.StartsWith("shots=", StringComparison.Ordinal)) shots = Path.GetFullPath(a[6..]);
            else if (a is "light" or "dark") themes.Add(a == "light" ? SystemTheme.Light : SystemTheme.Dark);
            else if (x > 0 && IsNumber(a[..x]) && IsNumber(a[(x + 1)..])) sizes.Add((Num(a[..x]), Num(a[(x + 1)..])));
            else if (a.StartsWith('-')) skip.Add(a[1..]);
            else only.Add(a);
        }
        (int w0, int h0, int minW, int minH) = host.StartSize;
        float nowW = host.Ui.Width, nowH = host.Ui.Height;
        SystemTheme nowTheme = host.Ui.SystemTheme;
        if (sizes.Count == 0)
        {
            if (minW > 0 || minH > 0) sizes.Add((Math.Max(minW, 1), Math.Max(minH, 1))); // the smallest it allows
            // Just under each width the app's layout changes at (ui.Below), and at it, within what the window allows.
            foreach (float b in host.Breakpoints.ToArray())
                foreach (float w in (float[])[b - 1, b])
                    if (w >= minW && !sizes.Exists(s => s.W == w)) sizes.Add((w, h0));
            if (!sizes.Exists(s => s.W == w0 && s.H == h0)) sizes.Add((w0, h0));
        }
        if (themes.Count == 0) themes.AddRange([SystemTheme.Light, SystemTheme.Dark]);
        // An app with a theme of its own looks the same under either, so check it once and say why.
        bool follows = host.FollowsSystemTheme;
        if (!follows)
        {
            themes.Clear();
            themes.Add(nowTheme);
            output.WriteLine("the app keeps a theme of its own (not Theme.System or Theme.Follow), so only it is checked, once a size");
        }
        if (shots != null) Directory.CreateDirectory(shots);
        // A problem found at several sizes and themes is one problem: printed once with where it was found, as
        // check prints a list's rows once (a narrow column in 8 rows at 2 themes was 16 lines, 4.6 KB).
        var found = new Dictionary<string, (List<string> Where, int Alike, string Line)>();
        var order = new List<string>();
        try
        {
            foreach ((float w, float h) in sizes)
                foreach (SystemTheme theme in themes)
                {
                    host.Resize(w, h);
                    root.SetSystemTheme(theme);
                    root.Settle();
                    string label = $"{w:0}x{h:0} {(!follows ? "own theme" : theme == SystemTheme.Dark ? "dark" : "light")}";
                    List<(string Key, string Line, int Alike)> lines = Problems(host, only, skip);
                    foreach ((string key, string line, int alike) in lines)
                    {
                        if (!found.TryGetValue(key, out var f)) { f = ([], 0, line); order.Add(key); }
                        f.Where.Add(label);
                        found[key] = (f.Where, Math.Max(f.Alike, alike), f.Line);
                    }
                    string shot = "";
                    if (shots != null)
                    {
                        string path = Path.Combine(shots, $"{w:0}x{h:0}-{(theme == SystemTheme.Dark ? "dark" : "light")}.png");
                        Png.Save(host.Capture(), path);
                        shot = $", {path}";
                    }
                    output.WriteLine($"{label}: {(lines.Count == 0 ? "no problems" : $"{lines.Count} problem(s)")}{shot}");
                }
        }
        finally
        {
            host.Resize(nowW, nowH);
            root.SetSystemTheme(nowTheme);
            root.Settle();
        }
        if (order.Count > 0)
            throw new ProblemsFound($"{order.Count} problem(s):\n" + string.Join('\n', order.ConvertAll(key =>
                $"[{Places(found[key].Where)}] {found[key].Line}{(found[key].Alike > 1 ? $" ({found[key].Alike} alike)" : "")}")));
    }

    // "380x560 light+dark, 899x820 dark": where a problem was found, each size once.
    private static string Places(List<string> labels)
    {
        var sizes = new List<string>();
        var themes = new Dictionary<string, List<string>>();
        foreach (string label in labels)
        {
            int space = label.IndexOf(' ');
            string size = label[..space], theme = label[(space + 1)..];
            if (!themes.TryGetValue(size, out List<string>? list)) { themes[size] = list = []; sizes.Add(size); }
            list.Add(theme);
        }
        return string.Join(", ", sizes.ConvertAll(size => $"{size} {string.Join('+', themes[size])}"));
    }

    // Two images, or one and the window now: where they differ, in logical px, and a picture of it.
    private static void Diff(HeadlessHost host, List<string> t, TextWriter output)
    {
        var files = new List<string>();
        string? outPath = null;
        int tolerance = 2;
        foreach (string a in t.GetRange(1, t.Count - 1))
            if (a.StartsWith("out=", StringComparison.Ordinal)) outPath = Path.GetFullPath(a[4..]);
            else if (a.StartsWith("tolerance=", StringComparison.Ordinal)) tolerance = Int(a.AsSpan(10));
            else files.Add(a);
        if (files.Count is 0 or > 2) throw new ArgumentException("diff <a.png> [b.png] [out=diff.png] [tolerance=N] (one image: against the window now)");
        RgbaImage a0 = Png.Load(Path.GetFullPath(files[0]));
        RgbaImage b0 = files.Count == 2 ? Png.Load(Path.GetFullPath(files[1])) : host.Capture();
        if (a0.Width != b0.Width || a0.Height != b0.Height)
        {
            output.WriteLine($"sizes differ: {a0.Width}x{a0.Height} and {b0.Width}x{b0.Height}");
            return;
        }
        var picture = outPath != null ? new RgbaImage(a0.Width, a0.Height) : null;
        ImageDiff d = ImageDiff.Compare(a0, b0, tolerance, picture);
        if (d.PixelsOverTolerance == 0)
        {
            output.WriteLine(d.MaxDelta == 0 ? "same" : $"same within {tolerance} (largest difference {d.MaxDelta})");
            return;
        }
        // The box round what changed, in the window's logical px.
        int x0 = a0.Width, y0 = a0.Height, x1 = -1, y1 = -1;
        byte[] pa = a0.Pixels, pb = b0.Pixels;
        for (int i = 0; i < pa.Length; i += 4)
        {
            int m = Math.Max(Math.Max(Math.Abs(pa[i] - pb[i]), Math.Abs(pa[i + 1] - pb[i + 1])), Math.Max(Math.Abs(pa[i + 2] - pb[i + 2]), Math.Abs(pa[i + 3] - pb[i + 3])));
            if (m <= tolerance) continue;
            int x = i / 4 % a0.Width, y = i / 4 / a0.Width;
            x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
        }
        float s = host.Ui.Scale;
        output.WriteLine($"{d.PixelsOverTolerance:N0} px differ by more than {tolerance} (largest {d.MaxDelta}), "
            + $"within [{x0 / s:0},{y0 / s:0} {(x1 - x0 + 1) / s:0}x{(y1 - y0 + 1) / s:0}]");
        if (picture != null)
        {
            Png.Save(picture, outPath!);
            output.WriteLine($"saved the difference in red to {outPath}");
        }
    }

    // A contact sheet: each frame of the next seconds, 1/60 s apart, cut to an element and tiled in one image.
    private static void Film(HeadlessHost host, List<string> t, TextWriter output)
    {
        float pad = TakePad(t);
        string path = Path.GetFullPath(t[Arg(t, 1)]);
        int frames = Math.Clamp((int)MathF.Round(Num(t[Arg(t, 2)]) * 60), 1, 240);
        float scale = host.Ui.Scale;
        // An element not wholly in the window is scrolled into view first, as shot does; one that is stays put, so
        // an animation started with nosettle isn't settled by the scroll.
        RgbaImage first = host.Capture();
        if (t.Count > 3)
        {
            RectF shown = host.Find(t[3], RoleAt(t, 4)).Bounds;
            bool inside = shown.X >= 0 && shown.Y >= 0
                && shown.Right * scale <= first.Width && shown.Bottom * scale <= first.Height;
            if (!inside)
            {
                host.ScrollIntoView(host.Find(t[3], RoleAt(t, 4)), pad);
                first = host.Capture();
            }
        }

        int x0 = 0, y0 = 0, w = first.Width, h = first.Height;
        if (t.Count > 3)
        {
            RectF b = host.Find(t[3], RoleAt(t, 4)).Bounds;
            x0 = Math.Max(0, (int)((b.X - pad) * scale));
            y0 = Math.Max(0, (int)((b.Y - pad) * scale));
            x0 = Math.Min(x0, first.Width - 1);
            y0 = Math.Min(y0, first.Height - 1);
            w = Math.Clamp((int)((b.Width + 2 * pad) * scale), 1, first.Width - x0);
            h = Math.Clamp((int)((b.Height + 2 * pad) * scale), 1, first.Height - y0);
        }
        int cols = Math.Max(1, Math.Min(frames, 2400 / Math.Max(1, w + 2))), rows = (frames + cols - 1) / cols;
        var sheet = new RgbaImage(cols * (w + 2), rows * (h + 2));
        for (int f = 0; f < frames; f++)
        {
            RgbaImage frame = f == 0 ? first : host.Capture();
            int sx = f % cols * (w + 2), sy = f / cols * (h + 2);
            for (int y = 0; y < h; y++)
                frame.Pixels.AsSpan(((y0 + y) * frame.Width + x0) * 4, w * 4)
                    .CopyTo(sheet.Pixels.AsSpan(((sy + y) * sheet.Width + sx) * 4));
            host.Advance(1.0 / 60);
        }
        Png.Save(sheet, path);
        output.WriteLine($"saved {frames} frames of {w}x{h}, {cols} a row, to {path}");
    }

    // pad=N: how much round an element a picture keeps (24 px), more to see what it moves into.
    private static float TakePad(List<string> t)
    {
        int i = t.FindIndex(a => a.StartsWith("pad=", StringComparison.Ordinal));
        if (i <= 0) return 24;
        float pad = Num(t[i][4..]);
        t.RemoveAt(i);
        return pad;
    }

    private static RgbaImage Crop(RgbaImage image, RectF b, float pad, float scale)
    {
        int x0 = Math.Clamp((int)((b.X - pad) * scale), 0, image.Width - 1), y0 = Math.Clamp((int)((b.Y - pad) * scale), 0, image.Height - 1);
        int w = Math.Clamp((int)((b.Width + 2 * pad) * scale), 1, image.Width - x0), h = Math.Clamp((int)((b.Height + 2 * pad) * scale), 1, image.Height - y0);
        var cut = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
            image.Pixels.AsSpan(((y0 + y) * image.Width + x0) * 4, w * 4).CopyTo(cut.Pixels.AsSpan(y * w * 4));
        return cut;
    }

    internal static int Arg(List<string> t, int i) =>
        i < t.Count ? i : throw new ArgumentException($"\"{t[0]}\" needs more arguments (try help)");

    internal static Role RoleAt(List<string> t, int i) =>
        i < t.Count && Semantics.TryParseRole(t[i], out Role role) ? role : Role.None;

    private static bool IsNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    internal static float Num(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v
        : throw new ArgumentException($"expected a number, not \"{s}\" (help lists each command's arguments)");

    private static int Int(ReadOnlySpan<char> s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v
        : throw new ArgumentException($"expected a whole number, not \"{s}\" (help lists each command's arguments)");

    /// <summary>"ctrl+shift+tab" → (Tab, Ctrl|Shift). Single characters are their own key code.</summary>
    internal static (int Key, KeyModifiers Mods) ParseKey(string combo)
    {
        var mods = KeyModifiers.None;
        string[] parts = combo.ToLowerInvariant().Split('+');
        for (int i = 0; i < parts.Length - 1; i++)
            mods |= parts[i] switch
            {
                "ctrl" or "control" => KeyModifiers.Ctrl,
                "shift" => KeyModifiers.Shift,
                "alt" => KeyModifiers.Alt,
                "meta" or "super" or "cmd" => KeyModifiers.Meta,
                _ => throw new ArgumentException($"unknown modifier \"{parts[i]}\""),
            };
        string name = parts[^1];
        int key = name switch
        {
            "tab" => Keys.Tab, "enter" or "return" => Keys.Enter, "escape" or "esc" => Keys.Escape,
            "space" => Keys.Space, "backspace" => Keys.Backspace, "delete" or "del" => Keys.Delete,
            "left" => Keys.Left, "right" => Keys.Right, "up" => Keys.Up, "down" => Keys.Down,
            "home" => Keys.Home, "end" => Keys.End, "pageup" => Keys.PageUp, "pagedown" => Keys.PageDown,
            "insert" or "ins" => Keys.Insert, "menu" or "application" => Keys.Application,
            _ when name.Length is 2 or 3 && name[0] == 'f' && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 12 => Keys.F1 + f - 1,
            _ when name.Length == 1 => name[0],
            _ => throw new ArgumentException($"unknown key \"{name}\""),
        };
        return (key, mods);
    }

    /// <summary>
    /// Splits on spaces like a shell: double quotes group anywhere in a word (<c>value="a b"</c> is one token,
    /// <c>value=a b</c>), with \" and \\ escapes inside them.
    /// </summary>
    internal static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        int i = 0;
        while (true)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;
            sb.Clear();
            bool quoted = false;
            for (; i < line.Length && (quoted || !char.IsWhiteSpace(line[i])); i++)
            {
                char c = line[i];
                if (c == '"') quoted = !quoted;
                else if (quoted && c == '\\' && i + 1 < line.Length && line[i + 1] is '"' or '\\') sb.Append(line[++i]);
                else sb.Append(c);
            }
            if (quoted) throw new FormatException("unclosed quote");
            tokens.Add(sb.ToString());
        }
        return tokens;
    }
}
