using System.Globalization;
using System.Text;
using GpuCs.Compositing;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

// The semantic tree: roles, names and states read from the element tree on demand. Nothing here runs
// per frame; it allocates the list it returns.
public sealed partial class ElementTree<TMsg>
{
    /// <inheritdoc/>
    public IReadOnlyList<SemanticNode> GetSemantics()
    {
        var list = new List<SemanticNode>();
        var name = new StringBuilder();
        if (_highWater > 0 && _nodes[0].Alive) Describe(0, -1, 0, inMenu: false, list, name);
        return list;
    }

    private int _semanticChanges;

    /// <inheritdoc/>
    public long SemanticVersion => ((long)_semanticChanges << 32) | (uint)(FocusedEditor?.Version ?? 0);

    /// <summary>
    /// A screen reader's "click" on a live, enabled clickable element: returns false if it can't be clicked;
    /// otherwise <paramref name="deliver"/> and the message to deliver (what Enter on it would). A select's button
    /// opens or closes its list instead (moving focus into it, as the keyboard does), and an option is picked.
    /// </summary>
    public bool TryActivate(int visualId, out bool deliver, out TMsg message)
    {
        int n = NodeOf(visualId);
        if (n >= 0 && _nodes[n].Alive && _nodes[n].IsSpan && !_nodes[n].Disabled && TryActivateRichLink(n, out deliver, out message)) return true;
        if (n >= 0 && _nodes[n].Alive && _nodes[n].HasClick && !_nodes[n].Disabled)
        {
            if (IsFieldClick(n))
            {
                deliver = FieldClick(n, out message);
                if (_controls[n] is IFieldPopup { IsOpen: true } popup) popup.OpenedByKey = true;
                return true;
            }
            if (IsComboClick(n))
            {
                ComboPointerDown(n, out deliver, out message);
                return true;
            }
            if (_selects[n] is { } select)
            {
                deliver = SelectClick(n, out message);
                if (select.IsOpen) select.OpenedByKey = true;
                return true;
            }
            if (IsListRow(n))
            {
                PressRow(n, chevron: false, GpuCs.Platform.KeyModifiers.None, clicks: 1, out message); // selects it, as a click does
                deliver = true;
                return true;
            }
            PrepareHeaderClick(n);
            message = Click(n);
            deliver = true;
            return true;
        }
        message = default;
        deliver = false;
        return false;
    }

    /// <summary>Sets a slider's value; <paramref name="changed"/> and its message if the value moved.</summary>
    public bool TrySetSlider(int visualId, float value, out bool changed, out TMsg message)
    {
        int n = NodeOf(visualId);
        changed = false;
        message = default;
        if (n < 0 || !_nodes[n].Alive || _nodes[n].Disabled) return false;
        if (_nodes[n].Part == ControlPart.ColorPad && _controls[n] is ColorState color)
        {
            changed = color.SetSv(value, color.Brightness); // the square's value is its saturation
            message = _clicks[n];
            return true;
        }
        if (_nodes[n].Part == ControlPart.FieldText && _controls[n] is NumberState number)
        {
            changed = number.Set(value);
            message = _clicks[n];
            _renderRequested = true;
            return true;
        }
        return false;
    }

    /// <summary>The editor of a live text field, or null.</summary>
    public TextEditor? EditorOf(int visualId)
    {
        int n = NodeOf(visualId);
        return n >= 0 && _nodes[n].Alive && !_nodes[n].Disabled ? _editors[n] : null;
    }

    /// <summary>The semantic tree as indented text (see <see cref="Semantics.Dump"/>).</summary>
    public string DumpSemantics() => Semantics.Dump(GetSemantics());

    private static bool IsLeaf(Role role) => role is Role.Text or Role.Button or Role.MenuItem or Role.Checkbox
        or Role.Switch or Role.Slider or Role.TextField or Role.Tooltip or Role.Image or Role.Link
        or Role.RadioButton or Role.Tab or Role.Option or Role.ComboBox or Role.ProgressBar or Role.CheckMenuItem
        or Role.Separator or Role.TreeItem or Role.TableCell or Role.ColumnHeader or Role.SpinButton or Role.PasswordText;

    private Role EffectiveRole(int n, bool inMenu)
    {
        ref Node node = ref _nodes[n];
        if (node.Role != Role.None) return node.Role;
        if (n == 0) return Role.Window;
        if (node.IsSpan) return node.HasClick ? Role.Link : Role.Decoration; // plain runs are part of the paragraph's text
        if (node.Overlay) return HasClickableDescendant(n) ? Role.Menu : Role.Popup;
        if (_editors[n] != null) return Role.TextField;
        if (node.HasInput && _inputs[n].Step != null) return Role.Slider;
        if (node.Virtual) return Role.List;
        if (node.Layout.Scroll != ScrollMode.None) return Role.ScrollView;
        if (node.HasClick) return inMenu ? Role.MenuItem : Role.Button;
        if (_images[n] != null || node.SentPathId != 0 || node.SentPlotId != 0) return Role.Image;
        if (node.HasText) return Role.Text;
        return Role.Group;
    }

    // The title that names a container with no Label: its first child, when that is a heading (Role.Heading), or
    // for a card (a column with a fill or border) bold text on one line, as ui.Text("Ingredients").Bold() over a
    // card's fields, starting with a letter (not a stat tile's value). -1 for none. So shot "Ingredients" group finds the card, and a screen reader hears its name.
    private int CardTitle(int n)
    {
        ref Node node = ref _nodes[n];
        if (node.Role != Role.None || _labels[n] != null || _a11y[n].LabelledBy != 0 || node.IsSpan || node.Overlay) return -1;
        int c = node.FirstChild;
        while (c >= 0 && (_nodes[c].Layout.Absolute || _nodes[c].Overlay || _nodes[c].Role == Role.Decoration)) c = _nodes[c].NextSibling;
        if (c < 0 || _nodes[c].NextSibling < 0) return -1; // a title over nothing names nothing
        ref Node first = ref _nodes[c];
        if (first.Role == Role.Heading) return c;
        if (node.Layout.Direction != Axis.Column || (node.Paint.Fill.A <= 0 && node.Paint.BorderWidth <= 0)) return -1;
        if (first.Role != Role.None || !first.HasText || first.HasClick || first.IsParagraph || _editors[c] != null) return -1;
        if (_texts[c] is not { } text || text.LineCount != 1) return -1;
        FontId font = text.Style.Font;
        if (font != FontId.Bold && font != FontId.BoldItalic) return -1;
        // A stat tile's value ("23", "82.50 ms") over its caption is not a title.
        ReadOnlySpan<char> words = text.Text.TrimStart();
        return words.Length > 0 && char.IsLetter(words[0]) ? c : -1;
    }

    private bool HasClickableDescendant(int n)
    {
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (_nodes[c].HasClick || (!_nodes[c].Overlay && HasClickableDescendant(c))) return true;
        return false;
    }

    private void Describe(int n, int parent, int depth, bool inMenu, List<SemanticNode> list, StringBuilder name)
    {
        if (_nodes[n].Inert) return; // a shut expander's body
        Role role = EffectiveRole(n, inMenu);
        if (role == Role.Decoration) return;
        // A number or password field's box is not a group: its text field carries the box's name.
        bool emit = role != Role.Group || (_labels[n] != null && _nodes[n].Part is not (ControlPart.NumberField or ControlPart.PasswordBox))
            || CardTitle(n) >= 0;
        int self = parent;
        if (emit)
        {
            self = list.Count;
            list.Add(SemanticOf(n, parent, depth, role, name, list));
            depth++;
        }
        bool childMenu = role == Role.Menu || (inMenu && role != Role.Popup);
        if (IsLeaf(role) && _nodes[n].Part is not (ControlPart.Combo or ControlPart.ChipField)) // an editable combo box holds its text
        {
            // A leaf's descendants make up its name; only popups opened from it, and a paragraph's links, appear under it.
            if (_nodes[n].IsParagraph)
                for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
                    if (_nodes[c].IsSpan && _nodes[c].HasClick) Describe(c, self, depth, inMenu: false, list, name);
            if (_nodes[n].Part == ControlPart.RichText && emit) DescribeRichLinks(n, self, depth, list, name);
            DescribePopupsUnder(n, self, depth, list, name);
            return;
        }
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            Describe(c, self, depth, childMenu, list, name);
    }

    private void DescribePopupsUnder(int n, int parent, int depth, List<SemanticNode> list, StringBuilder name)
    {
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            if (_nodes[c].Overlay) Describe(c, parent, depth, inMenu: false, list, name);
            else DescribePopupsUnder(c, parent, depth, list, name);
        }
    }

    private SemanticNode SemanticOf(int n, int parent, int depth, Role role, StringBuilder name, List<SemanticNode> list)
    {
        ref Node node = ref _nodes[n];
        var state = SemanticState.None;
        if (_focused == n) state |= SemanticState.Focused;
        if (IsFocusable(n)) state |= SemanticState.Focusable;
        if (node.Checked) state |= node.Role is Role.Tab or Role.Option or Role.TreeItem or Role.TableRow or Role.TableCell ? SemanticState.Selected : SemanticState.Checked;
        int level = 0;
        if (node.Part == ControlPart.TreeRow && _controls[n] is TreeState tree && (uint)node.OptionIndex < (uint)tree.Count)
        {
            TreeRow row = tree.Rows[node.OptionIndex];
            level = row.Depth + 1;
            if (row.HasChildren) state |= SemanticState.Expandable | (row.Expanded ? SemanticState.Expanded : 0);
        }
        if (node.Modal && n == TopModal()) state |= SemanticState.Modal;
        if (_hovered == n) state |= SemanticState.Hovered;
        if (_pressed == n) state |= SemanticState.Pressed;
        if (node.ShowsPlaceholder) state |= SemanticState.Placeholder;
        if (node.Disabled) state |= SemanticState.Disabled;
        if (node.HasContextMenu) state |= SemanticState.ContextMenu;
        if (node.MenuPart is MenuPart.Title or MenuPart.Sub)
        {
            state |= SemanticState.Expandable;
            if (node.Expanded) state |= SemanticState.Expanded;
        }
        if (node.Part == ControlPart.ExpanderHeader)
        {
            state |= SemanticState.Expandable;
            if (node.Expanded) state |= SemanticState.Expanded;
        }
        if (node.HasInput)
        {
            ref InputDesc<TMsg> input = ref _inputs[n];
            if (input.Checked != 0)
            {
                state &= ~SemanticState.Checked;
                if (input.Checked == 2) state |= SemanticState.Checked;
                else if (input.Checked == 3) state |= SemanticState.Mixed;
            }
            if (input.Selected != 0)
            {
                state &= ~SemanticState.Selected;
                if (input.Selected == 2) state |= SemanticState.Selected;
            }
            if (input.Expanded != 0) state = (state & ~SemanticState.Expanded) | SemanticState.Expandable | (input.Expanded == 2 ? SemanticState.Expanded : 0);
        }
        if (node.IsDefault) state |= SemanticState.Default;
        if (node.Invalid) state |= SemanticState.Invalid;
        if (node.Busy) state |= SemanticState.Busy;
        if (node.Draggable) state |= SemanticState.Draggable;
        if (node.HasText && _editors[n] == null && SelectableRoot(n) >= 0) state |= SemanticState.SelectableText;
        if (node.HasDrop || node.HasFileDrop) state |= SemanticState.DropTarget;
        if (_images[n] is { } image)
        {
            if (image.State == ImageState.Loading) state |= SemanticState.Busy;
            else if (image.State == ImageState.Failed) state |= SemanticState.Invalid;
        }

        string? value = null;
        float min = 0, max = 0, step = 0;
        double numeric = double.NaN; // a value given as a number, read as words (ValueText)
        int caret = -1, anchor = -1;
        List<TextAttributeRun>? runs = null;
        if (node.HasInput && _inputs[n].HasValue)
        {
            ref InputDesc<TMsg> input = ref _inputs[n];
            value = input.ValueText ?? Math.Round(input.Value, 3).ToString("0.###", CultureInfo.InvariantCulture);
            min = (float)input.Min;
            max = (float)input.Max;
            step = (float)input.ValueStep;
            numeric = input.Value;
        }
        else if (node.Part == ControlPart.Divider && _controls[n] is SplitState split)
        {
            value = split.Shown.ToString("0", CultureInfo.InvariantCulture);
            min = split.MinFirst;
            max = split.Max;
            step = 10;
        }
        else if (node.Part == ControlPart.ColorPad && _controls[n] is ColorState pad)
        {
            value = MathF.Round(pad.Saturation, 3).ToString("0.###", CultureInfo.InvariantCulture);
            max = 1;
            step = 0.01f;
        }
        else if (node.Part == ControlPart.RichText && _controls[n] is RichTextState rich)
        {
            value = RichValue(rich);
            caret = rich.Caret;
            anchor = rich.Anchor;
            runs = SpellRuns(n, RichRuns(rich), rich.Length);
            if (rich.IsEmpty && _labels[n] != null) state |= SemanticState.Placeholder;
        }
        else if (_editors[n] is { } editor)
        {
            value = node.Masked ? new string('\u2022', editor.Text.Length) : editor.Text.ToString(); // a password reads as dots
            caret = editor.Caret;
            anchor = editor.Anchor;
            if (!node.Masked) runs = SpellRuns(n, null, editor.Text.Length);
            if (_controls[n] is NumberState number && node.Part == ControlPart.FieldText)
            {
                min = (float)number.Min;
                max = (float)number.Max;
                step = (float)number.Step;
            }
        }
        else if (node.Part == ControlPart.DateField && _controls[n] is DateState date)
        {
            Span<char> text = stackalloc char[64];
            value = text[..date.FormatValue(text)].ToString();
            if (date.IsOpen) state |= SemanticState.Expanded;
        }
        else if (node.Part is ControlPart.Combo or ControlPart.ChipField && _controls[n] is ComboState combo)
        {
            value = combo.Editor.Text.ToString();
            if (combo.IsOpen && combo.Count > 0) state |= SemanticState.Expanded;
        }
        else if (node.Part == ControlPart.ColorField && _controls[n] is ColorState color)
        {
            value = color.Hex.Text.ToString();
            if (color.IsOpen) state |= SemanticState.Expanded;
        }
        else if (node.HasProgress)
        {
            max = 1;
            if (node.Progress < 0) state |= SemanticState.Busy;
            else value = MathF.Round(node.Progress, 3).ToString("0.###", CultureInfo.InvariantCulture);
        }
        else if (_selects[n] is { } select && node.SelectPart == SelectPart.Button)
        {
            value = (uint)select.Selected < (uint)select.Options.Length ? select.Options[select.Selected].Label : "";
            if (select.IsOpen) state |= SemanticState.Expanded;
        }
        else if (node.SelB > node.SelA && _texts[n] is { } selected)
        {
            // Selected text, in the trimmed text the name gives; the caret is where the selection's focus is.
            ReadOnlySpan<char> text = selected.Text;
            int a = TrimmedOffset(text, node.SelA), b = TrimmedOffset(text, node.SelB);
            bool focusFirst = n == _selFocusNode && _selFocus <= node.SelA && !(n == _selAnchorNode && _selAnchor < _selFocus);
            (anchor, caret) = focusFirst ? (b, a) : (a, b);
        }

        // Names, strongest first: Label(), LabelledBy(), a text field's placeholder, a menu's opener, the
        // element's own text, and for a control with no text, its tooltip.
        // A field's text inside a number or password box is named by the box.
        int named = RingOwner(n) is var box && box != n && (_labels[box] != null || _a11y[box].LabelledBy != 0) ? box : n;
        ref A11y a11y = ref _a11y[named];
        int labelledBy = a11y.LabelledBy != 0 ? FindRelated(named, a11y.LabelledBy) : -1;
        int describedBy = a11y.DescribedBy != 0 ? FindRelated(n, a11y.DescribedBy) : -1;
        string label;
        if (_labels[named] is { } explicitLabel && !a11y.LabelIsFallback) label = explicitLabel;
        else if (labelledBy >= 0 && WordsOf(labelledBy, name) is { Length: > 0 } words) label = words;
        else if (_labels[named] is { } fallback) label = fallback;
        else if (_labels[n] is { } own) label = own; // the box had a LabelledBy that found nothing
        else if (node.Part == ControlPart.CalDay && _controls[n] is DateState cal)
            label = DateOnly.FromDayNumber(node.OptionIndex).ToString("dddd, d MMMM yyyy", cal.Culture);
        else if (role == Role.Menu && parent >= 0) label = list[parent].Name; // a menu is named by what opened it
        else if (node.Part == ControlPart.Divider && parent >= 0) label = list[parent].Name; // a divider, by its split
        else if (role == Role.Group && CardTitle(n) is >= 0 and var title)
        {
            name.Clear();
            AppendText(title, name);
            label = name.ToString(); // a card is named by its title
        }
        else if (_editors[n] != null || node.Part == ControlPart.RichText || !IsLeaf(role)) label = ""; // containers are named by Label() or a title
        else if (node.IsSpan) label = SpanText(n).Trim().ToString();
        else
        {
            name.Clear();
            AppendText(n, name);
            label = name.ToString();
        }
        if (label.Length == 0 && Semantics.NeedsName(role) && _tooltips[n] is { Length: > 0 } tip) label = tip; // an icon button

        // Descriptions: Description(), DescribedBy(), or a tooltip that says more than the name.
        string description = a11y.Description
            ?? (describedBy >= 0 ? WordsOf(describedBy, name) : null)
            ?? (_tooltips[n] is { Length: > 0 } t && (label.Length == 0 || !t.Trim().StartsWith(label.Trim(), StringComparison.Ordinal)) ? t : null)
            ?? "";

        // Where it is: the presented entry (after scrolling, motion and clipping) if it was drawn.
        RectF bounds = node.HasSentRect ? node.SentRect : node.Rect; // laid out (snapped), then scrolled below
        if (Snapshot != null)
            for (int p = node.Parent; p >= 0; p = _nodes[p].Parent)
                if (_nodes[p].Layout.Scroll != ScrollMode.None && Snapshot.TryGetScrollOffset(p + 1, out System.Numerics.Vector2 offset))
                    bounds = new RectF(bounds.X - offset.X, bounds.Y - offset.Y, bounds.Width, bounds.Height);
        float opacity = 0;
        if (Snapshot != null && Snapshot.TryGetEntry(n + 1, out PresentationSnapshot.Entry entry))
        {
            opacity = entry.Opacity;
            RectF visible = entry.Bounds.Intersect(entry.Clip);
            bounds = visible.Width > 0 && visible.Height > 0 ? visible : entry.Bounds;
            // Drawn through a transform: where it is on screen (the bounding box of what is drawn).
            if (entry.Transform != 0 && Snapshot.TryGetScreenBounds(n + 1, out RectF screen))
            {
                visible = screen;
                if (screen.Width > 0 && screen.Height > 0) bounds = screen;
            }
            if (opacity > 0.01f && visible.Width > 0 && visible.Height > 0) state |= SemanticState.Visible;
        }
        int? key = (ulong)node.Key >> 62 == 1 ? (int)(uint)node.Key : null;
        return new SemanticNode(n + 1, parent, depth, role, label, value, state, bounds, opacity, key, min, max, step, caret, anchor)
        {
            Description = description,
            LabelledBy = labelledBy >= 0 ? labelledBy + 1 : 0,
            DescribedBy = describedBy >= 0 ? describedBy + 1 : 0,
            Shortcut = node.HasClick ? node.Shortcut : default,
            Level = level,
            Number = numeric,
            LinkStart = node.IsSpan ? LinkOffset(n, node.SpanStart) : -1,
            LinkEnd = node.IsSpan ? LinkOffset(n, node.SpanEnd) : -1,
            MultiLine = runs != null,
            TextRuns = runs,
        };
    }

    /// <summary>A span's characters, from its paragraph's text.</summary>
    private ReadOnlySpan<char> SpanText(int n)
    {
        ref Node node = ref _nodes[n];
        int p = node.Parent;
        if (p < 0 || _texts[p] is not { } layout) return default;
        ReadOnlySpan<char> text = layout.Text;
        int start = Math.Clamp(node.SpanStart, 0, text.Length), end = Math.Clamp(node.SpanEnd, start, text.Length);
        return text[start..end];
    }

    // An offset in the span's paragraph as its name gives the text (with the leading whitespace AppendText trims).
    private int LinkOffset(int n, int offset)
    {
        int p = _nodes[n].Parent;
        return p < 0 || _texts[p] is not { } layout ? offset : TrimmedOffset(layout.Text, offset);
    }

    private static int TrimmedOffset(ReadOnlySpan<char> text, int offset)
    {
        int lead = text.Length - text.TrimStart().Length;
        return Math.Clamp(offset - lead, 0, text.Trim().Length);
    }

    /// <summary>
    /// The element a relation names: the first alive element with that key inside <paramref name="n"/>'s
    /// parent (in document order), else inside its grandparent, and so on; never <paramref name="n"/> itself.
    /// </summary>
    // Nearest first: inside the element, then among its parent's other children, and so on up.
    private int FindRelated(int n, long key)
    {
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (FindKeyed(c, key, n) is var inside and >= 0) return inside;
        int searched = n;
        for (int p = _nodes[n].Parent; p >= 0; searched = p, p = _nodes[p].Parent)
            for (int c = _nodes[p].FirstChild; c >= 0; c = _nodes[c].NextSibling)
                if (c != searched && FindKeyed(c, key, n) is var found and >= 0) return found;
        return -1;
    }

    private int FindKeyed(int n, long key, int except)
    {
        if (n != except && _nodes[n].Key == key) return n;
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (FindKeyed(c, key, except) is var found and >= 0) return found;
        return -1;
    }

    /// <summary>What an element says when another names or describes itself by it: its label, else its text.</summary>
    private string WordsOf(int n, StringBuilder sb)
    {
        if (_labels[n] is { } l && !_a11y[n].LabelIsFallback) return l;
        sb.Clear();
        AppendText(n, sb);
        return sb.ToString();
    }

    /// <summary>The text of a node and its descendants (not popups or decorations), joined by spaces.</summary>
    private void AppendText(int n, StringBuilder sb)
    {
        if (_nodes[n].Role == Role.Decoration) return;
        if (_nodes[n].HasText && _texts[n] is { } layout && !_nodes[n].ShowsPlaceholder)
        {
            ReadOnlySpan<char> text = layout.Text.Trim();
            if (!text.IsEmpty)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(text);
            }
        }
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (!_nodes[c].Overlay) AppendText(c, sb);
    }
}
