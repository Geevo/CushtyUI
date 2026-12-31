using System.Globalization;
using System.Text;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Hosting;

/// <summary>
/// Runs any app headless from a line-based script, so a person or an agent can drive it and look at it with
/// no window: <c>MyApp --headless script.txt</c>, <c>MyApp --headless -c "check; shot page.png"</c> for commands
/// on the command line (separated by <c>;</c>), or <c>--headless</c> alone (or <c>--headless -</c>) to read
/// commands from stdin one at a time. <c>CUSHTY_HEADLESS=script.txt</c> does the same without the argument.
/// Every command prints its result and then <c>ok</c> or <c>error: ...</c>. A script file stops at the first
/// error with exit code 1; stdin carries on. <c>check</c> finding problems is not such an error: the script goes on
/// (to the <c>shot</c> after it, say) and exits with 1 at its end. Run <c>help</c> for the commands.
/// </summary>
public static partial class HeadlessScript
{
    /// <summary>Every command and all it takes, as <c>help all</c> prints.</summary>
    public static readonly string Help = ("""
        Commands (names are matched exactly; quote them; a role narrows the match):
          dump [all] [focus] [full]     print the semantic tree (role "name" value state key #id [x,y wxh]);
                                        three or more hidden siblings fold to one line unless all; focus prints
                                        the focused element and what's in it; a name, description or value past
                                        200 characters is cut, with its length, unless full
          find "name" [role] [full]     print one element and the app's line that described it
          actions "name" [role] [full]  what the element does when used: each click, key, menu, drop or drag and
                                        the command it runs, with the file and line that set it up; keys bound by
                                        what it's in say "inside" and are taken while the focus is in it
          tree ["name" [role]] [depth=N|all] [parts]
                                        print the element tree (or that of each element so named) with bounds,
                                        flags and each element's key, method and file:line in the app; one past
                                        6,000 characters is an outline, as deep as fits, unless depth= says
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
          middleclick "name" [role]     press the wheel's button on an element; middleclick <x> <y> at a point
          menu "name" [role]            right-click an element (opens its context menu)
          menu <x> <y>                  right-click a point (logical px)
          drag "from" [role] [#n] "to" [role] [#n] [keys] [hold] [nosettle]
                                        drag one element onto another (the middle of each), with keys held as
                                        click takes them; with hold the
                                        button stays down over it, to look at or film the drag, until release;
                                        held at an edge, what it's in scrolls as advance moves the clock
          drag <x0> <y0> <x1> <y1> [keys] [hold] [nosettle]  the same between two points (logical px)
          release                       let go of the button where the pointer is
          dragfile "name" [role]        hold a drag from another app over an element, named once the drag has
                                        come in and been drawn (as a drop hint it shows); again to move it
          dragfile <x> <y>              the same at a point (logical px)
          dropfile "name" [role] <path>... [nosettle]
                                        drop files from another app onto an element, the held drag if there
                                        is one; a word that names a role and no file is the role
          droptext "name" [role] "text" drop text from another app onto an element, the same way
          leavedrag                     take the held drag out of the window, dropping nothing
          hover "name" [role]           move the pointer over an element; says the cursor it shows
          hover <x> <y>                 the same at a point (logical px)
          move "name" [role] [over=S]   move the pointer to an element, travelling there in S seconds if given
          move <x> <y> [over=S]         the same to a point (logical px)
          focus "name" [role]           press Tab until the element has focus
        """
        + "\n  key <combo> [nosettle]        e.g. tab, shift+tab, enter, escape, space, down, ctrl+a, backspace, "
        + "x, f5, shift+f10, menu; alt, shift, ctrl or meta alone\n"
        + """
          key <combo> hold              press it and keep it down, as a game's keys are; again, and it repeats
          key <combo> release           let go of it; a click, a wheel or a key between key shift hold and
                                        key shift release has Shift held
          type "text" [over=S] [nosettle]
                                        type text into the focused element, a letter at a time in S seconds if given
          typeinto "name" "text"        focus a field (text, password, number or combo box), select all, type; a
                                        number is taken on key enter or as the focus leaves
          scroll "name" [role] <dy> [dx] [keys]  wheel over an element (positive dy scrolls down, dx right),
                                        with keys held: ctrl zooms where the app takes it
          scroll <x> <y> <dy> [dx] [keys]  the same at a point (logical px)
          scroll "name" [role] top|bottom  wheel what's under an element to its start or its end
          clipboard                     what the clipboard holds
          clipboard text "text" | files <path>... | image <file.png>
                                        put it there, as a copy in another app would; key ctrl+v pastes it
          wait <seconds>                real time passes, what other threads post to the app (a server's stream)
                                        running as it comes and the app's clock with it; its own async
                                        work isn't waited for, so a page can be seen while it loads
          wait "name" [role] [seconds]  the same until an element of that name is there (10 s at most)
          expect "name" [role] <check>  fail unless: checked, unchecked, focused, visible, hidden, selected, unselected,
                                        disabled, enabled, invalid, valid, present, gone (no such element), value=TEXT
          settle [max-seconds]          step frames until nothing moves, then wait for image decodes and the app's
                                        async work (done after every input command)
          advance <seconds>             move the clock forward frame by frame (for tooltips, timers)
          windows                       list the open windows (the active one gets the commands)
          window "title"                send the commands to another window
          close                         press the active window's close button (the app may refuse); a
                                        command after the main window has closed fails the script
          urls                          the links the app opened, oldest first
          dragout [copied|moved|cancelled]  what the last drag out to another app carried; with a word,
                                        end it as a target that took a copy, moved it or refused it would
          dialog                        list the file dialogs waiting for an answer
          dialog <path>... | cancel     answer the oldest file dialog with paths, or cancel it
          size <w> <h>                  resize the window (logical px) and lay out again
          theme light | dark            change the system's light or dark setting (an error if the app keeps a
                                        theme of its own, which it would not follow)
          lang [tag]                    show the app in a language (fr, pt-BR), as a page setting Language does:
                                        every window renders again; alone, the language and those it ships;
                                        pseudo (words longer, accented, bracketed) and pseudo-rtl (and right to
                                        left) in a debug build, where check untranslated finds words from no key
          lang reset                    back to the language the app started in
          lang report                   for a translator: each language shipped, its keys and those it lacks
          textscale <n>                 change the system's text size, as a multiple (1.25 makes 14 px 17.5)
          scale <n>                     move the window to a screen of another scale (physical px per logical px,
                                        1.5 or 2 as laptops have): it renders again there at the same logical size,
                                        and the app's OnWindowChanged hears Scale
          motion reduced | full         change the system's reduced motion setting
          remote on | off               the window used with a TV's remote: the arrows move the focus by direction
          capture | shot <file.png> ["name" [role]] [pad=N]
                                        render the window and save it (needs a GPU; not with CUSHTY_HEADLESS_GPU=0);
                                        with an element, scrolled into view and cut to it and 24 px (or N) around;
                                        a click settles first, so a transition shows finished: film shows it running
          film <file.png> <seconds> ["name" [role]] [pad=N]
                                        render every frame of the next seconds into one sheet, left to right then
                                        down, cut to the element and 24 px (or N) around it; after click or key
                                        ... nosettle it shows a transition as it runs
          record <file.mp4 | folder> [fps=60] [blur=1] [sound=<file>]
                                        film the window from here on: every frame the clock passes, with the
                                        pointer drawn in, which now travels to what it clicks and presses it, and
                                        text typed a letter at a time. An .mp4 needs ffmpeg on the PATH; a folder
                                        (no extension) gets a PNG a frame. blur=4 averages 4 moments a frame, so
                                        what moves blurs. sound=music.wav goes under an .mp4 and fades out where
                                        it ends. size and scale come before it.
                                        A command waits half a second at most for motion: advance films more
          record stop                   end the video and say how long it is (the script's end does too)
          zoom "name" [role] [times] [over=0.8]
                                        bring the recording's camera up to an element, in that many seconds: as
                                        close as shows all of it, twice its size at most, or that many times its
                                        size. The picture is enlarged, not the app, and is sharp to twice its size
          zoom out [over=0.8]           back to the whole window
          sweep [WxH...] [light|dark...] [lang...] [shots=<dir>] [code... -code...]
                                        check at each size and theme (by default the smallest the window
                                        allows, each side of each width the layout changes at, the window's
                                        or a container's, and its own size, light and dark), a shot of each in <dir>,
                                        then go back; then each size at the scales 1, 1.5 and 2 (but its own), in
                                        the first theme; fails as check does, each problem with its size, theme and
                                        scale (light@2x); an app with a theme of its own is checked in it alone;
                                        then each size with the system's text at 1.5 times its size (light text
                                        1.5x), and each side of the widths the layout changes at
                                        in that text; then in pseudo and pseudo-rtl (a debug build),
                                        where it finds words from no key too, or in the languages
                                        named (sweep fr ar pseudo-rtl)
          diff <a.png> [b.png] [out=<diff.png>] [tolerance=N]
                                        where two images differ (one: against the window now), as a box in
                                        logical px, with the difference in red in out=
          alloc <command...>            run a command and say what the app allocated in the frames it ran
                                        (alloc advance 2, alloc scroll "Inbox" 600); run it once before
          names                         fail if a control has no name a screen reader could say (lists them)
          gpu [frames]                  redraw the window unchanged (120 times by default) and say how many layers and
                                        passes it drew, and what the GPU took a frame where the renderer measures it
                                        (none does yet)
          stats                         frames, clock time, renderer, layers and passes of the last frame
          help                          the commands on one screen
          help <command>...             all that each takes (help click expect)
          help all                      this text
          restart                      starts the app again, its data as at a start, in a session --ask keeps;
                                       the window's size and theme and the tabs shown come back
          save <file.txt>               write what the session did since the app started as a script, a test to run
                                       again: dotnet run -- --headless file.txt, which exits with 1 when it fails. It
                                       has each click, key, wait and expect that worked, not what only looked (check,
                                       find, shot) or failed, and what was typed as it was typed. The app starts again
                                       to run it first, and it's saved when all of it works; in a session --ask keeps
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

        source = Environment.GetEnvironmentVariable("CUSHTY_HEADLESS") ?? "";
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

        // A library's host (Android's NativeActivity) gives no program path, so no arguments at all.
        int headless = args.Length > 1 ? Array.IndexOf(args, "--headless", 1) : -1;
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

    /// <summary>
    /// Runs a script on an app and returns the process's exit code: 0, or 1 where a command failed or <c>check</c>
    /// found something. <paramref name="source"/> is a file's path, the commands themselves with
    /// <paramref name="inline"/>, or <c>-</c> for stdin, which goes on past a failed command: piped in, the code is
    /// still 1 at the end, while at a terminal, where a person sees each answer, it is 0.
    /// </summary>
    public static int Run(AppBase app, WindowOptions window, DesktopOptions options, string source, bool inline = false)
    {
        bool interactive = source == "-" && !inline;
        using AskedLines? asked = AskedSession.IsSupported ? AskedSession.Commands() : null;
        TextReader input;
        if (asked != null)
        {
            input = asked;
        }
        else if (inline)
        {
            input = new StringReader(Lines(source));
        }
        else if (interactive)
        {
            input = Console.In;
        }
        else if (File.Exists(source))
        {
            input = File.OpenText(source);
        }
        else
        {
            Console.WriteLine($"error: there is no script {Path.GetFullPath(source)}");
            return 1;
        }

        using var fonts = FontLibrary.CreateDefault(options.Fonts);
        if (fonts != null)
        {
            options.AddFonts?.Invoke(fonts);
        }

        string? scaleSetting = Environment.GetEnvironmentVariable("CUSHTY_HEADLESS_SCALE");
        float scale = float.TryParse(scaleSetting, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
            ? parsed
            : 1;
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Window = window,
            Scale = scale,
            Fonts = fonts,
            IconRead = options.Icon,
            IconSize = options.IconSize,
            QuitWhenLastWindowCloses = options.QuitWhenLastWindowCloses,
        });
        string prompt = interactive ? " | type help" : "";
        Console.WriteLine(
            $"[cushtyui] headless {window.Width}x{window.Height} at {scale:0.##}x, {host.ThemeDescription} | "
                + $"{host.RendererDescription}{prompt}");
        // Piped in (tail -f cmds.txt | app --headless, a session kept open), each command is echoed as a script's is,
        // so the log reads as one, and a failed line doesn't end it, as at a terminal, but fails the run at its end.
        LiveEdits? edits = null;
        try
        {
            if (interactive && LiveEdits.UnderWatch)
            {
                string picture = Path.Combine(AppContext.BaseDirectory, "headless-changed.png");
                DateTime building = AskedSession.IsSupported ? AskedSession.Building() : default;
                WatchLog? log = AskedSession.IsSupported ? AskedSession.Log() : null;
                edits = new LiveEdits(SourceEdits.OfThisApp(building, log), SessionPlace.OfThisApp(), picture)
                {
                    CanRestart = asked != null,
                    Steps = asked != null ? SessionSteps.OfThisApp() : null,
                };
                // The app started again for an edit reads on from the same pipe.
                input = Console.IsInputRedirected && asked == null
                    ? new PipedLines(Console.OpenStandardInput())
                    : input;
            }

            bool echo = interactive && Console.IsInputRedirected;
            int result = Execute(host, input, Console.Out, interactive, echo, edits);
            if (AskedSession.IsSupported && asked != null && edits is not { NeedsRestart: true })
            {
                AskedSession.EndThis();
            }

            return result;
        }
        finally
        {
            edits?.Dispose();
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
    /// Runs commands from <paramref name="input"/> against <paramref name="host"/>; 1 if a line of a script failed,
    /// or, with <paramref name="echo"/>, one piped to an <paramref name="interactive"/> session.
    /// </summary>
    public static int Execute(
        HeadlessHost host,
        TextReader input,
        TextWriter output,
        bool interactive,
        bool echo = false) => Execute(host, input, output, interactive, echo, edits: null);

    // With the edits a session under dotnet watch waits for.
    internal static int Execute(
        HeadlessHost host,
        TextReader input,
        TextWriter output,
        bool interactive,
        bool echo,
        LiveEdits? edits)
    {
        // Counted before the page is rendered: a patch that comes as it settles may not be on it, so it's taken up as
        // new before the first command.
        int patches = host.Patches;
        host.Settle(untilAutoScroll: true); // a drag held at an edge from the last script scrolls as advance says
        int lineNumber = 0;
        int result = 0;
        int failed = 0;
        SessionPlace? place = edits?.Place;
        SessionSteps? steps = edits?.Steps;
        string? next = place?.GoBack(host, output, command => Execute(host, Tokenize(command), TextWriter.Null));
        if (next == null || !SessionPlace.IsSave(next))
        {
            steps?.Begin(place?.Restored ?? []);
        }

        edits?.Remember(host);
        while ((next ?? input.ReadLine()) is { } line)
        {
            bool waited = next != null;
            next = null;
            lineNumber++;
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            if (trimmed == "restart" && edits is { CanRestart: true })
            {
                edits.Restart(output);
                return result;
            }

            string? behind = trimmed is "quit" or "exit" ? null : edits?.WaitForPatch(host, trimmed, output);
            if (edits is { NeedsRestart: true } && trimmed is not ("quit" or "exit"))
            {
                place?.Wait(trimmed);
                steps?.Keep();
                return result;
            }

            // dotnet watch patched the code while the script waited for this line: the window rendered again on its
            // own thread's next pass, which a script only runs when a command settles, so this one would read the
            // page as it was.
            if (host.Patches != patches)
            {
                patches = host.Patches;
                // The page is as the code before the patch made it until it settles.
                List<ElementProblem> before = edits != null ? host.Check() : [];
                host.Settle();
                output.WriteLine("note: the code was patched (hot reload) and the windows rendered again");
                TellChanges(host, edits, output);
                if (edits != null)
                {
                    TellNewProblems(before, host.Check(), output);
                }
            }

            // A save that had the app start again was printed when it was asked.
            if ((!interactive || echo) && !(waited && SessionPlace.IsSave(trimmed)))
            {
                output.WriteLine("> " + trimmed);
            }

            try
            {
                List<string> words = Tokenize(trimmed);
                if (words[0] is "quit" or "exit")
                {
                    place?.Forget();
                    steps?.Forget();
                    break;
                }

                if (behind != null && edits!.TellFirst())
                {
                    throw new InvalidOperationException(
                        behind + ", so this wasn't run: dotnet watch prints why, most often a compile error. "
                            + "Send it again to run it on the window as it is");
                }

                if (behind != null)
                {
                    output.WriteLine("note: " + behind);
                }

                if (words[0] == SessionSteps.Save)
                {
                    if (!Save(host, edits, words, waited, output))
                    {
                        edits!.Restart(output, trimmed);
                        return result;
                    }
                }
                else
                {
                    Execute(host, words, output);
                    steps?.Did(trimmed);
                    place?.Did(trimmed);
                }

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
                failed++;
                result = 1; // the rest of the script still runs: the shot after a check is what shows the problem
            }
            catch (Exception error) when (IsCommandError(error))
            {
                string where = interactive ? "" : $"line {lineNumber}: ";
                output.WriteLine($"error: {where}{error.Message}");
                failed++;
                steps?.Failing(trimmed);
                if (!interactive)
                {
                    FinishRecording(host, output);
                    host.Close();
                    return 1;
                }
            }

            output.Flush();
            if (host.QuitRequested)
            {
                place?.Forget();
                steps?.Forget();
                result = Math.Max(result, interactive ? 0 : NotRun(input, output, lineNumber));
                break;
            }

            place?.Save(host);
            edits?.Remember(host);
        }

        if (!FinishRecording(host, output))
        {
            failed++;
            result = 1;
        }

        host.Close();
        if (interactive && echo && failed > 0)
        {
            output.WriteLine(failed == 1 ? "1 command failed" : $"{failed} commands failed");
            output.Flush();
            return 1;
        }

        return interactive ? 0 : result;
    }

    // The app closed with commands left: the script asked for what it didn't get, so it says so and fails.
    private static int NotRun(TextReader input, TextWriter output, int lineNumber)
    {
        int first = 0;
        int count = 0;
        string next = "";
        while (input.ReadLine() is { } line)
        {
            lineNumber++;
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            if (count == 0)
            {
                if (trimmed is "quit" or "exit")
                {
                    return 0;
                }

                first = lineNumber;
                next = trimmed;
            }

            count++;
        }

        if (count == 0)
        {
            return 0;
        }

        string left = count == 1 ? "1 command wasn't run" : $"{count} commands weren't run";
        output.WriteLine($"error: line {first}: the app has closed, so {left}, from \"{next}\" on");
        return 1;
    }

    // The words from the one at index on, as typed: the text of a type or typeinto, quoted or not.
    private static string RestOf(List<string> words, int index) =>
        string.Join(' ', words.GetRange(index, words.Count - index));

    // What check found: reported, and the script fails at its end rather than here.
    private sealed class ProblemsFound(string message) : Exception(message);

    private static void Execute(HeadlessHost root, List<string> words, TextWriter output)
    {
        // click "Rename" #2: the second element of that name, for every command that names one.
        // A drag has two names, each with its own.
        int pick = words[0] is "type" or "drag" ? 0 : TakePick(words);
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
            int pick = PickOf(words[i]);
            if (pick > 0)
            {
                words.RemoveAt(i);
                return pick;
            }
        }

        return 0;
    }

    // The n of a word "#n", or 0.
    private static int PickOf(string word) =>
        word.Length > 1 && word[0] == '#' && int.TryParse(word.AsSpan(1), out int pick) && pick > 0 ? pick : 0;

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

    private const string CheckWords = "checked unchecked on off focused visible hidden selected unselected disabled "
        + "enabled invalid valid present gone value=<text>";

    private static void Expect(HeadlessHost host, List<string> words)
    {
        Role role = RoleAt(words, 2);
        int checkAt = role == Role.None ? 2 : 3;
        if (words.Count <= checkAt)
        {
            throw new ArgumentException(
                $"expect needs what to check after the name (and a role, if any): expect \"{NameOr(words)}\" "
                    + $"[role] <check>, the check one of {CheckWords}; a role is one of {RoleWords()}");
        }

        string check = words[checkAt];
        bool ofValue = check.StartsWith("value=", StringComparison.Ordinal);
        if (!ofValue && !CheckWords.Split(' ').Contains(check))
        {
            throw new ArgumentException(
                $"\"{check}\" is no role and no check: a check is one of {CheckWords}; a role is one of {RoleWords()}");
        }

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
            // A script's line is one line: \n in it is a line's end in the value.
            _ => node.Value == check[6..] || node.Value == check[6..].Replace("\\n", "\n", StringComparison.Ordinal),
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

    // The words from no key.
    private static List<(string Key, string Line, int Alike)> Untranslated(HeadlessHost host) =>
        OneACause(ElementChecks.Untranslated(host.Elements));

    // " (8 alike)" after a problem a loop's rows repeat.
    private static string Alike(int alike) => alike > 1 ? $" ({alike} alike)" : "";

    private static List<(string Key, string Line, int Alike)> Problems(
        HeadlessHost host,
        HashSet<string> only,
        HashSet<string> skip) =>
        OneACause(host.Check().Where(problem => Wanted(problem.Code, only, skip)));

    // Whether the problems of a code were asked for: those named, or all but those left out.
    private static bool Wanted(string code, HashSet<string> only, HashSet<string> skip) =>
        (only.Count == 0 || only.Contains(code)) && !skip.Contains(code);

    // One line per cause: a loop's rows that differ only in their text ("Maya", "Theo") are one problem at one line.
    private static List<(string Key, string Line, int Alike)> OneACause(IEnumerable<ElementProblem> problems)
    {
        var counts = new Dictionary<string, (string Line, int Count)>();
        var order = new List<string>();
        foreach (ElementProblem problem in problems)
        {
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

    // What a sweep was asked for: its sizes and themes, the elements it checks or leaves out, and where its shots go.
    private sealed record SweepRequest(
        List<(float W, float H)> Sizes,
        List<SystemTheme> Themes,
        HashSet<string> Only,
        HashSet<string> Skip,
        string? Shots,
        List<string> Languages);

    // What a sweep has found so far, each problem once with where, and the pass it is on.
    private sealed class SweepFindings
    {
        private readonly Dictionary<string, (List<string> Where, int Alike, string Line)> _found = [];
        private readonly List<string> _order = [];
        private readonly List<string> _untranslated = [];
        private HashSet<string> _before = [];

        // What the pass changes besides the size, theme and scale, as a label says it: " text 1.5x", " pseudo".
        public string Pass { get; private set; } = "";

        // Whether this pass looks for words from no key too.
        public bool FindsUntranslated { get; private set; }

        public int Count => _order.Count + _untranslated.Count;

        public void Begin(string pass, bool findsUntranslated = false)
        {
            Pass = pass;
            FindsUntranslated = findsUntranslated;
        }

        // The passes from here say only what they broke: a problem found before them too keeps the places it has.
        public void KeepPlaces() => _before = [.. _found.Keys];

        public void Add(
            string label, List<(string Key, string Line, int Alike)> problems, bool untranslated = false)
        {
            foreach ((string key, string line, int alike) in problems)
            {
                if (_before.Contains(key))
                {
                    continue;
                }

                if (!_found.TryGetValue(key, out (List<string> Where, int Alike, string Line) entry))
                {
                    entry = ([], 0, line);
                    (untranslated ? _untranslated : _order).Add(key);
                }

                entry.Where.Add(label);
                _found[key] = (entry.Where, Math.Max(entry.Alike, alike), entry.Line);
            }
        }

        // The words from no key last, and only the first few unless all were asked for: a page not translated yet has
        // dozens, which would bury the rest.
        public List<string> Lines(bool everyUntranslated)
        {
            const int Few = 3;
            List<string> lines = _order.ConvertAll(LineOf);
            int shown = everyUntranslated || _untranslated.Count <= Few + 1 ? _untranslated.Count : Few;
            lines.AddRange(_untranslated.Take(shown).Select(LineOf));
            if (shown < _untranslated.Count)
            {
                int more = _untranslated.Count - shown;
                lines.Add($"... and {more} more words from no key: sweep untranslated lists them");
            }

            return lines;
        }

        private string LineOf(string key) =>
            $"[{Places(_found[key].Where)}] {_found[key].Line}{Alike(_found[key].Alike)}";
    }

    // check at each size and theme, a shot of each when asked, then back to where it was.
    private static void Sweep(HeadlessHost root, List<string> words, TextWriter output)
    {
        HeadlessHost host = root.Active;
        SweepRequest request = ReadSweep(words);
        float nowWidth = host.Ui.Width;
        float nowHeight = host.Ui.Height;
        float nowScale = host.Ui.Scale;
        float nowTextScale = host.Ui.TextScale;
        SystemTheme nowTheme = host.Ui.SystemTheme;
        string? nowLanguage = AppLanguage.Asked;
        List<(float W, float H)> sizes = request.Sizes;
        if (sizes.Count == 0)
        {
            sizes = SweepSizes(host);
        }

        List<SystemTheme> themes = request.Themes;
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

        if (request.Shots != null)
        {
            Directory.CreateDirectory(request.Shots);
        }

        // Each size again in the pseudo languages, when the build has them: words a third longer find what is cut
        // off in German or Finnish, and pseudo-rtl what doesn't turn round for Arabic or Hebrew.
        // A page that shows no words from keys looks the same in them: it's rendered once to see.
        List<string> languages = request.Languages;
        if (languages.Count == 0 && AppLanguage.HasPseudo)
        {
            int keysRead = StringBook.KeysRead;
            host.RenderAgain();
            root.Settle();
            if (StringBook.KeysRead != keysRead)
            {
                languages.AddRange([AppLanguage.Pseudo, AppLanguage.PseudoRightToLeft]);
            }
        }

        // The words from no key show without brackets in either pseudo language: looked for in the first.
        string? bracketed = languages.Find(AppLanguage.IsPseudo);
        if (bracketed == null && request.Only.Contains(UntranslatedCode))
        {
            throw new ArgumentException(
                "sweep untranslated looks for words from no key in the pseudo languages, and this page shows none "
                    + "from one, or the build has no pseudo languages (a debug build does)");
        }

        // A problem found at several sizes and themes is one problem: printed once with where it was found, as
        // check prints a list's rows once (a narrow column in 8 rows at 2 themes was 16 lines, 4.6 KB).
        var found = new SweepFindings();
        try
        {
            foreach ((float width, float height) in sizes)
            {
                foreach (SystemTheme theme in themes)
                {
                    SweepOne(root, host, request, (width, height), theme, follows, found, output);
                }
            }

            // Each size again at the other device scales a screen has, in the first theme: text and edges round to
            // other pixels there, which is where a label that just fits stops fitting.
            foreach (float scale in SweepScales)
            {
                if (scale == nowScale)
                {
                    continue;
                }

                host.SetScale(scale);
                foreach ((float width, float height) in sizes)
                {
                    SweepOne(root, host, request, (width, height), themes[0], follows, found, output);
                }
            }

            if (host.Ui.Scale != nowScale)
            {
                host.SetScale(nowScale);
            }

            // Then with the system's text larger, as people who read small text badly set it: what holds text in a
            // fixed width or height cuts it off there.
            if (nowTextScale < SweepTextScale)
            {
                found.KeepPlaces();
                found.Begin(string.Create(CultureInfo.InvariantCulture, $" text {SweepTextScale:0.##}x"));
                root.SetSystemPreferences(host.Ui.SystemReducedMotion, SweepTextScale);
                List<(float W, float H)> largerTextSizes = sizes;
                if (request.Sizes.Count == 0)
                {
                    // A width worked out from TextScale has moved with the text: its new sides are checked too.
                    root.Settle();
                    largerTextSizes = [.. sizes.Union(SweepSizes(host))];
                }

                foreach ((float width, float height) in largerTextSizes)
                {
                    SweepOne(root, host, request, (width, height), themes[0], follows, found, output);
                }

                root.SetSystemPreferences(host.Ui.SystemReducedMotion, nowTextScale);
            }

            found.KeepPlaces(); // once for them all: one that two languages break says both
            bool wantsUntranslated = Wanted(UntranslatedCode, request.Only, request.Skip);
            foreach (string language in languages)
            {
                found.Begin(" " + language, wantsUntranslated && language == bracketed);
                AppLanguage.Set(language);
                foreach ((float width, float height) in sizes)
                {
                    SweepOne(root, host, request, (width, height), themes[0], follows, found, output);
                }
            }
        }
        finally
        {
            AppLanguage.Restore(nowLanguage);
            if (host.Ui.TextScale != nowTextScale)
            {
                root.SetSystemPreferences(host.Ui.SystemReducedMotion, nowTextScale);
            }

            if (host.Ui.Scale != nowScale)
            {
                host.SetScale(nowScale);
            }

            host.Resize(nowWidth, nowHeight);
            root.SetSystemTheme(nowTheme);
            root.Settle();
        }

        if (found.Count > 0)
        {
            List<string> lines = found.Lines(everyUntranslated: request.Only.Contains(UntranslatedCode));
            throw new ProblemsFound($"{found.Count} problem(s):\n" + string.Join('\n', lines));
        }
    }

    // The device scales sweep checks at: a plain screen's, and the two most laptops and 4K screens are set to.
    private static readonly float[] SweepScales = [1, 1.5f, 2];

    // The text size sweep checks at, as a multiple of the usual.
    private const float SweepTextScale = 1.5f;

    private const string UntranslatedCode = "untranslated";

    // sweep's words: sizes as 800x600, light or dark, shots=folder, -name to leave out, a name to check alone.
    private static SweepRequest ReadSweep(List<string> words)
    {
        var request = new SweepRequest([], [], [], [], null, []);
        foreach (string word in words.GetRange(1, words.Count - 1))
        {
            int x = word.IndexOf('x');
            if (word.StartsWith("shots=", StringComparison.Ordinal))
            {
                request = request with { Shots = Path.GetFullPath(word[6..]) };
            }
            else if (IsLanguage(word))
            {
                RequireLanguage(word);
                request.Languages.Add(word);
            }
            else if (word is "light" or "dark")
            {
                request.Themes.Add(word == "light" ? SystemTheme.Light : SystemTheme.Dark);
            }
            else if (x > 0 && IsNumber(word[..x]) && IsNumber(word[(x + 1)..]))
            {
                request.Sizes.Add((Num(word[..x]), Num(word[(x + 1)..])));
            }
            else if (word.StartsWith('-'))
            {
                request.Skip.Add(word[1..]);
            }
            else
            {
                request.Only.Add(word);
            }
        }

        KnowCodes("sweep", request.Only, request.Skip);
        return request;
    }

    // A code mistyped would find nothing and pass every page, so it's an error naming the ones there are.
    private static void KnowCodes(string command, IEnumerable<string> only, IEnumerable<string> skip)
    {
        foreach (string code in only.Concat(skip))
        {
            if (!ElementChecks.IsCode(code))
            {
                throw new ArgumentException(
                    $"{command}: no problem is called '{code}'. They are:\n{ElementChecks.Codes}");
            }
        }
    }

    // A word of sweep's that names a language: one the app ships, or a pseudo language.
    private static bool IsLanguage(string word) =>
        AppLanguage.IsPseudo(word)
        || AppLanguage.Shipped.Any(language => string.Equals(language.Tag, word, StringComparison.OrdinalIgnoreCase));

    // The sizes a sweep takes when given none: the smallest the window allows, each side of each breakpoint, the
    // window's own and the container's found by resizing, and the size it starts at.
    internal static List<(float W, float H)> SweepSizes(HeadlessHost host)
    {
        (int startWidth, int startHeight, int minWidth, int minHeight) = host.StartSize;
        var sizes = new List<(float W, float H)>();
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

        return sizes;
    }

    // check at one size and theme: its problems added to those found, with where, and a line saying how it went.
    private static void SweepOne(
        HeadlessHost root,
        HeadlessHost host,
        SweepRequest request,
        (float Width, float Height) size,
        SystemTheme theme,
        bool follows,
        SweepFindings found,
        TextWriter output)
    {
        (float width, float height) = size;
        host.Resize(width, height);
        root.SetSystemTheme(theme);
        root.Settle();
        string themeName = theme == SystemTheme.Dark ? "dark" : "light";
        float scale = host.Ui.Scale;
        string scaled = scale == 1 ? "" : string.Create(CultureInfo.InvariantCulture, $"@{scale:0.##}x");
        string label = follows
            ? $"{width:0}x{height:0} {themeName}{scaled}{found.Pass}"
            : $"{width:0}x{height:0} own theme{scaled}{found.Pass}";
        List<(string Key, string Line, int Alike)> lines = Problems(host, request.Only, request.Skip);
        found.Add(label, lines);
        if (found.FindsUntranslated)
        {
            List<(string Key, string Line, int Alike)> words = Untranslated(host);
            found.Add(label, words, untranslated: true);
            lines.AddRange(words);
        }

        string shot = "";
        if (request.Shots != null)
        {
            string path = Path.Combine(
                request.Shots, $"{width:0}x{height:0}-{themeName}{scaled}{found.Pass.Replace(' ', '-')}.png");
            Png.Save(host.Capture(), path);
            shot = $", {path}";
        }

        string problems = lines.Count == 0 ? "no problems" : $"{lines.Count} problem(s)";
        output.WriteLine($"{label}: {problems}{shot}");
    }

    // "380x560 light+dark, 899x820 dark@2x": where a problem was found, each size once; the scales only where it was
    // found at some of them, not all.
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

        foreach (List<string> list in themes.Values)
        {
            int scaled = list.Count(theme => theme.Contains('@', StringComparison.Ordinal));
            bool everyScale = scaled == SweepScales.Length - 1 && scaled < list.Count;
            if (everyScale)
            {
                list.RemoveAll(theme => theme.Contains('@', StringComparison.Ordinal));
            }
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
            RectF shown = host.Find(words[3], OnlyRoleAt(words, 4)).Bounds;
            bool inside = shown.X >= 0 && shown.Y >= 0
                && shown.Right * scale <= first.Width && shown.Bottom * scale <= first.Height;
            if (!inside)
            {
                host.ScrollIntoView(host.Find(words[3], OnlyRoleAt(words, 4)), pad);
                first = host.Capture();
            }
        }

        int x0 = 0;
        int y0 = 0;
        int width = first.Width;
        int height = first.Height;
        if (words.Count > 3)
        {
            RectF bounds = host.Find(words[3], OnlyRoleAt(words, 4)).Bounds;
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

    // What the patch changed on the page, and a picture of that part, so the next command needn't be a look for it.
    private static void TellChanges(HeadlessHost host, LiveEdits? edits, TextWriter output)
    {
        if (edits?.Changes(host) is not { } changes)
        {
            return;
        }

        changes.Write(output);
        if (edits.Picture is not { } path || changes.Box.IsEmpty || !host.Draws)
        {
            return;
        }

        const float Pad = 12;
        RgbaImage picture = Crop(host.Capture(), changes.Box, Pad, host.Ui.Scale);
        Png.Save(picture, path);
        output.WriteLine($"  picture of it: {path} ({picture.Width}x{picture.Height})");
    }

    // The problems check finds that it didn't before the patch.
    private static void TellNewProblems(List<ElementProblem> before, List<ElementProblem> now, TextWriter output)
    {
        List<(string Key, string Line, int Alike)> brought = OneACause(NewProblems(before, now));
        if (brought.Count == 0)
        {
            return;
        }

        output.WriteLine(brought.Count == 1 ? "  a new problem:" : $"  {brought.Count} new problems:");
        foreach ((_, string line, int alike) in brought)
        {
            output.WriteLine("    " + line + Alike(alike));
        }
    }

    // Not by their lines, which an edit moves. One of the same kind in the same method as one that went is that one,
    // its element's text or value changed.
    internal static List<ElementProblem> NewProblems(List<ElementProblem> before, List<ElementProblem> now)
    {
        List<ElementProblem> old = [.. before];
        List<ElementProblem> changed = now.FindAll(problem => !Take(old, problem, sameElement: true));
        return changed.FindAll(problem => !Take(old, problem, sameElement: false));
    }

    private static bool Take(List<ElementProblem> old, ElementProblem problem, bool sameElement)
    {
        int found = old.FindIndex(other =>
            other.Code == problem.Code
            && other.SourceFile == problem.SourceFile
            && other.SourceMember == problem.SourceMember
            && (!sameElement || other.Element == problem.Element));
        if (found >= 0)
        {
            old.RemoveAt(found);
        }

        return found >= 0;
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

    private static string NameOr(List<string> words) => words.Count > 1 ? words[1] : "name";

    // The roles a script names, as it writes them: button, textfield, combobox and the rest.
    private static string RoleWords()
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Role role in Enum.GetValues<Role>())
        {
            if (role != Role.None)
            {
                names.Add(Semantics.RoleName(role));
            }
        }

        return string.Join(' ', names);
    }

    internal static Role RoleAt(List<string> words, int index) =>
        index < words.Count && Semantics.TryParseRole(words[index], out Role role) ? role : Role.None;

    // The role after a name, where nothing else may come: a word that is none is refused, not passed over.
    private static Role OnlyRoleAt(List<string> words, int index)
    {
        Role role = RoleAt(words, index);
        if (role == Role.None && index < words.Count)
        {
            throw new ArgumentException($"no role \"{words[index]}\": a role is one of {RoleWords()}");
        }

        return role;
    }

    // A role with nothing after it: a word there was meant to do something ("right", a misspelt "double").
    private static Role LastRoleAt(List<string> words, int index)
    {
        Role role = OnlyRoleAt(words, index);
        NothingFrom(words, index + 1);
        return role;
    }

    private static void NothingFrom(List<string> words, int index)
    {
        if (index < words.Count)
        {
            throw new ArgumentException($"{words[0]} doesn't know \"{words[index]}\": help lists what it takes");
        }
    }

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

    // Longer than any list: a million rows are 28 million px.
    private const float WheelPastAnyEnd = 1e12f;

    // wait <seconds>: real time passes, what other threads post to the app running as it comes, as a stream from a
    // server does. wait "name" [role] [seconds]: the same until an element of that name is there (10 s at most).
    // The app's clock goes with real time, then what moves settles.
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

        if (forTime)
        {
            host.RunFor(limit);
        }
        else
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!host.RunFor(limit, () => Semantics.FindAll(host.Semantics(), first, role).Count > 0))
            {
                string nearest = Semantics.Nearest(host.Semantics(), first, role);
                throw new TimeoutException($"no element \"{first}\" after {limit:0.###} s." + nearest);
            }

            double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds;
            output.WriteLine($"there after {seconds:0.###} s");
        }

        // Not for the app's own work: a page while it loads is what a wait is for. What goes on moving (a clock, a
        // bar that a timer keeps filling) is as it is at the end of the time.
        try
        {
            host.Settle(maxSeconds: 1, work: false);
        }
        catch (TimeoutException)
        {
        }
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
        + "rightbracket minus equals plus backquote, after ctrl+, shift+, alt+ or meta+, or one of those four alone";

    internal static (int Key, KeyModifiers Mods) ParseKey(string combo)
    {
        KeyModifiers mods = KeyModifiers.None;
        string[] parts = combo.ToLowerInvariant().Split('+');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            int modifier = ModifierKey(parts[i]);
            mods |= modifier != 0
                ? Keys.ModifierOf(modifier)
                : throw new ArgumentException($"unknown modifier \"{parts[i]}\"");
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
            _ when ModifierKey(name) is not 0 and int modifier => modifier,
            _ => throw new ArgumentException($"unknown key \"{name}\"; {KeyNames}"),
        };
        return (key, mods);
    }

    // The left one of a modifier's two keys; 0 for a word that names none.
    private static int ModifierKey(string name) => name switch
    {
        "ctrl" or "control" => Keys.LeftCtrl,
        "shift" => Keys.LeftShift,
        "alt" => Keys.LeftAlt,
        "meta" or "super" or "cmd" => Keys.LeftMeta,
        _ => 0,
    };

    /// <summary>
    /// Splits on spaces like a shell: double quotes group anywhere in a word (<c>value="a b"</c> is one token,
    /// <c>value=a b</c>), with \" and \\ escapes inside them. A word that opens with a quote ends with it, and a text
    /// to type in quotes is the whole of it: what follows is an error, rather than typed with it.
    /// A live script's type has settings after its text: <paramref name="textIsLast"/> false.
    /// </summary>
    internal static List<string> Tokenize(string line, bool textIsLast = true)
    {
        var tokens = new List<string>();
        var token = new StringBuilder();
        int at = 0;
        int quotedText = -1; // where a type or typeinto's text in quotes ends in tokens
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
            bool opensQuoted = line[at] == '"';
            int start = at;
            for (; at < line.Length && (quoted || !char.IsWhiteSpace(line[at])); at++)
            {
                char character = line[at];
                if (character == '"')
                {
                    quoted = !quoted;
                    bool ends = at + 1 == line.Length || char.IsWhiteSpace(line[at + 1]);
                    if (opensQuoted && !quoted && !ends)
                    {
                        throw AfterQuote(line[start..(at + 1)], line[(at + 1)..]);
                    }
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

            string word = token.ToString();
            bool timed = tokens.Count > 0 && tokens[0] == "type" && IsSetting(word, "over");
            if (quotedText >= 0 && word != "nosettle" && !timed && PickOf(word) == 0)
            {
                throw AfterQuote($"\"{tokens[quotedText]}\"", line[start..]);
            }

            tokens.Add(word);
            if (textIsLast && opensQuoted && tokens.Count - 1 == TextAt(tokens))
            {
                quotedText = tokens.Count - 1;
            }
        }

        return tokens;
    }

    // Which word of a type or typeinto starts the text to type, or -1: typeinto "Name" #2 "text" has a pick first.
    private static int TextAt(List<string> words)
    {
        if (words[0] == "type")
        {
            return 1;
        }

        if (words[0] != "typeinto")
        {
            return -1;
        }

        return words.Count > 2 && PickOf(words[2]) > 0 ? 3 : 2;
    }

    private static FormatException AfterQuote(string quoted, string left) => new(
        $"\"{left.Trim()}\" follows {quoted}, whose quote has closed: put it inside the quotes (\\\" for a quote), or "
            + "on a line of its own if it's another command (; separates commands in -c and --live only)");
}
