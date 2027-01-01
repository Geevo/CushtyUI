using CushtyUI.Platform;

namespace CushtyUI;

// Moving the focus by the keyboard: Tab and the arrows in a group. TabOrder and RovingGroups say where a key goes, and
// here the focus goes there and what it chose is clicked.
internal sealed partial class ElementTree<TMsg> : IFocusable
{
    private readonly RovingGroups _groups;
    private readonly TabOrder _tabOrder;

    // A virtual list box scrolling to an end row for Home or End, -1 for none.
    private int _edgeGroup = -1;
    private bool _edgeForward;
    private double _edgeUntil;

    bool IFocusable.TakesFocus(int node) => IsFocusable(node);

    int IFocusable.TabIndexOf(int node) => TabIndexOf(node);

    bool IFocusable.IsEntry(int node) => _fields.At(node) != null || _nodes[node].Role == Role.ComboBox;

    bool IFocusable.IsTabGroup(int node) => _nodes[node].HasInput && _inputs[node].TabGroup;

    int IFocusable.CurrentRowOf(int list) => RowsAt(list) is { } rows ? RowNode(list, rows.RowNow) : -1;

    private bool IsFocusable(int node) => _nodes[node].Alive && !_nodes[node].Disabled
        && !_nodes[node].Inert
        && !(_nodes[node].HasInput && _inputs[node].Unfocusable)
        && (_nodes[node].HasClick
            || _fields.At(node) != null
            || _nodes[node].Part == DocumentPart.Document
            || TakesFocus(node)
            || IsBareScroller(node, overflowing: true)
            // an empty list is a stop of its own
            || (IsListContainer(node) && RowNode(node, 0) < 0 && _nodes[node].FirstChild < 0));

    /// <summary>Focuses the element with this visual id (-1 clears focus).</summary>
    public void Focus(int visualId, double now)
    {
        Now = now;
        LastCommands = 0;
        int node = _nodes.OfVisual(visualId);
        SetFocus(node >= 0 && IsFocusable(node) ? node : -1);
    }

    /// <summary>
    /// Moves focus to the next (or previous) clickable element in tree order, wrapping around. A radio group or
    /// tab list is one stop: Tab lands on its selected item (or its first) and the next Tab leaves it.
    /// </summary>
    public bool FocusNext(bool backward, double now)
    {
        Now = now;
        LastCommands = 0;
        _focusBackward = backward;
        return FocusNextWithin(0, -1, backward);
    }

    // Tab over the elements from root up to end (exclusive; -1 for the whole page).
    private bool FocusNextWithin(int root, int end, bool backward)
    {
        Navigated(); // the ring shows where the focus stays too, a page's one control
        int from = _focus.Node, group = -1;
        if (from >= 0)
        {
            group = IsListContainer(from) ? from : _groups.Of(from);
        }

        int target = _tabOrder.Next(from, group, root, end, backward);
        if (target < 0)
        {
            return false;
        }

        SetFocus(target);
        if (_fields.At(target) is { Multiline: false } editor)
        {
            // Tab into a field of one line selects its text, as everywhere: typing replaces it, an arrow keeps it.
            editor.SelectAll();
            SyncEditor(target);
            LeavePrimarySelection(target, editor);
            _tabSelected = (target, editor.TextVersion);
        }

        return true;
    }

    // The field whose text Tab selected, and the text's version then.
    private (int Field, int Version) _tabSelected = (-1, 0);

    // The focus left a field for good: a selection Tab made goes, as it was only there to type over. One the person
    // made stays, paler.
    private void DropTabSelection(int field)
    {
        if (_tabSelected.Field != field)
        {
            return;
        }

        if (_fields.At(field) is { HasSelection: true } editor
            && editor.TextVersion == _tabSelected.Version
            && editor.SelectionStart == 0
            && editor.SelectionEnd == editor.Length)
        {
            editor.MoveTo(editor.Length, extend: false);
        }

        _tabSelected.Field = -1;
    }

    /// <summary>
    /// Arrow keys on an item of a radio group (Up, Down, Left, Right), tab list (Left, Right, Home, End) or list box
    /// (Up, Down, Home, End, stopping at its ends): moves focus to the next enabled item, wrapping, and returns its
    /// click message (selection follows focus).
    /// Ctrl+Tab and Ctrl+Shift+Tab select the next or previous tab of the tab list nearest the focus, wherever
    /// the focus is (true with <paramref name="moved"/> false when there is nothing to move to).
    /// </summary>
    public bool RovingKey(int key, KeyModifiers modifiers, double now, out bool moved, out TMsg message)
    {
        moved = false;
        message = default;
        bool ctrlTab = key == Keys.Tab && (modifiers & KeyModifiers.Ctrl) != 0;
        int group, from;
        GroupStep step;
        if (ctrlTab)
        {
            group = _groups.NearestTabList(_focus.Node);
            if (group < 0)
            {
                return false;
            }

            from = _groups.SelectedIn(group);
            step = new GroupStep(Forward: (modifiers & KeyModifiers.Shift) == 0, ToEnd: false);
        }
        else
        {
            bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
            from = _focus.Node;
            group = from >= 0 && plain ? _groups.Of(from) : -1;
            if (group < 0
                || _nodes[group].Roving is Roving.List or Roving.Grid
                || _groups.StepFor(group, TurnedRound(group, key)) is not { } found)
            {
                return false;
            }

            step = found;
            from = _groups.ItemOf(group, from);
        }

        Now = now;
        LastCommands = 0;
        GroupNeighbours around = _groups.Around(group, from);
        // A list box stops at its ends rather than wrapping round, as a list does.
        bool isListBox = _nodes[group].Roving == Roving.Options;
        bool atEnd = from == (step.Forward ? around.Last : around.First);
        // With the arrows moving the focus, a group's items are each a stop the arrows reach by where they are, and
        // a list box's ends let the arrow go on out of it.
        bool arrow = key is Keys.Up or Keys.Down or Keys.Left or Keys.Right;
        if (ArrowsMoveFocus && arrow && (!isListBox || (!step.ToEnd && atEnd)))
        {
            return false;
        }

        if (isListBox && ((!step.ToEnd && atEnd) || (step.ToEnd && ScrollsToEnd(group, step.Forward))))
        {
            return true;
        }

        int target = around.At(step);
        if (target < 0 || (target == from && _nodes[target].Checked))
        {
            return true;
        }

        if (!ctrlTab || (_focus.Node >= 0 && _groups.Of(_focus.Node) == group))
        {
            SetFocus(target);
        }

        moved = true;
        message = _clicks[target];
        return true;
    }

    // Home or End in a long virtual list box: where its end row isn't realised, scrolls it in, to move there once it
    // is. False where the row is there already.
    private bool ScrollsToEnd(int group, bool forward)
    {
        if (!_nodes[group].Virtual)
        {
            return false;
        }

        int row = EndRowOf(group, forward);
        if (row < 0 || IsRealised(group, row))
        {
            return false;
        }

        RevealRowOf(group, row, Now);
        _edgeGroup = group;
        _edgeForward = forward;
        _edgeUntil = Now + 1;
        return true;
    }

    // After a render: if the end row Home or End scrolled to is realised now, focus and select it.
    private void ApplyPendingEdge()
    {
        int group = _edgeGroup;
        if (group < 0)
        {
            return;
        }

        if (!_nodes[group].Alive || !_nodes[group].Virtual || Now > _edgeUntil)
        {
            _edgeGroup = -1;
            return;
        }

        if (!IsRealised(group, EndRowOf(group, _edgeForward)))
        {
            return;
        }

        _edgeGroup = -1;
        int target = _groups.Around(group, -1).At(new GroupStep(_edgeForward, ToEnd: true));
        if (target < 0)
        {
            return;
        }

        SetFocus(target);
        if (!_nodes[target].Checked)
        {
            QueueMessage(_clicks[target]);
        }
    }

    private int EndRowOf(int list, bool last) => last ? _nodes[list].VCount - 1 : 0;

    private bool IsRealised(int list, int row) => row >= _nodes[list].VFirst && row < _nodes[list].VEnd;
}
