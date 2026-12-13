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
        if (_highWater > 0 && _nodes[0].Alive)
        {
            Describe(0, -1, 0, inMenu: false, list, name);
        }

        return list;
    }

    private int _semanticChanges;

    private PresentationSnapshot.Entry[] _presented = [];
    private int[] _entryOf = [];

    /// <inheritdoc/>
    public bool TryGetBounds(ReadOnlySpan<int> visualIds, Span<RectF> bounds)
    {
        if (Snapshot == null)
        {
            return false;
        }

        // Where each visual's presented entry is, by visual id: one pass over the snapshot for all of them.
        int count = Snapshot.CopyEntries(ref _presented);
        if (_entryOf.Length < _highWater + 1)
        {
            _entryOf = new int[Math.Max(_highWater + 1, _entryOf.Length * 2)];
        }

        _entryOf.AsSpan(0, _highWater + 1).Fill(-1);
        for (int i = 0; i < count; i++)
        {
            int id = _presented[i].Id;
            if (id > 0 && id <= _highWater)
            {
                _entryOf[id] = i;
            }
        }

        for (int i = 0; i < visualIds.Length; i++)
        {
            int node = NodeOf(visualIds[i]);
            if (node < 0)
            {
                continue;
            }

            int entry = _entryOf[node + 1];
            if (entry >= 0)
            {
                Presented(in _presented[entry], out bounds[i], out _);
            }
            else
            {
                RectF laidOut = _nodes[node].HasSentRect ? _nodes[node].SentRect : _nodes[node].Rect;
                bounds[i] = NotDrawnBounds(node, laidOut);
            }
        }

        return true;
    }

    // Where a drawn element is, as its semantic node says (after scrolling, motion and clipping): the bounds, and the
    // part inside its clips or, drawn through a transform, the bounding box of what is drawn.
    private void Presented(in PresentationSnapshot.Entry entry, out RectF bounds, out RectF visible)
    {
        visible = entry.Bounds.Intersect(entry.Clip);
        bounds = visible.Width > 0 && visible.Height > 0 ? visible : entry.Bounds;
        if (entry.Transform != 0 && Snapshot!.TryGetScreenBounds(entry.Id, out RectF screen))
        {
            visible = screen;
            if (screen.Width > 0 && screen.Height > 0)
            {
                bounds = screen;
            }
        }
    }

    /// <inheritdoc/>
    public long SemanticVersion => ((long)_semanticChanges << 32) | (uint)(FocusedEditor?.Version ?? 0);

    /// <summary>
    /// A screen reader's "click" on a live, enabled clickable element: returns false if it can't be clicked;
    /// otherwise <paramref name="deliver"/> and the message to deliver (what Enter on it would). A select's button
    /// opens or closes its list instead (moving focus into it, as the keyboard does), and an option is picked.
    /// </summary>
    public bool TryActivate(int visualId, out bool deliver, out TMsg message)
    {
        int node = NodeOf(visualId);
        if (node >= 0
            && _nodes[node].Alive
            && _nodes[node].IsSpan
            && !_nodes[node].Disabled
            && TryActivateRichLink(node, out deliver, out message))
        {
            return true;
        }

        if (node >= 0 && _nodes[node].Alive && _nodes[node].HasClick && !_nodes[node].Disabled)
        {
            if (IsFieldClick(node))
            {
                deliver = FieldClick(node, out message);
                if (_controls[node] is IFieldPopup { IsOpen: true } popup)
                {
                    popup.OpenedByKey = true;
                }

                return true;
            }

            if (IsComboClick(node))
            {
                ComboPointerDown(node, out deliver, out message);
                return true;
            }

            if (_selects[node] is { } select)
            {
                deliver = SelectClick(node, out message);
                if (select.IsOpen)
                {
                    select.OpenedByKey = true;
                }

                return true;
            }

            if (IsListRow(node))
            {
                // Selects it, as a click does.
                PressRow(node, chevron: false, Platform.KeyModifiers.None, clicks: 1, out message);
                deliver = true;
                return true;
            }

            PrepareHeaderClick(node);
            message = Click(node);
            deliver = true;
            return true;
        }

        message = default;
        deliver = false;
        return false;
    }

    /// <summary>
    /// A screen reader's value for a colour square or a number field, as it was asked for (a number field keeps a
    /// double's places); <paramref name="changed"/> and its message if the value moved.
    /// </summary>
    public bool TrySetValue(int visualId, double value, out bool changed, out TMsg message)
    {
        int node = NodeOf(visualId);
        changed = false;
        message = default;
        if (node < 0 || !_nodes[node].Alive || _nodes[node].Disabled)
        {
            return false;
        }

        if (_nodes[node].Part == ControlPart.ColorPad && _controls[node] is ColorState color)
        {
            changed = color.SetSv((float)value, color.Brightness); // the square's value is its saturation
            message = _clicks[node];
            return true;
        }

        if (_nodes[node].Part == ControlPart.FieldText && _controls[node] is NumberState number)
        {
            changed = number.Set(value);
            message = _clicks[node];
            _renderRequested = true;
            return true;
        }

        return false;
    }

    /// <summary>The editor of a live text field, or null.</summary>
    public TextEditor? EditorOf(int visualId)
    {
        int node = NodeOf(visualId);
        return node >= 0 && _nodes[node].Alive && !_nodes[node].Disabled ? _editors[node] : null;
    }

    /// <summary>The semantic tree as indented text (see <see cref="Semantics.Dump"/>).</summary>
    public string DumpSemantics() => Semantics.Dump(GetSemantics());

    private static bool IsLeaf(Role role) => role is Role.Text or Role.Button or Role.MenuItem or Role.Checkbox
        or Role.Switch or Role.Slider or Role.TextField or Role.Tooltip or Role.Image or Role.Link
        or Role.RadioButton or Role.Tab or Role.Option or Role.ComboBox or Role.ProgressBar or Role.CheckMenuItem
        or Role.Separator or Role.TreeItem or Role.TableCell or Role.ColumnHeader or Role.SpinButton
        or Role.PasswordText;

    private Role EffectiveRole(int index, bool inMenu)
    {
        ref Node node = ref _nodes[index];
        if (node.Role != Role.None)
        {
            return node.Role;
        }

        if (index == 0)
        {
            return Role.Window;
        }

        if (node.IsSpan)
        {
            return node.HasClick ? Role.Link : Role.Decoration; // plain runs are part of the paragraph's text
        }

        if (node.Overlay)
        {
            return HasClickableDescendant(index) ? Role.Menu : Role.Popup;
        }

        if (_editors[index] != null)
        {
            return Role.TextField;
        }

        if (node.HasInput && _inputs[index].Step != null)
        {
            return Role.Slider;
        }

        if (node.Virtual)
        {
            return Role.List;
        }

        if (node.Layout.Scroll != ScrollMode.None)
        {
            return Role.ScrollView;
        }

        if (node.HasClick)
        {
            return inMenu ? Role.MenuItem : Role.Button;
        }

        if (_images[index] != null || node.SentPathId != 0 || node.SentPlotId != 0)
        {
            return Role.Image;
        }

        if (node.HasText)
        {
            return Role.Text;
        }

        return Role.Group;
    }

    // The title that names a container with no Label: its first child, when that is a heading (Role.Heading), or for a
    // card (a column with a fill or border) bold text on one line, as ui.Text("Ingredients").Bold() over a card's
    // fields, starting with a letter (not a stat tile's value). -1 for none. So shot "Ingredients" group finds the
    // card, and a screen reader hears its name.
    // The first thing in a banner after its icon, not its close button: what the page wrote in it.
    private int BannerWords(int index)
    {
        for (int child = _nodes[index].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Role != Role.Decoration && _nodes[child].Part != ControlPart.BannerClose)
            {
                return child;
            }
        }

        return -1;
    }

    private static readonly long DialogTitleKeyed = ElementIds.Of("gpu-cs.dialog.title");

    // The DialogTitle in a dialog, not in another popup opened inside it: -1 for none.
    private int DialogTitleIn(int node)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Overlay)
            {
                continue;
            }

            if (_nodes[child].Key == DialogTitleKeyed)
            {
                return child;
            }

            if (DialogTitleIn(child) is >= 0 and var inside)
            {
                return inside;
            }
        }

        return -1;
    }

    private int CardTitle(int index)
    {
        ref Node node = ref _nodes[index];
        if (node.Role != Role.None
            || _labels[index] != null
            || _a11y[index].LabelledBy != 0
            || node.IsSpan
            || node.Overlay)
        {
            return -1;
        }

        int child = InFlowFrom(node.FirstChild);
        if (child < 0 || InFlowFrom(_nodes[child].NextSibling) < 0)
        {
            // A title over nothing names nothing: a heading with only a button pinned over it (a link to copy, shown on
            // hover) is a heading, not a section.
            return -1;
        }

        ref Node first = ref _nodes[child];
        if (first.Role == Role.Heading)
        {
            return child;
        }

        if (node.Layout.Direction != Axis.Column || (node.Paint.Fill.A <= 0 && node.Paint.BorderWidth <= 0))
        {
            return -1;
        }

        if (first.Role != Role.None || !first.HasText || first.HasClick || first.IsParagraph || _editors[child] != null)
        {
            return -1;
        }

        if (_texts[child] is not { } text || text.LineCount != 1)
        {
            return -1;
        }

        FontId font = text.Style.Font;
        if (font != FontId.Bold && font != FontId.BoldItalic)
        {
            return -1;
        }
        // A stat tile's value ("23", "82.50 ms") over its caption is not a title.
        ReadOnlySpan<char> words = text.Text.TrimStart();
        return words.Length > 0 && char.IsLetter(words[0]) ? child : -1;
    }

    // The first of child and its next siblings in the container's flow: not pinned over it, a popup or a decoration.
    private int InFlowFrom(int child)
    {
        while (child >= 0
            && (_nodes[child].Layout.Absolute || _nodes[child].Overlay || _nodes[child].Role == Role.Decoration))
        {
            child = _nodes[child].NextSibling;
        }

        return child;
    }

    private bool HasClickableDescendant(int node)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].HasClick || (!_nodes[child].Overlay && HasClickableDescendant(child)))
            {
                return true;
            }
        }

        return false;
    }

    private void Describe(int node, int parent, int depth, bool inMenu, List<SemanticNode> list, StringBuilder name)
    {
        if (_nodes[node].Inert)
        {
            return; // a shut expander's body
        }

        Role role = EffectiveRole(node, inMenu);
        if (role == Role.Decoration)
        {
            return;
        }
        // A number, password or search field's box is not a group: its text field carries the box's name.
        bool emit = role != Role.Group
            || (_labels[node] != null && !IsFieldBox(_nodes[node].Part))
            || CardTitle(node) >= 0;
        int self = parent;
        if (emit)
        {
            self = list.Count;
            list.Add(SemanticOf(node, parent, depth, role, name, list));
            depth++;
        }

        bool childMenu = role == Role.Menu || (inMenu && role != Role.Popup);
        // An editable combo box holds its text.
        if (IsLeaf(role) && _nodes[node].Part is not (ControlPart.Combo or ControlPart.ChipField))
        {
            // A leaf's descendants make up its name; only popups opened from it, controls of their own inside it (a
            // tab's close button) and a paragraph's links appear under it.
            if (_nodes[node].IsParagraph)
            {
                for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
                {
                    if (_nodes[child].IsSpan && _nodes[child].HasClick)
                    {
                        Describe(child, self, depth, inMenu: false, list, name);
                    }
                }
            }

            if (_nodes[node].Part == ControlPart.RichText && emit)
            {
                DescribeRichLinks(node, self, depth, list, name);
            }

            DescribeNestedUnder(node, self, depth, inMenu, list, name);
            return;
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            Describe(child, self, depth, childMenu, list, name);
        }
    }

    // Under a leaf: the popups opened from it and the controls of their own inside it.
    private void DescribeNestedUnder(
        int node,
        int parent,
        int depth,
        bool inMenu,
        List<SemanticNode> list,
        StringBuilder name)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Overlay)
            {
                Describe(child, parent, depth, inMenu: false, list, name);
            }
            else if (IsOwnControl(child))
            {
                Describe(child, parent, depth, inMenu, list, name);
            }
            else
            {
                DescribeNestedUnder(child, parent, depth, inMenu, list, name);
            }
        }
    }

    // A control inside another that a person operates apart from it: a tab's close button, an option's remove button,
    // a field in a table's cell. It is not part of the name of what holds it.
    private bool IsOwnControl(int node) =>
        !_nodes[node].IsSpan
        && !_nodes[node].Inert
        && _nodes[node].Role != Role.Decoration
        && (_nodes[node].HasClick || _editors[node] != null);

    private SemanticNode SemanticOf(
        int index,
        int parent,
        int depth,
        Role role,
        StringBuilder name,
        List<SemanticNode> list)
    {
        ref Node node = ref _nodes[index];
        var state = SemanticState.None;
        if (_focused == index)
        {
            state |= SemanticState.Focused;
        }

        if (IsFocusable(index))
        {
            state |= SemanticState.Focusable;
        }

        if (node.Checked)
        {
            bool picked = node.Role is Role.Tab or Role.Option or Role.TreeItem or Role.TableRow or Role.TableCell;
            state |= picked ? SemanticState.Selected : SemanticState.Checked;
        }

        int level = node.Level;
        if (node.Part == ControlPart.TreeRow
            && _controls[index] is TreeState tree
            && (uint)node.OptionIndex < (uint)tree.Count)
        {
            TreeRow row = tree.Rows[node.OptionIndex];
            level = row.Depth + 1;
            if (row.HasChildren)
            {
                state |= SemanticState.Expandable | (row.Expanded ? SemanticState.Expanded : 0);
            }
        }

        if (node.Modal && index == TopModal())
        {
            state |= SemanticState.Modal;
        }

        if (_hovered == index)
        {
            state |= SemanticState.Hovered;
        }

        if (_pressed == index)
        {
            state |= SemanticState.Pressed;
        }

        if (node.ShowsPlaceholder)
        {
            state |= SemanticState.Placeholder;
        }

        if (node.ReadOnly)
        {
            state |= SemanticState.ReadOnly;
        }
        else if (node.Disabled)
        {
            state |= SemanticState.Disabled;
        }

        if (node.HasContextMenu)
        {
            state |= SemanticState.ContextMenu;
        }

        if (node.MenuPart is MenuPart.Title or MenuPart.Sub || node.Part == ControlPart.ExpanderHeader)
        {
            state |= SemanticState.Expandable;
        }

        if (node.HasInput)
        {
            ref InputDesc<TMsg> input = ref _inputs[index];
            if (input.Checked != 0)
            {
                state &= ~SemanticState.Checked;
                if (input.Checked == 2)
                {
                    state |= SemanticState.Checked;
                }
                else if (input.Checked == 3)
                {
                    state |= SemanticState.Mixed;
                }
            }

            if (input.Selected != 0)
            {
                state &= ~SemanticState.Selected;
                if (input.Selected == 2)
                {
                    state |= SemanticState.Selected;
                }
            }

            if (input.Expanded != 0)
            {
                SemanticState expanded = input.Expanded == 2 ? SemanticState.Expanded : 0;
                state = (state & ~SemanticState.Expanded) | SemanticState.Expandable | expanded;
            }
        }

        if (node.IsDefault)
        {
            state |= SemanticState.Default;
        }

        if (node.Invalid)
        {
            state |= SemanticState.Invalid;
        }

        if (node.Busy)
        {
            state |= SemanticState.Busy;
        }

        if (node.Draggable)
        {
            state |= SemanticState.Draggable;
        }

        if (node.HasText && _editors[index] == null && SelectableRoot(index) >= 0)
        {
            state |= SemanticState.SelectableText;
        }

        if (node.HasDrop || node.HasFileDrop)
        {
            state |= SemanticState.DropTarget;
        }

        if (_images[index] is { } image)
        {
            if (image.State == ImageState.Loading)
            {
                state |= SemanticState.Busy;
            }
            else if (image.State == ImageState.Failed)
            {
                state |= SemanticState.Invalid;
            }
        }

        string? value = null;
        double min = 0;
        double max = 0;
        double step = 0;
        double numeric = double.NaN; // a value given as a number, read as words (ValueText)
        int caret = -1;
        int anchor = -1;
        List<TextAttributeRun>? runs = null;
        if (node.HasInput && _inputs[index].HasValue)
        {
            ref InputDesc<TMsg> input = ref _inputs[index];
            value = input.ValueText ?? Math.Round(input.Value, 3).ToString("0.###", CultureInfo.InvariantCulture);
            min = input.Min;
            max = input.Max;
            step = input.ValueStep;
            numeric = input.Value;
        }
        else if (node.Part == ControlPart.Divider && _controls[index] is SplitState split)
        {
            value = split.Shown.ToString("0", CultureInfo.InvariantCulture);
            min = split.Min;
            max = split.Max;
            step = 10;
        }
        else if (node.Part == ControlPart.ColorPad && _controls[index] is ColorState pad)
        {
            value = MathF.Round(pad.Saturation, 3).ToString("0.###", CultureInfo.InvariantCulture);
            max = 1;
            step = 0.01f;
        }
        else if (node.Part == ControlPart.RichText && _controls[index] is RichTextState rich)
        {
            value = RichValue(rich);
            caret = rich.Caret;
            anchor = rich.Anchor;
            runs = SpellRuns(index, RichRuns(rich), rich.Length);
            if (rich.IsEmpty && _labels[index] != null)
            {
                state |= SemanticState.Placeholder;
            }
        }
        else if (_editors[index] is { } editor)
        {
            // A password reads as dots.
            value = node.Masked ? new string('\u2022', editor.Text.Length) : editor.Text.ToString();
            caret = editor.Caret;
            anchor = editor.Anchor;
            if (!node.Masked)
            {
                runs = SpellRuns(index, null, editor.Text.Length);
            }

            if (_controls[index] is NumberState number && node.Part == ControlPart.FieldText)
            {
                min = number.Min;
                max = number.Max;
                step = number.Step;
                numeric = number.Value; // the text may be a draft, "-", not yet a number
            }
        }
        else if (node.Part == ControlPart.DateField && _controls[index] is DateState date)
        {
            Span<char> text = stackalloc char[64];
            value = text[..date.FormatValue(text)].ToString();
            state |= SemanticState.Expandable;
            if (date.IsOpen)
            {
                state |= SemanticState.Expanded;
            }
        }
        else if (node.Part is ControlPart.Combo or ControlPart.ChipField && _controls[index] is ComboState combo)
        {
            value = combo.Editor.Text.ToString();
            state |= SemanticState.Expandable;
            if (combo.IsOpen && combo.Count > 0)
            {
                state |= SemanticState.Expanded;
            }
        }
        else if (node.Part == ControlPart.ColorField && _controls[index] is ColorState color)
        {
            value = color.Hex.Text.ToString();
            state |= SemanticState.Expandable;
            if (color.IsOpen)
            {
                state |= SemanticState.Expanded;
            }
        }
        else if (node.HasProgress)
        {
            max = 1;
            if (node.Progress < 0)
            {
                state |= SemanticState.Busy;
            }
            else
            {
                value = MathF.Round(node.Progress, 3).ToString("0.###", CultureInfo.InvariantCulture);
            }
        }
        else if (_selects[index] is { } select && node.SelectPart == SelectPart.Button)
        {
            value = (uint)select.Selected < (uint)select.Options.Length ? select.Options[select.Selected].Label : "";
            state |= SemanticState.Expandable;
            if (select.IsOpen)
            {
                state |= SemanticState.Expanded;
            }
        }
        else if (node.SelB > node.SelA && _texts[index] is { } selected)
        {
            // Selected text, in the trimmed text the name gives; the caret is where the selection's focus is.
            ReadOnlySpan<char> text = selected.Text;
            int selectionFrom = TrimmedOffset(text, node.SelA);
            int selectionTo = TrimmedOffset(text, node.SelB);
            bool focusFirst = index == _selFocusNode
                && _selFocus <= node.SelA
                && !(index == _selAnchorNode && _selAnchor < _selFocus);
            (anchor, caret) = focusFirst ? (selectionTo, selectionFrom) : (selectionFrom, selectionTo);
        }

        // Names, strongest first: Label(), LabelledBy(), a text field's placeholder, a menu's opener, the
        // element's own text, and for a control with no text, its tooltip.
        // A field's text inside a number or password box is named by the box.
        int named = index;
        int box = RingOwner(index);
        if (box != index && (_labels[box] != null || _a11y[box].LabelledBy != 0))
        {
            named = box;
        }

        ref A11y a11y = ref _a11y[named];
        int labelledBy = a11y.LabelledBy != 0 ? FindRelated(named, a11y.LabelledBy) : -1;
        int describedBy = a11y.DescribedBy != 0 ? FindRelated(index, a11y.DescribedBy) : -1;
        string label;
        if (_labels[named] is { } explicitLabel && !a11y.LabelIsFallback)
        {
            label = explicitLabel;
        }
        else if (labelledBy >= 0 && WordsOf(labelledBy, name) is { Length: > 0 } words)
        {
            label = words;
        }
        else if (_labels[named] is { } fallback)
        {
            label = fallback;
        }
        else if (_labels[index] is { } own)
        {
            label = own; // the box had a LabelledBy that found nothing
        }
        else if (node.Part == ControlPart.CalDay && _controls[index] is DateState calendar)
        {
            label = DateOnly.FromDayNumber(node.OptionIndex).ToString("dddd, d MMMM yyyy", calendar.Culture);
        }
        else if (role == Role.Menu && parent >= 0)
        {
            label = list[parent].Name; // a menu is named by what opened it
        }
        else if (node.Part == ControlPart.Divider && parent >= 0)
        {
            label = list[parent].Name; // a divider, by its split
        }
        else if (role == Role.Group && CardTitle(index) is >= 0 and var title)
        {
            name.Clear();
            AppendText(title, name);
            label = name.ToString(); // a card is named by its title
        }
        else if (role is Role.Dialog or Role.Alert && node.Overlay && DialogTitleIn(index) is >= 0 and var dialogTitle)
        {
            name.Clear();
            AppendText(dialogTitle, name);
            label = name.ToString(); // a dialog is named by its DialogTitle
        }
        else if (node.Part == ControlPart.Banner && BannerWords(index) is >= 0 and var bannerWords)
        {
            name.Clear();
            AppendText(bannerWords, name);
            label = name.ToString(); // a banner of the page's own words is named by them
        }
        else if (_editors[index] != null
            || node.Part == ControlPart.RichText
            || (!IsLeaf(role) && !(node.HasText && role is Role.Status or Role.Alert or Role.Heading)))
        {
            label = ""; // containers are named by Label() or a title
        }
        else if (node.IsSpan)
        {
            label = SpanText(index).Trim().ToString();
        }
        else
        {
            name.Clear();
            AppendText(index, name);
            label = name.ToString();
        }

        if (label.Length == 0 && Semantics.NeedsName(role) && _tooltips[index] is { Length: > 0 } tip)
        {
            label = tip; // an icon button
        }

        // Descriptions: Description(), DescribedBy(), or a tooltip that says more than the name.
        string? described = a11y.Description;
        if (described == null && describedBy >= 0)
        {
            described = WordsOf(describedBy, name);
        }

        if (described == null
            && _tooltips[index] is { Length: > 0 } tooltipText
            && (label.Length == 0 || !tooltipText.Trim().StartsWith(label.Trim(), StringComparison.Ordinal)))
        {
            described = tooltipText;
        }

        string description = described ?? "";

        // Where it is: the presented entry (after scrolling, motion and clipping) if it was drawn.
        RectF bounds = node.HasSentRect ? node.SentRect : node.Rect; // laid out (snapped), then scrolled below
        if (Snapshot != null)
        {
            bounds = NotDrawnBounds(index, bounds);
        }

        float opacity = 0;
        if (Snapshot != null && Snapshot.TryGetEntry(index + 1, out PresentationSnapshot.Entry entry))
        {
            opacity = entry.Opacity;
            Presented(in entry, out bounds, out RectF visible);
            if (opacity > 0.01f && visible.Width > 0 && visible.Height > 0)
            {
                state |= SemanticState.Visible;
            }
        }

        int? key = (ulong)node.Key >> 62 == 1 ? (int)(uint)node.Key : null;
        return new SemanticNode(
            index + 1,
            parent,
            depth,
            role,
            label,
            value,
            state,
            bounds,
            opacity,
            key,
            min,
            max,
            step,
            caret,
            anchor)
        {
            Description = description,
            LabelledBy = labelledBy >= 0 ? labelledBy + 1 : 0,
            DescribedBy = describedBy >= 0 ? describedBy + 1 : 0,
            Shortcut = node.HasClick ? node.Shortcut : default,
            Level = level,
            Number = numeric,
            LinkStart = node.IsSpan ? LinkOffset(index, node.SpanStart) : -1,
            LinkEnd = node.IsSpan ? LinkOffset(index, node.SpanEnd) : -1,
            MultiLine = runs != null,
            TextRuns = runs,
        };
    }

    /// <summary>A span's characters, from its paragraph's text.</summary>
    private ReadOnlySpan<char> SpanText(int index)
    {
        ref Node node = ref _nodes[index];
        int parent = node.Parent;
        if (parent < 0 || _texts[parent] is not { } layout)
        {
            return default;
        }

        ReadOnlySpan<char> text = layout.Text;
        int start = Math.Clamp(node.SpanStart, 0, text.Length);
        int end = Math.Clamp(node.SpanEnd, start, text.Length);
        return text[start..end];
    }

    // An offset in the span's paragraph as its name gives the text (with the leading whitespace AppendText trims).
    private int LinkOffset(int node, int offset)
    {
        int parent = _nodes[node].Parent;
        return parent < 0 || _texts[parent] is not { } layout ? offset : TrimmedOffset(layout.Text, offset);
    }

    private static int TrimmedOffset(ReadOnlySpan<char> text, int offset)
    {
        int lead = text.Length - text.TrimStart().Length;
        return Math.Clamp(offset - lead, 0, text.Trim().Length);
    }

    /// <summary>
    /// The element a relation names: the first alive element with that id inside <paramref name="node"/>'s
    /// parent (in document order), else inside its grandparent, and so on; never <paramref name="node"/> itself.
    /// </summary>
    // Nearest first: inside the element, then among its parent's other children, and so on up.
    private int FindRelated(int node, long key)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (FindKeyed(child, key, node) is var inside and >= 0)
            {
                return inside;
            }
        }

        int searched = node;
        for (int ancestor = _nodes[node].Parent; ancestor >= 0; searched = ancestor, ancestor = _nodes[ancestor].Parent)
        {
            for (int child = _nodes[ancestor].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (child != searched && FindKeyed(child, key, node) is var found and >= 0)
                {
                    return found;
                }
            }
        }

        return -1;
    }

    private int FindKeyed(int node, long key, int except)
    {
        if (node != except && _nodes[node].Key == key)
        {
            return node;
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (FindKeyed(child, key, except) is var found and >= 0)
            {
                return found;
            }
        }

        return -1;
    }

    /// <summary>What an element says when another names or describes itself by it: its label, else its text.</summary>
    private string WordsOf(int node, StringBuilder builder)
    {
        if (_labels[node] is { } label && !_a11y[node].LabelIsFallback)
        {
            return label;
        }

        builder.Clear();
        AppendText(node, builder);
        return builder.ToString();
    }

    /// <summary>The text of a node and its descendants (not popups or decorations), joined by spaces.</summary>
    private void AppendText(int node, StringBuilder builder)
    {
        if (_nodes[node].Role == Role.Decoration)
        {
            return;
        }

        if (_nodes[node].HasText && _texts[node] is { } layout && !_nodes[node].ShowsPlaceholder)
        {
            ReadOnlySpan<char> text = layout.Text.Trim();
            if (!text.IsEmpty)
            {
                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(text);
            }
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (!_nodes[child].Overlay && !IsOwnControl(child))
            {
                AppendText(child, builder);
            }
        }
    }
}
