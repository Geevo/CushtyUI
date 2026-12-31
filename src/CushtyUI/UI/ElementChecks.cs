using System.Text;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// Something wrong on a page that a person would see or hit, found by <see cref="ElementChecks.Run"/>: what it is
/// (<see cref="Code"/>), the element, what's wrong, how to fix it and the app's line that described the element (or,
/// for a control's inner part, the control).
/// </summary>
public sealed record ElementProblem(
    string Code,
    int Id,
    string Element,
    string Message,
    string Fix,
    string? SourceFile,
    int SourceLine,
    string? SourceMember)
{
    /// <summary>"Pages/Chat.cs:612", or "(no source line)".</summary>
    public string Where =>
        SourceFile != null ? $"{ElementInspection.ShortPath(SourceFile)}:{SourceLine}" : "(no source line)";

    /// <summary>One line, the way a compiler reports: where, code, element, what's wrong, the fix.</summary>
    public override string ToString()
    {
        string inMember = SourceMember is { Length: > 0 } member ? $" (in {member})" : "";
        return $"{Where}: {Code}: {Element}{inMember} {Message} Fix: {Fix}";
    }
}

/// <summary>
/// Looks over a window's laid-out elements for what a person would trip on and says where in the app's code each
/// was described: controls a screen reader can't name, text that doesn't fit its box, content cut off by a clipping
/// box or running off the window, targets too small to hit and text too faint to read. For tools and agents that
/// build pages without looking at them; run it once the page has settled.
/// </summary>
internal static partial class ElementChecks
{
    /// <summary>Every problem code with what it means, for help texts.</summary>
    public const string Codes = """
          unnamed      a control with no name a screen reader could say
          text-fit     text wider or taller than its box, drawn over what's next to it
          cut-off      content cut off by a box that clips and doesn't scroll
          off-window   content past the window's edge with nothing to scroll it into view
          small-target a control under 24 x 24 px with others close by, hard to hit
          squeezed     text pressed into a box a letter or two wide, ending in … or a word a line
          split-word   a word cut in two at the end of a line, in a box too narrow for it
          hidden-text  text with a control drawn over some of it
          contrast     text too faint against what's behind it (under 4.5:1, or 3:1 from 24 px)
          no-id        three or more siblings from one line (a loop) with no Id(): state and motion follow places
          same-id      two siblings with one id: the later loses its state and motion as their order changes
          lone-item    a wrapping row whose last line holds one item under fuller lines
          cell-fill    a grid cell's child with a fixed Width() narrower than its neighbours, not filling its cell
          no-padding   text touching the edge of the card or panel it sits on
          spills       content running past the card or panel it sits on, which doesn't clip it, or into a row's padding
          columns      a table's header whose cells don't line up with the rows under it
          shortcut     two controls with one chord where the later is reached only from itself
          covered      a control under a box that draws nothing and takes nothing, which takes its clicks
          not-a-number a size, place or opacity worked out as NaN, which draws nothing
          two-content  a second Content() (main landmark) in one window: a window shows one, and is named after it
          lacks-child  a control that lays out several children without one of them: a Drawer with no page in it
          untranslated (by check when named, in lang pseudo, and by sweep) words shown or named that came from no key
        """;

    /// <summary>Whether <paramref name="code"/> is one of the problem codes in <see cref="Codes"/>.</summary>
    public static bool IsCode(string code)
    {
        foreach (ReadOnlySpan<char> line in Codes.AsSpan().EnumerateLines())
        {
            ReadOnlySpan<char> named = line.TrimStart();
            int end = named.IndexOf(' ');
            if (end > 0 && named[..end].SequenceEqual(code))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The smallest a control may be on either side, as WCAG 2.2's target size (minimum) asks.</summary>
    public const float MinTarget = 24;

    /// <summary>
    /// Checks the window's tree. <paramref name="semantics"/>, when given, adds controls with no name, and
    /// <paramref name="hitTest"/> (the visual id the pointer finds at a point, as presented) controls something
    /// invisible takes the clicks of. <paramref name="textScale"/> is how much larger the system asks for text.
    /// </summary>
    public static List<ElementProblem> Run(
        IElementInspector tree,
        IReadOnlyList<SemanticNode>? semantics,
        Func<float, float, int>? hitTest = null,
        float textScale = 1)
    {
        var problems = new List<ElementProblem>();
        int root = tree.InspectRoot;
        if (root < 0 || !tree.TryInspect(root, out ElementInfo rootInfo))
        {
            return problems;
        }

        if (semantics != null)
        {
            foreach (SemanticNode node in Semantics.FindUnnamed(semantics))
            {
                if (tree.TryInspect(node.VisualId - 1, out ElementInfo info))
                {
                    string fix = node.Role == Role.TrayIcon
                        ? "give it the app's name, TrayIcon(icon, \"Notes\"): the pointer over it shows that too."
                        : "give it text, .Label(\"...\") or .LabelledBy(key) of the text that names it.";
                    problems.Add(Problem(tree, info, "unnamed", "has no name a screen reader could say.", fix));
                }
            }
        }

        if (semantics != null)
        {
            SecondContent(tree, semantics, problems);
        }

        var walk = new Walk(tree, problems, rootInfo.Bounds, textScale);
        walk.Visit(rootInfo.Id, rootInfo.Bounds, tree.InspectBackground);
        walk.SmallTargets();
        walk.HiddenText();
        if (hitTest != null)
        {
            walk.Covered(hitTest);
        }

        ShortcutClashes(tree, root, problems);
        SharedIds(tree, problems);
        return problems;
    }

    /// <summary>
    /// In a pseudo language, the words on screen and the names a screen reader says that came from no key of the
    /// app's (a key's are bracketed, <c>⟦Sàvé··⟧</c>): what is shown in English whatever the language. Words marked
    /// <c>Untranslated()</c> (the person's own, a brand's) and what is in them pass, as do those of a date or a time a
    /// hole writes (<c>Text($"{day:dddd d MMMM}")</c>), which the region gives.
    /// </summary>
    public static List<ElementProblem> Untranslated(IElementInspector tree)
    {
        var problems = new List<ElementProblem>();
        if (tree.InspectRoot >= 0)
        {
            UntranslatedIn(tree, tree.InspectRoot, problems);
        }

        return problems;
    }

    private static void UntranslatedIn(IElementInspector tree, int id, List<ElementProblem> problems)
    {
        if (!tree.TryInspect(id, out ElementInfo info) || (info.Flags & ElementFlags.Untranslated) != 0)
        {
            return;
        }

        if (Unbracketed(info.Text) && info.Role != Role.TextField)
        {
            problems.Add(Problem(tree, info, "untranslated", $"shows \"{Short(info.Text!)}\", which came from no key.",
                "add it to Strings/en.txt and pass Strings.Key, or mark the person's own words .Untranslated()."));
        }
        else if (Unbracketed(info.Label) && info.Label != info.Text)
        {
            problems.Add(Problem(tree, info, "untranslated",
                $"is named \"{Short(info.Label!)}\" for a screen reader, which came from no key.",
                "give label: or .Label(...) a key of Strings, or mark it .Untranslated()."));
        }

        for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
        {
            UntranslatedIn(tree, child, problems);
        }
    }

    // Words with a letter in them and no pseudo language's brackets: shown as written.
    private static bool Unbracketed(string? words) =>
        HasLetters(words) && !words!.Contains('⟦') && HasLetters(AppLanguage.WithoutDates(words));

    private static bool HasLetters(string? words) => words.AsSpan().ContainsAnyInRange('A', 'z');

    private static string Short(string words) => words.Length > 40 ? words[..40] + "…" : words;

    // A window's content is one: a second Content() (or Role.Main) is a page placed inside another, or two views
    // each taking the window as theirs.
    private static void SecondContent(
        IElementInspector tree, IReadOnlyList<SemanticNode> semantics, List<ElementProblem> problems)
    {
        string? first = null;
        foreach (SemanticNode node in semantics)
        {
            if (node.Role != Role.Main)
            {
                continue;
            }

            if (first == null)
            {
                first = node.Name;
                continue;
            }

            if (tree.TryInspect(node.VisualId - 1, out ElementInfo info))
            {
                problems.Add(Problem(tree, info, "two-content",
                    $"is a second Content() in the window, after \"{first}\": the window shows one, named after it.",
                    "make the outer one a Column() and keep Content() for the page placed in it."));
            }
        }
    }

    private static void SharedIds(IElementInspector tree, List<ElementProblem> problems)
    {
        foreach ((int element, long key) in tree.InspectSharedIds)
        {
            if (tree.TryInspect(element, out ElementInfo info))
            {
                // Of a string id only the hash is kept.
                string id = ElementInspection.KeyText(key);
                string named = id.StartsWith('#') ? $" ({id})" : "";
                problems.Add(Problem(tree, info, "same-id",
                    $"has the id of a sibling before it{named}: what's asked for by that id is the first, and when "
                        + "their order changes this one's state (focus, hover, text, motion) goes to another.",
                    "give each sibling an id of its own."));
            }
        }
    }

    // A shortcut is looked for from the focused element (or the last one pressed) out, an ancestor at a time. Of two
    // enabled controls with one chord, the later in tree order is reached only from inside its own branch below
    // the two's nearest common ancestor; when that branch is the control itself, only from the control.
    private static void ShortcutClashes(IElementInspector tree, int root, List<ElementProblem> problems)
    {
        var bound = new List<ElementInfo>();
        CollectShortcuts(tree, root, bound);
        var ancestors = new HashSet<int>();
        for (int later = 1; later < bound.Count; later++)
        {
            ElementInfo control = bound[later];
            for (int earlier = 0; earlier < later; earlier++)
            {
                ElementInfo first = bound[earlier];
                if (first.Shortcut != control.Shortcut)
                {
                    continue;
                }

                ancestors.Clear();
                for (int node = first.Id; node >= 0 && tree.TryInspect(node, out ElementInfo up); node = up.Parent)
                {
                    ancestors.Add(node);
                }

                if (!ancestors.Contains(control.Id) && !ancestors.Contains(control.Parent))
                {
                    continue;
                }

                string where = first.SourceShort is { } file ? $" ({file}:{first.SourceLine})" : "";
                problems.Add(Problem(tree, control, "shortcut",
                    $"has the shortcut {control.Shortcut}, which {ElementInspection.Describe(in first)}{where} "
                    + "answers first from everywhere but this control.",
                    "give one a chord of its own, or put each in the pane it acts on so the search from focus finds "
                    + "it first."));
                break;
            }
        }
    }

    private static void CollectShortcuts(IElementInspector tree, int id, List<ElementInfo> bound)
    {
        if (!tree.TryInspect(id, out ElementInfo info))
        {
            return;
        }

        if (!info.Shortcut.IsNone && (info.Flags & ElementFlags.Disabled) == 0)
        {
            bound.Add(info);
        }

        for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
        {
            CollectShortcuts(tree, child, bound);
        }
    }

    private sealed partial class Walk(
        IElementInspector tree, List<ElementProblem> problems, RectF window, float textScale)
    {
        // A drawn box smaller than this is a label (a shortcut's keys, a count), not a card.
        private const float CardLeastWidth = 48, CardLeastHeight = 24;

        // Each control's whole bounds (its size) and the part that can be hit now (what's close to it).
        public readonly List<(int Id, RectF Bounds, RectF Hit)> Targets = [];

        // WCAG 2.2's target size (minimum): a control under 24 x 24 passes when a 24 px circle on its middle touches no
        // other control and no other small control's circle; its own parts and the control it is part of don't count.
        public void SmallTargets()
        {
            // With a dialog open, what's behind it takes no clicks: only the dialog's own controls are targets.
            bool modal = false;
            foreach ((int id, _, _) in Targets)
            {
                modal |= InModal(id);
            }

            if (modal)
            {
                Targets.RemoveAll(target => !InModal(target.Id));
            }

            foreach ((int id, RectF bounds, RectF hit) in Targets)
            {
                // A row half scrolled out of view is as big as it was: judge its size whole.
                if (bounds.Width >= MinTarget - 0.5f && bounds.Height >= MinTarget - 0.5f)
                {
                    continue;
                }

                int crowded = -1;
                foreach ((int otherId, RectF whole, RectF otherHit) in Targets)
                {
                    // An open menu lies over the page: what's under it isn't beside what's in it.
                    if (otherId == id
                        || Inside(id, otherId)
                        || Inside(otherId, id)
                        || PopupOf(id) != PopupOf(otherId))
                    {
                        continue;
                    }

                    bool small = whole.Width < MinTarget - 0.5f || whole.Height < MinTarget - 0.5f;
                    float distance = small
                        ? Distance(hit.Center, otherHit.Center)
                        : DistanceToRect(hit.Center, otherHit);
                    if (distance < (small ? MinTarget : MinTarget / 2))
                    {
                        crowded = otherId;
                        break;
                    }
                }

                if (crowded < 0
                    || !tree.TryInspect(id, out ElementInfo element)
                    || !tree.TryInspect(crowded, out ElementInfo near))
                {
                    continue;
                }

                problems.Add(Problem(
                    tree,
                    element,
                    "small-target",
                    $"is {bounds.Width:0} x {bounds.Height:0} px, under {MinTarget:0} x {MinTarget:0}, "
                        + $"and close to {ElementInspection.Describe(in near)}.",
                    "give it Pad() or a MinWidth()/MinHeight() so it takes clicks over at least 24 x 24, "
                        + "or more space around it."));
            }
        }

        // A control whose middle the pointer finds something else at: a box over it that draws nothing and handles
        // nothing, an empty overlay or a spacer laid over it, takes its clicks and nothing shows why. The box reported
        // is the highest such one over it, the one to give HitTest(false). One drawn over it is seen, and meant.
        public void Covered(Func<float, float, int> hitTest)
        {
            var reported = new HashSet<int>();
            foreach ((int id, _, RectF hit) in Targets)
            {
                if (ShownOnHover(id))
                {
                    continue; // away while its row isn't pointed at: the click there isn't meant for it
                }

                int over = hitTest(hit.Center.X, hit.Center.Y) - 1;
                if (over < 0 || Inside(over, id) || Inside(id, over) || !tree.TryInspect(over, out ElementInfo at))
                {
                    continue; // the control, a part of it, or the box it is in
                }

                // Up to the box that holds the control too: each one on the way lies over it, and all draw nothing.
                ElementInfo cover = at;
                bool blank = Blank(in at);
                while (blank
                    && cover.Parent >= 0
                    && !Inside(id, cover.Parent)
                    && tree.TryInspect(cover.Parent, out ElementInfo up))
                {
                    blank = Blank(in up);
                    cover = up;
                }

                if (!blank || !reported.Add(cover.Id) || !tree.TryInspect(id, out ElementInfo control))
                {
                    continue;
                }

                problems.Add(Problem(
                    tree,
                    cover,
                    "covered",
                    $"lies over {ElementInspection.Describe(in control)}{At(control)} and takes its clicks, "
                        + "drawing nothing.",
                    "give it hitTest: false (HitTest(false)) so the pointer goes through it, or move it off."));
            }
        }

        private bool ShownOnHover(int id)
        {
            for (int node = id; node >= 0 && tree.TryInspect(node, out ElementInfo element); node = element.Parent)
            {
                if ((element.Flags & ElementFlags.ShowOnHover) != 0)
                {
                    return true;
                }
            }

            return false;
        }

        // Draws nothing a person could see and takes no pointer of its own: a click on it does nothing.
        private static bool Blank(in ElementInfo element)
        {
            PaintStyle paint = element.Paint;
            bool draws = paint.Fill.A > 0.01f
                || paint.Gradient != GradientKind.None
                || paint.BorderWidth > 0 && paint.BorderColor.A > 0.01f
                || paint.HasShadow
                || (element.Flags & (ElementFlags.Text | ElementFlags.Icon)) != 0
                || element.Kind is "Image" or "Plot" or "TextField";
            bool takes = (element.Flags & (ElementFlags.Clickable | ElementFlags.Scrolls | ElementFlags.Draggable
                    | ElementFlags.Virtual | ElementFlags.Popup | ElementFlags.Modal)) != 0
                || element.Tooltip != null;
            return !draws && !takes;
        }

        private bool InModal(int id)
        {
            for (int node = id; node >= 0 && tree.TryInspect(node, out ElementInfo element); node = element.Parent)
            {
                if ((element.Flags & ElementFlags.Modal) != 0)
                {
                    return true;
                }
            }

            return false;
        }

        // The popup an element is in, or -1 for one on the page.
        private int PopupOf(int id)
        {
            for (int node = id; node >= 0 && tree.TryInspect(node, out ElementInfo element); node = element.Parent)
            {
                if ((element.Flags & ElementFlags.Popup) != 0)
                {
                    return node;
                }
            }

            return -1;
        }

        private bool Inside(int id, int ancestor)
        {
            for (int node = id; node >= 0 && tree.TryInspect(node, out ElementInfo element); node = element.Parent)
            {
                if (node == ancestor)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool InDecoration(IElementInspector tree, in ElementInfo element)
        {
            if (element.Role == Role.Decoration)
            {
                return true;
            }

            for (int node = element.Parent; node >= 0 && tree.TryInspect(node, out ElementInfo up); node = up.Parent)
            {
                if (up.Role == Role.Decoration)
                {
                    return true;
                }
            }

            return false;
        }

        private static float Distance(System.Numerics.Vector2 from, System.Numerics.Vector2 to) => (from - to).Length();

        private static float DistanceToRect(System.Numerics.Vector2 point, RectF rect)
        {
            float dx = MathF.Max(MathF.Max(rect.X - point.X, 0), point.X - rect.Right);
            float dy = MathF.Max(MathF.Max(rect.Y - point.Y, 0), point.Y - rect.Bottom);
            return MathF.Sqrt((dx * dx) + (dy * dy));
        }

        // What an element is in. Background2 is what's behind at the far end of a gradient (else the same as
        // Background): text over a gradient has to read against both ends. Reported: something it's in is cut off.
        private readonly record struct Surroundings(
            int Element,
            int Clip,
            RectF ClipBounds,
            RectF Visible,
            ColorF Background,
            ColorF Background2,
            float Opacity,
            bool Reported);

        // The elements still to look at, the next one last: a list and not a call a level, as a level takes 7 KB of
        // stack and a page may have hundreds.
        private readonly List<Surroundings> _left = [];

        /// <summary>Looks at an element and everything in it, in the order they're described.</summary>
        public void Visit(int root, RectF visible, ColorF background)
        {
            _left.Add(new Surroundings(root, -1, visible, visible, background, background, 1, false));
            while (_left.Count > 0)
            {
                Surroundings next = _left[^1];
                _left.RemoveAt(_left.Count - 1);
                if (tree.TryInspect(next.Element, out ElementInfo element))
                {
                    VisitOne(element, next);
                }
            }
        }

        private void VisitOne(in ElementInfo element, in Surroundings around)
        {
            if (!IsNumber(element.Bounds))
            {
                // What's in it is placed from it: the first is the one to fix.
                problems.Add(Problem(
                    tree,
                    element,
                    "not-a-number",
                    "has a size or place that isn't a number (NaN), so it can't be laid out or seen.",
                    "give Length.Auto for no size rather than float.NaN, or keep a size worked out from 0 / 0."));
                return;
            }

            if (tree.InspectLacking(element.Id) is { } lacking)
            {
                problems.Add(Problem(tree, element, "lacks-child", $"lacks {lacking}.",
                    "describe it inside this one's using, after what's there, rather than after the using."));
            }

            float opacity = around.Opacity * element.Paint.Opacity;
            if (opacity <= 0.01f || element.Bounds.Width <= 0 || element.Bounds.Height <= 0)
            {
                if (opacity > 0.01f && element.Bounds.Width > 0)
                {
                    FindHiddenList(in element);
                }

                return; // not seen: nothing to trip on
            }

            Surroundings here = around with { Opacity = opacity };
            if ((element.Flags & ElementFlags.Popup) != 0)
            {
                // Over everything, out of its owner's clip.
                here = here with { Clip = -1, ClipBounds = window, Visible = window };
            }

            if (!here.Reported && Overflows(in element, in here))
            {
                here = here with { Reported = true };
            }

            ColorF behind = here.Background;
            here = WithFill(in element, here);
            if (element.Id != 0)
            {
                Children(element, behind, here.Background);
            }

            RememberForReading(in element, in here);
            bool disabled = (element.Flags & ElementFlags.Disabled) != 0;
            if ((element.Flags & ElementFlags.Text) != 0 && element.Text is { Length: > 0 } && !IsEditor(element.Role))
            {
                CheckTextFits(in element);
                if (!disabled && element.Paint.TextColor.A > 0)
                {
                    CheckTextContrast(in element, in here);
                }
            }

            // Left out: a hover-only icon, which sits on a hover fill, and a control's own parts (a checkbox's mark is
            // clear until checked), which the app didn't describe.
            if ((element.Flags & ElementFlags.Icon) != 0
                && !disabled
                && (element.Flags & ElementFlags.ShowOnHover) == 0
                && element.SourceFile != null)
            {
                CheckIconContrast(in element, in here);
            }

            // A target is where it can be hit: what a scroller or a clipping box hides of it can't be.
            RectF hit = Intersect(here.Visible, element.Bounds);
            if (!disabled && IsTarget(element) && hit.Width > 0 && hit.Height > 0)
            {
                Targets.Add((element.Id, element.Bounds, hit));
            }

            VisitChildrenNext(in element, in here);
        }

        // A list with rows in it that its column gave no height: the column often has none either, so what's looked at
        // is down to the first that has. One set to a height of 0 is closed on purpose, and so is what it holds.
        private void FindHiddenList(in ElementInfo element)
        {
            if ((element.Flags & (ElementFlags.Inert | ElementFlags.Popup)) != 0
                || element.Layout.Height.Kind == SizeKind.Fixed
                || element.Paint.Opacity <= 0.01f)
            {
                return;
            }

            bool scrolls = (element.Layout.Scroll & ScrollMode.Vertical) != 0;
            for (int child = tree.InspectFirstChild(element.Id); child >= 0; child = tree.InspectNextSibling(child))
            {
                if (!tree.TryInspect(child, out ElementInfo inside))
                {
                    continue;
                }

                if (inside.Bounds.Height <= 0)
                {
                    FindHiddenList(in inside);
                }
                else if (scrolls)
                {
                    problems.Add(Problem(
                        tree,
                        element,
                        "cut-off",
                        "scrolls but is 0 px high, so nothing in it shows.",
                        "give it room: Grow() in a column that has a height (each one round it growing too), or "
                            + "MaxHeight() or Shrink() to be its content's size up to a point."));
                    return;
                }
            }
        }

        // Content past the box that clips it, or past the window with nothing to scroll it there. A box that runs over
        // with nothing in it to read or use (a glow, empty space) is fine. Role.Decoration only hides an element from a
        // screen reader: what it shows is checked like anything else. Whether it was reported: a child of something
        // reported is part of the same problem.
        private bool Overflows(in ElementInfo element, in Surroundings here)
        {
            if (element.Id == 0 || (element.Flags & ElementFlags.Inert) != 0)
            {
                return false;
            }

            float over = OverflowingContent(tree, element, here.ClipBounds);
            bool overflows = over > 1;
            if (!overflows)
            {
                return false;
            }

            if (here.Clip < 0)
            {
                problems.Add(Problem(
                    tree,
                    element,
                    "off-window",
                    $"runs {over:0} px past the window's edge.",
                    "let it give way: Shrink() or Grow() on it, Wrap() or Ellipsis() on a text; or put it in a "
                        + "Scroll() area."));
            }
            else if (tree.TryInspect(here.Clip, out ElementInfo box))
            {
                problems.Add(Problem(
                    tree,
                    element,
                    "cut-off",
                    $"is cut off by {ElementInspection.Describe(in box)}{At(box)} by {over:0} px.",
                    "make the box big enough, let it scroll (Scroll(), or ScrollsItself() where the page "
                        + "moves its content), or let the content give way: Shrink() on it, Wrap() or Ellipsis() "
                        + "on a text."));
            }

            return true;
        }

        // What is behind the element's content once its own fill or gradient is laid on what is behind it. A ring
        // draws only along its edge: what's inside it is on what's behind it.
        private static Surroundings WithFill(in ElementInfo element, Surroundings here)
        {
            PaintStyle paint = element.Paint;
            if (paint.Gradient.IsRing())
            {
                return here;
            }

            ColorF fill = paint.Fill with { A = paint.Fill.A * here.Opacity };
            if (paint.Gradient != GradientKind.None)
            {
                ColorF farEnd = element.Extras.GradientTo with { A = element.Extras.GradientTo.A * here.Opacity };
                return here with
                {
                    Background = ColorF.Over(here.Background, fill),
                    Background2 = ColorF.Over(here.Background2, farEnd),
                };
            }

            if (paint.Fill.A > 0)
            {
                return here with
                {
                    Background = ColorF.Over(here.Background, fill),
                    Background2 = ColorF.Over(here.Background2, fill),
                };
            }

            return here;
        }

        // Text past its box, or fitting only by being squeezed: ending in … after a letter or two, or wrapping a word
        // to a line, laid out for by its neighbours rather than for itself. Short labels ("OK", "3") are left alone.
        private void CheckTextFits(in ElementInfo element)
        {
            Edges pad = element.Layout.Padding;
            float innerWidth = element.LayoutBounds.Width - pad.Start - pad.End;
            float innerHeight = element.LayoutBounds.Height - pad.Top - pad.Bottom;
            bool ellipsis = (element.Flags & ElementFlags.Ellipsis) != 0;
            bool wide = element.TextWidth > innerWidth + 1 && !ellipsis;
            bool tall = element.TextHeight > innerHeight + 1;
            if (wide || tall)
            {
                string message = wide
                    ? $"is {element.TextWidth:0} px wide in a {innerWidth:0} px box."
                    : $"is {element.TextHeight:0} px tall in a {innerHeight:0} px box.";
                string fix = wide
                    ? "let it wrap (Wrap()), end in … (Ellipsis()), or give it room (Grow(), a wider Width())."
                    : "let its box grow to fit it (no fixed Height()), or make the text shorter or smaller.";
                problems.Add(Problem(tree, element, "text-fit", message, fix));
                return;
            }

            bool cutShort = ellipsis && element.TextWidth > innerWidth + 1;
            bool wordALine = element.TextHeight > element.FontSize * 2.6f;
            if (element.Text!.Length > 3
                && element.FontSize > 0
                && innerWidth < element.FontSize * 2.5f
                && (cutShort || wordALine))
            {
                string how = ellipsis ? ", ending in … after a letter or two" : ", a word or two a line";
                problems.Add(Problem(
                    tree,
                    element,
                    "squeezed",
                    $"is squeezed into a {innerWidth:0} px wide box{how}.",
                    "give it room: a Width() or MinWidth() on it or its column, Grow() on it, "
                        + "or less beside it at this size."));
                return;
            }

            CheckWordsWhole(in element);
        }

        // Text under 4.5:1 against what's behind it, 3:1 when large, at whichever end of a gradient is worse.
        private void CheckTextContrast(in ElementInfo element, in Surroundings here)
        {
            ColorF ink = element.Paint.TextColor with { A = element.Paint.TextColor.A * here.Opacity };
            double ratio = ColorF.Over(here.Background, ink).Contrast(here.Background);
            double ratio2 = ColorF.Over(here.Background2, ink).Contrast(here.Background2);
            ColorF under = ratio2 < ratio ? here.Background2 : here.Background;
            ratio = Math.Min(ratio, ratio2);
            double need = element.FontSize >= 24 ? 3 : 4.5;
            bool tooFaint = ratio < need - 0.05;
            if (!tooFaint)
            {
                return;
            }

            string where = here.Background2 != here.Background ? ", where its gradient is lightest or darkest" : "";
            problems.Add(Problem(
                tree,
                element,
                "contrast",
                $"is {ratio:0.0}:1 against what's behind it, under {need}:1 "
                    + $"({element.Paint.TextColor} on {under with { A = 1 }}{where}).",
                "use the theme's Text or MutedText colour, or a darker or lighter one."));
        }

        // An icon is drawn in its text colour: one that doesn't stand out 3:1 from what's behind it (WCAG's non-text
        // contrast) is hard to see, and one with no colour at all isn't drawn.
        private void CheckIconContrast(in ElementInfo element, in Surroundings here)
        {
            if (element.Paint.TextColor.A < 0.01f)
            {
                problems.Add(Problem(
                    tree,
                    element,
                    "contrast",
                    "has no colour, so it draws nothing.",
                    "give it one: .TextColor(t.Text) or t.MutedText (an icon inside a Button takes the button's)."));
                return;
            }

            ColorF ink = element.Paint.TextColor with { A = element.Paint.TextColor.A * here.Opacity };
            double ratio1 = ColorF.Over(here.Background, ink).Contrast(here.Background);
            double ratio2 = ColorF.Over(here.Background2, ink).Contrast(here.Background2);
            double ratio = Math.Min(ratio1, ratio2);
            // A decoration (itself or the tile it sits on) says nothing a person needs, which WCAG exempts.
            bool tooFaint = ratio < 2.95 && !InDecoration(tree, in element);
            if (!tooFaint)
            {
                return;
            }

            ColorF under = ratio2 < ratio1 ? here.Background2 : here.Background;
            problems.Add(Problem(
                tree,
                element,
                "contrast",
                $"is {ratio:0.0}:1 against what's behind it, under 3:1 for an icon "
                    + $"({element.Paint.TextColor} on {under with { A = 1 }}).",
                "use the theme's Text or MutedText colour, or a darker or lighter one."));
        }

        // The element's children, to be looked at next in the order they're described, each with what clips it and
        // what is behind it. A scroller's content may run past it: that's what scrolling is for, so nothing inside it
        // is cut off by it.
        private void VisitChildrenNext(in ElementInfo element, in Surroundings here)
        {
            bool clips = (element.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) != 0;
            bool scrolls = (element.Flags & ElementFlags.Scrolls) != 0;
            int childClip = clips ? element.Id : here.Clip;
            RectF childBounds = clips ? Intersect(here.ClipBounds, element.Bounds) : here.ClipBounds;
            ScrollMode axes = element.Layout.Scroll | element.Layout.ScrollsItself;
            RectF childClipBounds = scrolls ? ScrollingClip(axes, childBounds) : childBounds;
            RectF childVisible = clips ? Intersect(here.Visible, element.Bounds) : here.Visible;
            int first = _left.Count;
            // A pill is its container's first child: only then is each child looked at for what's under it.
            bool hasPill = tree.TryInspect(tree.InspectFirstChild(element.Id), out ElementInfo firstChild)
                && (firstChild.Flags & ElementFlags.SelectionIndicator) != 0;
            for (int childId = tree.InspectFirstChild(element.Id);
                childId >= 0;
                childId = tree.InspectNextSibling(childId))
            {
                if (!tree.TryInspect(childId, out ElementInfo child))
                {
                    continue;
                }

                ColorF under = here.Background;
                ColorF under2 = here.Background2;
                if (child.Layout.Absolute || hasPill)
                {
                    SiblingsUnder(element.Id, in child, here.Opacity, ref under, ref under2);
                }

                _left.Add(new Surroundings(
                    childId, childClip, childClipBounds, childVisible, under, under2, here.Opacity, here.Reported));
            }

            _left.Reverse(first, _left.Count - first);
        }

        // An element placed absolutely is drawn over the siblings before it, not only its parent: a title over a
        // banner reads against the banner. The siblings in the flow under its middle count, in the order they're
        // drawn; others placed absolutely are decorations, as ReadableText takes them. One in the flow is over its
        // parent, or over the pill that slides behind the selected one of them.
        private void SiblingsUnder(
            int parent,
            in ElementInfo child,
            float opacity,
            ref ColorF background,
            ref ColorF background2)
        {
            float x = child.Bounds.X + (child.Bounds.Width / 2);
            float y = child.Bounds.Y + (child.Bounds.Height / 2);
            for (int siblingId = tree.InspectFirstChild(parent);
                siblingId >= 0 && siblingId != child.Id;
                siblingId = tree.InspectNextSibling(siblingId))
            {
                if (!tree.TryInspect(siblingId, out ElementInfo sibling)
                    || sibling.Paint.Fill.A <= 0
                    || sibling.Paint.Gradient.IsRing())
                {
                    continue;
                }

                bool pill = (sibling.Flags & ElementFlags.SelectionIndicator) != 0 && !sibling.Paint.IsGlass;
                if (!pill && (sibling.Layout.Absolute || !child.Layout.Absolute))
                {
                    continue;
                }

                RectF box = sibling.Bounds;
                if (x < box.X || x >= box.Right || y < box.Y || y >= box.Bottom)
                {
                    continue;
                }

                float alpha = opacity * sibling.Paint.Opacity;
                ColorF far = sibling.Paint.Gradient != GradientKind.None
                    ? sibling.Extras.GradientTo
                    : sibling.Paint.Fill;
                background = ColorF.Over(background, sibling.Paint.Fill with { A = sibling.Paint.Fill.A * alpha });
                background2 = ColorF.Over(background2, far with { A = far.A * alpha });
            }
        }
    }

    // How far the element's content (text, a control, an image) reaches past the box; 0 when it all fits. Its
    // descendants count where it doesn't clip them itself.
    private static float OverflowingContent(IElementInspector tree, in ElementInfo element, RectF box)
    {
        float over = OwnOverflow(element, box, out bool inside);
        int at = inside ? tree.InspectFirstChild(element.Id) : -1;
        while (at >= 0)
        {
            inside = false;
            int above = -1;
            if (tree.TryInspect(at, out ElementInfo child))
            {
                over = MathF.Max(over, OwnOverflow(child, box, out inside));
                above = child.Parent;
            }

            int next = inside ? tree.InspectFirstChild(at) : -1;
            if (next < 0)
            {
                next = tree.InspectNextSibling(at);
            }

            // The last of what's in it: on to what comes after that, until it's the element's own last.
            while (next < 0 && above >= 0 && above != element.Id)
            {
                next = tree.InspectNextSibling(above);
                above = tree.TryInspect(above, out ElementInfo parent) ? parent.Parent : -1;
            }

            at = next;
        }

        return over;
    }

    // How far an element's own content reaches past the box, and whether what's inside it may too.
    private static float OwnOverflow(in ElementInfo element, RectF box, out bool inside)
    {
        inside = false;
        // A popup floats over the page, not clipped by the box it was described in nor sitting in it: a menu opening
        // from a button in a card runs past the card as it should.
        if (element.Paint.Opacity <= 0.01f
            || element.Bounds.Width <= 0
            || element.Bounds.Height <= 0
            || (element.Flags & ElementFlags.Popup) != 0)
        {
            return 0;
        }

        bool content = (element.Flags & (ElementFlags.Text | ElementFlags.Clickable)) != 0
            || Semantics.NeedsName(element.Role);
        inside = (element.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) == 0;
        return content ? Over(element.Bounds, box) : 0;
    }

    // What only looking at the page showed before: loops without keys, a lone item on a wrapped line, a grid cell
    // its child doesn't fill and text against a card's edge.
    private sealed partial class Walk
    {
        private readonly List<ElementInfo> _kids = [];

        private void Children(in ElementInfo element, ColorF behind, ColorF background)
        {
            _kids.Clear();
            for (int childId = tree.InspectFirstChild(element.Id);
                childId >= 0;
                childId = tree.InspectNextSibling(childId))
            {
                if (tree.TryInspect(childId, out ElementInfo child) && child.Paint.Opacity > 0.01f)
                {
                    _kids.Add(child);
                }
            }

            if (_kids.Count == 0)
            {
                return;
            }

            if ((element.Flags & ElementFlags.Virtual) == 0)
            {
                Unkeyed();
            }

            if (element.Layout.Wrap && element.Layout.Direction == Axis.Row)
            {
                LoneItem(element);
            }

            if (element.Layout.Grid)
            {
                CellFill();
            }

            if (element.Layout.Direction == Axis.Column && !element.Layout.Wrap && _kids.Count >= 3)
            {
                Columns();
            }

            if (element.Layout.Direction == Axis.Row && !element.Layout.Wrap)
            {
                PastPadding(element);
            }

            Card(element, behind, background);
        }

        // A padded row whose controls or text run on into the room it keeps at its end: not past its edge yet, which
        // spills, cut-off and off-window say, but the row has run out of width.
        private void PastPadding(in ElementInfo element)
        {
            Edges pad = element.Layout.Padding;
            float scale = DrawnScale(in element);
            float least = MathF.Min(pad.Start, pad.End) * scale;
            if (least < 8 * scale || (element.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) != 0)
            {
                return;
            }

            // Either end by the smaller padding: which side the end is depends on the direction written in.
            RectF room = new(
                element.Bounds.X + least, element.Bounds.Y, element.Bounds.Width - (2 * least), element.Bounds.Height);
            foreach (ElementInfo kid in _kids)
            {
                // Without what turning it adds: a spinner's corners go round past the box it was given.
                float turned = MathF.Max(0, (kid.Bounds.Width - (kid.LayoutBounds.Width * scale)) / 2);
                float over = MathF.Max(kid.Bounds.Right - room.Right, room.X - kid.Bounds.X) - turned;
                Edges margin = kid.Layout.Margin;
                if (kid.Layout.Absolute || margin.Start < 0 || margin.End < 0
                    || (kid.Flags & ElementFlags.Popup) != 0
                    || over <= 1 || over > least + 0.5f)
                {
                    continue;
                }

                problems.Add(Problem(
                    tree,
                    kid,
                    "spills",
                    $"runs {over:0} px into the {least:0} px of padding of "
                        + $"{ElementInspection.Describe(in element)}{At(element)}: the row is out of width.",
                    "let the row wrap (Wrap()) or something in it shrink (Shrink(), Ellipsis()), "
                        + "or show less at this size."));
                return;
            }
        }

        // A table's header: the row just above two or more rows from one line (a loop), as wide as them, with as many
        // cells (three or more, mostly text) and at least one lining up already. A column of it whose cell shares no
        // edge and no middle with the rows' is a header sized apart from them, which only a picture showed before.
        private void Columns()
        {
            for (int i = 0; i + 2 < _kids.Count; i++)
            {
                ElementInfo first = _kids[i + 1];
                if (!TableRow(first, out int cells) || first.SourceFile == null)
                {
                    continue;
                }
                // A divider between the header and the rows is allowed.
                if (Cells(first.Id) == 0 && i + 3 < _kids.Count)
                {
                    continue;
                }

                ElementInfo second = _kids[i + 2];
                if (second.SourceLine != first.SourceLine || second.SourceFile != first.SourceFile)
                {
                    continue;
                }

                ElementInfo head = _kids[i];
                if (Cells(head.Id) == 0 && head.Bounds.Height <= 2 && i > 0)
                {
                    head = _kids[i - 1];
                }

                // Rows of a list under a line that names them are no table.
                if (head.Role == Role.ListItem || first.Role == Role.ListItem)
                {
                    continue;
                }

                if (!TableRow(head, out int headCells)
                    || headCells != cells
                    || (head.SourceLine == first.SourceLine && head.SourceFile == first.SourceFile)
                    || MathF.Abs(head.Bounds.X - first.Bounds.X) > 1
                    || MathF.Abs(head.Bounds.Width - first.Bounds.Width) > 1)
                {
                    continue;
                }

                List<RectF> top = CellBounds(head.Id);
                List<RectF> row = CellBounds(first.Id);
                int texts = 0;
                int aligned = 0;
                int off = -1;
                for (int column = 0; column < cells; column++)
                {
                    if (tree.TryInspect(CellId(head.Id, column), out ElementInfo cellInfo)
                        && (cellInfo.Flags & ElementFlags.Text) != 0)
                    {
                        texts++;
                    }

                    RectF headCell = top[column];
                    RectF rowCell = row[column];
                    bool leftsMeet = MathF.Abs(headCell.X - rowCell.X) <= 1.5f;
                    bool rightsMeet = MathF.Abs(headCell.Right - rowCell.Right) <= 1.5f;
                    bool centresMeet = MathF.Abs(headCell.Center.X - rowCell.Center.X) <= 1.5f;
                    if (leftsMeet || rightsMeet || centresMeet)
                    {
                        aligned++;
                    }
                    else if (off < 0)
                    {
                        off = column;
                    }
                }

                if (off < 0 || aligned == 0 || texts * 2 < cells)
                {
                    return;
                }

                ElementInfo at = tree.TryInspect(CellId(head.Id, off), out ElementInfo cell) ? cell : head;
                string rows = ElementInspection.ShortPath(first.SourceFile);
                string inHeader = FormattableString.Invariant(
                    $"is column {off + 1} of a table's header, at x {top[off].X:0} to {top[off].Right:0}, ");
                float rowStart = row[off].X;
                float rowEnd = row[off].Right;
                string inRows = FormattableString.Invariant(
                    $"where the rows of {rows}:{first.SourceLine} under it have it at {rowStart:0} to {rowEnd:0}");
                problems.Add(Problem(
                    tree,
                    at,
                    "columns",
                    inHeader + inRows + ": they don't line up.",
                    "size each column alike in the header and the rows (the same Width(), or Share() with the same "
                        + "weights), or lay the table out as a Grid()."));
                return;
            }
        }

        private bool TableRow(in ElementInfo row, out int cells)
        {
            cells = 0;
            if (row.Layout.Direction != Axis.Row || row.Layout.Wrap || row.Layout.Absolute)
            {
                return false;
            }

            cells = Cells(row.Id);
            return cells >= 3;
        }

        private int Cells(int row)
        {
            int count = 0;
            for (int child = tree.InspectFirstChild(row); child >= 0; child = tree.InspectNextSibling(child))
            {
                if (tree.TryInspect(child, out ElementInfo kid) && !kid.Layout.Absolute && kid.Paint.Opacity > 0.01f)
                {
                    count++;
                }
            }

            return count;
        }

        private List<RectF> CellBounds(int row)
        {
            var list = new List<RectF>();
            for (int child = tree.InspectFirstChild(row); child >= 0; child = tree.InspectNextSibling(child))
            {
                if (tree.TryInspect(child, out ElementInfo kid) && !kid.Layout.Absolute && kid.Paint.Opacity > 0.01f)
                {
                    list.Add(kid.Bounds);
                }
            }

            return list;
        }

        private int CellId(int row, int index)
        {
            for (int child = tree.InspectFirstChild(row); child >= 0; child = tree.InspectNextSibling(child))
            {
                if (tree.TryInspect(child, out ElementInfo kid)
                    && !kid.Layout.Absolute
                    && kid.Paint.Opacity > 0.01f
                    && index-- == 0)
                {
                    return child;
                }
            }

            return row;
        }

        private void Unkeyed()
        {
            for (int i = 0; i < _kids.Count; i++)
            {
                ElementInfo kid = _kids[i];
                if (kid.SourceFile == null || kid.KeyText.Length > 0)
                {
                    continue;
                }

                int same = 0;
                bool first = true;
                for (int j = 0; j < _kids.Count; j++)
                {
                    ElementInfo other = _kids[j];
                    if (other.SourceLine != kid.SourceLine || other.SourceFile != kid.SourceFile)
                    {
                        continue;
                    }

                    if (other.KeyText.Length > 0)
                    {
                        same = 0;
                        break; // keyed from the same line: the app chose
                    }

                    if (j < i)
                    {
                        first = false;
                    }

                    same++;
                }

                if (same >= 3 && first)
                {
                    problems.Add(Problem(
                        tree,
                        kid,
                        "no-id",
                        $"and {same - 1} siblings come from one line with no Id(): when one is added, removed or "
                            + "moved, the rest take its state (focus, hover, text, motion) by place.",
                        "give each .Id(...) with something of the item's own (an id, a name), not its index."));
                }
            }
        }

        private const float TileHeight = 40;

        private void LoneItem(in ElementInfo element)
        {
            if (_kids.Count < 4)
            {
                return;
            }

            int lines = 1;
            int firstLine = 0;
            int lastLine = 0;
            float top = _kids[0].Bounds.Y;
            foreach (ElementInfo kid in _kids)
            {
                if (kid.Layout.Absolute)
                {
                    continue;
                }

                if (kid.Bounds.Y > top + 1)
                {
                    if (lines == 1)
                    {
                        firstLine = lastLine;
                    }

                    lines++;
                    lastLine = 0;
                    top = kid.Bounds.Y;
                }

                lastLine++;
            }

            if (lines == 1)
            {
                return;
            }

            if (lines == 2)
            {
                firstLine = _kids.Count - lastLine;
            }
            // Tiles, not words: chips, tags and buttons wrap as text does, and one alone on a line reads fine.
            // A caption after them is text, not a tile.
            if (lastLine == 1
                && firstLine >= 3
                && _kids[^1].Bounds.Height >= TileHeight
                && _kids[0].Bounds.Height >= TileHeight
                && (_kids[^1].Flags & ElementFlags.Text) == 0
                && !element.Layout.Balance)
            {
                problems.Add(Problem(
                    tree,
                    _kids[^1],
                    "lone-item",
                    $"is alone on the last line of {ElementInspection.Describe(in element)}{At(element)}, "
                        + $"under lines of {firstLine}.",
                    "balance the lines (WrapItems(Wrapping.Balanced)), use a Grid() of Fr columns, "
                        + "or let the items Grow() to fill each line."));
            }
        }

        private void CellFill()
        {
            float widest = 0;
            foreach (ElementInfo kid in _kids)
            {
                if (kid.Layout.ColumnSpan <= 1 && !kid.Layout.Absolute)
                {
                    widest = MathF.Max(widest, kid.Bounds.Width);
                }
            }

            foreach (ElementInfo kid in _kids)
            {
                if (kid.Layout.Width.Kind == SizeKind.Fixed
                    && kid.Layout.ColumnSpan <= 1
                    && kid.Bounds.Width < widest * 0.85f)
                {
                    problems.Add(Problem(
                        tree,
                        kid,
                        "cell-fill",
                        $"is {kid.Bounds.Width:0} px wide (its Width({kid.Layout.Width.Value:0})) "
                            + $"in a grid whose cells are {widest:0} px.",
                        "drop the Width() and let the cell size it (FillWidth()), or MaxWidth() it."));
                }
            }
        }

        // A box drawn apart from what's behind it (its own fill or a border) whose text starts at its very edge.
        private void Card(in ElementInfo element, ColorF behind, ColorF background)
        {
            // Rules over and under a row, or beside a quote (borders on two opposite sides at most) draw lines, not a
            // box: text runs to the row's ends as a table's does.
            System.Numerics.Vector4 sides = element.Paint.BorderSides;
            bool ruleOnly = sides != default && (sides.Y == 0 && sides.W == 0 || sides.X == 0 && sides.Z == 0);
            bool drawn = element.Paint.BorderWidth > 0 && element.Paint.BorderColor.A > 0.1f && !ruleOnly
                || element.Paint.Fill.A > 0.1f && background.Contrast(behind) > 1.08;
            if (!drawn
                || element.Bounds.Width < CardLeastWidth
                || element.Bounds.Height < CardLeastHeight
                || IsEditor(element.Role))
            {
                return;
            }

            // Past the edge of a box that doesn't clip: drawn over the box's border and what's beside it. A box that
            // clips or scrolls is cut-off's.
            if ((element.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) == 0)
            {
                foreach (ElementInfo kid in _kids)
                {
                    if (kid.Layout.Absolute || (kid.Flags & ElementFlags.Popup) != 0)
                    {
                        continue;
                    }

                    float over = OverflowingContent(tree, kid, element.Bounds);
                    if (over > 1)
                    {
                        ElementInfo at = kid;
                        if (Spiller(kid, element.Bounds) is int spiller
                            && tree.TryInspect(spiller, out ElementInfo inner))
                        {
                            at = inner;
                        }

                        problems.Add(Problem(
                            tree,
                            at,
                            "spills",
                            $"runs {over:0} px past the edge of {ElementInspection.Describe(in element)}{At(element)}, "
                                + "which it sits on.",
                            "let it wrap (Wrap()) or shrink (Shrink(), Ellipsis()), "
                                + "or give the box more room at this size."));
                        return;
                    }
                }
            }

            if ((element.Flags & ElementFlags.Clickable) != 0)
            {
                return; // a control's own padding is its design: small in a toolbar
            }

            // Larger text grows a label past a card's least size, and it's a label still.
            float labelScale = MathF.Max(1, textScale);
            if (element.Bounds.Width < CardLeastWidth * labelScale
                || element.Bounds.Height < CardLeastHeight * labelScale)
            {
                return;
            }

            // A box that scrolls moves its content under its edges by design (a dialog opened on its default button
            // starts scrolled down to it): its own padding says whether text has room when it rests. One that scrolls
            // itself (a line-number gutter kept level with its text) moves its content by Translate, so where that
            // content rests is the app's: the edges along the axes it moves on aren't judged.
            bool scrolls = (element.Flags & ElementFlags.Scrolls) != 0;
            ScrollMode moves = element.Layout.ScrollsItself;
            var judged = new InsetEdges(
                Top: (moves & ScrollMode.Vertical) == 0 && !Band(element),
                Sides: (moves & ScrollMode.Horizontal) == 0);
            if (!judged.Top && !judged.Sides)
            {
                return;
            }

            Edges padding = element.Layout.Padding;
            float least = MathF.Min(MathF.Min(padding.Start, padding.End), MathF.Min(padding.Top, padding.Bottom));
            bool padded = least >= 2;
            int text = -1;
            float inset = TextInset(element.Id, element.Bounds, depth: 0, judged, ref text);
            if (inset < 2 && !(scrolls && padded) && tree.TryInspect(text, out ElementInfo near))
            {
                problems.Add(Problem(tree, element, "no-padding",
                    $"has {ElementInspection.Describe(in near)}{At(near)} {MathF.Max(0, inset):0} px from its edge.",
                    "give it Pad() (12 to 16 is usual for a card), or the text a margin of its own."));
            }
        }

        // The innermost text or control that runs past the box: the one to wrap or shrink.
        private int? Spiller(in ElementInfo element, RectF box)
        {
            for (int child = tree.InspectFirstChild(element.Id); child >= 0; child = tree.InspectNextSibling(child))
            {
                if (tree.TryInspect(child, out ElementInfo kid) && OverflowingContent(tree, kid, box) > 1)
                {
                    // One that clips its own content is the one; else the innermost inside it, else it.
                    if ((kid.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) != 0)
                    {
                        return kid.Id;
                    }

                    return Spiller(kid, box) ?? kid.Id;
                }
            }

            return null;
        }

        // How much larger an element is drawn than it was laid out (a canvas zoomed with Scale), for its padding, which
        // is as laid out. 1 for one turned, whose bounds on screen say nothing of it.
        private static float DrawnScale(in ElementInfo element)
        {
            RectF laidOut = element.LayoutBounds;
            if (laidOut.Width <= 0 || laidOut.Height <= 0)
            {
                return 1;
            }

            float across = element.Bounds.Width / laidOut.Width;
            float down = element.Bounds.Height / laidOut.Height;
            return MathF.Abs(across - down) < 0.05f * across ? across : 1;
        }

        // A row filled without a border as wide as the column it's in, one of a stack of lines: a diff's added line, a
        // highlighted row. Its text runs to its top and bottom as the line before and after it does; only its ends
        // need room.
        private bool Band(in ElementInfo element)
        {
            if ((element.Paint.BorderWidth > 0 && element.Paint.BorderColor.A > 0.1f)
                || !tree.TryInspect(element.Parent, out ElementInfo column))
            {
                return false;
            }

            Edges pad = column.Layout.Padding;
            float scale = DrawnScale(in column);
            return element.Layout.Direction == Axis.Row && column.Layout.Direction == Axis.Column && !column.Layout.Wrap
                && MathF.Abs(element.Bounds.X - (column.Bounds.X + (pad.Start * scale))) < 1
                && MathF.Abs(element.Bounds.Right - (column.Bounds.Right - (pad.End * scale))) < 1;
        }

        // How close any text drawn inside comes to the box's judged edges (left and right, top): where its glyphs
        // start, past its own padding. Stops at boxes drawn on their own (a nested card judges its own
        // text).
        private float TextInset(int id, RectF box, int depth, InsetEdges judged, ref int text)
        {
            float least = float.MaxValue;
            if (depth > 6)
            {
                return least;
            }

            for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
            {
                if (!tree.TryInspect(child, out ElementInfo kid) || kid.Paint.Opacity <= 0.01f || kid.Layout.Absolute)
                {
                    continue;
                }

                if (kid.Paint.Fill.A > 0.1f
                    || kid.Paint.BorderWidth > 0
                    || (kid.Flags & (ElementFlags.Clickable | ElementFlags.Scrolls)) != 0)
                {
                    continue;
                }

                if ((kid.Flags & ElementFlags.Text) != 0 && kid.Text is { Length: > 0 } && kid.TextWidth > 0)
                {
                    Edges padding = kid.Layout.Padding;
                    // Where its glyphs start: a right-aligned line number's are at the end of its box, not its left.
                    float room = kid.Bounds.Width - padding.Start - padding.End - kid.TextWidth;
                    float shift = kid.TextAlign switch
                    {
                        TextAlign.End => MathF.Max(0, room),
                        TextAlign.Center => MathF.Max(0, room / 2),
                        _ => 0,
                    };
                    float left = judged.Sides ? kid.Bounds.X + padding.Start + shift - box.X : float.MaxValue;
                    float top = judged.Top ? kid.Bounds.Y + padding.Top - box.Y : float.MaxValue;
                    float inset = MathF.Min(left, top);
                    // Right-aligned text ends at its box's right. Text ending past it, a long line in a view scrolling
                    // sideways, is cut off or spills, which other checks judge, not text at the edge.
                    float end = kid.Bounds.Right - padding.End;
                    bool atRight = end >= box.Right - 0.5f && end <= box.Right + 0.5f;
                    if (judged.Sides && atRight && kid.TextWidth >= kid.Bounds.Width - padding.Start - padding.End - 1)
                    {
                        inset = MathF.Min(inset, box.Right - (kid.Bounds.Right - padding.End));
                    }

                    if (inset < least)
                    {
                        least = inset;
                        text = kid.Id;
                    }
                }
                else
                {
                    int innerText = -1;
                    float inset = TextInset(kid.Id, box, depth + 1, judged, ref innerText);
                    if (inset < least)
                    {
                        least = inset;
                        text = innerText;
                    }
                }
            }

            return least;
        }
    }

    // Which of a box's edges the no-padding check judges: its top, and its left and right.
    private readonly record struct InsetEdges(bool Top, bool Sides);

    private static readonly RectF Infinite = new(-1e9f, -1e9f, 2e9f, 2e9f);

    // What a scroller's content can run past: anything along the axis it scrolls, but not across it. A column that
    // scrolls down cuts off a row wider than it as any box does, since nothing brings that row's ends into view. One
    // moved by another's scrolling (a table's header following its rows) has no axis of its own and runs free.
    private static RectF ScrollingClip(ScrollMode scroll, RectF box)
    {
        if (scroll == ScrollMode.None)
        {
            return Infinite;
        }

        bool down = (scroll & ScrollMode.Vertical) != 0;
        bool across = (scroll & ScrollMode.Horizontal) != 0;
        return new RectF(
            across ? Infinite.X : box.X,
            down ? Infinite.Y : box.Y,
            across ? Infinite.Width : box.Width,
            down ? Infinite.Height : box.Height);
    }

    // How far the rect reaches past the box on its worst side.
    private static float Over(RectF rect, RectF box) =>
        MathF.Max(
            MathF.Max(box.X - rect.X, box.Y - rect.Y),
            MathF.Max(rect.Right - box.Right, rect.Bottom - box.Bottom));

    private static RectF Intersect(RectF first, RectF second)
    {
        float x = MathF.Max(first.X, second.X);
        float y = MathF.Max(first.Y, second.Y);
        float width = MathF.Max(0, MathF.Min(first.Right, second.Right) - x);
        float height = MathF.Max(0, MathF.Min(first.Bottom, second.Bottom) - y);
        return new RectF(x, y, width, height);
    }

    // Text boxes scroll their own text.
    private static bool IsEditor(Role role) =>
        role is Role.TextField or Role.PasswordText or Role.SpinButton or Role.ComboBox;

    // What a pointer has to land on: a control with a role a person acts on, or anything that takes a click.
    // A link in a paragraph is as tall as its line, which WCAG allows.
    // A text field's box takes the click, not the text inside it.
    private static bool IsTarget(in ElementInfo element) =>
        element.Role is not (Role.Link or Role.Image or Role.Dialog or Role.Alert) && !IsEditor(element.Role)
        && (Semantics.NeedsName(element.Role)
            || ((element.Flags & ElementFlags.Clickable) != 0 && element.Role != Role.None));

    private static bool IsNumber(RectF rect) =>
        !float.IsNaN(rect.X) && !float.IsNaN(rect.Y) && !float.IsNaN(rect.Width) && !float.IsNaN(rect.Height);

    private static string At(in ElementInfo box) =>
        box.SourceFile != null ? $" ({ElementInspection.ShortPath(box.SourceFile)}:{box.SourceLine})" : "";

    private static ElementProblem Problem(
        IElementInspector tree,
        in ElementInfo element,
        string code,
        string message,
        string fix)
    {
        // A control's inner part says where the control was described.
        ElementInfo at = element;
        for (int node = element.Parent;
            at.SourceFile == null && node >= 0 && tree.TryInspect(node, out ElementInfo up);
            node = up.Parent)
        {
            at = up;
        }

        string description = ElementInspection.Describe(in element);
        if (at.Id != element.Id)
        {
            description = $"{description} in {ElementInspection.Describe(in at)}";
        }

        return new ElementProblem(
            code,
            element.Id,
            description,
            message,
            fix,
            at.SourceFile,
            at.SourceLine,
            at.SourceMember);
    }
}
