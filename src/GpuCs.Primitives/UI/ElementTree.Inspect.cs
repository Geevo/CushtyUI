using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// What an element is, for an inspector: set from what it was described with and how it was laid out.
/// </summary>
[Flags]
public enum ElementFlags
{
    None = 0,
    Text = 1 << 0,
    Clickable = 1 << 1,
    Scrolls = 1 << 2,
    Virtual = 1 << 3,
    StickToEnd = 1 << 4,
    ShowOnHover = 1 << 5,
    AlphaGroup = 1 << 6,
    TransformGroup = 1 << 7,
    Popup = 1 << 8,
    Draggable = 1 << 9,
    Animated = 1 << 10,
    Disabled = 1 << 11,
    Inert = 1 << 12,
    Clips = 1 << 13,
    Focused = 1 << 14,
    Hovered = 1 << 15,
    /// <summary>Text that ends in "…" where it doesn't fit, so it may be wider than its box.</summary>
    Ellipsis = 1 << 16,
    /// <summary>An icon (<c>ui.Icon</c>): a path drawn in the text colour.</summary>
    Icon = 1 << 17,
    /// <summary>A dialog: while it's open, what's outside it takes no clicks.</summary>
    Modal = 1 << 18,
    /// <summary>The pointer goes through it to what's under (<c>HitTest(false)</c>, or a box round it).</summary>
    NoHit = 1 << 19,
}

/// <summary>
/// One element of a window's tree as an inspector shows it. <see cref="Id"/> is the element's place in the tree
/// (stable while it lives; its visual is <c>Id + 1</c>). <see cref="SourceFile"/> and <see cref="SourceLine"/> are the
/// app's call that described it and <see cref="SourceMember"/> the method it was in; a control's inner parts have
/// none (their nearest ancestor with one says where). <see cref="TextWidth"/> and <see cref="TextHeight"/> are what its
/// text takes laid out (its widest line and all its lines), 0 without text, and <see cref="TextAlign"/> where its lines
/// sit across its box. <see cref="Extras"/> holds the paint few elements have.
/// </summary>
public readonly record struct ElementInfo(
    int Id,
    int Parent,
    int Depth,
    long Key,
    string Kind,
    RectF Bounds,
    LayoutStyle Layout,
    PaintStyle Paint,
    Role Role,
    string? Label,
    string? Text,
    string? Tooltip,
    ElementFlags Flags,
    string? SourceFile,
    int SourceLine,
    string? SourceMember,
    float TextWidth = 0,
    float TextHeight = 0,
    float FontSize = 0,
    RectF LayoutBounds = default,
    TextAlign TextAlign = TextAlign.Start,
    KeyChord Shortcut = default,
    PaintExtras Extras = default)
{
    /// <summary>
    /// The source file as shown: relative to the folder above the framework's <c>src</c> when it's in it.
    /// </summary>
    public string? SourceShort => SourceFile is { } file ? ElementInspection.ShortPath(file) : null;

    /// <summary>
    /// The element's key as described: <c>#3</c> for <c>Key(3)</c>, <c>#3L</c> for a long, <c>"…"</c> for a string
    /// (only its hash is kept), empty when it has none (it is matched by its place among its siblings).
    /// </summary>
    public string KeyText => ElementInspection.KeyText(Key);
}

/// <summary>
/// One thing an element does when used: <see cref="Input"/> what a person does ("click", "Ctrl+S anywhere", "Escape
/// inside"), <see cref="Runs"/> the command it runs (its method's name) or, for what a control does by itself, empty,
/// and <see cref="From"/> the element that set it up, whose line says where.
/// </summary>
public readonly record struct ElementAction(string Input, string Runs, int From);

/// <summary>A window's element tree as an inspector reads it, whatever the app's message type.</summary>
public interface IElementInspector
{
    /// <summary>
    /// What <paramref name="id"/> does when used, added to <paramref name="into"/>: what it and its parts (the elements
    /// inside it no line of the app made) run on a click, a key, a drop and the rest, then the keys bound by what it's
    /// in, which it takes while the focus is in it.
    /// </summary>
    void InspectActions(int id, List<ElementAction> into);

    /// <summary>Changes whenever the tree is described again: read it again when it moves on.</summary>
    int InspectVersion { get; }

    /// <summary>The root (0) once the tree has one, else -1.</summary>
    int InspectRoot { get; }

    /// <summary>The first child of <paramref name="id"/>, or -1. Popups are children of what they belong to.</summary>
    int InspectFirstChild(int id);

    /// <summary>The next sibling of <paramref name="id"/>, or -1.</summary>
    int InspectNextSibling(int id);

    /// <summary>The element <paramref name="id"/>, if it lives.</summary>
    bool TryInspect(int id, out ElementInfo info);

    /// <summary>The element a hit-tested visual belongs to, or -1.</summary>
    int ElementOfVisual(int visualId);

    /// <summary>The window's colour where no element fills: the theme's background.</summary>
    ColorF InspectBackground { get; }

    /// <summary>
    /// Outlines <paramref name="id"/> in the window, over everything and never hit by the pointer, where it is
    /// presented now (scrolled and moved); -1 takes the outline away. Call <see cref="RefreshHighlight"/> as what's
    /// presented changes (a scroll) to keep it on the element.
    /// </summary>
    void Highlight(int id);

    /// <summary>Moves the outline to where its element is presented now, if that changed.</summary>
    void RefreshHighlight();
}

/// <summary>Helpers shared by inspectors.</summary>
public static class ElementInspection
{
    /// <summary>The visual id of the inspector's outline: at the top of the range no element uses, never hit.</summary>
    public const int HighlightVisualId = Compositor.InertVisualIds + 1;

    /// <summary>
    /// A key as described: <c>#3</c> for <c>Key(3)</c>, <c>#3L</c> for a long, <c>"…"</c> for a string (only its hash
    /// is kept), empty for none. Morph keys are kept the same way.
    /// </summary>
    public static string KeyText(long key) => ((ulong)key >> 62) switch
    {
        1 => "#" + (int)(uint)key,
        3 => "#" + (key & 0x3FFF_FFFF_FFFF_FFFFL) + "L",
        2 => "\"…\"",
        _ => "",
    };

    /// <summary>
    /// <paramref name="file"/> relative to the folder above the framework's <c>src</c>, when it's in it.
    /// </summary>
    public static string ShortPath(string file)
    {
        string root = Ui<NoMessage>.SourceRoot;
        if (root.Length > 0 && file.StartsWith(root, StringComparison.Ordinal))
        {
            return file[root.Length..];
        }
        // An app outside gpu-cs's tree: relative to where it was run from, its project folder.
        string here = Environment.CurrentDirectory;
        if (here.Length > 1 && file.Length > here.Length + 1 && file.StartsWith(here, StringComparison.Ordinal)
            && file[here.Length] is '/' or '\\')
        {
            return file[(here.Length + 1)..];
        }

        return file.StartsWith("/_/", StringComparison.Ordinal) ? file[3..] : file;
    }

    /// <summary>
    /// What the element is and what it says or is labelled, as an inspector's row reads: <c>Tab 'general'</c>,
    /// <c>Text "CHANNELS"</c>, <c>Button "Send"</c>. Text is cut at its first line and 32 characters.
    /// </summary>
    public static string Describe(in ElementInfo info)
    {
        var builder = new System.Text.StringBuilder(info.Kind);
        if (info.Text is { Length: > 0 } text)
        {
            ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
            int lineBreak = trimmed.IndexOfAny('\n', '\r');
            if (lineBreak >= 0)
            {
                trimmed = trimmed[..lineBreak];
            }

            bool cut = trimmed.Length > 32;
            builder.Append(" \"").Append(cut ? trimmed[..32] : trimmed).Append(cut ? "…\"" : "\"");
        }
        else if (info.Label is { Length: > 0 } label)
        {
            builder.Append(" '").Append(label).Append('\'');
        }

        return builder.ToString();
    }

    /// <summary>
    /// The tree from <paramref name="id"/> down <paramref name="depth"/> levels as indented text, one element a line:
    /// what it is, its bounds, its flags, its key and where the app described it,
    /// <c>Button "Send" [812,640 64x32] clickable #3 · Composer · samples/Gallery/Pages/Chat.cs:612</c>. Written to be
    /// read in few tokens: a source file or method the same as the line above it gives is left out (<c>:614</c>),
    /// motion is shown only where it changes from the parent's (<c>snap</c>, <c>animated</c>), and a control's inner
    /// parts, which the app didn't describe and have no role or name, are counted on the control's line (<c>+3
    /// parts</c>) unless <paramref name="parts"/> asks for them.
    /// </summary>
    public static string Dump(IElementInspector tree, int id = 0, int depth = int.MaxValue, bool parts = false)
    {
        var builder = new System.Text.StringBuilder();
        if (!tree.TryInspect(id, out ElementInfo top))
        {
            return "";
        }

        bool parentAnimated = !tree.TryInspect(top.Parent, out ElementInfo parent)
            || (parent.Flags & ElementFlags.Animated) != 0;
        Append(tree, builder, top, top.Depth, depth, parts, new Above(null, null, parentAnimated));
        return builder.ToString();
    }

    // What the nearest line above said, so a line repeats none of it.
    private readonly record struct Above(string? File, string? Member, bool Animated);

    private static void Append(
        IElementInspector tree,
        System.Text.StringBuilder builder,
        in ElementInfo element,
        int topDepth,
        int depth,
        bool parts,
        Above above)
    {
        builder.Append(' ', (element.Depth - topDepth) * 2).Append(Describe(in element));
        RectF bounds = element.Bounds;
        builder.Append(FormattableString.Invariant(
            $" [{bounds.X:0.#},{bounds.Y:0.#} {bounds.Width:0.#}x{bounds.Height:0.#}]"));
        bool animated = (element.Flags & ElementFlags.Animated) != 0;
        ElementFlags flags = element.Flags & ~(ElementFlags.Text | ElementFlags.Ellipsis | ElementFlags.Animated);
        string motion = "";
        if (animated != above.Animated)
        {
            motion = animated ? "animated" : "snap";
        }

        if (flags != ElementFlags.None || motion.Length > 0)
        {
            builder.Append(' ');
            if (flags != ElementFlags.None)
            {
                builder.Append(flags.ToString().ToLowerInvariant().Replace(", ", ","));
            }

            if (motion.Length > 0)
            {
                builder.Append(flags != ElementFlags.None ? "," : "").Append(motion);
            }
        }

        bool expand = element.Depth - topDepth < depth;
        int hidden = 0;
        if (expand && !parts)
        {
            for (int childId = tree.InspectFirstChild(element.Id);
                childId >= 0;
                childId = tree.InspectNextSibling(childId))
            {
                if (!Described(tree, childId))
                {
                    hidden += Count(tree, childId);
                }
            }
        }

        string key = element.KeyText;
        if (key == "\"…\"")
        {
            key = ""; // a string key keeps only its hash: "…" says nothing an agent can use
        }

        bool any = false;
        if (key.Length > 0)
        {
            builder.Append("  ").Append(key);
            any = true;
        }

        string? member = element.SourceMember is { Length: > 0 } named ? named : null;
        bool newFile = element.SourceFile != null && element.SourceFile != above.File;
        if (member != null && (member != above.Member || newFile))
        {
            builder.Append(any ? " · " : "  ").Append(member);
            any = true;
        }

        if (element.SourceFile != null)
        {
            builder.Append(any ? " · " : "  ");
            if (element.SourceFile != above.File)
            {
                builder.Append(ShortPath(element.SourceFile));
            }

            builder.Append(':').Append(element.SourceLine);
        }

        if (hidden > 0)
        {
            builder.Append(hidden == 1 ? "  +1 part" : $"  +{hidden} parts");
        }

        if (!expand && tree.InspectFirstChild(element.Id) >= 0 && element.Text is not { Length: > 0 })
        {
            Says(tree, builder, element.Id);
        }

        builder.Append('\n');
        if (!expand)
        {
            return;
        }

        string? nextMember = element.SourceFile != null ? member : member ?? above.Member;
        var next = new Above(element.SourceFile ?? above.File, nextMember, animated);
        var children = new List<ElementInfo>();
        for (int childId = tree.InspectFirstChild(element.Id);
            childId >= 0;
            childId = tree.InspectNextSibling(childId))
        {
            if ((parts || Described(tree, childId)) && tree.TryInspect(childId, out ElementInfo child))
            {
                children.Add(child);
            }
        }
        // A loop's rows come from one line: the first few and the last say what they are, the rest are counted.
        for (int i = 0; i < children.Count;)
        {
            int run = 1;
            while (i + run < children.Count
                && children[i].SourceFile != null
                && children[i + run].SourceFile == children[i].SourceFile
                && children[i + run].SourceLine == children[i].SourceLine)
            {
                run++;
            }

            if (run <= FoldAfter + 2)
            {
                for (int item = 0; item < run; item++)
                {
                    Append(tree, builder, children[i + item], topDepth, depth, parts, next);
                }
            }
            else
            {
                for (int item = 0; item < FoldAfter; item++)
                {
                    Append(tree, builder, children[i + item], topDepth, depth, parts, next);
                }

                builder.Append(' ', (children[i].Depth - topDepth) * 2)
                  .Append("… ").Append(run - FoldAfter - 1).Append(" more from :").Append(children[i].SourceLine);
                int room = 80;
                int left = 0;
                for (int item = FoldAfter; item < run - 1; item++)
                {
                    ElementInfo folded = children[i + item];
                    string? name = null;
                    if (folded.Label is { Length: > 0 } label)
                    {
                        name = label;
                    }
                    else if (folded.Text is { Length: > 0 } text)
                    {
                        name = text;
                    }

                    if (name is null || name.Length + 3 > room)
                    {
                        left++;
                        continue;
                    }

                    builder.Append(room == 80 ? ": '" : ", '").Append(name).Append('\'');
                    room -= name.Length + 4;
                }

                if (left > 0 && room < 80)
                {
                    builder.Append(", +").Append(left);
                }

                builder.Append('\n');
                Append(tree, builder, children[i + run - 1], topDepth, depth, parts, next);
            }

            i += run;
        }
    }

    // How many of a loop's rows a tree prints before counting the rest (and then the last).
    private const int FoldAfter = 3;

    // What a container cut off by the depth says inside it, so a row reads as its content: > "Pro plan" "$12/mo" +2.
    private static void Says(IElementInspector tree, System.Text.StringBuilder builder, int id)
    {
        int shown = 0;
        int more = 0;
        int room = 60;
        builder.Append("  >");
        Walk(tree.InspectFirstChild(id));
        if (shown == 0)
        {
            builder.Length -= 3;
            return;
        }

        if (more > 0)
        {
            builder.Append(" +").Append(more);
        }

        void Walk(int child)
        {
            for (; child >= 0; child = tree.InspectNextSibling(child))
            {
                if (!tree.TryInspect(child, out ElementInfo element))
                {
                    continue;
                }

                string? say = null;
                if (element.Text is { Length: > 0 } text)
                {
                    say = text.Trim();
                }
                else if (element.Role != Role.None)
                {
                    say = element.Label;
                }

                if (say is { Length: > 0 })
                {
                    int lineBreak = say.IndexOfAny(['\n', '\r']);
                    if (lineBreak >= 0)
                    {
                        say = say[..lineBreak];
                    }

                    if (say.Length > 24)
                    {
                        say = say[..24] + "…";
                    }

                    if (room >= say.Length || shown == 0)
                    {
                        builder.Append(" \"").Append(say).Append('"');
                        shown++;
                        room -= say.Length + 3;
                    }
                    else
                    {
                        more++;
                    }

                    continue;
                }

                Walk(tree.InspectFirstChild(child));
            }
        }
    }

    // Whether the app described this element or anything in it, or it is something a person operates or reads by
    // name (a title bar's Close button): what's left are a control's own parts, its icon, its track, its indicator.
    internal static bool Described(IElementInspector tree, int id)
    {
        if (tree.TryInspect(id, out ElementInfo element)
            && (element.SourceFile != null || element.Label is { Length: > 0 }))
        {
            return true;
        }

        for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
        {
            if (Described(tree, child))
            {
                return true;
            }
        }

        return false;
    }

    internal static int Count(IElementInspector tree, int id)
    {
        int count = 1;
        for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
        {
            count += Count(tree, child);
        }

        return count;
    }

    /// <summary>
    /// Where the app described <paramref name="id"/>, "samples/Gallery/Pages/Chat.cs:612 in Composer", or for a
    /// control's inner part where the control was; <paramref name="at"/> is the element that has the line. Null when
    /// none has one.
    /// </summary>
    public static string? SourceOf(IElementInspector tree, int id, out ElementInfo at)
    {
        for (int node = id; node >= 0 && tree.TryInspect(node, out at); node = at.Parent)
        {
            if (at.SourceFile != null)
            {
                string inMember = at.SourceMember is { Length: > 0 } member ? $" in {member}" : "";
                return $"{ShortPath(at.SourceFile)}:{at.SourceLine}{inMember}";
            }
        }

        at = default;
        return null;
    }

    private struct NoMessage;
}

public sealed partial class ElementTree<TMsg> : IElementInspector
{
    private readonly record struct SourceRef(string? File, int Line, string? Member);

    private int _highlight = -1;
    private RectF _highlightAt;
    private bool _highlightShown;

    public int InspectVersion => (int)_generation;

    public int InspectRoot => NodeCount > 0 && _nodes[0].Alive ? 0 : -1;

    public int InspectFirstChild(int id) => Lives(id) ? _nodes[id].FirstChild : -1;

    public int InspectNextSibling(int id) => Lives(id) ? _nodes[id].NextSibling : -1;

    private bool Lives(int id) => id >= 0 && id < _nodes.Length && _nodes[id].Alive;

    public int ElementOfVisual(int visualId) => Lives(visualId - 1) ? visualId - 1 : -1;

    public ColorF InspectBackground => _theme.Background;

    public bool TryInspect(int id, out ElementInfo info)
    {
        info = default;
        if (!Lives(id))
        {
            return false;
        }

        ref Node node = ref _nodes[id];
        int depth = 0;
        for (int ancestor = node.Parent; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            depth++;
        }

        ElementFlags flags = ElementFlags.None;
        if (node.HasText)
        {
            flags |= ElementFlags.Text;
        }

        if (node.SentPathId != 0)
        {
            flags |= ElementFlags.Icon;
        }

        if (node.HasClick)
        {
            flags |= ElementFlags.Clickable;
        }
        // A table's header moves sideways with a body that scrolls both ways, so what runs past it scrolls into view
        // too.
        if (node.Layout.Scroll != ScrollMode.None
            || node.Layout.ScrollsItself != ScrollMode.None
            || (node.Part == ControlPart.TableHeader && node.SentScrollFollow != 0))
        {
            flags |= ElementFlags.Scrolls;
        }

        if (node.Layout.Clip)
        {
            flags |= ElementFlags.Clips;
        }

        if (node.Virtual)
        {
            flags |= ElementFlags.Virtual;
        }

        if (node.Layout.StickToEnd)
        {
            flags |= ElementFlags.StickToEnd;
        }

        if (node.Paint.ShowOnHover)
        {
            flags |= ElementFlags.ShowOnHover;
        }

        if (node.AlphaGroup)
        {
            flags |= ElementFlags.AlphaGroup;
        }

        if (node.TransformGroup)
        {
            flags |= ElementFlags.TransformGroup;
        }

        if (node.Overlay)
        {
            flags |= ElementFlags.Popup;
        }

        if (node.Draggable)
        {
            flags |= ElementFlags.Draggable;
        }

        if (node.Animated)
        {
            flags |= ElementFlags.Animated;
        }

        if (node.Disabled)
        {
            flags |= ElementFlags.Disabled;
        }

        if (node.Inert)
        {
            flags |= ElementFlags.Inert;
        }

        if (node.Modal)
        {
            flags |= ElementFlags.Modal;
        }

        if (node.NoHit)
        {
            flags |= ElementFlags.NoHit;
        }

        if (FocusedVisualId == id + 1)
        {
            flags |= ElementFlags.Focused;
        }

        if (HoveredVisualId == id + 1)
        {
            flags |= ElementFlags.Hovered;
        }

        TextLayout? layout = node.HasText ? _texts[id] : null;
        if (layout is { Style.Ellipsis: true })
        {
            flags |= ElementFlags.Ellipsis;
        }

        info = new ElementInfo(
            id,
            node.Parent,
            depth,
            node.Key,
            KindOf(id),
            PresentedBounds(id),
            node.Layout,
            node.Paint,
            node.Role,
            _labels[id],
            layout?.Text.ToString(),
            _tooltips[id],
            flags,
            _sources[id].File,
            _sources[id].Line,
            _sources[id].Member,
            layout?.Width ?? 0,
            layout?.Height ?? 0,
            layout?.Style.Size ?? 0,
            node.Rect,
            layout?.Style.Align ?? TextAlign.Start,
            node.HasClick ? node.Shortcut : default,
            node.HasExtras ? _extras[id] : default);
        return true;
    }

    /// <inheritdoc/>
    public void InspectActions(int id, List<ElementAction> into)
    {
        if ((uint)id >= (uint)_nodes.Length || !_nodes[id].Alive)
        {
            return;
        }

        if (_nodes[id].Disabled)
        {
            into.Add(new("nothing: it's disabled", "", id));
            return;
        }

        ActionsOf(id, into, own: true);
        for (int above = _nodes[id].Parent; above >= 0; above = _nodes[above].Parent)
        {
            KeysOf(above, into, " inside");
        }
    }

    // What one element runs, and with own, what its parts do: those inside it no line of the app described.
    private void ActionsOf(int index, List<ElementAction> into, bool own)
    {
        ref Node node = ref _nodes[index];
        if (node.WindowPart != WindowPart.None)
        {
            into.Add(new(WindowPartAction(node.WindowPart), "", index));
        }
        else if (node.HasClick)
        {
            // Space presses what has the focus, Enter all but a checkbox or radio button (Enter is the dialog's)
            string press = node.Role is Role.Checkbox or Role.RadioButton ? "click or Space" : "click, Space or Enter";
            string click = IsFocusable(index) ? press : "click";
            into.Add(new(click, ActionName(ClickRuns(index)), index));
            if (!node.Shortcut.IsNone)
            {
                into.Add(new(node.Shortcut + " anywhere", ActionName(_clicks[index]), index));
            }
        }

        if (node.HasInput)
        {
            ref InputDesc<TMsg> input = ref _inputs[index];
            AddIf(into, input.HasDoubleClick, "double-click", input.DoubleClick, index);
            AddIf(into, input.Text != null, "typing", input.TextMessage, index);
            AddIf(into, input.Step != null, "arrow keys", input.StepMessage, index);
            AddIf(into, input.Drag != null, "drag", input.DragMessage, index);
            AddIf(into, input.Wheel != null, "wheel", input.WheelMessage, index);
            AddIf(into, input.Move != null, "pointer move", input.MoveMessage, index);
            AddIf(into, input.HasFocusChange, "focus in or out", input.FocusChange, index);
        }

        KeysOf(index, into, "");
        AddIf(into, node.HasMiddleClick, "middle-click", _middleClicks[index], index);
        AddIf(into, node.HasContextMenu, "right-click, Menu or Shift+F10", _contextMenus[index], index);
        AddIf(into, node.HasChange, "text edited", _changes[index], index);
        AddIf(into, node.HasDismiss, "Escape or a click outside", _dismiss[index], index);
        AddIf(into, node.HasDrop, "a drag dropped on it", _drops[index], index);
        AddIf(into, node.HasFileDrop, "files or text dropped from another app", _fileDrops[index], index);
        AddIf(into, node.HasSelectAll, "Ctrl+A", _selectAlls[index], index);
        AddIf(into, node.HasCopy, "Ctrl+C", _copies[index], index);
        AddIf(into, node.HasRichLink, "Ctrl+K or Ctrl+click on a link", _richLinks[index], index);
        AddIf(into, _scrollWatchers.Contains(index), "scrolled", _scrolled[index], index);
        if (_editors[index] != null)
        {
            string edits = node.ReadOnly ? "selecting and copying its text (read-only)" : "typing edits its text";
            into.Add(new(edits, "", index));
        }

        if (node.Draggable)
        {
            into.Add(new("drag it elsewhere", "", index));
        }

        if (!own)
        {
            return;
        }

        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_sources[child].File == null && _labels[child] is not { Length: > 0 } && !_nodes[child].Disabled)
            {
                ActionsOf(child, into, own: true);
            }
        }
    }

    // The keys an element binds with OnKey, each as its chord with what's after it ("Escape inside").
    private void KeysOf(int index, List<ElementAction> into, string where)
    {
        if (!_nodes[index].HasInput)
        {
            return;
        }

        ref InputDesc<TMsg> input = ref _inputs[index];
        // the bindings are kept last first: listed as the page binds them
        int first = into.Count;
        for (int binding = input.KeyBindings; binding > 0; binding = _renderKeyBindings[binding - 1].Next)
        {
            ref KeyBinding<TMsg> bound = ref _renderKeyBindings[binding - 1];
            into.Add(new(bound.Chord + where, ActionName(bound.Message), index));
        }

        into.Reverse(first, into.Count - first);

        if (input.Key != null)
        {
            into.Add(new("any key" + where, ActionName(input.KeyMessage), index));
        }
    }

    private static void AddIf(List<ElementAction> into, bool has, string input, TMsg message, int from)
    {
        if (has)
        {
            into.Add(new(input, ActionName(message), from));
        }
    }

    private static string WindowPartAction(WindowPart part) => part switch
    {
        WindowPart.TitleBar => "drag moves the window, double-click maximizes, right-click opens its menu",
        WindowPart.Minimize => "click minimizes the window",
        WindowPart.Maximize => "click maximizes or restores the window",
        WindowPart.Close => "click closes the window",
        WindowPart.Menu => "click opens the window menu",
        _ => part.ToString(),
    };

    // A message as an inspector names it: a command by its method, anything else as it prints.
    // A click's message: its own, or for one only its control hears, the control's, which it may send.
    private TMsg ClickRuns(int index)
    {
        bool quiet = _nodes[index].HasInput && _inputs[index].ClickIsQuiet;
        int around = quiet ? ControlAround(index) : -1;
        return around >= 0 ? _inputs[around].ControlMessage : _clicks[index];
    }

    private static string ActionName(TMsg message)
    {
        if (message is Command command)
        {
            return command.Name ?? (command.IsSet ? "a command made without [Command]" : "");
        }

        return message.ToString() ?? "";
    }

    // A name for what the element is: the control part it is, else what it holds or how it lays out.
    private string KindOf(int index)
    {
        ref Node node = ref _nodes[index];
        if (node.Part != ControlPart.None)
        {
            return node.Part.ToString();
        }

        if (index == 0)
        {
            return "Root";
        }
        // A control made as one element (a button is a text with a click): what it is to the user.
        if (node.Role is not (Role.None or Role.Text or Role.Group or Role.Decoration or Role.Image))
        {
            return node.Role.ToString();
        }

        if (node.HasInput && _inputs[index].Step != null)
        {
            return "Slider"; // a row of track and knob that steps with the keys
        }

        if (node.IsSpan)
        {
            return "Span";
        }

        if (node.IsParagraph)
        {
            return "Paragraph";
        }

        if (_editors[index] != null)
        {
            return "TextField";
        }

        if (node.HasText)
        {
            return "Text";
        }

        if (_images[index] != null)
        {
            return "Image";
        }

        if (node.SentPathId != 0)
        {
            return "Icon";
        }

        if (node.SentPlotId != 0)
        {
            return "Plot";
        }

        if (node.Overlay)
        {
            return "Popup";
        }

        if (node.Layout.Grid)
        {
            return "Grid";
        }

        if (node.Virtual)
        {
            return "List";
        }

        if (node.FirstChild < 0)
        {
            return "Box"; // a swatch, a divider, a dot: nothing laid out in it
        }

        return node.Layout.Direction == Axis.Row ? "Row" : "Column";
    }

    // Where the element is on screen now, whole: its presented bounds, else where it would be drawn.
    private RectF PresentedBounds(int index)
    {
        ref Node node = ref _nodes[index];
        RectF bounds = node.HasSentRect ? node.SentRect : node.Rect;
        if (Snapshot == null)
        {
            return bounds;
        }

        if (Snapshot.TryGetEntry(index + 1, out PresentationSnapshot.Entry entry))
        {
            // Through a transform as without one, the whole box, not the part its clips leave: an element that
            // wasn't drawn is compared with it whole.
            if (entry.Transform != 0
                && Snapshot.TryGetToLocal(index + 1, out System.Numerics.Matrix3x2 toLocal)
                && System.Numerics.Matrix3x2.Invert(toLocal, out System.Numerics.Matrix3x2 toScreen))
            {
                return PresentationSnapshot.TransformBounds(toScreen, entry.Bounds);
            }

            return entry.Bounds;
        }

        return NotDrawnBounds(index, bounds);
    }

    // Where an element that wasn't drawn (culled, or clipped out whole) would be: its layout scrolled by the scrollers
    // above it, then moved, scaled or turned as the nearest ancestor that was drawn is, as a Translate()d column
    // moves a line pinned out of its row.
    private RectF NotDrawnBounds(int index, RectF bounds)
    {
        System.Numerics.Matrix3x2 toLocal = System.Numerics.Matrix3x2.Identity;
        bool transformFound = false;
        for (int ancestor = _nodes[index].Parent; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Layout.Scroll != ScrollMode.None
                && Snapshot!.TryGetScrollOffset(ancestor + 1, out System.Numerics.Vector2 offset))
            {
                bounds = new RectF(bounds.X - offset.X, bounds.Y - offset.Y, bounds.Width, bounds.Height);
            }

            if (!transformFound && Snapshot!.TryGetToLocal(ancestor + 1, out toLocal))
            {
                transformFound = true;
            }
        }

        if (transformFound
            && !toLocal.IsIdentity
            && System.Numerics.Matrix3x2.Invert(toLocal, out System.Numerics.Matrix3x2 toScreen))
        {
            return PresentationSnapshot.TransformBounds(toScreen, bounds);
        }

        return bounds;
    }

    public void Highlight(int id)
    {
        if (!Lives(id))
        {
            id = -1;
        }

        _highlight = id;
        if (id < 0)
        {
            if (_highlightShown)
            {
                Send(CompositorCommand.Remove(ElementInspection.HighlightVisualId, _now));
            }

            _highlightShown = false;
            return;
        }

        int visual = ElementInspection.HighlightVisualId;
        if (!_highlightShown)
        {
            Send(CompositorCommand.Create(visual, _now));
            Send(CompositorCommand.Order(visual, int.MaxValue, _now));
            var fill = new System.Numerics.Vector4(0.25f, 0.55f, 1f, 0.18f);
            var borderWidth = new System.Numerics.Vector4(1.5f, 0, 0, 0);
            var borderColor = new System.Numerics.Vector4(0.3f, 0.6f, 1f, 1f);
            Send(CompositorCommand.Set(visual, VisualProperty.Fill, fill, _now));
            Send(CompositorCommand.Set(visual, VisualProperty.BorderWidth, borderWidth, _now));
            Send(CompositorCommand.Set(visual, VisualProperty.BorderColor, borderColor, _now));
            _highlightShown = true;
            _highlightAt = default;
        }

        RefreshHighlight();
    }

    public void RefreshHighlight()
    {
        if (!_highlightShown)
        {
            return;
        }

        if (!Lives(_highlight))
        {
            Highlight(-1);
            return;
        }

        RectF at = PresentedBounds(_highlight);
        if (at == _highlightAt)
        {
            return;
        }

        _highlightAt = at;
        Send(CompositorCommand.Set(ElementInspection.HighlightVisualId, VisualProperty.Bounds,
            new System.Numerics.Vector4(at.X, at.Y, at.Width, at.Height), _now));
    }
}
