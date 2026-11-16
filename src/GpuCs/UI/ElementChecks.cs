using System.Text;

namespace GpuCs.UI;

/// <summary>
/// Something wrong on a page that a person would see or hit, found by <see cref="ElementChecks.Run"/>: what it is
/// (<see cref="Code"/>), the element, what's wrong, how to fix it and the app's line that described the element (or,
/// for a control's inner part, the control).
/// </summary>
public sealed record ElementProblem(
    string Code, int Id, string Element, string Message, string Fix, string? SourceFile, int SourceLine, string? SourceMember)
{
    /// <summary>"Pages/Chat.cs:612", or "(no source line)".</summary>
    public string Where => SourceFile != null ? $"{ElementInspection.ShortPath(SourceFile)}:{SourceLine}" : "(no source line)";

    /// <summary>One line, the way a compiler reports: where, code, element, what's wrong, the fix.</summary>
    public override string ToString() =>
        $"{Where}: {Code}: {Element}{(SourceMember is { Length: > 0 } m ? $" (in {m})" : "")} {Message} Fix: {Fix}";
}

/// <summary>
/// Looks over a window's laid-out elements for what a person would trip on and says where in the app's code each
/// was described: controls a screen reader can't name, text that doesn't fit its box, content cut off by a clipping
/// box or running off the window, targets too small to hit and text too faint to read. For tools and agents that
/// build pages without looking at them; run it once the page has settled.
/// </summary>
public static class ElementChecks
{
    /// <summary>Every problem code with what it means, for help texts.</summary>
    public const string Codes = """
          unnamed      a control with no name a screen reader could say
          text-fit     text wider or taller than its box, drawn over what's next to it
          cut-off      content cut off by a box that clips and doesn't scroll
          off-window   content past the window's edge with nothing to scroll it into view
          small-target a control under 24 x 24 px with others close by, hard to hit
          squeezed     text pressed into a box a letter or two wide, ending in … or a word a line
          contrast     text too faint against what's behind it (under 4.5:1, or 3:1 from 24 px)
        """;

    /// <summary>The smallest a control may be on either side, as WCAG 2.2's target size (minimum) asks.</summary>
    public const float MinTarget = 24;

    /// <summary>
    /// Checks the window's tree. <paramref name="semantics"/>, when given, adds controls with no name.
    /// </summary>
    public static List<ElementProblem> Run(IElementInspector tree, IReadOnlyList<SemanticNode>? semantics)
    {
        var problems = new List<ElementProblem>();
        int root = tree.InspectRoot;
        if (root < 0 || !tree.TryInspect(root, out ElementInfo rootInfo)) return problems;
        if (semantics != null)
            foreach (SemanticNode n in Semantics.FindUnnamed(semantics))
                if (tree.TryInspect(n.VisualId - 1, out ElementInfo info))
                    problems.Add(Problem(tree, info, "unnamed", "has no name a screen reader could say.",
                        "give it text, .Label(\"...\") or .LabelledBy(key) of the text that names it."));
        var ctx = new Walk(tree, problems, rootInfo.Bounds);
        ctx.Visit(rootInfo, clip: -1, clipBounds: rootInfo.Bounds, visible: rootInfo.Bounds, background: tree.InspectBackground, opacity: 1, reported: false);
        ctx.SmallTargets();
        return problems;
    }

    private sealed class Walk(IElementInspector tree, List<ElementProblem> problems, RectF window)
    {
        // Each control's whole bounds (its size) and the part that can be hit now (what's close to it).
        public readonly List<(int Id, RectF Bounds, RectF Hit)> Targets = [];

        // WCAG 2.2's target size (minimum): a control under 24 x 24 passes when a 24 px circle on its middle touches no
        // other control and no other small control's circle; its own parts and the control it is part of don't count.
        public void SmallTargets()
        {
            foreach ((int id, RectF b, RectF hit) in Targets)
            {
                // A row half scrolled out of view is as big as it was: judge its size whole.
                if (b.Width >= MinTarget - 0.5f && b.Height >= MinTarget - 0.5f) continue;
                int crowded = -1;
                foreach ((int otherId, RectF whole, RectF o) in Targets)
                {
                    if (otherId == id || Inside(id, otherId) || Inside(otherId, id)) continue;
                    bool small = whole.Width < MinTarget - 0.5f || whole.Height < MinTarget - 0.5f;
                    float d = small ? Distance(hit.Center, o.Center) : DistanceToRect(hit.Center, o);
                    if (d < (small ? MinTarget : MinTarget / 2)) { crowded = otherId; break; }
                }
                if (crowded < 0 || !tree.TryInspect(id, out ElementInfo e) || !tree.TryInspect(crowded, out ElementInfo near)) continue;
                problems.Add(Problem(tree, e, "small-target",
                    $"is {b.Width:0} x {b.Height:0} px, under {MinTarget:0} x {MinTarget:0}, and close to {ElementInspection.Describe(in near)}.",
                    "give it Padding() or a MinWidth()/MinHeight() so it takes clicks over at least 24 x 24, or more space around it."));
            }
        }

        private bool Inside(int id, int ancestor)
        {
            for (int p = id; p >= 0 && tree.TryInspect(p, out ElementInfo e); p = e.Parent)
                if (p == ancestor) return true;
            return false;
        }

        private static float Distance(System.Numerics.Vector2 a, System.Numerics.Vector2 b) => (a - b).Length();

        private static float DistanceToRect(System.Numerics.Vector2 p, RectF r)
        {
            float dx = MathF.Max(MathF.Max(r.X - p.X, 0), p.X - r.Right), dy = MathF.Max(MathF.Max(r.Y - p.Y, 0), p.Y - r.Bottom);
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        public void Visit(in ElementInfo e, int clip, RectF clipBounds, RectF visible, ColorF background, float opacity, bool reported)
        {
            opacity *= e.Paint.Opacity;
            if (opacity <= 0.01f || e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return; // not seen: nothing to trip on
            bool popup = (e.Flags & ElementFlags.Popup) != 0;
            if (popup) { clip = -1; clipBounds = window; visible = window; } // over everything, out of its owner's clip

            // Content past the box that clips it, or past the window with nothing to scroll it there. A box that
            // runs over with nothing in it to read or use (a glow, empty space) is fine. Role.Decoration only hides an
            // element from a screen reader: what it shows is checked like anything else. A child of something already
            // reported is part of the same problem.
            if (!reported && e.Id != 0 && (e.Flags & ElementFlags.Inert) == 0)
            {
                float over = OverflowingContent(tree, e, clipBounds);
                if (over > 1)
                {
                    reported = true;
                    if (clip < 0)
                        problems.Add(Problem(tree, e, "off-window", $"runs {over:0} px past the window's edge.",
                            "let it shrink or wrap (Grow(), Width(Length.Fill()), Wrap()), or put it in a Scroll() area."));
                    else if (tree.TryInspect(clip, out ElementInfo box))
                        problems.Add(Problem(tree, e, "cut-off", $"is cut off by {ElementInspection.Describe(in box)}{At(box)} by {over:0} px.",
                            "make the box big enough, let it scroll (Scroll()), or let the content shrink or wrap."));
                }
            }

            if (e.Paint.Fill.A > 0 && e.Paint.Gradient == GradientKind.None)
                background = ColorF.Over(background, e.Paint.Fill with { A = e.Paint.Fill.A * opacity });

            bool disabled = (e.Flags & ElementFlags.Disabled) != 0;
            if ((e.Flags & ElementFlags.Text) != 0 && e.Text is { Length: > 0 } && !IsEditor(e.Role))
            {
                Edges pad = e.Layout.Padding;
                float w = e.LayoutBounds.Width - pad.Left - pad.Right, h = e.LayoutBounds.Height - pad.Top - pad.Bottom;
                bool wide = e.TextWidth > w + 1 && (e.Flags & ElementFlags.Ellipsis) == 0;
                bool tall = e.TextHeight > h + 1;
                if (wide || tall)
                    problems.Add(Problem(tree, e, "text-fit",
                        wide ? $"is {e.TextWidth:0} px wide in a {w:0} px box." : $"is {e.TextHeight:0} px tall in a {h:0} px box.",
                        wide ? "let it wrap (Wrap()), end in … (Ellipsis()), or give it room (Grow(), a wider Width())."
                             : "let its box grow to fit it (no fixed Height()), or make the text shorter or smaller."));
                // Fits only by ending in … after a letter or two, or by wrapping a word to a line: squeezed by its
                // neighbours rather than laid out for. Short labels ("OK", "3") are left alone.
                else if (e.Text.Length > 3 && e.FontSize > 0 && w < e.FontSize * 2.5f
                         && ((e.Flags & ElementFlags.Ellipsis) != 0 && e.TextWidth > w + 1 || e.TextHeight > e.FontSize * 2.6f))
                    problems.Add(Problem(tree, e, "squeezed",
                        $"is squeezed into a {w:0} px wide box{((e.Flags & ElementFlags.Ellipsis) != 0 ? ", ending in … after a letter or two" : ", a word or two a line")}.",
                        "give it room: a Width() or MinWidth() on it or its column, Grow() on it, or less beside it at this size."));

                if (!disabled && e.Paint.TextColor.A > 0)
                {
                    ColorF fg = ColorF.Over(background, e.Paint.TextColor with { A = e.Paint.TextColor.A * opacity });
                    double ratio = fg.Contrast(background);
                    double need = e.FontSize >= 24 ? 3 : 4.5;
                    if (ratio < need - 0.05)
                        problems.Add(Problem(tree, e, "contrast", $"is {ratio:0.0}:1 against what's behind it, under {need}:1 ({e.Paint.TextColor} on {background with { A = 1 }}).",
                            "use the theme's Text or MutedText colour, or a darker or lighter one."));
                }
            }

            // A target is where it can be hit: what a scroller or a clipping box hides of it can't be.
            RectF hit = Intersect(visible, e.Bounds);
            if (!disabled && IsTarget(e) && hit.Width > 0 && hit.Height > 0) Targets.Add((e.Id, e.Bounds, hit));

            bool clips = (e.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) != 0;
            // A scroller's content may run past it: that's what scrolling is for. Nothing inside it is cut off by it.
            int childClip = clips ? e.Id : clip;
            RectF childBounds = clips ? Intersect(clipBounds, e.Bounds) : clipBounds;
            bool scrolls = (e.Flags & ElementFlags.Scrolls) != 0;
            for (int c = tree.InspectFirstChild(e.Id); c >= 0; c = tree.InspectNextSibling(c))
                if (tree.TryInspect(c, out ElementInfo child))
                    Visit(child, childClip, scrolls ? Infinite : childBounds, clips ? Intersect(visible, e.Bounds) : visible, background, opacity, reported);
        }
    }

    // How far the element's content (text, a control, an image) reaches past the box; 0 when it all fits. Its
    // descendants count where it doesn't clip them itself.
    private static float OverflowingContent(IElementInspector tree, in ElementInfo e, RectF box)
    {
        if (e.Paint.Opacity <= 0.01f || e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return 0;
        bool content = (e.Flags & (ElementFlags.Text | ElementFlags.Clickable)) != 0 || Semantics.NeedsName(e.Role);
        float over = content ? Over(e.Bounds, box) : 0;
        if ((e.Flags & (ElementFlags.Clips | ElementFlags.Scrolls | ElementFlags.Popup)) != 0) return over;
        for (int c = tree.InspectFirstChild(e.Id); c >= 0; c = tree.InspectNextSibling(c))
            if (tree.TryInspect(c, out ElementInfo child)) over = MathF.Max(over, OverflowingContent(tree, child, box));
        return over;
    }

    private static readonly RectF Infinite = new(-1e9f, -1e9f, 2e9f, 2e9f);

    // How far the rect reaches past the box on its worst side.
    private static float Over(RectF r, RectF box) =>
        MathF.Max(MathF.Max(box.X - r.X, box.Y - r.Y), MathF.Max(r.Right - box.Right, r.Bottom - box.Bottom));

    private static RectF Intersect(RectF a, RectF b)
    {
        float x = MathF.Max(a.X, b.X), y = MathF.Max(a.Y, b.Y);
        return new RectF(x, y, MathF.Max(0, MathF.Min(a.Right, b.Right) - x), MathF.Max(0, MathF.Min(a.Bottom, b.Bottom) - y));
    }

    // Text boxes scroll their own text.
    private static bool IsEditor(Role role) => role is Role.TextField or Role.PasswordText or Role.SpinButton or Role.ComboBox;

    // What a pointer has to land on: a control with a role a person acts on, or anything that takes a click.
    // A link in a paragraph is as tall as its line, which WCAG allows.
    // A text field's box takes the click, not the text inside it.
    private static bool IsTarget(in ElementInfo e) =>
        e.Role is not (Role.Link or Role.Image or Role.Dialog or Role.Alert) && !IsEditor(e.Role)
        && (Semantics.NeedsName(e.Role) || (e.Flags & ElementFlags.Clickable) != 0 && e.Role != Role.None);

    private static string At(in ElementInfo box) =>
        box.SourceFile != null ? $" ({ElementInspection.ShortPath(box.SourceFile)}:{box.SourceLine})" : "";

    private static ElementProblem Problem(IElementInspector tree, in ElementInfo e, string code, string message, string fix)
    {
        // A control's inner part says where the control was described.
        ElementInfo at = e;
        for (int p = e.Parent; at.SourceFile == null && p >= 0 && tree.TryInspect(p, out ElementInfo up); p = up.Parent) at = up;
        string element = at.Id == e.Id ? ElementInspection.Describe(in e) : $"{ElementInspection.Describe(in e)} in {ElementInspection.Describe(in at)}";
        return new ElementProblem(code, e.Id, element, message, fix, at.SourceFile, at.SourceLine, at.SourceMember);
    }
}
