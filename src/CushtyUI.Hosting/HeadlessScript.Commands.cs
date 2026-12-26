using System.Globalization;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Hosting;

// The script's commands: a line of Execute's switch each, and a method where one takes more than a few.
public static partial class HeadlessScript
{
    private static void ExecuteCommand(HeadlessHost root, List<string> words, TextWriter output)
    {
        HeadlessHost host = root.Active; // commands go to the window a user would be looking at
        string command = words[0].ToLowerInvariant();
        switch (command)
        {
            case "windows":
                ListWindows(root, host, output);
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
                AnswerDialog(root, words, output);
                break;
            case "help":
                WriteHelp(words, output);
                break;
            case "dragout":
                EndDragOut(root, host, words, output);
                break;
            case "urls":
                foreach (string url in root.OpenedUrls)
                {
                    output.WriteLine(url);
                }

                break;
            case "dump":
                Dump(host, words, output);
                break;
            case "find":
                Find(host, words, output);
                break;
            case "actions":
                Actions(host, words, output);
                break;
            case "tree":
                Tree(host, words, output);
                break;
            case "check":
                Check(host, words, output);
                break;
            case "sweep":
                Sweep(root, words, output);
                break;
            case "diff":
                Diff(host, words, output);
                break;
            case "alloc":
                Alloc(root, words, output);
                break;
            case "names":
                Names(host);
                break;
            case "stats":
                output.WriteLine(
                    $"frames {host.FramesRendered}, clock {host.Now:0.###} s, renderer {host.RendererDescription}, "
                        + Drawn(host));
                break;
            case "gpu":
                TimeGpu(host, words, output);
                break;
            case "settle":
                Settle(host, words, output);
                break;
            case "advance":
                host.Advance(Num(words[Arg(words, 1)]));
                break;
            case "size":
                Resize(root, host, words, output);
                break;
            case "theme":
                SetTheme(root, host, words);
                break;
            case "lang":
                SetLanguage(root, words, output);
                break;
            case "textscale":
                SetTextScale(root, host, words);
                break;
            case "scale":
                SetScale(root, host, words);
                break;
            case "motion":
                SetMotion(root, host, words);
                break;
            case "remote":
                SetRemote(host, words);
                break;
            case "restart":
                throw new InvalidOperationException(
                    "restart is for a session --ask keeps: run a script again to start its app again");
            case "click":
                Click(host, words);
                break;
            case "middleclick":
                MiddleClick(host, words);
                break;
            case "film":
                Film(host, words, output);
                break;
            case "record":
                Record(root, host, words, output);
                break;
            case "zoom":
                Zoom(root, words);
                break;
            case "menu":
                ContextClick(host, words);
                break;
            case "drag":
                Drag(host, words);
                break;
            case "release":
                host.PointerUp(host.Pointer.X, host.Pointer.Y);
                host.Settle();
                break;
            case "dragfile":
                DragFile(host, words);
                break;
            case "dropfile" or "droptext":
                DropOnto(host, words);
                break;
            case "leavedrag":
                if (host.ExternalDragHeld)
                {
                    host.LeaveExternalDrag();
                }

                host.Settle();
                break;
            case "hover":
                Hover(host, words, output);
                break;
            case "move":
                MovePointer(host, words);
                break;
            case "focus":
                host.Focus(words[Arg(words, 1)], LastRoleAt(words, 2));
                host.Settle();
                break;
            case "key":
                PressKey(host, words);
                break;
            case "type":
                TypeText(host, words);
                break;
            case "typeinto":
                host.TypeInto(words[Arg(words, 1)], RestOf(words, Arg(words, 2)));
                host.Settle();
                break;
            case "scroll":
                Scroll(host, words);
                break;
            case "clipboard":
                UseClipboard(host.TextInput, words, output);
                break;
            case "wait":
                Wait(host, words, output);
                break;
            case "expect":
                Expect(host, words);
                break;
            case "capture" or "shot":
                Shoot(host, words, output);
                break;
            default:
                throw new ArgumentException($"unknown command \"{words[0]}\" (try help)");
        }
    }

    // Every window, one a line, the one commands go to marked.
    private static void ListWindows(HeadlessHost root, HeadlessHost host, TextWriter output)
    {
        foreach (HeadlessHost window in root.Windows)
        {
            string active = window == host ? " active" : "";
            string modal = window.Window.Options.Modal ? " modal" : "";
            string blocked = window.Ui.Blocked ? " blocked" : "";
            string size = $"{window.Ui.Width:0.#}x{window.Ui.Height:0.#}";
            output.WriteLine($"window \"{window.Title}\"{active}{modal}{blocked} [{size}]");
        }
    }

    // The file dialogs waiting for an answer, or the answer of the first.
    private static void AnswerDialog(HeadlessHost root, List<string> words, TextWriter output)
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

                string location = dialog.Location != null ? $" location=\"{dialog.Location}\"" : "";
                string name = dialog.FileName != null ? $" name=\"{dialog.FileName}\"" : "";
                output.WriteLine($"{kind} dialog{title}{many}{location}{name}" + filters);
            }

            if (dialogs.Count == 0)
            {
                output.WriteLine("no file dialog open");
            }

            return;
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
    }

    // What the app last began dragging out of its window, and its end if one is given.
    private static void EndDragOut(HeadlessHost root, HeadlessHost host, List<string> words, TextWriter output)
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
    }

    private static void Dump(HeadlessHost host, List<string> words, TextWriter output)
    {
        int longest = Full(words) ? int.MaxValue : Semantics.LineLength;
        bool all = false, focus = false;
        foreach (string word in words.GetRange(1, words.Count - 1))
        {
            switch (word)
            {
                case "all":
                    all = true;
                    break;
                case "focus":
                    focus = true;
                    break;
                default:
                    throw new ArgumentException(
                        $"dump takes all, focus and full, not \"{word}\": dump [all] [focus] [full]; "
                            + "find \"name\" or tree \"name\" for one element");
            }
        }

        IReadOnlyList<SemanticNode> nodes = host.Semantics();
        if (focus)
        {
            nodes = FocusedSubtree(host, nodes);
        }

        output.Write(all ? Semantics.Dump(nodes, longest) : Semantics.DumpFolded(nodes, longest));
    }

    // The focused element and everything below it, in the tree's order.
    private static List<SemanticNode> FocusedSubtree(HeadlessHost host, IReadOnlyList<SemanticNode> nodes)
    {
        int focused = host.Focused?.VisualId
            ?? throw new InvalidOperationException("Nothing has focus: click or focus an element first.");
        var subtree = new List<SemanticNode>();
        int depth = -1;
        foreach (SemanticNode node in nodes)
        {
            if (depth < 0 && node.VisualId == focused)
            {
                depth = node.Depth;
            }
            else if (depth >= 0 && node.Depth <= depth)
            {
                break;
            }

            if (depth >= 0)
            {
                subtree.Add(node);
            }
        }

        return subtree;
    }

    // An element, with the line that made it.
    private static void Find(HeadlessHost host, List<string> words, TextWriter output)
    {
        int longest = Full(words) ? int.MaxValue : Semantics.LineLength;
        SemanticNode node = host.Find(words[Arg(words, 1)], LastRoleAt(words, 2));
        output.Write(node.ToString(longest));
        if (ElementInspection.SourceOf(host.Elements, node.VisualId - 1, out ElementInfo at) is { } where)
        {
            string inside = at.Id != node.VisualId - 1
                ? $", inside {ElementInspection.Describe(in at)}"
                : "";
            output.WriteLine($"  at {where}{inside}");
        }
    }

    private static void Actions(HeadlessHost host, List<string> words, TextWriter output)
    {
        int longest = Full(words) ? int.MaxValue : Semantics.LineLength;
        SemanticNode node = host.Find(words[Arg(words, 1)], LastRoleAt(words, 2));
        output.Write(node.ToString(longest));
        WriteActions(host.Elements, node.VisualId - 1, output);
    }

    // The elements below a name or a line of the app, or the whole page.
    private static void Tree(HeadlessHost host, List<string> words, TextWriter output)
    {
        int? depth = null;
        bool parts = false;
        var rest = new List<string>();
        foreach (string word in words.GetRange(1, words.Count - 1))
        {
            if (word.StartsWith("depth=", StringComparison.Ordinal))
            {
                depth = word == "depth=all" ? int.MaxValue : Int(word.AsSpan(6));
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
            WriteTree(host, 0, depth, parts, output);
            return;
        }
        // What a line of the app made: :88 or Billing.cs:88, the outermost elements from it.
        if (ByLine(host, rest[0]) is { } made)
        {
            WriteMade(host, made, rest[0], depth, parts, output);
        }
        else
        {
            WriteNamed(host, rest, depth, parts, output);
        }
    }

    // About two screens: a page's tree past this is an outline, as deep as fits, and the parts of it are asked for.
    private const int LongestTree = 6000;

    private static void WriteTree(HeadlessHost host, int element, int? depth, bool parts, TextWriter output)
    {
        string whole = host.ElementDump(element, depth ?? int.MaxValue, parts);
        if (depth != null || whole.Length <= LongestTree)
        {
            output.Write(whole);
            return;
        }

        int shown = 1;
        string outline = host.ElementDump(element, shown, parts);
        while (host.ElementDump(element, shown + 1, parts) is { Length: <= LongestTree } deeper)
        {
            outline = deeper;
            shown++;
        }

        output.Write(outline);
        output.WriteLine(
            $"-- an outline, to depth={shown}: tree \"name\" or tree :88 (a line above) shows a part, depth=all the "
                + $"whole ({whole.Length / 1000} KB)");
    }

    private static void WriteMade(
        HeadlessHost host, List<int> made, string line, int? depth, bool parts, TextWriter output)
    {
        if (made.Count == 0)
        {
            throw new InvalidOperationException(
                $"Nothing on the page was made at {line}; `tree` shows each element's line.");
        }

        for (int i = 0; i < made.Count && i < 3; i++)
        {
            if (made.Count > 1)
            {
                output.WriteLine($"-- {i + 1} of {made.Count}");
            }

            WriteTree(host, made[i], depth, parts, output);
        }

        if (made.Count > 3)
        {
            output.WriteLine($"-- {made.Count - 3} more from {line}");
        }
    }

    // Every element so named, one tree after another: a name the page uses twice shows both.
    private static void WriteNamed(HeadlessHost host, List<string> rest, int? depth, bool parts, TextWriter output)
    {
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

            WriteTree(host, all[i].VisualId - 1, depth, parts, output);
        }
    }

    // The page's problems: the kinds named, or all but those with a - before them.
    private static void Check(HeadlessHost host, List<string> words, TextWriter output)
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

        KnowCodes("check", only, skip);
        List<string> lines = Report(host, only, skip);
        if (only.Contains(UntranslatedCode))
        {
            if (!AppLanguage.IsPseudo(AppLanguage.Shown))
            {
                throw new ArgumentException(
                    "check untranslated looks for words with no pseudo language's brackets: lang pseudo first"
                    + (AppLanguage.HasPseudo
                        ? ""
                        : " (in a debug build, or one built with -p:CushtyPseudoLanguages=true)"));
            }

            lines.AddRange(Untranslated(host).ConvertAll(problem => problem.Line + Alike(problem.Alike)));
        }

        if (lines.Count > 0)
        {
            throw new ProblemsFound($"{lines.Count} problem(s):\n" + string.Join('\n', lines));
        }

        output.WriteLine("no problems");
    }

    // Runs a command and says what the app allocated in the frames it ran.
    private static void Alloc(HeadlessHost root, List<string> words, TextWriter output)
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
    }

    // Fails with the controls a screen reader would have no name for.
    private static void Names(HeadlessHost host)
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
    }

    // What the GPU takes for a frame, over some drawn again.
    private static void TimeGpu(HeadlessHost host, List<string> words, TextWriter output)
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

        string drawn = Drawn(host);
        output.WriteLine(times.Count == 0
            ? $"no GPU times: this renderer doesn't measure them; {drawn}"
            : $"gpu {times.Compute()} us over {frames} redrawn frame(s), {drawn}");
    }

    private static string Drawn(HeadlessHost host) =>
        $"layers {host.LastLayers}, passes {host.LastRenderPasses}, glass blurs {host.LastBackdropBlurs}";

    private static void Settle(HeadlessHost host, List<string> words, TextWriter output)
    {
        double took = host.Settle(words.Count > 1 ? Num(words[1]) : 10);
        output.WriteLine(host.WaitedForWork > 0
            ? $"settled after {took:0.###} s, and {host.WaitedForWork:0.###} s for the app's work"
            : $"settled after {took:0.###} s");
    }

    private static void Resize(HeadlessHost root, HeadlessHost host, List<string> words, TextWriter output)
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
    }

    private static void SetTheme(HeadlessHost root, HeadlessHost host, List<string> words)
    {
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
    }

    // The app's language, as a page's command sets it: every window renders again in it. Alone, what it is and ships.
    private static void SetLanguage(HeadlessHost root, List<string> words, TextWriter output)
    {
        if (words.Count < 2)
        {
            IEnumerable<string> shipped = AppLanguage.Shipped.Select(language => $"{language.Tag} ({language.Name})");
            string list = string.Join(", ", shipped);
            output.WriteLine($"lang={AppLanguage.Current}; ships {(list.Length > 0 ? list : "no Strings folder")}");
            return;
        }

        if (words[1] == "report")
        {
            WriteTranslatorReport(output);
            return;
        }

        if (words[1] == "reset")
        {
            AppLanguage.Set(root.StartLanguage);
        }
        else
        {
            RequireLanguage(words[1]);
            AppLanguage.Set(words[1]);
        }

        root.Settle();
    }

    // A language the app doesn't ship would show its source language and say nothing.
    private static void RequireLanguage(string tag)
    {
        IReadOnlyList<LanguageInfo> shipped = AppLanguage.Shipped;
        if (AppLanguage.IsPseudo(tag))
        {
            // An app with no words from keys still turns round in pseudo-rtl.
            bool turnsRound = shipped.Count == 0 && AppLanguage.WritesRightToLeft(tag);
            if (AppLanguage.HasPseudo || turnsRound)
            {
                return;
            }

            throw new ArgumentException(
                $"this build has no {tag}: the pseudo languages are in a debug build of an app with a Strings "
                    + "folder, or one built with -p:CushtyPseudoLanguages=true");
        }

        string language = LanguageOf(tag);
        if (shipped.Any(each => LanguageOf(each.Tag).Equals(language, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        string ships = shipped.Count > 0
            ? $"it ships {string.Join(", ", shipped.Select(each => each.Tag))}"
            : "it has no Strings folder";
        string instead = AppLanguage.WritesRightToLeft(tag)
            ? "; pseudo-rtl shows its pages right to left"
            : "; lang reset goes back to the one it started in";
        throw new ArgumentException($"the app isn't in \"{tag}\": {ships}{instead}");
    }

    // A tag's language without its region: pt of pt-BR.
    private static string LanguageOf(string tag) => tag.Split('-', '_')[0];

    // For a translator: each language the app ships, how many of the source's keys it has, and the ones it lacks,
    // shown in the source language until translated.
    // Written a piece at a time, as it is little used: a report in a few lines of code, not in an exe's size.
    private static void WriteTranslatorReport(TextWriter output)
    {
        bool any = false;
        foreach (StringBook book in AppLanguage.AllBooks)
        {
            if (book.IsFramework)
            {
                continue;
            }

            any = true;
            ReadOnlySpan<LanguageInfo> languages = book.Languages;
            if (book.Lacking is not { } lacking)
            {
                output.WriteLine("a debug build lists the keys each language lacks (or see the build's CUSHTY019)");
                continue;
            }

            for (int language = 0; language < languages.Length && language < lacking.Length; language++)
            {
                output.Write(languages[language].Tag);
                output.Write(" (");
                output.Write(languages[language].Name);
                output.Write(language == 0 ? "), the source: " : "): ");
                output.Write(book.KeyCount - lacking[language].Length);
                output.Write(" of ");
                output.Write(book.KeyCount);
                output.Write(" keys");
                for (int key = 0; key < lacking[language].Length; key++)
                {
                    output.Write(key == 0 ? ", lacks " : ", ");
                    output.Write(lacking[language][key]);
                }

                output.WriteLine(language > 0 && lacking[language].Length == 0 ? ", all translated" : "");
            }
        }

        if (!any)
        {
            output.WriteLine("no Strings folder: the app's words are as written");
        }
    }

    private static void SetTextScale(HeadlessHost root, HeadlessHost host, List<string> words)
    {
        string given = words[Arg(words, 1)];
        if (!float.TryParse(given, System.Globalization.CultureInfo.InvariantCulture, out float scale)
            || scale is < 0.5f or > 3f)
        {
            throw new ArgumentException($"textscale is a multiple from 0.5 to 3, not \"{given}\"");
        }

        host.SetSystemPreferences(host.Ui.SystemReducedMotion, scale);
        root.Settle();
    }

    // The window's device scale, as on a screen with another: it renders again at it, its logical size kept.
    private static void SetScale(HeadlessHost root, HeadlessHost host, List<string> words)
    {
        string given = words[Arg(words, 1)];
        if (!float.TryParse(given, System.Globalization.CultureInfo.InvariantCulture, out float scale)
            || scale is < 0.5f or > 4f)
        {
            throw new ArgumentException($"scale is physical px per logical px, from 0.5 to 4, not \"{given}\"");
        }

        host.SetScale(scale);
        root.Settle();
    }

    private static void SetMotion(HeadlessHost root, HeadlessHost host, List<string> words)
    {
        bool reduced = words[Arg(words, 1)].ToLowerInvariant() switch
        {
            "reduced" => true,
            "full" => false,
            _ => throw new ArgumentException($"motion is reduced or full, not \"{words[1]}\""),
        };
        host.SetSystemPreferences(reduced, host.Ui.TextScale);
        root.Settle();
    }

    // remote on|off: the window used with a TV's remote, its arrows moving the focus by direction.
    private static void SetRemote(HeadlessHost host, List<string> words)
    {
        host.WindowControls.Remote = words[Arg(words, 1)].ToLowerInvariant() switch
        {
            "on" => true,
            "off" => false,
            _ => throw new ArgumentException($"remote is on or off, not \"{words[1]}\""),
        };
        host.Settle();
    }

    // click "name" [role] or x y, with modifiers, double, clicks n and nosettle after it.
    private static void Click(HeadlessHost host, List<string> words)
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
        if (StartsAtPoint(words))
        {
            NothingFrom(words, 3);
            host.Click(Num(words[1]), Num(words[2]), held, clicks);
            if (twice)
            {
                host.Click(Num(words[1]), Num(words[2]), held, clicks: 2);
            }
        }
        else if (twice)
        {
            host.DoubleClick(words[Arg(words, 1)], LastRoleAt(words, 2), held);
        }
        else
        {
            host.Click(words[Arg(words, 1)], LastRoleAt(words, 2), held);
        }

        if (settle)
        {
            host.Settle();
        }
    }

    // menu "name" [role], or menu x y: a right click.
    private static void ContextClick(HeadlessHost host, List<string> words)
    {
        if (StartsAtPoint(words))
        {
            NothingFrom(words, 3);
            host.ContextClick(Num(words[1]), Num(words[2]));
            host.Settle();
        }
        else
        {
            host.ContextClick(words[Arg(words, 1)], LastRoleAt(words, 2));
        }
    }

    // middleclick "name" [role], or middleclick x y.
    private static void MiddleClick(HeadlessHost host, List<string> words)
    {
        if (StartsAtPoint(words))
        {
            NothingFrom(words, 3);
            host.MiddleClick(Num(words[1]), Num(words[2]));
            host.Settle();
        }
        else
        {
            host.MiddleClick(words[Arg(words, 1)], LastRoleAt(words, 2));
        }
    }

    // A point in place of a name: move 420 310.
    private static bool StartsAtPoint(List<string> words) =>
        words.Count >= 3 && IsNumber(words[1]) && IsNumber(words[2]);

    // drag "from" "onto", or x y x y, with the keys held, hold and nosettle after it.
    private static void Drag(HeadlessHost host, List<string> words)
    {
        bool settle = !TakeNoSettle(words, 2);

        bool hold = words[^1] == "hold";
        if (hold)
        {
            words.RemoveAt(words.Count - 1);
        }

        KeyModifiers held = TakeModifiers(words);
        bool points = words.Count >= 5
            && IsNumber(words[1])
            && IsNumber(words[2])
            && IsNumber(words[3])
            && IsNumber(words[4]);
        if (points)
        {
            host.DragTo(Num(words[1]), Num(words[2]), Num(words[3]), Num(words[4]), release: !hold, modifiers: held);
            if (settle)
            {
                host.Settle(untilAutoScroll: hold);
            }
        }
        else
        {
            int at = 1;
            SemanticNode from = Dragged(host, words, ref at, last: false);
            SemanticNode onto = Dragged(host, words, ref at, last: true);
            host.Drag(from, onto, release: !hold, held);
            if (settle)
            {
                host.Settle(untilAutoScroll: hold);
            }
        }
    }

    // One end of a drag, from the word at on: "name" [role] [#n]. The first name's role is one only with another name
    // after it: drag "Row" "button" drags onto what's called button.
    private static SemanticNode Dragged(HeadlessHost host, List<string> words, ref int at, bool last)
    {
        string name = words[Arg(words, at++)];
        Role role = RoleAt(words, at);
        if (role != Role.None && !last && !words.Skip(at + 1).Any(word => PickOf(word) == 0))
        {
            role = Role.None;
        }

        if (role != Role.None)
        {
            at++;
        }

        int pick = at < words.Count ? PickOf(words[at]) : 0;
        if (pick > 0)
        {
            at++;
        }

        if (last && at < words.Count)
        {
            throw new ArgumentException(
                $"drag \"from\" [role] [#n] \"to\" [role] [#n]: \"{words[at]}\" is more than it takes");
        }

        host.Pick = pick;
        try
        {
            return host.Find(name, role);
        }
        finally
        {
            host.Pick = 0;
        }
    }

    // A file from another app held over an element or a point.
    private static void DragFile(HeadlessHost host, List<string> words)
    {
        if (words.Count >= 3 && IsNumber(words[1]) && IsNumber(words[2]))
        {
            host.DragExternalTo(Num(words[1]), Num(words[2]));
        }
        else
        {
            DragExternalOnto(host, words[Arg(words, 1)], LastRoleAt(words, 2));
        }

        host.Settle();
    }

    // dropfile and droptext: what another app drags, let go on an element.
    private static void DropOnto(HeadlessHost host, List<string> words)
    {
        bool settle = !TakeNoSettle(words, 3);
        // A role after the name, as other commands take, unless it's a file of that name to drop.
        Role role = RoleAt(words, 2);
        bool hasRole = role != Role.None && !File.Exists(words[2]) && !Directory.Exists(words[2]);
        int first = hasRole ? 3 : 2;
        DragExternalOnto(host, words[Arg(words, 1)], hasRole ? role : Role.None);
        if (words[0].Equals("droptext", StringComparison.OrdinalIgnoreCase))
        {
            host.DropHeldText(words[Arg(words, first)]);
        }
        else
        {
            int count = Math.Max(1, words.Count - first);
            List<string> paths = words.GetRange(Arg(words, first), count).ConvertAll(Path.GetFullPath);
            host.DropHeldFiles([.. paths]);
        }

        if (settle)
        {
            host.Settle();
        }
    }

    private static void Hover(HeadlessHost host, List<string> words, TextWriter output)
    {
        MovePointer(host, words);
        output.WriteLine($"cursor {host.TextInput.Cursor}");
    }

    private static void PressKey(HeadlessHost host, List<string> words)
    {
        bool settle = !TakeNoSettle(words, 2);
        (int key, KeyModifiers mods) = ParseKey(words[Arg(words, 1)]);
        string part = words.Count > 2 ? words[2] : "";
        switch (part)
        {
            case "":
                host.Key(key, mods);
                break;
            case "hold":
                host.KeyDown(key, mods);
                break;
            case "release":
                host.KeyUp(key, mods);
                break;
            default:
                throw new ArgumentException($"key {words[1]} takes hold, release or nosettle after it, not \"{part}\"");
        }

        if (settle)
        {
            host.Settle();
        }
    }

    private static void TypeText(HeadlessHost host, List<string> words)
    {
        if (host.Focused is null)
        {
            throw new InvalidOperationException(NothingFocused(host));
        }

        bool settle = !TakeNoSettle(words, 2);
        double? over = words.Count > 2 && IsSetting(words[^1], "over") ? TakeSetting(words, "over") : null;
        string text = RestOf(words, Arg(words, 1)); // type Why does it flake? types all of it
        if (over is null)
        {
            host.Type(text);
        }
        else
        {
            host.Hand.Type(text, over);
        }

        if (settle)
        {
            host.Settle();
        }
    }

    // scroll "name" [role] <down> [across] [keys], the role as click and find take it, or scroll x y <down> ...
    private static void Scroll(HeadlessHost host, List<string> words)
    {
        KeyModifiers held = TakeModifiers(words);
        float x, y;
        int amountAt;
        if (words.Count >= 4 && StartsAtPoint(words) && IsScroll(words[3]))
        {
            (x, y) = (Num(words[1]), Num(words[2]));
            amountAt = 3;
        }
        else
        {
            Role role = RoleAt(words, 2);
            RectF bounds = host.Find(words[Arg(words, 1)], role).Bounds;
            (x, y) = (bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
            amountAt = role == Role.None ? 2 : 3;
        }

        string amount = words[Arg(words, amountAt)];
        // top and bottom: a wheel further than any content goes, which stops at the end.
        float down = amount switch
        {
            "top" => -WheelPastAnyEnd,
            "bottom" => WheelPastAnyEnd,
            _ => Num(amount),
        };
        float across = words.Count > amountAt + 1 ? Num(words[amountAt + 1]) : 0;
        host.Wheel(x, y, across, down, held);
        host.Settle();

        static bool IsScroll(string word) => word is "top" or "bottom" || IsNumber(word);
    }

    // What the clipboard holds, or what a copy in another app would leave on it.
    private static void UseClipboard(HeadlessTextInput clipboard, List<string> words, TextWriter output)
    {
        if (words.Count == 1)
        {
            output.WriteLine($"text {Quoted(clipboard.Clipboard)}");
            foreach (string path in clipboard.ClipboardFiles)
            {
                output.WriteLine($"file {Quoted(path)}");
            }

            if (clipboard.ClipboardImage is { } image)
            {
                output.WriteLine($"image, {image.Length} bytes");
            }

            return;
        }

        string kind = words[1];
        string first = words[Arg(words, 2)];
        clipboard.SetClipboardText(kind == "text" ? RestOf(words, 2) : "");
        switch (kind)
        {
            case "text":
                break;
            case "files":
                clipboard.ClipboardFiles = words.GetRange(2, words.Count - 2).ConvertAll(Path.GetFullPath);
                break;
            case "image":
                clipboard.ClipboardImage = File.ReadAllBytes(first);
                break;
            default:
                throw new ArgumentException($"clipboard takes text, files or image, not \"{kind}\".");
        }

        static string Quoted(string text) => $"\"{text}\"";
    }

    // A picture of the window, or of one element scrolled into view.
    private static void Shoot(HeadlessHost host, List<string> words, TextWriter output)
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
            host.ScrollIntoView(host.Find(words[2], OnlyRoleAt(words, 3)), pad);
        }

        RgbaImage image = host.Capture();
        if (words.Count > 2)
        {
            image = Crop(image, host.Find(words[2], OnlyRoleAt(words, 3)).Bounds, pad, host.Ui.Scale);
        }

        Png.Save(image, path);
        output.WriteLine($"saved {image.Width}x{image.Height} to {path}");
    }
}
