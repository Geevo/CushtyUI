using System.Text;
using GpuCs.Text;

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
          unkeyed      three or more siblings from one line (a loop) with no Key(): state and motion follow places
          lone-item    a wrapping row whose last line holds one item under fuller lines
          cell-fill    a grid cell's child with a fixed Width() narrower than its neighbours, not filling its cell
          no-padding   text touching the edge of the card or panel it sits on
          spills       content running past the card or panel it sits on, which doesn't clip it
          columns      a table's header whose cells don't line up with the rows under it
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
        ctx.Visit(rootInfo, clip: -1, clipBounds: rootInfo.Bounds, visible: rootInfo.Bounds, background: tree.InspectBackground, background2: tree.InspectBackground, opacity: 1, reported: false);
        ctx.SmallTargets();
        return problems;
    }

    private sealed partial class Walk(IElementInspector tree, List<ElementProblem> problems, RectF window)
    {
        // Each control's whole bounds (its size) and the part that can be hit now (what's close to it).
        public readonly List<(int Id, RectF Bounds, RectF Hit)> Targets = [];

        // WCAG 2.2's target size (minimum): a control under 24 x 24 passes when a 24 px circle on its middle touches no
        // other control and no other small control's circle; its own parts and the control it is part of don't count.
        public void SmallTargets()
        {
            // With a dialog open, what's behind it takes no clicks: only the dialog's own controls are targets.
            bool modal = false;
            foreach ((int id, _, _) in Targets)
                modal |= InModal(id);
            if (modal)
                Targets.RemoveAll(target => !InModal(target.Id));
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

        private bool InModal(int id)
        {
            for (int p = id; p >= 0 && tree.TryInspect(p, out ElementInfo e); p = e.Parent)
                if ((e.Flags & ElementFlags.Modal) != 0) return true;
            return false;
        }

        private bool Inside(int id, int ancestor)
        {
            for (int p = id; p >= 0 && tree.TryInspect(p, out ElementInfo e); p = e.Parent)
                if (p == ancestor) return true;
            return false;
        }

        private static bool InDecoration(IElementInspector tree, in ElementInfo e)
        {
            if (e.Role == Role.Decoration) return true;
            for (int p = e.Parent; p >= 0 && tree.TryInspect(p, out ElementInfo up); p = up.Parent)
                if (up.Role == Role.Decoration) return true;
            return false;
        }

        private static float Distance(System.Numerics.Vector2 a, System.Numerics.Vector2 b) => (a - b).Length();

        private static float DistanceToRect(System.Numerics.Vector2 p, RectF r)
        {
            float dx = MathF.Max(MathF.Max(r.X - p.X, 0), p.X - r.Right), dy = MathF.Max(MathF.Max(r.Y - p.Y, 0), p.Y - r.Bottom);
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        // background2 is what's behind at the far end of a gradient (else the same as background): text over a gradient
        // has to read against both ends.
        public void Visit(in ElementInfo e, int clip, RectF clipBounds, RectF visible, ColorF background, ColorF background2, float opacity, bool reported)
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

            ColorF behind = background;
            if (e.Paint.Gradient != GradientKind.None)
            {
                background = ColorF.Over(background, e.Paint.Fill with { A = e.Paint.Fill.A * opacity });
                background2 = ColorF.Over(background2, e.Paint.GradientTo with { A = e.Paint.GradientTo.A * opacity });
            }
            else if (e.Paint.Fill.A > 0)
            {
                background = ColorF.Over(background, e.Paint.Fill with { A = e.Paint.Fill.A * opacity });
                background2 = ColorF.Over(background2, e.Paint.Fill with { A = e.Paint.Fill.A * opacity });
            }
            if (e.Id != 0) Children(e, behind, background);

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
                    ColorF ink = e.Paint.TextColor with { A = e.Paint.TextColor.A * opacity };
                    ColorF fg = ColorF.Over(background, ink), fg2 = ColorF.Over(background2, ink);
                    double ratio = fg.Contrast(background), ratio2 = fg2.Contrast(background2);
                    ColorF under = ratio2 < ratio ? background2 : background;
                    ratio = Math.Min(ratio, ratio2);
                    double need = e.FontSize >= 24 ? 3 : 4.5;
                    if (ratio < need - 0.05)
                        problems.Add(Problem(tree, e, "contrast", $"is {ratio:0.0}:1 against what's behind it, under {need}:1 ({e.Paint.TextColor} on {under with { A = 1 }}{(background2 != background ? ", where its gradient is lightest or darkest" : "")}).",
                            "use the theme's Text or MutedText colour, or a darker or lighter one."));
                }
            }

            // An icon is drawn in its text colour: one that doesn't stand out 3:1 from what's behind it (WCAG's
            // non-text contrast) is hard to see, and one with no colour at all isn't drawn.
            // Left out: a hover-only icon, which sits on a hover fill, and a control's own parts (a checkbox's mark is
            // clear until checked), which the app didn't describe.
            if ((e.Flags & ElementFlags.Icon) != 0 && !disabled && (e.Flags & ElementFlags.ShowOnHover) == 0 && e.SourceFile != null)
            {
                ColorF ink = e.Paint.TextColor with { A = e.Paint.TextColor.A * opacity };
                ColorF fg = ColorF.Over(background, ink), fg2 = ColorF.Over(background2, ink);
                double ratio = Math.Min(fg.Contrast(background), fg2.Contrast(background2));
                if (e.Paint.TextColor.A < 0.01f)
                    problems.Add(Problem(tree, e, "contrast", "has no colour, so it draws nothing.",
                        "give it one: .TextColor(t.Text) or t.MutedText (an icon inside a Button takes the button's)."));
                // A decoration (itself or the tile it sits on) says nothing a person needs, which WCAG exempts.
                else if (ratio < 2.95 && !InDecoration(tree, in e))
                    problems.Add(Problem(tree, e, "contrast", $"is {ratio:0.0}:1 against what's behind it, under 3:1 for an icon ({e.Paint.TextColor} on {(fg2.Contrast(background2) < fg.Contrast(background) ? background2 : background) with { A = 1 }}).",
                        "use the theme's Text or MutedText colour, or a darker or lighter one."));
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
            {
                if (!tree.TryInspect(c, out ElementInfo child))
                    continue;
                ColorF under = background, under2 = background2;
                if (child.Layout.Absolute)
                    SiblingsUnder(e.Id, c, child.Bounds, opacity, ref under, ref under2);
                Visit(child, childClip, scrolls ? Infinite : childBounds, clips ? Intersect(visible, e.Bounds) : visible, under, under2, opacity, reported);
            }
        }

        // An element placed absolutely is drawn over the siblings before it, not only its parent: a title over a
        // banner reads against the banner. The siblings in the flow under its middle count, in the order they're
        // drawn; others placed absolutely are decorations, as ReadableText takes them.
        private void SiblingsUnder(int parent, int child, RectF bounds, float opacity, ref ColorF background, ref ColorF background2)
        {
            float x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
            for (int c = tree.InspectFirstChild(parent); c >= 0 && c != child; c = tree.InspectNextSibling(c))
            {
                if (!tree.TryInspect(c, out ElementInfo sibling) || sibling.Paint.Fill.A <= 0 || sibling.Layout.Absolute)
                    continue;
                RectF box = sibling.Bounds;
                if (x < box.X || x >= box.Right || y < box.Y || y >= box.Bottom) continue;
                float alpha = opacity * sibling.Paint.Opacity;
                ColorF far = sibling.Paint.Gradient != GradientKind.None ? sibling.Paint.GradientTo : sibling.Paint.Fill;
                background = ColorF.Over(background, sibling.Paint.Fill with { A = sibling.Paint.Fill.A * alpha });
                background2 = ColorF.Over(background2, far with { A = far.A * alpha });
            }
        }
    }

    // How far the element's content (text, a control, an image) reaches past the box; 0 when it all fits. Its
    // descendants count where it doesn't clip them itself.
    private static float OverflowingContent(IElementInspector tree, in ElementInfo e, RectF box)
    {
        // A popup floats over the page, not clipped by the box it was described in nor sitting in it: a menu opening
        // from a button in a card runs past the card as it should.
        if (e.Paint.Opacity <= 0.01f || e.Bounds.Width <= 0 || e.Bounds.Height <= 0 || (e.Flags & ElementFlags.Popup) != 0)
            return 0;
        bool content = (e.Flags & (ElementFlags.Text | ElementFlags.Clickable)) != 0 || Semantics.NeedsName(e.Role);
        float over = content ? Over(e.Bounds, box) : 0;
        if ((e.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) != 0) return over;
        for (int c = tree.InspectFirstChild(e.Id); c >= 0; c = tree.InspectNextSibling(c))
            if (tree.TryInspect(c, out ElementInfo child)) over = MathF.Max(over, OverflowingContent(tree, child, box));
        return over;
    }

    // What only looking at the page showed before: loops without keys, a lone item on a wrapped line, a grid cell
    // its child doesn't fill and text against a card's edge.
    private sealed partial class Walk
    {
        private readonly List<ElementInfo> _kids = [];

        private void Children(in ElementInfo e, ColorF behind, ColorF background)
        {
            _kids.Clear();
            for (int c = tree.InspectFirstChild(e.Id); c >= 0; c = tree.InspectNextSibling(c))
                if (tree.TryInspect(c, out ElementInfo child) && child.Paint.Opacity > 0.01f) _kids.Add(child);
            if (_kids.Count == 0) return;
            if ((e.Flags & ElementFlags.Virtual) == 0) Unkeyed();
            if (e.Layout.Wrap && e.Layout.Direction == Axis.Row) LoneItem(e);
            if (e.Layout.Grid) CellFill();
            if (e.Layout.Direction == Axis.Column && !e.Layout.Wrap && _kids.Count >= 3) Columns();
            Card(e, behind, background);
        }

        // A table's header: the row just above two or more rows from one line (a loop), as wide as them, with as many
        // cells (three or more, mostly text) and at least one lining up already. A column of it whose cell shares no
        // edge and no middle with the rows' is a header sized apart from them, which only a picture showed before.
        private void Columns()
        {
            for (int i = 0; i + 2 < _kids.Count; i++)
            {
                ElementInfo first = _kids[i + 1];
                if (!TableRow(first, out int cells) || first.SourceFile == null) continue;
                // A divider between the header and the rows is allowed.
                if (Cells(first.Id) == 0 && i + 3 < _kids.Count) continue;
                ElementInfo second = _kids[i + 2];
                if (second.SourceLine != first.SourceLine || second.SourceFile != first.SourceFile) continue;
                ElementInfo head = _kids[i];
                if (Cells(head.Id) == 0 && head.Bounds.Height <= 2 && i > 0) head = _kids[i - 1];
                if (!TableRow(head, out int headCells) || headCells != cells || head.SourceLine == first.SourceLine && head.SourceFile == first.SourceFile
                    || MathF.Abs(head.Bounds.X - first.Bounds.X) > 1 || MathF.Abs(head.Bounds.Width - first.Bounds.Width) > 1)
                    continue;
                List<RectF> top = CellBounds(head.Id), row = CellBounds(first.Id);
                int texts = 0, aligned = 0, off = -1;
                for (int c = 0; c < cells; c++)
                {
                    if (tree.TryInspect(CellId(head.Id, c), out ElementInfo k) && (k.Flags & ElementFlags.Text) != 0) texts++;
                    RectF x = top[c], y = row[c];
                    if (MathF.Abs(x.X - y.X) <= 1.5f || MathF.Abs(x.Right - y.Right) <= 1.5f || MathF.Abs(x.X + x.Width / 2 - (y.X + y.Width / 2)) <= 1.5f) aligned++;
                    else if (off < 0) off = c;
                }
                if (off < 0 || aligned == 0 || texts * 2 < cells) return;
                ElementInfo at = tree.TryInspect(CellId(head.Id, off), out ElementInfo cell) ? cell : head;
                problems.Add(Problem(tree, at, "columns",
                    System.FormattableString.Invariant($"is column {off + 1} of a table's header, at x {top[off].X:0} to {top[off].Right:0}, where the rows of {ElementInspection.ShortPath(first.SourceFile)}:{first.SourceLine} under it have it at {row[off].X:0} to {row[off].Right:0}: they don't line up."),
                    "size each column alike in the header and the rows (the same Width(), or Share() with the same weights), or lay the table out as a Grid()."));
                return;
            }
        }

        private bool TableRow(in ElementInfo k, out int cells)
        {
            cells = 0;
            if (k.Layout.Direction != Axis.Row || k.Layout.Wrap || k.Layout.Absolute) return false;
            cells = Cells(k.Id);
            return cells >= 3;
        }

        private int Cells(int row)
        {
            int n = 0;
            for (int c = tree.InspectFirstChild(row); c >= 0; c = tree.InspectNextSibling(c))
                if (tree.TryInspect(c, out ElementInfo k) && !k.Layout.Absolute && k.Paint.Opacity > 0.01f) n++;
            return n;
        }

        private List<RectF> CellBounds(int row)
        {
            var list = new List<RectF>();
            for (int c = tree.InspectFirstChild(row); c >= 0; c = tree.InspectNextSibling(c))
                if (tree.TryInspect(c, out ElementInfo k) && !k.Layout.Absolute && k.Paint.Opacity > 0.01f) list.Add(k.Bounds);
            return list;
        }

        private int CellId(int row, int index)
        {
            for (int c = tree.InspectFirstChild(row); c >= 0; c = tree.InspectNextSibling(c))
                if (tree.TryInspect(c, out ElementInfo k) && !k.Layout.Absolute && k.Paint.Opacity > 0.01f && index-- == 0) return c;
            return row;
        }

        private void Unkeyed()
        {
            for (int i = 0; i < _kids.Count; i++)
            {
                ElementInfo a = _kids[i];
                if (a.SourceFile == null || a.KeyText.Length > 0) continue;
                int same = 0;
                bool first = true;
                for (int j = 0; j < _kids.Count; j++)
                {
                    ElementInfo b = _kids[j];
                    if (b.SourceLine != a.SourceLine || b.SourceFile != a.SourceFile) continue;
                    if (b.KeyText.Length > 0) { same = 0; break; } // keyed from the same line: the app chose
                    if (j < i) first = false;
                    same++;
                }
                if (same >= 3 && first)
                    problems.Add(Problem(tree, a, "unkeyed",
                        $"and {same - 1} siblings come from one line with no Key(): when one is added, removed or moved, the rest take its state (focus, hover, text, motion) by place.",
                        "give each .Key(id) with something of the item's own (an id, a name), not its index."));
            }
        }

        private const float TileHeight = 40;

        private void LoneItem(in ElementInfo e)
        {
            if (_kids.Count < 4) return;
            int lines = 1, firstLine = 0, lastLine = 0;
            float top = _kids[0].Bounds.Y;
            foreach (ElementInfo k in _kids)
            {
                if (k.Layout.Absolute) continue;
                if (k.Bounds.Y > top + 1)
                {
                    if (lines == 1) firstLine = lastLine;
                    lines++;
                    lastLine = 0;
                    top = k.Bounds.Y;
                }
                lastLine++;
            }
            if (lines == 1) return;
            if (lines == 2) firstLine = _kids.Count - lastLine;
            // Tiles, not words: chips, tags and buttons wrap as text does, and one alone on a line reads fine.
            // A caption after them is text, not a tile.
            if (lastLine == 1 && firstLine >= 3 && _kids[^1].Bounds.Height >= TileHeight && _kids[0].Bounds.Height >= TileHeight
                && (_kids[^1].Flags & ElementFlags.Text) == 0 && !e.Layout.Balance)
                problems.Add(Problem(tree, _kids[^1], "lone-item",
                    $"is alone on the last line of {ElementInspection.Describe(in e)}{At(e)}, under lines of {firstLine}.",
                    "balance the lines (WrapItems(balance: true)), use a Grid() of Fr columns, or let the items Grow() to fill each line."));
        }

        private void CellFill()
        {
            float widest = 0;
            foreach (ElementInfo k in _kids)
                if (k.Layout.ColumnSpan <= 1 && !k.Layout.Absolute) widest = MathF.Max(widest, k.Bounds.Width);
            foreach (ElementInfo k in _kids)
                if (k.Layout.Width.Kind == SizeKind.Fixed && k.Layout.ColumnSpan <= 1 && k.Bounds.Width < widest * 0.85f)
                    problems.Add(Problem(tree, k, "cell-fill",
                        $"is {k.Bounds.Width:0} px wide (its Width({k.Layout.Width.Value:0})) in a grid whose cells are {widest:0} px.",
                        "drop the Width() and let the cell size it (FillWidth()), or MaxWidth() it."));
        }

        // A box drawn apart from what's behind it (its own fill or a border) whose text starts at its very edge.
        private void Card(in ElementInfo e, ColorF behind, ColorF background)
        {
            // Rules over and under a row, or beside a quote (borders on two opposite sides at most) draw lines, not a box:
            // text runs to the row's ends as a table's does.
            System.Numerics.Vector4 sides = e.Paint.BorderSides;
            bool ruleOnly = sides != default && (sides.Y == 0 && sides.W == 0 || sides.X == 0 && sides.Z == 0);
            bool drawn = e.Paint.BorderWidth > 0 && e.Paint.BorderColor.A > 0.1f && !ruleOnly
                || e.Paint.Fill.A > 0.1f && background.Contrast(behind) > 1.08;
            if (!drawn || e.Bounds.Width < 48 || e.Bounds.Height < 24 || (e.Flags & ElementFlags.Clickable) != 0 || IsEditor(e.Role)) return;
            // Past the edge of a box that doesn't clip: drawn over the box's border and what's beside it. A box that
            // clips or scrolls is cut-off's.
            if ((e.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) == 0)
                foreach (ElementInfo k in _kids)
                {
                    if (k.Layout.Absolute || (k.Flags & ElementFlags.Popup) != 0) continue;
                    float over = OverflowingContent(tree, k, e.Bounds);
                    if (over > 1)
                    {
                        ElementInfo at = Spiller(k, e.Bounds) is int sp && tree.TryInspect(sp, out ElementInfo inner) ? inner : k;
                        problems.Add(Problem(tree, at, "spills",
                            $"runs {over:0} px past the edge of {ElementInspection.Describe(in e)}{At(e)}, which it sits on.",
                            "let it wrap (Wrap()) or shrink (Shrink(), Ellipsis()), or give the box more room at this size."));
                        return;
                    }
                }
            int text = -1;
            float inset = TextInset(e.Id, e.Bounds, depth: 0, Band(e), ref text);
            if (inset < 2 && tree.TryInspect(text, out ElementInfo near))
                problems.Add(Problem(tree, e, "no-padding",
                    $"has {ElementInspection.Describe(in near)}{At(near)} {MathF.Max(0, inset):0} px from its edge.",
                    "give it Padding() (12 to 16 is usual for a card), or the text a margin of its own."));
        }

        // The innermost text or control that runs past the box: the one to wrap or shrink.
        private int? Spiller(in ElementInfo e, RectF box)
        {
            for (int c = tree.InspectFirstChild(e.Id); c >= 0; c = tree.InspectNextSibling(c))
                if (tree.TryInspect(c, out ElementInfo k) && OverflowingContent(tree, k, box) > 1)
                    return (k.Flags & (ElementFlags.Clips | ElementFlags.Scrolls)) != 0 ? k.Id : Spiller(k, box) ?? k.Id;
            return null;
        }

        // A row filled without a border as wide as the column it's in, one of a stack of lines: a diff's added line, a
        // highlighted row. Its text runs to its top and bottom as the line before and after it does; only its ends
        // need room.
        private bool Band(in ElementInfo e)
        {
            if (e.Paint.BorderWidth > 0 && e.Paint.BorderColor.A > 0.1f || !tree.TryInspect(e.Parent, out ElementInfo column))
                return false;
            Edges pad = column.Layout.Padding;
            return e.Layout.Direction == Axis.Row && column.Layout.Direction == Axis.Column && !column.Layout.Wrap
                && MathF.Abs(e.Bounds.X - (column.Bounds.X + pad.Left)) < 1
                && MathF.Abs(e.Bounds.Right - (column.Bounds.Right - pad.Right)) < 1;
        }

        // How close any text drawn inside comes to the box's left, top or right edge (a band's left or right): where its glyphs start, past
        // its own padding. Stops at boxes drawn on their own (a nested card judges its own text).
        private float TextInset(int id, RectF box, int depth, bool band, ref int text)
        {
            float least = float.MaxValue;
            if (depth > 6) return least;
            for (int c = tree.InspectFirstChild(id); c >= 0; c = tree.InspectNextSibling(c))
            {
                if (!tree.TryInspect(c, out ElementInfo k) || k.Paint.Opacity <= 0.01f || k.Layout.Absolute) continue;
                if (k.Paint.Fill.A > 0.1f || k.Paint.BorderWidth > 0 || (k.Flags & (ElementFlags.Clickable | ElementFlags.Scrolls)) != 0) continue;
                if ((k.Flags & ElementFlags.Text) != 0 && k.Text is { Length: > 0 } && k.TextWidth > 0)
                {
                    Edges p = k.Layout.Padding;
                    // Where its glyphs start: a right-aligned line number's are at the end of its box, not its left.
                    float room = k.Bounds.Width - p.Left - p.Right - k.TextWidth;
                    float shift = k.TextAlign switch
                    {
                        TextAlign.End => MathF.Max(0, room),
                        TextAlign.Center => MathF.Max(0, room / 2),
                        _ => 0,
                    };
                    float left = k.Bounds.X + p.Left + shift - box.X;
                    float inset = band ? left : MathF.Min(left, k.Bounds.Y + p.Top - box.Y);
                    // Right-aligned text ends at its box's right. Text ending past it, a long line in a view scrolling
                    // sideways, is cut off or spills, which other checks judge, not text at the edge.
                    float end = k.Bounds.Right - p.Right;
                    bool atRight = end >= box.Right - 0.5f && end <= box.Right + 0.5f;
                    if (atRight && k.TextWidth >= k.Bounds.Width - p.Left - p.Right - 1)
                        inset = MathF.Min(inset, box.Right - (k.Bounds.Right - p.Right));
                    if (inset < least) { least = inset; text = k.Id; }
                }
                else
                {
                    int t = -1;
                    float inset = TextInset(k.Id, box, depth + 1, band, ref t);
                    if (inset < least) { least = inset; text = t; }
                }
            }
            return least;
        }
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
