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
    public static readonly string Help = ("""
        Commands (names are matched exactly; quote them; a role narrows the match):
          dump [all] [full]             print the semantic tree (role "name" value state key #id [x,y wxh]);
                                        three or more hidden siblings fold to one line unless all; a name,
                                        description or value past 200 characters is cut, with its length, unless full
          find "name" [role] [full]     print one element and the app's line that described it
          actions "name" [role] [full]  what the element does when used: each click, key, menu, drop or drag and
                                        the command it runs, with the file and line that set it up; keys bound by
                                        what it's in say "inside" and are taken while the focus is in it
          tree ["name" [role]] [depth=N] [parts] print the element tree (or that of each element so named) with bounds,
                                        flags and each element's key, method and file:line in the app
          tree :88 | tree Page.cs:88    the tree of what that line of the app made, unnamed boxes too (first three)
          check [code...] [-code...]    list what a person would trip on, each with file:line and a fix, and
                                        fail the script at its end (the rest still runs); name codes to check
                                        only those, -code to leave one out. Codes:
        {CODES}
        """
        + "\n  click \"name\" [role] [keys] [double] [nosettle]  click the middle of an element (scrolled into "
        + "view), twice with double, with keys held: ctrl, shift, alt, meta or ctrl+shift\n"
        + """
          click <x> <y> [keys] [double] click at a point (logical px)
          click <x> <y> clicks <n>      one press the system counts as the nth of quick ones: whether a press
                                        after one on a neighbouring row is a double click
          menu "name" [role]            right-click an element (opens its context menu)
          drag "from" "to" [hold] [nosettle]  drag one element onto another (the middle of each); with hold the
                                        button stays down over it, to look at or film the drag, until release;
                                        held at an edge, what it's in scrolls as advance moves the clock
          drag <x0> <y0> <x1> <y1> [hold] [nosettle]  the same between two points (logical px)
          release                       let go of the button where the pointer is
          dragfile "name" [role]        hold a drag from another app over an element, named once the drag has
                                        come in and been drawn (as a drop hint it shows); again to move it
          dragfile <x> <y>              the same at a point (logical px)
          dropfile "name" [role] <path>...  drop files from another app onto an element, the held drag if there
                                        is one; a word that names a role and no file is the role
          droptext "name" [role] "text" drop text from another app onto an element, the same way
          leavedrag                     take the held drag out of the window, dropping nothing
          hover "name" [role]           move the pointer over an element; says the cursor it shows
          hover <x> <y>                 the same at a point (logical px)
          move <x> <y>                  move the pointer
          focus "name" [role]           press Tab until the element has focus
        """
        + "\n  key <combo> [nosettle]        e.g. tab, shift+tab, enter, escape, space, down, ctrl+a, backspace, "
        + "x, f5, shift+f10, menu\n"
        + """
          type "text" [nosettle]        type text into the focused element
          typeinto "name" "text"        focus a text or password field, select all, type
          scroll "name" [role] <dy> [dx]  wheel over an element (positive dy scrolls down, dx right)
          scroll "name" [role] top|bottom  wheel what's under an element to its start or its end
          wait <seconds>                real time passes, what other threads post to the app (a server's stream)
                                        running as it comes; the clock stands still
          wait "name" [role] [seconds]  the same until an element of that name is there (10 s at most)
          expect "name" [role] <check>  fail unless: checked, unchecked, focused, visible, hidden, selected, unselected,
                                        disabled, enabled, invalid, valid, present, gone (no such element), value=TEXT
          settle [max-seconds]          step frames until nothing moves, then wait for image decodes and the app's
                                        async work (done after every input command)
          advance <seconds>             move the clock forward frame by frame (for tooltips, timers)
          windows                       list the open windows (the active one gets the commands)
          window "title"                send the commands to another window
          close                         press the active window's close button (the app may refuse)
          urls                          the links the app opened, oldest first
          dragout [copied|moved|cancelled]  what the last drag out to another app carried; with a word,
                                        end it as a target that took a copy, moved it or refused it would
          dialog                        list the file dialogs waiting for an answer
          dialog <path>... | cancel     answer the oldest file dialog with paths, or cancel it
          size <w> <h>                  resize the window (logical px) and lay out again
          theme light | dark            change the system's light or dark setting (an error if the app keeps a
                                        theme of its own, which it would not follow)
          textscale <n>                 change the system's text size, as a multiple (1.25 makes 14 px 17.5)
          motion reduced | full         change the system's reduced motion setting
          capture | shot <file.png> ["name" [role]] [pad=N]
                                        render the window and save it (needs a GPU; not with GPUCS_HEADLESS_GPU=0);
                                        with an element, scrolled into view and cut to it and 24 px (or N) around;
                                        a click settles first, so a transition shows finished: film shows it running
          film <file.png> <seconds> ["name" [role]] [pad=N]
                                        render every frame of the next seconds into one sheet, left to right then
                                        down, cut to the element and 24 px (or N) around it; after click or key
                                        ... nosettle it shows a transition as it runs
          sweep [WxH...] [light|dark...] [shots=<dir>] [code... -code...]
                                        check at each size and theme (by default the smallest the window
                                        allows, each side of each width the layout changes at, the window's
                                        or a container's, and its own size, light and dark), a shot of each in <dir>,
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
        Where several elements have a name, #n after it picks the nth as an error lists them: click "Rename" #2.
        Lines starting with # are comments.
        """).Replace("{CODES}\n", Indent(ElementChecks.Codes, 34));

    private static string Indent(string lines, int by)
    {
        var text = new StringBuilder();
        foreach (string line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            text.Append(' ', by).Append(line.TrimStart()).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// True if the command line or environment asks for a headless run; <paramref name="source"/> is a file, "-"
    /// for stdin, or with <paramref name="inline"/> the commands themselves (<c>--headless -c "..."</c>).
    /// </summary>
    public static bool Requested(out string source, out bool inline)
    {
        if (Requested(Environment.GetCommandLineArgs(), out source, out inline))
        {
            return true;
        }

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
        {
            return false;
        }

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

    public static int Run(AppBase app, DesktopOptions options, string source, bool inline = false)
    {
        bool interactive = source == "-" && !inline;
        TextReader input;
        if (inline)
        {
            input = new StringReader(Lines(source));
        }
        else if (interactive)
        {
            input = Console.In;
        }
        else
        {
            input = File.OpenText(source);
        }

        using var fonts = FontLibrary.CreateDefault(options.Fonts);
        if (fonts != null)
        {
            options.AddFonts?.Invoke(fonts);
        }

        bool gpu = Environment.GetEnvironmentVariable("GPUCS_HEADLESS_GPU") != "0";
        string? scaleSetting = Environment.GetEnvironmentVariable("GPUCS_HEADLESS_SCALE");
        float scale = float.TryParse(scaleSetting, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
            ? parsed
            : 1;
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Title = options.Title,
            Width = options.Width,
            Height = options.Height,
            Scale = scale,
            Fonts = fonts,
            Render = gpu,
            MinWidth = options.MinWidth,
            MinHeight = options.MinHeight,
            Frame = options.Frame,
            Icon = options.Icon,
            IconSize = options.IconSize,
            Maximized = options.Maximized,
            X = options.X,
            Y = options.Y,
        });
        string prompt = interactive ? " | type help" : "";
        Console.WriteLine(
            $"[gpu-cs] headless {options.Width}x{options.Height} at {scale:0.##}x, {host.ThemeDescription} | "
                + $"{host.RendererDescription}{prompt}");
        // On the system's text libraries without SheenBidi, right-to-left text lays out left to right and nothing
        // else says so: a new worktree of gpu-cs has no native/out, and seven tests failed for it with no clue why.
        if (fonts != null && !FontLibrary.SupportsBidi)
        {
            Console.WriteLine(
                "[gpu-cs] no right-to-left text: SheenBidi isn't loaded, so this build is on the system's text "
                    + "libraries (gpu-cs's native/out missing?)");
        }
        // Piped in (tail -f cmds.txt | app --headless, a session kept open), each command is echoed as a script's is,
        // so the log reads as one, and a failed line doesn't end it, as at a terminal.
        try
        {
            return Execute(host, input, Console.Out, interactive, echo: interactive && Console.IsInputRedirected);
        }
        finally
        {
            if (!interactive)
            {
                input.Dispose();
            }
        }
    }

    /// <summary>Commands on one line separated by <c>;</c> (not inside quotes), one a line.</summary>
    internal static string Lines(string commands)
    {
        var text = new StringBuilder(commands.Length);
        bool quoted = false;
        for (int i = 0; i < commands.Length; i++)
        {
            char character = commands[i];
            if (character == '"' && (i == 0 || commands[i - 1] != '\\'))
            {
                quoted = !quoted;
            }

            text.Append(character == ';' && !quoted ? '\n' : character);
        }

        return text.ToString();
    }

    /// <summary>
    /// Runs commands from <paramref name="input"/> against <paramref name="host"/>; 1 if a script line failed.
    /// </summary>
    public static int Execute(
        HeadlessHost host,
        TextReader input,
        TextWriter output,
        bool interactive,
        bool echo = false)
    {
        host.Settle(untilAutoScroll: true); // a drag held at an edge from the last script scrolls as advance says
        int lineNumber = 0;
        int result = 0;
        int patches = host.Patches;
        while (input.ReadLine() is { } line)
        {
            lineNumber++;
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            // dotnet watch patched the code while the script waited for this line: the window rendered again on its
            // own thread's next pass, which a script only runs when a command settles, so this one would read the
            // page as it was.
            if (host.Patches != patches)
            {
                patches = host.Patches;
                host.Settle();
                output.WriteLine("note: the code was patched (hot reload) and the windows rendered again");
            }

            if (!interactive || echo)
            {
                output.WriteLine("> " + trimmed);
            }

            try
            {
                List<string> words = Tokenize(trimmed);
                if (words[0] is "quit" or "exit")
                {
                    break;
                }

                Execute(host, words, output);
                foreach (string note in host.TakeNotes())
                {
                    output.WriteLine("note: " + note);
                }

                output.WriteLine("ok");
            }
            catch (ProblemsFound problems)
            {
                string where = interactive ? "" : $"line {lineNumber}: ";
                output.WriteLine($"error: {where}{problems.Message}");
                result = 1; // the rest of the script still runs: the shot after a check is what shows the problem
            }
            catch (Exception error) when (error
                is InvalidOperationException
                or ArgumentException
                or FormatException
                or IOException
                or TimeoutException)
            {
                string where = interactive ? "" : $"line {lineNumber}: ";
                output.WriteLine($"error: {where}{error.Message}");
                if (!interactive)
                {
                    return 1;
                }
            }

            output.Flush();
            if (host.QuitRequested)
            {
                break;
            }
        }

        return result;
    }

    // The words from the one at index on, as typed: the text of a type or typeinto, quoted or not.
    private static string RestOf(List<string> words, int index) =>
        string.Join(' ', words.GetRange(index, words.Count - index));

    // What check found: reported, and the script fails at its end rather than here.
    private sealed class ProblemsFound(string message) : Exception(message);

    private static void Execute(HeadlessHost root, List<string> words, TextWriter output)
    {
        // click "Rename" #2: the second element of that name, for every command that names one.
        int pick = words[0] == "type" ? 0 : TakePick(words);
        HeadlessHost picking = root.Active;
        if (pick > 0)
        {
            picking.Pick = pick;
        }

        try
        {
            ExecuteCommand(root, words, output);
        }
        finally
        {
            if (pick > 0)
            {
                picking.Pick = 0;
            }
        }
    }

    // A word "#2" after a command's name: taken off the words and returned, 0 if there's none.
    private static int TakePick(List<string> words)
    {
        for (int i = 2; i < words.Count; i++)
        {
            string word = words[i];
            if (word.Length > 1 && word[0] == '#' && int.TryParse(word.AsSpan(1), out int pick) && pick > 0)
            {
                words.RemoveAt(i);
                return pick;
            }
        }

        return 0;
    }

    private static void ExecuteCommand(HeadlessHost root, List<string> words, TextWriter output)
    {
        HeadlessHost host = root.Active; // commands go to the window a user would be looking at
        string command = words[0].ToLowerInvariant();
        switch (command)
        {
            case "windows":
                foreach (HeadlessHost window in root.Windows)
                {
                    string active = window == host ? " active" : "";
                    string modal = window.Window.Options.Modal ? " modal" : "";
                    string blocked = window.Ui.Blocked ? " blocked" : "";
                    string size = $"{window.Ui.Width:0.#}x{window.Ui.Height:0.#}";
                    output.WriteLine($"window \"{window.Title}\"{active}{modal}{blocked} [{size}]");
                }

                break;
            case "window":
                root.Activate(words[Arg(words, 1)]);
                root.Settle();
                break;
            case "close":
                host.RequestClose();
                root.Settle();
                break;
            case "dialog":
                {
                    HeadlessFileDialogs dialogs = root.FileDialogs;
                    if (words.Count == 1)
                    {
                        foreach (FileDialog dialog in dialogs.Pending)
                        {
                            string kind = dialog.Kind.ToString().ToLowerInvariant();
                            string title = dialog.Title != null ? $" \"{dialog.Title}\"" : "";
                            string many = dialog.AllowMany ? " many" : "";
                            string filters = "";
                            if (dialog.Filters.Length > 0)
                            {
                                string[] each = Array.ConvertAll(
                                    dialog.Filters,
                                    filter => $"{filter.Name}:{filter.Pattern}");
                                filters = " filters=" + string.Join(";", each);
                            }

                            output.WriteLine($"{kind} dialog{title}{many}" + filters);
                        }

                        if (dialogs.Count == 0)
                        {
                            output.WriteLine("no file dialog open");
                        }

                        break;
                    }

                    if (words[1] == "cancel")
                    {
                        dialogs.Cancel();
                    }
                    else
                    {
                        dialogs.Answer([.. words.GetRange(1, words.Count - 1).ConvertAll(Path.GetFullPath)]);
                    }

                    root.Settle();
                    break;
                }
            case "help":
                output.WriteLine(Help.TrimEnd()); // the ok after it on a line of its own
                break;
            case "dragout":
                {
                    List<HeadlessDragOut> drags = host.WindowControls.DragsOut;
                    if (drags.Count == 0)
                    {
                        throw new InvalidOperationException("The app began no drag out.");
                    }

                    HeadlessDragOut last = drags[^1];
                    foreach (string file in last.Data.Files)
                    {
                        output.WriteLine($"file {file}");
                    }

                    if (last.Data.Text is { } text)
                    {
                        output.WriteLine($"text \"{text}\"");
                    }

                    if (words.Count > 1)
                    {
                        DragOutResult result = words[1] switch
                        {
                            "copied" => DragOutResult.Copied,
                            "moved" => DragOutResult.Moved,
                            "cancelled" => DragOutResult.Cancelled,
                            _ => throw new InvalidOperationException(
                                $"dragout takes copied, moved or cancelled, not \"{words[1]}\"."),
                        };
                        if (last.Result != null)
                        {
                            throw new InvalidOperationException($"The last drag out has ended ({last.Result}).");
                        }

                        last.End(result);
                        root.Settle();
                    }
                    else if (last.Result is { } ended)
                    {
                        output.WriteLine($"ended {ended}");
                    }

                    break;
                }
            case "urls":
                foreach (string url in root.OpenedUrls)
                {
                    output.WriteLine(url);
                }

                break;
            case "dump":
                {
                    int longest = Full(words) ? int.MaxValue : Semantics.LineLength;
                    output.Write(words.Contains("all") ? host.Dump(longest) : host.DumpFolded(longest));
                    break;
                }
            case "find":
                {
                    int longest = Full(words) ? int.MaxValue : Semantics.LineLength;
                    SemanticNode node = host.Find(words[Arg(words, 1)], RoleAt(words, 2));
                    output.Write(node.ToString(longest));
                    if (ElementInspection.SourceOf(host.Elements, node.VisualId - 1, out ElementInfo at) is { } where)
                    {
                        string inside = at.Id != node.VisualId - 1
                            ? $", inside {ElementInspection.Describe(in at)}"
                            : "";
                        output.WriteLine($"  at {where}{inside}");
                    }

                    break;
                }
            case "actions":
                {
                    int longest = Full(words) ? int.MaxValue : Semantics.LineLength;
                    SemanticNode node = host.Find(words[Arg(words, 1)], RoleAt(words, 2));
                    output.Write(node.ToString(longest));
                    WriteActions(host.Elements, node.VisualId - 1, output);
                    break;
                }
            case "tree":
                {
                    int depth = int.MaxValue;
                    int id = 0;
                    bool parts = false;
                    var rest = new List<string>();
                    foreach (string word in words.GetRange(1, words.Count - 1))
                    {
                        if (word.StartsWith("depth=", StringComparison.Ordinal))
                        {
                            depth = Int(word.AsSpan(6));
                        }
                        else if (word == "parts")
                        {
                            parts = true;
                        }
                        else
                        {
                            rest.Add(word);
                        }
                    }

                    if (rest.Count == 0)
                    {
                        output.Write(host.ElementDump(id, depth, parts));
                        break;
                    }
                    // What a line of the app made: :88 or Billing.cs:88, the outermost elements from it.
                    if (ByLine(host, rest[0]) is { } made)
                    {
                        if (made.Count == 0)
                        {
                            throw new InvalidOperationException(
                                $"Nothing on the page was made at {rest[0]}; `tree` shows each element's line.");
                        }

                        for (int i = 0; i < made.Count && i < 3; i++)
                        {
                            if (made.Count > 1)
                            {
                                output.WriteLine($"-- {i + 1} of {made.Count}");
                            }

                            output.Write(host.ElementDump(made[i], depth, parts));
                        }

                        if (made.Count > 3)
                        {
                            output.WriteLine($"-- {made.Count - 3} more from {rest[0]}");
                        }

                        break;
                    }
                    // Every element so named, one tree after another: a name the page uses twice shows both.
                    Role role = rest.Count > 1 && Semantics.TryParseRole(rest[1], out Role parsed) ? parsed : Role.None;
                    List<SemanticNode> all = Semantics.FindAll(host.Semantics(), rest[0], role);
                    if (all.Count <= 1)
                    {
                        all = [host.Find(rest[0], role)]; // none: fails with what there is
                    }
                    // A card and its title both named alike: the card's tree holds the title, so show the card alone.
                    all.RemoveAll(node => all.Exists(other =>
                        other.VisualId != node.VisualId && Inside(host, node.VisualId - 1, other.VisualId - 1)));
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (all.Count > 1)
                        {
                            output.WriteLine($"-- {i + 1} of {all.Count}: {all[i].ToString().Trim()}");
                        }

                        output.Write(host.ElementDump(all[i].VisualId - 1, depth, parts));
                    }

                    break;
                }
            case "check":
                {
                    var only = new HashSet<string>();
                    var skip = new HashSet<string>();
                    foreach (string word in words.GetRange(1, words.Count - 1))
                    {
                        if (word.StartsWith('-'))
                        {
                            skip.Add(word[1..]);
                        }
                        else
                        {
                            only.Add(word);
                        }
                    }

                    List<string> lines = Report(host, only, skip);
                    if (lines.Count > 0)
                    {
                        throw new ProblemsFound($"{lines.Count} problem(s):\n" + string.Join('\n', lines));
                    }

                    output.WriteLine("no problems");
                    break;
                }
            case "sweep":
                Sweep(root, words, output);
                break;
            case "diff":
                Diff(host, words, output);
                break;
            case "alloc":
                {
                    if (words.Count < 2)
                    {
                        throw new ArgumentException(
                            "alloc needs a command to measure, e.g. alloc advance 2 (try help)");
                    }

                    long bytes = root.AllocatedBytes;
                    long inRender = root.AppRenderAllocatedBytes;
                    int pumps = root.Pumps;
                    int allocating = root.AllocatingPumps;
                    Execute(root, words.GetRange(1, words.Count - 1), output);
                    bytes = root.AllocatedBytes - bytes;
                    inRender = root.AppRenderAllocatedBytes - inRender;
                    pumps = root.Pumps - pumps;
                    allocating = root.AllocatingPumps - allocating;
                    string message = $"allocated {bytes:N0} B in {allocating} of {pumps} frame(s)";
                    if (pumps > 0)
                    {
                        message += $", {bytes / (double)pumps:N0} B a frame";
                    }

                    if (bytes > 0)
                    {
                        message += $"; {inRender:N0} B of it in the app's Render, "
                            + $"{bytes - inRender:N0} B in Update, the tree and the frame";
                    }

                    if (bytes > 0 && !root.AllocCaveatSaid)
                    {
                        message += " (run it once before to leave out first-time work: caches, glyphs, layouts)";
                    }

                    if (bytes > 0 && !root.AllocCaveatSaid && System.Runtime.JitInfo.GetCompiledMethodCount() > 0)
                    {
                        message += "\n  under JIT, code run a few times a second can stay unoptimised, "
                            + "where $\"{n}\" into a span boxes n"
                            + " (24 B a hole): measure the published NativeAOT build before calling it a leak";
                    }

                    output.WriteLine(message);
                    if (bytes > 0)
                    {
                        root.AllocCaveatSaid = true; // said once a run: an agent reads it every time it's printed
                    }

                    break;
                }
            case "names":
                {
                    List<SemanticNode> unnamed = Semantics.FindUnnamed(host.Semantics());
                    if (unnamed.Count > 0)
                    {
                        var text = new System.Text.StringBuilder(
                            $"{unnamed.Count} control(s) with no name (give them text, Label() or LabelledBy()):");
                        foreach (SemanticNode node in unnamed)
                        {
                            text.Append("\n  ").Append(node.ToString(Semantics.LineLength).TrimEnd());
                        }

                        throw new InvalidOperationException(text.ToString());
                    }

                    break;
                }
            case "stats":
                output.WriteLine(
                    $"frames {host.FramesRendered}, clock {host.Now:0.###} s, renderer {host.RendererDescription}, "
                        + $"layers {host.LastLayers}, passes {host.LastRenderPasses}");
                break;
            case "gpu":
                {
                    int frames = words.Count > 1 ? Int(words[1]) : 120;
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
                    finally
                    {
                        host.GpuTimes = null;
                    }

                    string drawn = $"layers {host.LastLayers}, passes {host.LastRenderPasses}";
                    output.WriteLine(times.Count == 0
                        ? $"no GPU times (the adapter has no timestamp queries, or GPUCS_GPU_TIMING=0); {drawn}"
                        : $"gpu {times.Compute()} us over {frames} redrawn frame(s), {drawn}");
                    break;
                }
            case "settle":
                double took = host.Settle(words.Count > 1 ? Num(words[1]) : 10);
                output.WriteLine(host.WaitedForWork > 0
                    ? $"settled after {took:0.###} s, and {host.WaitedForWork:0.###} s for the app's work"
                    : $"settled after {took:0.###} s");
                break;
            case "advance":
                host.Advance(Num(words[Arg(words, 1)]));
                break;
            case "size":
                {
                    float width = Num(words[Arg(words, 1)]);
                    float height = Num(words[Arg(words, 2)]);
                    host.Resize(width, height);
                    host.Settle();
                    // Below the app's smallest window: laid out all the same, but no one will see it, so a problem
                    // found there isn't one. Said, not refused, as a test may want it.
                    (int _, int _, int minWidth, int minHeight) = root.StartSize;
                    if (width < minWidth || height < minHeight)
                    {
                        output.WriteLine(
                            $"note: {width:0}x{height:0} is smaller than the window can be ({minWidth}x{minHeight}, "
                                + "the app's MinWidth and MinHeight); check there finds what no one sees");
                    }

                    break;
                }
            case "theme":
                if (!host.FollowsSystemTheme)
                {
                    throw new ArgumentException(
                        "the app keeps a theme of its own, so the system's light or dark changes nothing; "
                            + "set UiApp.Theme to Theme.System or Theme.Follow(light, dark) to follow it, "
                            + "or switch the app's own way");
                }

                host.SetSystemTheme(words[Arg(words, 1)].ToLowerInvariant() switch
                {
                    "light" => SystemTheme.Light,
                    "dark" => SystemTheme.Dark,
                    _ => throw new ArgumentException($"theme is light or dark, not \"{words[1]}\""),
                });
                root.Settle();
                break;
            case "textscale":
                {
                    string given = words[Arg(words, 1)];
                    if (!float.TryParse(given, System.Globalization.CultureInfo.InvariantCulture, out float scale)
                        || scale is < 0.5f or > 3f)
                    {
                        throw new ArgumentException($"textscale is a multiple from 0.5 to 3, not \"{given}\"");
                    }

                    host.SetSystemPreferences(host.Ui.SystemReducedMotion, scale);
                    root.Settle();
                    break;
                }

            case "motion":
                {
                    bool reduced = words[Arg(words, 1)].ToLowerInvariant() switch
                    {
                        "reduced" => true,
                        "full" => false,
                        _ => throw new ArgumentException($"motion is reduced or full, not \"{words[1]}\""),
                    };
                    host.SetSystemPreferences(reduced, host.Ui.TextScale);
                    root.Settle();
                    break;
                }

            case "click":
                {
                    bool settle = !TakeNoSettle(words, 2); // to film what the click starts

                    KeyModifiers held = TakeModifiers(words);
                    bool twice = words.Count >= 3 && words[^1] == "double";
                    if (twice)
                    {
                        words.RemoveAt(words.Count - 1);
                    }

                    held |= TakeModifiers(words);
                    byte clicks = 1;
                    if (words.Count >= 5 && words[^2] == "clicks")
                    {
                        clicks = (byte)Math.Clamp(Num(words[^1]), 1, 255);
                        words.RemoveRange(words.Count - 2, 2);
                    }

                    held |= TakeModifiers(words);
                    if (words.Count >= 3 && IsNumber(words[1]) && IsNumber(words[2]))
                    {
                        host.Click(Num(words[1]), Num(words[2]), held, clicks);
                        if (twice)
                        {
                            host.Click(Num(words[1]), Num(words[2]), held, clicks: 2);
                        }
                    }
                    else if (twice)
                    {
                        host.DoubleClick(words[Arg(words, 1)], RoleAt(words, 2), held);
                    }
                    else
                    {
                        host.Click(words[Arg(words, 1)], RoleAt(words, 2), held);
                    }

                    if (settle)
                    {
                        host.Settle();
                    }

                    break;
                }
            case "film":
                Film(host, words, output);
                break;
            case "menu":
                host.ContextClick(words[Arg(words, 1)], RoleAt(words, 2));
                break;
            case "drag":
                {
                    bool settle = !TakeNoSettle(words, 2);

                    bool hold = words[^1] == "hold";
                    if (hold)
                    {
                        words.RemoveAt(words.Count - 1);
                    }

                    bool points = words.Count >= 5
                        && IsNumber(words[1])
                        && IsNumber(words[2])
                        && IsNumber(words[3])
                        && IsNumber(words[4]);
                    if (points)
                    {
                        host.DragTo(Num(words[1]), Num(words[2]), Num(words[3]), Num(words[4]), release: !hold);
                        if (settle)
                        {
                            host.Settle(untilAutoScroll: hold);
                        }
                    }
                    else
                    {
                        host.Drag(words[Arg(words, 1)], words[Arg(words, 2)], release: !hold, settle: false);
                        if (settle)
                        {
                            host.Settle(untilAutoScroll: hold);
                        }
                    }

                    break;
                }
            case "release":
                host.PointerUp(host.Pointer.X, host.Pointer.Y);
                host.Settle();
                break;
            case "dragfile":
                {
                    if (words.Count >= 3 && IsNumber(words[1]) && IsNumber(words[2]))
                    {
                        host.DragExternalTo(Num(words[1]), Num(words[2]));
                    }
                    else
                    {
                        DragExternalOnto(host, words[Arg(words, 1)], RoleAt(words, 2));
                    }

                    host.Settle();
                    break;
                }
            case "dropfile" or "droptext":
                {
                    // A role after the name, as other commands take, unless it's a file of that name to drop.
                    Role role = RoleAt(words, 2);
                    bool hasRole = role != Role.None && !File.Exists(words[2]) && !Directory.Exists(words[2]);
                    int first = hasRole ? 3 : 2;
                    DragExternalOnto(host, words[Arg(words, 1)], hasRole ? role : Role.None);
                    if (command == "droptext")
                    {
                        host.DropHeldText(words[Arg(words, first)]);
                    }
                    else
                    {
                        int count = Math.Max(1, words.Count - first);
                        List<string> paths = words.GetRange(Arg(words, first), count).ConvertAll(Path.GetFullPath);
                        host.DropHeldFiles([.. paths]);
                    }

                    host.Settle();
                    break;
                }
            case "leavedrag":
                if (host.ExternalDragHeld)
                {
                    host.LeaveExternalDrag();
                }

                host.Settle();
                break;
            case "hover":
                {
                    // hover "name" [role], or hover x y as move takes it.
                    if (words.Count >= 3 && IsNumber(words[1]) && IsNumber(words[2]))
                    {
                        host.PointerMove(Num(words[1]), Num(words[2]));
                    }
                    else
                    {
                        SemanticNode node = host.Find(words[Arg(words, 1)], RoleAt(words, 2));
                        host.PointerMove(
                            node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));
                    }

                    host.Settle();
                    output.WriteLine($"cursor {host.TextInput.Cursor}");
                    break;
                }
            case "move":
                host.PointerMove(Num(words[Arg(words, 1)]), Num(words[Arg(words, 2)]));
                host.Settle();
                break;
            case "focus":
                host.Focus(words[Arg(words, 1)], RoleAt(words, 2));
                host.Settle();
                break;
            case "key":
                {
                    bool settle = !TakeNoSettle(words, 2);
                    (int key, KeyModifiers mods) = ParseKey(words[Arg(words, 1)]);
                    host.Key(key, mods);
                    if (settle)
                    {
                        host.Settle();
                    }

                    break;
                }
            case "type":
                {
                    if (host.Focused is null)
                    {
                        throw new InvalidOperationException(NothingFocused(host));
                    }

                    bool settle = !TakeNoSettle(words, 2);
                    host.Type(RestOf(words, Arg(words, 1))); // type Why does it flake? types all of it
                    if (settle)
                    {
                        host.Settle();
                    }

                    break;
                }
            case "typeinto":
                host.TypeInto(words[Arg(words, 1)], RestOf(words, Arg(words, 2)));
                host.Settle();
                break;
            case "scroll":
                {
                    // scroll "name" [role] <down> [across], the role as click and find take it.
                    Role role = RoleAt(words, 2);
                    SemanticNode node = host.Find(words[Arg(words, 1)], role);
                    float x = node.Bounds.X + (node.Bounds.Width / 2);
                    float y = node.Bounds.Y + (node.Bounds.Height / 2);
                    int amountAt = role == Role.None ? 2 : 3;
                    string amount = words[Arg(words, amountAt)];
                    // top and bottom: a wheel further than any content goes, which stops at the end.
                    float down = amount switch
                    {
                        "top" => -WheelPastAnyEnd,
                        "bottom" => WheelPastAnyEnd,
                        _ => Num(amount),
                    };
                    float across = words.Count > amountAt + 1 ? Num(words[amountAt + 1]) : 0;
                    host.Wheel(x, y, across, down);
                    host.Settle();
                    break;
                }
            case "wait":
                Wait(host, words, output);
                break;
            case "expect":
                Expect(host, words);
                break;
            case "capture" or "shot":
                {
                    float pad = TakePad(words);
                    string path = Path.GetFullPath(words[Arg(words, 1)]);
                    if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException(
                            $"shot writes a PNG: give a path ending .png, not {words[Arg(words, 1)]}");
                    }
                    // With an element: scrolled into view and cut to it, so a part below the fold can be looked at.
                    if (words.Count > 2)
                    {
                        host.ScrollIntoView(host.Find(words[2], RoleAt(words, 3)), pad);
                    }

                    RgbaImage image = host.Capture();
                    if (words.Count > 2)
                    {
                        image = Crop(image, host.Find(words[2], RoleAt(words, 3)).Bounds, pad, host.Ui.Scale);
                    }

                    Png.Save(image, path);
                    output.WriteLine($"saved {image.Width}x{image.Height} to {path}");
                    break;
                }
            default:
                throw new ArgumentException($"unknown command \"{words[0]}\" (try help)");
        }
    }

    // An element's actions, one a line: what a person does, the command it runs, and the file and line that set it up.
    private static void WriteActions(IElementInspector tree, int id, TextWriter output)
    {
        var actions = new List<ElementAction>();
        tree.InspectActions(id, actions);
        if (actions.Count == 0)
        {
            output.WriteLine("  nothing: no click, key, menu, drop or drag of its own or of what it's in");
            return;
        }

        foreach (ElementAction action in actions)
        {
            string runs = action.Runs.Length > 0 ? $" → {action.Runs}" : "";
            string where = "";
            if (ElementInspection.SourceOf(tree, action.From, out ElementInfo at) != null)
            {
                // the file each time: a page split over partial classes has its handlers in several
                where = $"  {ElementInspection.ShortPath(at.SourceFile!)}:{at.SourceLine}";
            }

            output.WriteLine($"  {action.Input}{runs}{where}");
        }
    }

    // A command's last word full, taken off: names, descriptions and values shown whole, not cut to a line's length.
    private static bool Full(List<string> words)
    {
        if (words.Count < 2 || words[^1] != "full")
        {
            return false;
        }

        words.RemoveAt(words.Count - 1);
        return true;
    }

    private static void Expect(HeadlessHost host, List<string> words)
    {
        Role role = RoleAt(words, 2);
        int checkAt = role == Role.None ? 2 : 3;
        string check = words[Arg(words, checkAt)];
        // gone: no element of that name (and role) at all, as after a dialog shuts or a row is removed.
        if (check is "gone")
        {
            List<SemanticNode> all = Semantics.FindAll(host.Semantics(), words[1], role);
            if (all.Count > 0)
            {
                throw new InvalidOperationException($"expected gone, found: {all[0].ToString().TrimEnd()}");
            }

            return;
        }

        SemanticNode node = host.Find(words[Arg(words, 1)], role);
        bool pass = check switch
        {
            "present" => true,
            "selected" => node.Is(SemanticState.Selected),
            "unselected" => !node.Is(SemanticState.Selected),
            "disabled" => node.Is(SemanticState.Disabled),
            "enabled" => !node.Is(SemanticState.Disabled),
            "invalid" => node.Is(SemanticState.Invalid),
            "valid" => !node.Is(SemanticState.Invalid),
            "checked" or "on" => node.Is(SemanticState.Checked),
            "unchecked" or "off" => !node.Is(SemanticState.Checked),
            "focused" => node.Is(SemanticState.Focused),
            "visible" => node.Is(SemanticState.Visible),
            "hidden" => !node.Is(SemanticState.Visible),
            _ when check.StartsWith("value=", StringComparison.Ordinal) => node.Value == check[6..],
            _ => throw new ArgumentException(
                $"unknown check \"{check}\": checked unchecked on off focused visible hidden selected unselected "
                    + "disabled enabled invalid valid present gone value=<text>"),
        };
        if (!pass)
        {
            string found = node.ToString(Semantics.LineLength).TrimEnd();
            throw new InvalidOperationException($"expected {check}, found: {found}");
        }
    }

    // check's lines: the same line described many times (a list's rows) is one problem to fix.
    // type with nothing focused would send the text nowhere and say ok: the next step then fails far from the cause.
    private static string NothingFocused(HeadlessHost host)
    {
        var text = new StringBuilder(
            "Nothing has focus, so the text would go nowhere. Click or focus a field first, "
                + "or use typeinto \"name\" \"text\"");
        int fields = 0;
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.TextField && fields++ < 5)
            {
                text.Append(fields == 1 ? ":\n" : "\n").Append("  ").Append(node.ToString(Semantics.LineLength).Trim());
            }
        }

        if (fields == 0)
        {
            text.Append(" (the page has no text field)");
        }

        return text.ToString();
    }

    // The outermost elements a line of the app made, for ":88" or "Billing.cs:88"; null when spec isn't a line.
    private static List<int>? ByLine(HeadlessHost host, string spec)
    {
        int colon = spec.LastIndexOf(':');
        if (colon < 0
            || !int.TryParse(spec.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int line))
        {
            return null;
        }

        string file = spec[..colon];
        if (file.Length > 0 && !file.EndsWith(".cs", StringComparison.Ordinal))
        {
            return null;
        }

        var found = new List<int>();
        Walk(0);
        return found;

        void Walk(int id)
        {
            if (!host.Elements.TryInspect(id, out ElementInfo info))
            {
                return;
            }

            if (info.SourceLine == line && info.SourceFile is { } source && InFile(source))
            {
                found.Add(id);
                return;
            }

            for (int child = host.Elements.InspectFirstChild(id);
                child >= 0;
                child = host.Elements.InspectNextSibling(child))
            {
                Walk(child);
            }
        }

        // No file given matches any; one given matches the path's end at a folder.
        bool InFile(string source)
        {
            if (file.Length == 0)
            {
                return true;
            }

            return source.EndsWith(file, StringComparison.Ordinal)
                && (source.Length == file.Length || source[^(file.Length + 1)] is '/' or '\\');
        }
    }

    // Whether element id is inside outer (or is it).
    private static bool Inside(HeadlessHost host, int id, int outer)
    {
        for (int element = id;
            element >= 0 && host.Elements.TryInspect(element, out ElementInfo info);
            element = info.Parent)
        {
            if (element == outer)
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> Report(HeadlessHost host, HashSet<string> only, HashSet<string> skip) =>
        Problems(host, only, skip).ConvertAll(problem => problem.Line + Alike(problem.Alike));

    // " (8 alike)" after a problem a loop's rows repeat.
    private static string Alike(int alike) => alike > 1 ? $" ({alike} alike)" : "";

    private static List<(string Key, string Line, int Alike)> Problems(
        HeadlessHost host,
        HashSet<string> only,
        HashSet<string> skip)
    {
        // One line per cause: a loop's rows that differ only in their text ("Maya", "Theo") are one problem at one
        // line.
        var counts = new Dictionary<string, (string Line, int Count)>();
        var order = new List<string>();
        foreach (ElementProblem problem in host.Check())
        {
            if ((only.Count > 0 && !only.Contains(problem.Code)) || skip.Contains(problem.Code))
            {
                continue;
            }

            string key = problem.SourceFile != null ? $"{problem.Where}: {problem.Code}" : problem.ToString();
            if (counts.TryGetValue(key, out (string Line, int Count) seen))
            {
                counts[key] = (seen.Line, seen.Count + 1);
            }
            else
            {
                counts[key] = (problem.ToString(), 1);
                order.Add(key);
            }
        }

        return order.ConvertAll(key => (key, counts[key].Line, counts[key].Count));
    }

    // The window widths at which a container query's answer changes (the first width with the new answers), found by
    // stepping the window from its least width to well past where it started and narrowing each change to a pixel.
    // The window is put back as it was.
    internal static List<float> ContainerBreakpoints(HeadlessHost host, float least, float start, float height)
    {
        const float Step = 16; // a container's width rarely turns back within this
        var found = new List<float>();
        if (host.ContainerAnswers.Count == 0)
        {
            return found;
        }

        float nowWidth = host.Ui.Width;
        float nowHeight = host.Ui.Height;
        float low = Math.Max(least, 200);
        float high = Math.Max(start, 1600);
        try
        {
            long AnswersAt(float width)
            {
                host.Resize(width, height);
                return host.ContainerAnswers.Answers;
            }

            float previous = low;
            long previousAnswers = AnswersAt(low);
            while (previous < high)
            {
                float next = Math.Min(previous + Step, high);
                long nextAnswers = AnswersAt(next);
                if (nextAnswers != previousAnswers)
                {
                    // Where in (previous, next] it changed: the first width with answers other than previous's.
                    float before = previous;
                    float after = next;
                    while (after - before > 1)
                    {
                        float middle = MathF.Floor((before + after) / 2);
                        if (AnswersAt(middle) == previousAnswers)
                        {
                            before = middle;
                        }
                        else
                        {
                            after = middle;
                        }
                    }

                    found.Add(after);
                }

                previous = next;
                previousAnswers = nextAnswers;
            }
        }
        finally
        {
            host.Resize(nowWidth, nowHeight);
        }

        return found;
    }

    // check at each size and theme, a shot of each when asked, then back to where it was.
    private static void Sweep(HeadlessHost root, List<string> words, TextWriter output)
    {
        HeadlessHost host = root.Active;
        var sizes = new List<(float W, float H)>();
        var themes = new List<SystemTheme>();
        var only = new HashSet<string>();
        var skip = new HashSet<string>();
        string? shots = null;
        foreach (string word in words.GetRange(1, words.Count - 1))
        {
            int x = word.IndexOf('x');
            if (word.StartsWith("shots=", StringComparison.Ordinal))
            {
                shots = Path.GetFullPath(word[6..]);
            }
            else if (word is "light" or "dark")
            {
                themes.Add(word == "light" ? SystemTheme.Light : SystemTheme.Dark);
            }
            else if (x > 0 && IsNumber(word[..x]) && IsNumber(word[(x + 1)..]))
            {
                sizes.Add((Num(word[..x]), Num(word[(x + 1)..])));
            }
            else if (word.StartsWith('-'))
            {
                skip.Add(word[1..]);
            }
            else
            {
                only.Add(word);
            }
        }

        (int startWidth, int startHeight, int minWidth, int minHeight) = host.StartSize;
        float nowWidth = host.Ui.Width;
        float nowHeight = host.Ui.Height;
        SystemTheme nowTheme = host.Ui.SystemTheme;
        if (sizes.Count == 0)
        {
            if (minWidth > 0 || minHeight > 0)
            {
                sizes.Add((Math.Max(minWidth, 1), Math.Max(minHeight, 1))); // the smallest it allows
            }
            // Just under each width the app's layout changes at (ui.Below), and at it, within what the window allows.
            foreach (float breakpoint in host.Breakpoints.ToArray())
            {
                foreach (float width in (float[])[breakpoint - 1, breakpoint])
                {
                    if (width >= minWidth && !sizes.Exists(size => size.W == width))
                    {
                        sizes.Add((width, startHeight));
                    }
                }
            }

            // Just under and at each window width where a container's layout changes (Element.Below), found by
            // resizing the window.
            foreach (float width in ContainerBreakpoints(host, Math.Max(minWidth, 1), startWidth, startHeight))
            {
                foreach (float near in (float[])[width - 1, width])
                {
                    if (!sizes.Exists(size => size.W == near))
                    {
                        sizes.Add((near, startHeight));
                    }
                }
            }

            if (!sizes.Exists(size => size.W == startWidth && size.H == startHeight))
            {
                sizes.Add((startWidth, startHeight));
            }
        }

        if (themes.Count == 0)
        {
            themes.AddRange([SystemTheme.Light, SystemTheme.Dark]);
        }
        // An app with a theme of its own looks the same under either, so check it once and say why.
        bool follows = host.FollowsSystemTheme;
        if (!follows)
        {
            themes.Clear();
            themes.Add(nowTheme);
            output.WriteLine(
                "the app keeps a theme of its own (not Theme.System or Theme.Follow), so only it is checked, "
                    + "once a size");
        }

        if (shots != null)
        {
            Directory.CreateDirectory(shots);
        }
        // A problem found at several sizes and themes is one problem: printed once with where it was found, as
        // check prints a list's rows once (a narrow column in 8 rows at 2 themes was 16 lines, 4.6 KB).
        var found = new Dictionary<string, (List<string> Where, int Alike, string Line)>();
        var order = new List<string>();
        try
        {
            foreach ((float width, float height) in sizes)
            {
                foreach (SystemTheme theme in themes)
                {
                    host.Resize(width, height);
                    root.SetSystemTheme(theme);
                    root.Settle();
                    string themeName = theme == SystemTheme.Dark ? "dark" : "light";
                    string label = follows ? $"{width:0}x{height:0} {themeName}" : $"{width:0}x{height:0} own theme";
                    List<(string Key, string Line, int Alike)> lines = Problems(host, only, skip);
                    foreach ((string key, string line, int alike) in lines)
                    {
                        if (!found.TryGetValue(key, out (List<string> Where, int Alike, string Line) entry))
                        {
                            entry = ([], 0, line);
                            order.Add(key);
                        }

                        entry.Where.Add(label);
                        found[key] = (entry.Where, Math.Max(entry.Alike, alike), entry.Line);
                    }

                    string shot = "";
                    if (shots != null)
                    {
                        string path = Path.Combine(shots, $"{width:0}x{height:0}-{themeName}.png");
                        Png.Save(host.Capture(), path);
                        shot = $", {path}";
                    }

                    string problems = lines.Count == 0 ? "no problems" : $"{lines.Count} problem(s)";
                    output.WriteLine($"{label}: {problems}{shot}");
                }
            }
        }
        finally
        {
            host.Resize(nowWidth, nowHeight);
            root.SetSystemTheme(nowTheme);
            root.Settle();
        }

        if (order.Count > 0)
        {
            List<string> each = order.ConvertAll(key =>
                $"[{Places(found[key].Where)}] {found[key].Line}{Alike(found[key].Alike)}");
            throw new ProblemsFound($"{order.Count} problem(s):\n" + string.Join('\n', each));
        }
    }

    // "380x560 light+dark, 899x820 dark": where a problem was found, each size once.
    private static string Places(List<string> labels)
    {
        var sizes = new List<string>();
        var themes = new Dictionary<string, List<string>>();
        foreach (string label in labels)
        {
            int space = label.IndexOf(' ');
            string size = label[..space];
            string theme = label[(space + 1)..];
            if (!themes.TryGetValue(size, out List<string>? list))
            {
                themes[size] = list = [];
                sizes.Add(size);
            }

            list.Add(theme);
        }

        return string.Join(", ", sizes.ConvertAll(size => $"{size} {string.Join('+', themes[size])}"));
    }

    // Two images, or one and the window now: where they differ, in logical px, and a picture of it.
    private static void Diff(HeadlessHost host, List<string> words, TextWriter output)
    {
        var files = new List<string>();
        string? outPath = null;
        int tolerance = 2;
        foreach (string word in words.GetRange(1, words.Count - 1))
        {
            if (word.StartsWith("out=", StringComparison.Ordinal))
            {
                outPath = Path.GetFullPath(word[4..]);
            }
            else if (word.StartsWith("tolerance=", StringComparison.Ordinal))
            {
                tolerance = Int(word.AsSpan(10));
            }
            else
            {
                files.Add(word);
            }
        }

        if (files.Count is 0 or > 2)
        {
            throw new ArgumentException(
                "diff <a.png> [b.png] [out=diff.png] [tolerance=N] (one image: against the window now)");
        }

        RgbaImage first = Png.Load(Path.GetFullPath(files[0]));
        RgbaImage second = files.Count == 2 ? Png.Load(Path.GetFullPath(files[1])) : host.Capture();
        if (first.Width != second.Width || first.Height != second.Height)
        {
            output.WriteLine($"sizes differ: {first.Width}x{first.Height} and {second.Width}x{second.Height}");
            return;
        }

        RgbaImage? picture = outPath != null ? new RgbaImage(first.Width, first.Height) : null;
        var diff = ImageDiff.Compare(first, second, tolerance, picture);
        if (diff.PixelsOverTolerance == 0)
        {
            output.WriteLine(diff.MaxDelta == 0
                ? "same"
                : $"same within {tolerance} (largest difference {diff.MaxDelta})");
            return;
        }
        // The box round what changed, in the window's logical px.
        int x0 = first.Width;
        int y0 = first.Height;
        int x1 = -1;
        int y1 = -1;
        byte[] firstPixels = first.Pixels;
        byte[] secondPixels = second.Pixels;
        for (int i = 0; i < firstPixels.Length; i += 4)
        {
            int red = Math.Abs(firstPixels[i] - secondPixels[i]);
            int green = Math.Abs(firstPixels[i + 1] - secondPixels[i + 1]);
            int blue = Math.Abs(firstPixels[i + 2] - secondPixels[i + 2]);
            int alpha = Math.Abs(firstPixels[i + 3] - secondPixels[i + 3]);
            int delta = Math.Max(Math.Max(red, green), Math.Max(blue, alpha));
            if (delta <= tolerance)
            {
                continue;
            }

            int x = i / 4 % first.Width;
            int y = i / 4 / first.Width;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }

        float scale = host.Ui.Scale;
        output.WriteLine($"{diff.PixelsOverTolerance:N0} px differ by more than {tolerance} (largest {diff.MaxDelta}), "
            + $"within [{x0 / scale:0},{y0 / scale:0} {(x1 - x0 + 1) / scale:0}x{(y1 - y0 + 1) / scale:0}]");
        if (picture != null)
        {
            Png.Save(picture, outPath!);
            output.WriteLine($"saved the difference in red to {outPath}");
        }
    }

    // A contact sheet: each frame of the next seconds, 1/60 s apart, cut to an element and tiled in one image.
    private static void Film(HeadlessHost host, List<string> words, TextWriter output)
    {
        float pad = TakePad(words);
        string path = Path.GetFullPath(words[Arg(words, 1)]);
        int frames = Math.Clamp((int)MathF.Round(Num(words[Arg(words, 2)]) * 60), 1, 240);
        float scale = host.Ui.Scale;
        // An element not wholly in the window is scrolled into view first, as shot does; one that is stays put, so
        // an animation started with nosettle isn't settled by the scroll.
        RgbaImage first = host.Capture();
        if (words.Count > 3)
        {
            RectF shown = host.Find(words[3], RoleAt(words, 4)).Bounds;
            bool inside = shown.X >= 0 && shown.Y >= 0
                && shown.Right * scale <= first.Width && shown.Bottom * scale <= first.Height;
            if (!inside)
            {
                host.ScrollIntoView(host.Find(words[3], RoleAt(words, 4)), pad);
                first = host.Capture();
            }
        }

        int x0 = 0;
        int y0 = 0;
        int width = first.Width;
        int height = first.Height;
        if (words.Count > 3)
        {
            RectF bounds = host.Find(words[3], RoleAt(words, 4)).Bounds;
            x0 = Math.Max(0, (int)((bounds.X - pad) * scale));
            y0 = Math.Max(0, (int)((bounds.Y - pad) * scale));
            x0 = Math.Min(x0, first.Width - 1);
            y0 = Math.Min(y0, first.Height - 1);
            width = Math.Clamp((int)((bounds.Width + (2 * pad)) * scale), 1, first.Width - x0);
            height = Math.Clamp((int)((bounds.Height + (2 * pad)) * scale), 1, first.Height - y0);
        }

        // Frames side by side up to a sheet 2400 px wide, each with a 2 px gap.
        int columns = Math.Max(1, Math.Min(frames, 2400 / Math.Max(1, width + 2)));
        int rows = (frames + columns - 1) / columns;
        var sheet = new RgbaImage(columns * (width + 2), rows * (height + 2));
        for (int i = 0; i < frames; i++)
        {
            RgbaImage frame = i == 0 ? first : host.Capture();
            int sx = i % columns * (width + 2);
            int sy = i / columns * (height + 2);
            for (int y = 0; y < height; y++)
            {
                frame.Pixels.AsSpan((((y0 + y) * frame.Width) + x0) * 4, width * 4)
                    .CopyTo(sheet.Pixels.AsSpan((((sy + y) * sheet.Width) + sx) * 4));
            }

            host.Advance(1.0 / 60);
        }

        Png.Save(sheet, path);
        output.WriteLine($"saved {frames} frames of {width}x{height}, {columns} a row, to {path}");
    }

    // pad=N: how much round an element a picture keeps (24 px), more to see what it moves into.
    private static float TakePad(List<string> words)
    {
        int index = words.FindIndex(word => word.StartsWith("pad=", StringComparison.Ordinal));
        if (index <= 0)
        {
            return 24;
        }

        float pad = Num(words[index][4..]);
        words.RemoveAt(index);
        return pad;
    }

    private static RgbaImage Crop(RgbaImage image, RectF bounds, float pad, float scale)
    {
        int x0 = Math.Clamp((int)((bounds.X - pad) * scale), 0, image.Width - 1);
        int y0 = Math.Clamp((int)((bounds.Y - pad) * scale), 0, image.Height - 1);
        int width = Math.Clamp((int)((bounds.Width + (2 * pad)) * scale), 1, image.Width - x0);
        int height = Math.Clamp((int)((bounds.Height + (2 * pad)) * scale), 1, image.Height - y0);
        var cut = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        {
            image.Pixels.AsSpan((((y0 + y) * image.Width) + x0) * 4, width * 4)
                .CopyTo(cut.Pixels.AsSpan(y * width * 4));
        }

        return cut;
    }

    // A last word nosettle, after at least the command's first arguments: the command leaves what it starts moving, to
    // look at or film, rather than stepping frames until it stops.
    private static bool TakeNoSettle(List<string> words, int least)
    {
        if (words.Count <= least || words[^1] != "nosettle")
        {
            return false;
        }

        words.RemoveAt(words.Count - 1);
        return true;
    }

    internal static int Arg(List<string> words, int index) =>
        index < words.Count ? index : throw new ArgumentException($"\"{words[0]}\" needs more arguments (try help)");

    internal static Role RoleAt(List<string> words, int index) =>
        index < words.Count && Semantics.TryParseRole(words[index], out Role role) ? role : Role.None;

    // A drag from another app moved over the element: one not held yet comes in at the window's middle first and is
    // drawn, so an element that shows only during a drag (a drop hint) can be named.
    private static void DragExternalOnto(HeadlessHost host, string name, Role role)
    {
        if (!host.ExternalDragHeld)
        {
            host.DragExternalTo(host.Ui.Width / 2, host.Ui.Height / 2);
            host.Settle();
        }

        SemanticNode node = host.Find(name, role);
        host.DragExternalTo(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));
    }

    private static bool IsNumber(string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private const float WheelPastAnyEnd = 1e7f;

    // wait <seconds>: real time passes, what other threads post to the app running as it comes, as a stream from a
    // server does. wait "name" [role] [seconds]: the same until an element of that name is there (10 s at most).
    // The clock stands still, then settles.
    private static void Wait(HeadlessHost host, List<string> words, TextWriter output)
    {
        string first = words[Arg(words, 1)];
        bool forTime = IsNumber(first);
        Role role = forTime ? Role.None : RoleAt(words, 2);
        int secondsAt = role == Role.None ? 2 : 3;
        double limit = forTime ? Num(first) : 10;
        if (!forTime && words.Count > secondsAt)
        {
            limit = Num(words[secondsAt]);
        }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            host.Pump();
            double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds;
            if (!forTime && Semantics.FindAll(host.Semantics(), first, role).Count > 0)
            {
                output.WriteLine($"there after {seconds:0.###} s");
                break;
            }

            if (seconds >= limit)
            {
                if (forTime)
                {
                    break;
                }

                string nearest = Semantics.Nearest(host.Semantics(), first, role);
                throw new TimeoutException($"no element \"{first}\" after {limit:0.###} s." + nearest);
            }

            Thread.Sleep(5);
        }

        host.Settle();
    }

    internal static float Num(string text)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number)
            ? number
            : throw new ArgumentException($"expected a number, not \"{text}\" (help lists each command's arguments)");

    private static int Int(ReadOnlySpan<char> text)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : throw new ArgumentException(
                $"expected a whole number, not \"{text}\" (help lists each command's arguments)");

    // A click's last word when it names keys held, "ctrl" or "ctrl+shift": taken off the words and returned.
    private static KeyModifiers TakeModifiers(List<string> words)
    {
        if (words.Count < 3)
        {
            return KeyModifiers.None;
        }

        KeyModifiers held = KeyModifiers.None;
        foreach (string part in words[^1].ToLowerInvariant().Split('+'))
        {
            KeyModifiers one = part switch
            {
                "ctrl" or "control" => KeyModifiers.Ctrl,
                "shift" => KeyModifiers.Shift,
                "alt" => KeyModifiers.Alt,
                "meta" or "super" or "cmd" => KeyModifiers.Meta,
                _ => KeyModifiers.None,
            };
            if (one == KeyModifiers.None)
            {
                return KeyModifiers.None;
            }

            held |= one;
        }

        words.RemoveAt(words.Count - 1);
        return held;
    }

    /// <summary>"ctrl+shift+tab" → (Tab, Ctrl|Shift). Single characters are their own key code.</summary>
    private const string KeyNames =
        "a key is one character (a, 7, [) or one of tab enter escape space backspace delete left right up down home "
        + "end pageup pagedown insert menu f1-f12 comma period slash backslash semicolon quote leftbracket "
        + "rightbracket minus equals plus backquote, after ctrl+, shift+, alt+ or meta+";

    internal static (int Key, KeyModifiers Mods) ParseKey(string combo)
    {
        KeyModifiers mods = KeyModifiers.None;
        string[] parts = combo.ToLowerInvariant().Split('+');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            mods |= parts[i] switch
            {
                "ctrl" or "control" => KeyModifiers.Ctrl,
                "shift" => KeyModifiers.Shift,
                "alt" => KeyModifiers.Alt,
                "meta" or "super" or "cmd" => KeyModifiers.Meta,
                _ => throw new ArgumentException($"unknown modifier \"{parts[i]}\""),
            };
        }

        string name = parts[^1];
        int key = name switch
        {
            "tab" => Keys.Tab,
            "enter" or "return" => Keys.Enter,
            "escape" or "esc" => Keys.Escape,
            "space" => Keys.Space,
            "backspace" => Keys.Backspace,
            "delete" or "del" => Keys.Delete,
            "left" => Keys.Left,
            "right" => Keys.Right,
            "up" => Keys.Up,
            "down" => Keys.Down,
            "home" => Keys.Home,
            "end" => Keys.End,
            "pageup" => Keys.PageUp,
            "pagedown" => Keys.PageDown,
            "insert" or "ins" => Keys.Insert,
            "menu" or "application" => Keys.Application,
            "comma" => Keys.Comma,
            "period" or "dot" => Keys.Period,
            "slash" => Keys.Slash,
            "backslash" => Keys.Backslash,
            "semicolon" => Keys.Semicolon,
            "quote" or "apostrophe" => Keys.Quote,
            "leftbracket" or "bracketleft" => Keys.LeftBracket,
            "rightbracket" or "bracketright" => Keys.RightBracket,
            "minus" => Keys.Minus,
            "equals" or "equal" => Keys.EqualsSign,
            "plus" => '+',
            "backquote" or "grave" => Keys.Backquote,
            _ when name.Length is 2 or 3
                && name[0] == 'f'
                && int.TryParse(name.AsSpan(1), out int number)
                && number is >= 1 and <= 12 => Keys.F1 + number - 1,
            _ when name.Length == 1 => name[0],
            _ => throw new ArgumentException($"unknown key \"{name}\"; {KeyNames}"),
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
        var token = new StringBuilder();
        int at = 0;
        while (true)
        {
            while (at < line.Length && char.IsWhiteSpace(line[at]))
            {
                at++;
            }

            if (at >= line.Length)
            {
                break;
            }

            token.Clear();
            bool quoted = false;
            for (; at < line.Length && (quoted || !char.IsWhiteSpace(line[at])); at++)
            {
                char character = line[at];
                if (character == '"')
                {
                    quoted = !quoted;
                }
                else if (quoted && character == '\\' && at + 1 < line.Length && line[at + 1] is '"' or '\\')
                {
                    token.Append(line[++at]);
                }
                else
                {
                    token.Append(character);
                }
            }

            if (quoted)
            {
                throw new FormatException("unclosed quote");
            }

            tokens.Add(token.ToString());
        }

        return tokens;
    }
}
