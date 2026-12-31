using System.Globalization;
using System.Text;
using CushtyUI.Compositing;
using CushtyUI.Imaging;
using CushtyUI.Text;

namespace CushtyUI;

// The semantic tree: roles, names and states read from the element tree on demand. Nothing here runs
// per frame; it allocates the list it returns.
internal sealed partial class ElementTree<TMsg>
{
    /// <inheritdoc/>
    public IReadOnlyList<SemanticNode> GetSemantics()
    {
        var list = new List<SemanticNode>();
        var name = new StringBuilder();
        if (_nodes.HighWater > 0 && _nodes[0].Alive)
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
        if (_entryOf.Length < _nodes.HighWater + 1)
        {
            _entryOf = new int[Math.Max(_nodes.HighWater + 1, _entryOf.Length * 2)];
        }

        _entryOf.AsSpan(0, _nodes.HighWater + 1).Fill(-1);
        for (int i = 0; i < count; i++)
        {
            int id = _presented[i].Id;
            if (id > 0 && id <= _nodes.HighWater)
            {
                _entryOf[id] = i;
            }
        }

        for (int i = 0; i < visualIds.Length; i++)
        {
            int node = _nodes.OfVisual(visualIds[i]);
            if (node >= 0)
            {
                bounds[i] = PlaceOfText(node, copied: true).Bounds;
            }
        }

        return true;
    }

    // Where a text in several pieces is, as its semantic node says: round those that show, or round them all while
    // none does, and how opaque. Any other element is its own one piece. With copied, by the entries TryGetBounds
    // copied, found at once.
    private (RectF Bounds, bool Shown, float Opacity) PlaceOfText(int first, bool copied = false)
    {
        (RectF Bounds, bool Shown, float Opacity) text = PlaceOf(first, copied);
        for (int piece = _nodes.NextPiece(first); piece >= 0; piece = _nodes.NextPiece(piece))
        {
            (RectF Bounds, bool Shown, float Opacity) place = PlaceOf(piece, copied);
            if (place.Shown && !text.Shown)
            {
                text = place;
            }
            else if (place.Shown == text.Shown)
            {
                text.Bounds = text.Bounds.Union(place.Bounds);
            }
        }

        return text;
    }

    // Where one element is: the presented entry (after scrolling, motion and clipping) if it was drawn.
    private (RectF Bounds, bool Shown, float Opacity) PlaceOf(int index, bool copied)
    {
        PresentationSnapshot.Entry entry = default;
        bool drawn = copied
            ? _entryOf[index + 1] >= 0
            : Snapshot != null && Snapshot.TryGetEntry(index + 1, out entry);
        if (!drawn)
        {
            return (_onScreen.NotDrawnBoundsOf(index), false, 0);
        }

        if (copied)
        {
            entry = _presented[_entryOf[index + 1]];
        }

        Presented(in entry, out RectF bounds, out RectF visible);
        bool shown = entry.Opacity > 0.01f && visible.Width > 0 && visible.Height > 0;
        return (bounds, shown, entry.Opacity);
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
    public long SemanticVersion =>
        ((long)(_semanticChanges + _marks.SelectionChanges + _misspellings.Changes) << 32)
        | (uint)(FocusedEditor?.Version ?? 0);

    /// <summary>
    /// A screen reader's "click" on a live, enabled clickable element: returns false if it can't be clicked;
    /// otherwise <paramref name="deliver"/> and the message to deliver (what Enter on it would). A select's button
    /// opens or closes its list instead (moving focus into it, as the keyboard does), and an option is picked.
    /// </summary>
    public bool TryActivate(int visualId, out bool deliver, out TMsg message)
    {
        int node = _nodes.OfVisual(visualId);
        if (node >= 0
            && _nodes[node].Alive
            && _nodes[node].IsSpan
            && !_nodes[node].Disabled
            && TryActivateDocumentLink(node, out deliver, out message))
        {
            return true;
        }

        if (node >= 0 && _nodes[node].Alive && _nodes[node].HasClick && !_nodes[node].Disabled)
        {
            // A list's row is selected, as a click selects it.
            if (IsListRow(node) && PressRow(node, cell: -1, Platform.KeyModifiers.None, clicks: 1, out message))
            {
                deliver = true;
                return true;
            }

            _controls.Click(node, byKey: true);
            message = Click(node);
            deliver = ClickSends;
            return true;
        }

        // The box of a text with a popup, a date or a combo box, which only its text and its button take a click in.
        if (node >= 0 && _nodes[node].HasInput && _inputs[node].Expanded != 0 && FramesText(node))
        {
            return TryExpand(visualId, expand: _inputs[node].Expanded != 2, out deliver, out message);
        }

        message = default;
        deliver = false;
        return false;
    }

    /// <summary>
    /// A screen reader's value for a control that takes one (<see cref="ControlState.OnSetValue"/>), as it was asked
    /// for (a number field keeps a double's places); <paramref name="changed"/> and its message if the value moved.
    /// </summary>
    public bool TrySetValue(int visualId, double value, out bool changed, out TMsg message)
    {
        int node = _nodes.OfVisual(visualId);
        changed = false;
        message = default;
        if (node < 0 || !_nodes[node].Alive || _nodes[node].Disabled)
        {
            return false;
        }

        return SetControlValue(node, value);
    }

    /// <summary>The editor of a live text field, or null.</summary>
    public TextEditor? EditorOf(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        return node >= 0 && _nodes[node].Alive && !_nodes[node].Disabled ? _fields.At(node) : null;
    }

    private static bool IsLeaf(Role role) => role is Role.Text or Role.Button or Role.MenuItem or Role.Checkbox
        or Role.Switch or Role.Slider or Role.TextField or Role.Tooltip or Role.Image or Role.Link
        or Role.RadioButton or Role.Tab or Role.Option or Role.ComboBox or Role.ProgressBar or Role.CheckMenuItem
        or Role.Separator or Role.TreeItem or Role.TableCell or Role.ColumnHeader or Role.SpinButton
        or Role.PasswordText or Role.RadioMenuItem;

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

        if (_fields.At(index) != null)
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

        if (_images[index] != null || DrawsShape(index))
        {
            return Role.Image;
        }

        if (node.HasText)
        {
            return Role.Text;
        }

        return Role.Group;
    }

    // The child whose words name this one (NamesParent), or -1.
    private int NamingChild(int index)
    {
        for (int child = _nodes[index].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].NamesParent)
            {
                return child;
            }
        }

        return -1;
    }

    private static readonly long DialogTitleKeyed = ElementIds.Of("cushtyui.dialog.title");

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

    // The title that names a container with no Label: its first child, when that is a heading (Role.Heading), or for a
    // card (a column with a fill or border) bold text on one line, as ui.Text("Ingredients").Bold() over a card's
    // fields, starting with a letter (not a stat tile's value). -1 for none. So shot "Ingredients" group finds the
    // card, and a screen reader hears its name.
    private int CardTitle(int index)
    {
        ref Node node = ref _nodes[index];
        if (node.Role != Role.None
            || HasLabel(index)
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

        if (first.Role != Role.None || !first.HasText || first.HasClick || first.IsParagraph || first.Field != null)
        {
            return -1;
        }

        if (_nodes[child].TextLayout is not { } text || text.LineCount != 1)
        {
            return -1;
        }

        FontId font = text.Style.Font;
        if (!font.IsBold)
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
        if (_nodes[node].Inert && !_nodes[node].Tray)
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
            || (HasLabel(node) && !FramesText(node))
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
        if (IsLeaf(role) && !FramesText(node))
        {
            // A leaf's descendants make up its name; only popups opened from it, controls of their own inside it (a
            // tab's close button) and a paragraph's links appear under it.
            for (int piece = node; piece >= 0 && _nodes[piece].IsParagraph; piece = _nodes.NextPiece(piece))
            {
                for (int child = _nodes[piece].FirstChild; child >= 0; child = _nodes[child].NextSibling)
                {
                    if (_nodes[child].IsSpan && _nodes[child].HasClick)
                    {
                        Describe(child, self, depth, inMenu: false, list, name);
                    }
                }
            }

            if (_nodes[node].Part == DocumentPart.Document && emit)
            {
                DescribeDocumentLinks(node, self, depth, list, name);
            }

            for (int piece = node; piece >= 0; piece = _nodes.NextPiece(piece))
            {
                DescribeNestedUnder(piece, self, depth, inMenu, list, name);
            }

            return;
        }

        bool isMenu = role is Role.Menu or Role.TrayIcon;
        for (int child = _nodes[node].FirstChild; child >= 0; child = AfterText(child))
        {
            _afterSeparator |= isMenu && _nodes[child].Role == Role.Decoration;
            Describe(child, self, depth, childMenu, list, name);
        }

        _afterSeparator &= !isMenu; // one at its end has nothing to be before
    }

    private bool _afterSeparator; // while a menu is described: a separator came since its last entry

    // The element beside one, past the paragraphs that are one text with it: that text is read once, at its first.
    private int AfterText(int node)
    {
        while (_nodes.NextPiece(node) is >= 0 and int next)
        {
            node = next;
        }

        return _nodes[node].NextSibling;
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
    // a field in a table's cell, an editor or a slider in a card that is an option. It is not part of the name of what
    // holds it.
    private bool IsOwnControl(int node) =>
        !_nodes[node].IsSpan
        && (!_nodes[node].Inert || _nodes[node].Tray)
        && _nodes[node].Role != Role.Decoration
        && (_nodes[node].HasClick
            || _fields.At(node) != null
            || _nodes[node].Part == DocumentPart.Document
            || TakesFocus(node));

    private SemanticNode SemanticOf(
        int index,
        int parent,
        int depth,
        Role role,
        StringBuilder name,
        List<SemanticNode> list)
    {
        ref Node node = ref _nodes[index];
        bool afterSeparator = _afterSeparator;
        _afterSeparator = false;
        SemanticState state = StateOf(index);
        SemanticValue value = ValueOf(index);
        state |= value.State;

        // A field's text inside a number or password box is named by the box.
        int named = index;
        int box = RingOwner(index);
        if (box != index && (HasLabel(box) || _a11y[box].LabelledBy != 0))
        {
            named = box;
        }

        ref A11y a11y = ref _a11y[named];
        int labelledBy = a11y.LabelledBy != 0 ? FindRelated(named, a11y.LabelledBy) : -1;
        int describedBy = a11y.DescribedBy != 0 ? FindRelated(index, a11y.DescribedBy) : -1;
        string label = NameOf(index, named, labelledBy, role, parent >= 0 ? list[parent].Name : null, name);
        string description = DescriptionOf(index, a11y.Description, describedBy, label, name);

        (RectF bounds, bool shown, float opacity) = PlaceOfText(index);
        if (shown)
        {
            state |= SemanticState.Visible;
        }

        // A control's part numbers itself: its id isn't one a page gave, so it isn't shown or read as one.
        int? key = (ulong)node.Key >> 62 == 1 && !IsControlPart(index) ? (int)(uint)node.Key : null;
        return new SemanticNode(
            index + 1,
            parent,
            depth,
            role,
            label,
            value.Text,
            state,
            bounds,
            opacity,
            key,
            value.Minimum,
            value.Maximum,
            value.Step,
            value.Caret,
            value.Anchor)
        {
            Description = description,
            Language = LanguageOf(index),
            LabelledBy = labelledBy >= 0 ? labelledBy + 1 : 0,
            DescribedBy = describedBy >= 0 ? describedBy + 1 : 0,
            Shortcut = node.HasClick ? node.Shortcut : default,
            Level = node.Level,
            Number = value.Number,
            LinkStart = node.IsSpan ? LinkOffset(index, node.SpanStart) : -1,
            LinkEnd = node.IsSpan ? LinkOffset(index, node.SpanEnd) : -1,
            MultiLine = value.Runs != null,
            TextRuns = value.Runs,
            InTray = node.Tray,
            AfterSeparator = afterSeparator,
        };
    }

    // The language its words are in, set on it or on what it's in; null for the window's.
    private string? LanguageOf(int index)
    {
        for (int at = index; at >= 0; at = _nodes[at].Parent)
        {
            if (_a11y[at].Language is { } language)
            {
                return language;
            }
        }

        return null;
    }

    // What it is now: focused, checked, open, busy and the rest. What its value adds is ValueOf's.
    private SemanticState StateOf(int index)
    {
        ref Node node = ref _nodes[index];
        var state = SemanticState.None;
        if (_focus.Node == index)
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

        if (node.Modal && index == _popups.TopModal)
        {
            state |= SemanticState.Modal;
        }

        if (_pointer.Hovered == index)
        {
            state |= SemanticState.Hovered;
        }

        if (_pointer.Pressed == index)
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

        if (node.HasInput)
        {
            ref readonly InputDesc<TMsg> input = ref _inputs[index];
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

        if (node.HasText && _fields.At(index) == null && _pageSelection.RootOf(index) >= 0)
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

        return state;
    }

    // An element's value: text, a number with its range, or a selection in it.
    private struct SemanticValue()
    {
        public string? Text;
        public double Minimum, Maximum, Step;
        public double Number = double.NaN; // a value given as a number, read as words (ValueText)
        public int Caret = -1;
        public int Anchor = -1;
        public List<TextAttributeRun>? Runs;
        public SemanticState State;        // what the value says of the element's state
    }

    private SemanticValue ValueOf(int index)
    {
        ref Node node = ref _nodes[index];
        var value = new SemanticValue();
        if (node.HasInput && _inputs[index].HasValue && _fields.At(index) == null)
        {
            ref InputDesc<TMsg> input = ref _inputs.Of(index);
            if (input.LiveValue is { } live)
            {
                (input.Value, input.Min, input.Max) = (live.Value, live.Minimum, live.Maximum);
                input.ValueStep = live.Step;
            }

            value.Text = input.ValueText ?? input.LiveValue?.ValueText
                ?? Math.Round(input.Value, 3).ToString("0.###", CultureInfo.InvariantCulture);
            value.Minimum = input.Min;
            value.Maximum = input.Max;
            value.Step = input.ValueStep;
            value.Number = input.Value;
        }
        else if (node.Part == DocumentPart.Document && _documents.At(index) is { } document)
        {
            value.Text = Documents.Value(document);
            value.Caret = document.Caret;
            value.Anchor = document.Anchor;
            value.Runs = _misspellings.FoldInto(Documents.Runs(document), index, document.Length);
            if (document.IsEmpty && HasLabel(index))
            {
                value.State |= SemanticState.Placeholder;
            }
        }
        else if (_fields.At(index) is { } editor)
        {
            // A password reads as dots.
            value.Text = _fields.IsMasked(index) ? new string('\u2022', editor.Text.Length) : editor.Text.ToString();
            value.Caret = editor.Caret;
            value.Anchor = editor.Anchor;
            if (!_fields.IsMasked(index))
            {
                value.Runs = _misspellings.FoldInto(null, index, editor.Text.Length);
            }

            if (node.HasInput && _inputs[index].LiveValue is { } number)
            {
                value.Minimum = number.Minimum;
                value.Maximum = number.Maximum;
                value.Step = number.Step;
                value.Number = number.Value; // the text may be a draft, "-", not yet a number
            }
        }
        else if (node.HasProgress)
        {
            value.Maximum = 1;
            if (node.Progress < 0)
            {
                value.State |= SemanticState.Busy;
            }
            else
            {
                value.Text = MathF.Round(node.Progress, 3).ToString("0.###", CultureInfo.InvariantCulture);
            }
        }
        else if (node.HasInput && _inputs[index].ValueText is { } words)
        {
            value.Text = words; // words alone, with no number behind them
        }
        else if (node.TextLayout != null)
        {
            (value.Anchor, value.Caret) = SelectedIn(index);
        }

        return value;
    }

    // Selected text, in the trimmed text the name gives; the caret is where the selection's focus is. -1s for none.
    private (int Anchor, int Caret) SelectedIn(int text)
    {
        int start = -1;
        int end = -1;
        int at = 0;
        bool backwards = false;
        for (int piece = text; piece >= 0; piece = _nodes.NextPiece(piece))
        {
            (int from, int to) = _marks.SelectionOf(piece);
            if (to > from && start < 0)
            {
                start = at + from;
                backwards = _pageSelection.FocusIsFirstIn(piece, from);
            }

            end = to > from ? at + to : end;
            at += TextOf(piece).Length + 1;
        }

        if (start < 0)
        {
            return (-1, -1);
        }

        (int first, int last) = WordsIn(text);
        start = Math.Clamp(start - first, 0, last - first);
        end = Math.Clamp(end - first, 0, last - first);
        return backwards ? (end, start) : (start, end);
    }

    // Whether the element was given a name, kept or formatted.
    private bool HasLabel(int index) => _labels[index] != null || _labelLengths[index] > 0;

    // The name the element was given, a formatted one made a string now and kept until it changes; null for none.
    private string? LabelOf(int index)
    {
        if (_labels[index] == null && _labelLengths[index] > 0)
        {
            _labels[index] = new string(_labelChars[index]!, 0, _labelLengths[index]);
        }

        return _labels[index];
    }

    // Names, strongest first: Label(), LabelledBy(), a text field's placeholder, a menu's opener, the element's own
    // text, and for a control with no text, its tooltip. The name of what it's in is parentName.
    private string NameOf(int index, int named, int labelledBy, Role role, string? parentName, StringBuilder name)
    {
        ref Node node = ref _nodes[index];
        string label;
        if (LabelOf(named) is { } explicitLabel && !_a11y[named].LabelIsFallback)
        {
            label = explicitLabel;
        }
        else if (labelledBy >= 0 && WordsOf(labelledBy, name) is { Length: > 0 } words)
        {
            label = words;
        }
        else if (LabelOf(named) is { } fallback)
        {
            label = fallback;
        }
        else if (LabelOf(index) is { } own)
        {
            label = own; // the box had a LabelledBy that found nothing
        }
        else if (ControlNameOf(index) is { } partName)
        {
            label = partName;
        }
        else if (role == Role.Menu && parentName != null)
        {
            label = parentName; // a menu is named by what opened it
        }
        else if (node.NamedByParent && parentName != null)
        {
            label = parentName; // a divider, by its split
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
        else if (NamingChild(index) is >= 0 and var naming)
        {
            name.Clear();
            AppendText(naming, name);
            label = name.ToString(); // by the words of the child made with NamesParent()
        }
        else if (_fields.At(index) != null
            || node.Part == DocumentPart.Document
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

        return label;
    }

    // Description(), DescribedBy(), or a tooltip that says more than the name.
    private string DescriptionOf(int index, string? described, int describedBy, string label, StringBuilder name)
    {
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

        return described ?? "";
    }

    /// <summary>A span's characters, from its paragraph's text.</summary>
    private ReadOnlySpan<char> SpanText(int index)
    {
        ref Node node = ref _nodes[index];
        int parent = node.Parent;
        if (parent < 0 || _nodes[parent].TextLayout is not { } layout)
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
        return parent < 0 || _nodes[parent].TextLayout == null ? offset : OffsetInName(parent, offset);
    }

    // An offset in a piece of a text as an offset in the whole of it, trimmed as its name is.
    private int OffsetInName(int piece, int offset)
    {
        int first = _nodes.FirstPiece(piece);
        (int start, int end) = WordsIn(first);
        for (int before = first; before != piece; before = _nodes.NextPiece(before))
        {
            offset += TextOf(before).Length + 1;
        }

        return Math.Clamp(offset - start, 0, end - start);
    }

    private ReadOnlySpan<char> TextOf(int node) =>
        _nodes[node].TextLayout is { } layout ? layout.Text : default;

    // From the first character of a text that isn't blank to past the last, in its pieces with a line break between.
    private (int Start, int End) WordsIn(int first)
    {
        int start = 0;
        int end = 0;
        int at = 0;
        for (int piece = first; piece >= 0; piece = _nodes.NextPiece(piece))
        {
            ReadOnlySpan<char> text = TextOf(piece);
            ReadOnlySpan<char> words = text.TrimEnd();
            if (words.Length > 0)
            {
                start = end > 0 ? start : at + text.Length - text.TrimStart().Length;
                end = at + words.Length;
            }

            at += text.Length + 1;
        }

        return (start, end);
    }

    // The element a relation names, the nearest with that id: inside the element, then among its parent's other
    // children, and so on up; never the element itself. A control's part means the nearest of any. The page's own
    // element means one the page described before a control's part with the id (a page's LabelledBy(1) isn't a
    // badge's dot), and a part only where none has it (a dialog the page made, named by the title it holds).
    private int FindRelated(int node, long key)
    {
        if (IsControlPart(node))
        {
            return FindRelated(node, key, parts: true);
        }

        int found = FindRelated(node, key, parts: false);
        return found >= 0 ? found : FindRelated(node, key, parts: true);
    }

    private int FindRelated(int node, long key, bool parts)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (FindKeyed(child, key, node, parts) is var inside and >= 0)
            {
                return inside;
            }
        }

        int searched = node;
        for (int ancestor = _nodes[node].Parent; ancestor >= 0; searched = ancestor, ancestor = _nodes[ancestor].Parent)
        {
            for (int child = _nodes[ancestor].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (child != searched && FindKeyed(child, key, node, parts) is var found and >= 0)
                {
                    return found;
                }
            }
        }

        return -1;
    }

    private int FindKeyed(int node, long key, int except, bool parts)
    {
        if (node != except && _nodes[node].Key == key && (parts || !IsControlPart(node)))
        {
            return node;
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (FindKeyed(child, key, except, parts) is var found and >= 0)
            {
                return found;
            }
        }

        return -1;
    }

    /// <summary>What an element says when another names or describes itself by it: its label, else its text.</summary>
    private string WordsOf(int node, StringBuilder builder)
    {
        if (LabelOf(node) is { } label && !_a11y[node].LabelIsFallback)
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

        if (_nodes[node].HasText && _nodes[node].TextLayout is { } layout && !_nodes[node].ShowsPlaceholder)
        {
            ReadOnlySpan<char> text = layout.Text.Trim();
            if (_nodes.NextPiece(node) >= 0)
            {
                AppendPieces(node, builder);
            }
            else if (!text.IsEmpty)
            {
                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(text);
            }
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = AfterText(child))
        {
            if (!_nodes[child].Overlay && !IsOwnControl(child))
            {
                AppendText(child, builder);
            }
        }
    }

    // A text in several pieces, a line break between two, trimmed as one: the blank lines and indents inside stay.
    private void AppendPieces(int first, StringBuilder builder)
    {
        (int start, int end) = WordsIn(first);
        if (end > start && builder.Length > 0)
        {
            builder.Append(' ');
        }

        int at = 0;
        for (int piece = first; piece >= 0; piece = _nodes.NextPiece(piece))
        {
            if (at > start && at <= end)
            {
                builder.Append('\n');
            }

            ReadOnlySpan<char> text = TextOf(piece);
            int from = Math.Clamp(start - at, 0, text.Length);
            int to = Math.Clamp(end - at, from, text.Length);
            builder.Append(text[from..to]);
            at += text.Length + 1;
        }
    }

    /// <inheritdoc/>
    public long MenuBarSignature
    {
        get
        {
            if (_nodes.HighWater <= 0 || !_nodes[0].Alive)
            {
                return 0;
            }

            int bar = FindMenuBar(0);
            if (bar < 0)
            {
                return 0;
            }

            var hash = new HashCode();
            int titles = HashTitles(bar, ref hash);
            return ((long)titles << 32) | (uint)hash.ToHashCode();
        }
    }

    // The first menu bar, in the order the tree describes it.
    private int FindMenuBar(int node)
    {
        if (_nodes[node].Inert)
        {
            return -1;
        }

        if (EffectiveRole(node, inMenu: false) == Role.MenuBar)
        {
            return node;
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            int found = FindMenuBar(child);
            if (found >= 0)
            {
                return found;
            }
        }

        return -1;
    }

    // The titles under a bar into the hash, each one's text: what its menus open from, not what they hold.
    private int HashTitles(int node, ref HashCode hash)
    {
        int titles = 0;
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Overlay || _nodes[child].Inert)
            {
                continue;
            }

            Role role = EffectiveRole(child, inMenu: false);
            if (role is Role.MenuItem or Role.CheckMenuItem or Role.RadioMenuItem)
            {
                HashText(child, ref hash);
                hash.Add('\n');
                titles++;
            }
            else if (role != Role.Menu)
            {
                titles += HashTitles(child, ref hash);
            }
        }

        return titles;
    }

    // A node's text as AppendText reads it, into a hash.
    private void HashText(int node, ref HashCode hash)
    {
        if (_nodes[node].Role == Role.Decoration)
        {
            return;
        }

        if (_nodes[node].HasText && _nodes[node].TextLayout is { } layout && !_nodes[node].ShowsPlaceholder)
        {
            hash.Add(string.GetHashCode(layout.Text.Trim()));
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (!_nodes[child].Overlay && !IsOwnControl(child))
            {
                HashText(child, ref hash);
            }
        }
    }
}
