using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// One visible row of a <c>TreeView</c>: the app flattens its hierarchy into these, in order, leaving
/// out the children of closed nodes.
/// </summary>
/// <param name="Label">What the row says (and what typing finds it by).</param>
/// <param name="Depth">0 for a top-level row, 1 for its children, and so on.</param>
/// <param name="HasChildren">It can be opened: it shows a chevron.</param>
/// <param name="Expanded">It is open: its children follow it.</param>
/// <param name="Icon">Drawn before the label, in <paramref name="IconColor"/>.</param>
/// <param name="Id">
/// The app's id for the node, the same on every flattening and unique in the tree (or -1 for every row: rows are then
/// matched by position). With ids, rows move to their new places when a node opens or closes.
/// </param>
/// <param name="Detail">Shown after the label in the muted text colour, cut short first when the row is narrow: a size,
/// a count, where it came from. Not part of what typing finds the row by.</param>
/// <param name="IconColor">The icon's colour, the theme's muted text where null: an editor's file tree colours a file's
/// icon by its kind.</param>
public readonly record struct TreeRow(
    string Label,
    int Depth = 0,
    bool HasChildren = false,
    bool Expanded = false,
    VectorPath? Icon = null,
    int Id = -1,
    string? Detail = null,
    ColorF? IconColor = null);

/// <summary>What the user asked a <c>TreeView</c> for: read it in the tree's message.</summary>
public enum TreeAction : byte
{
    /// <summary>Nothing.</summary>
    None,
    /// <summary>A row was selected (<see cref="TreeState.Selected"/> is already set).</summary>
    Select,
    /// <summary>Open the row: describe its children after it.</summary>
    Expand,
    /// <summary>Close the row.</summary>
    Collapse,
    /// <summary>
    /// Enter, or a double click (the second click only, not a third): open the thing the row stands for.
    /// </summary>
    Activate,
}

/// <summary>
/// App-owned state of a <c>TreeView</c>: keep one instance per tree and pass it on every render. The
/// tree writes <see cref="Selected"/> and, with each message, <see cref="Action"/> and <see cref="Target"/>; the app
/// opens and closes rows in its own data and flattens it again. Chained on the tree, <c>OnContextMenu</c> is any row's
/// menu (<see cref="RowsState.MenuRow"/>) and <c>OnDrop</c> a drop on any (<see cref="RowsState.DropRow"/>).
/// </summary>
public sealed class TreeState(int selected = -1) : RowsState
{
    // The rows of the last render (the app's array, not copied), for keys that reach rows not realised.
    private TreeRow[] _rows = [];
    private int _count;
    private int _chosen = -1; // a row chosen that isn't there yet: the next render may bring it

    /// <summary>The selected row (an index into the rows), or -1.</summary>
    public int Selected
    {
        get;
        set
        {
            field = value;
            _chosen = -1;
        }
    } = selected;

    /// <summary>
    /// A click anywhere on a row with children selects it and opens or closes it, as in an editor's file tree. Off
    /// (the default), a click selects and only the chevron, or a double click, opens one.
    /// </summary>
    public bool OpenOnClick { get; set; }

    /// <summary>
    /// Each row's height in logical px, 28 by default; an editor's file tree, dense,
    /// has 22 or 24.
    /// </summary>
    public float RowHeight { get; set; } = TableState.StandardRowHeight;

    /// <summary>How far each level is set in from the one above, in logical px: 16 by default; a deep tree (an
    /// element inspector's) keeps its names in view with less.</summary>
    public float Indent { get; set; } = 16;

    /// <summary>What the last message asks for.</summary>
    public TreeAction Action { get; private set; }

    /// <summary>The row the last message is about.</summary>
    public int Target { get; private set; }

    /// <summary>Binds the current render's visible rows and clamps <see cref="Selected"/>.</summary>
    public int BindRows(TreeRow[] rows, int count)
    {
        count = Math.Clamp(count, 0, rows.Length);
        _rows = rows;
        _count = count;
        if (_chosen >= 0)
        {
            Selected = _chosen < count ? _chosen : Selected;
            _chosen = -1;
        }

        if (Selected >= count)
        {
            Selected = count - 1;
        }

        return count;
    }

    /// <inheritdoc/>
    protected override int CurrentRow => Selected;

    /// <summary>
    /// Selects a row, as a click on it does: one the same command added is selected once the window is rendered with
    /// it, and a row there isn't then leaves the one selected. It sends no message: <c>Focus("tree", row)</c> from a
    /// command also scrolls the row into view and gives it the keyboard focus.
    /// </summary>
    public override void Choose(int row)
    {
        if ((uint)row < (uint)_count)
        {
            Selected = row;
        }
        else
        {
            _chosen = row;
        }
    }

    /// <inheritdoc/>
    protected override string? TextOfRow(int row) => _rows[row].Label;

    // The chevron, the first thing in a row, opens and closes it; a press elsewhere selects it, and with OpenOnClick
    // opens and closes it too, every click, however quick.
    /// <inheritdoc/>
    protected override bool OnRowPress(int row, int cell, int clicks, KeyModifiers modifiers)
    {
        TreeRow pressed = RowAt(row);
        bool chevron = cell == 0;
        if (!(chevron && pressed.HasChildren))
        {
            Selected = row;
        }

        if (pressed.HasChildren && (chevron || OpenOnClick))
        {
            Ask(pressed.Expanded ? TreeAction.Collapse : TreeAction.Expand, row);
        }
        else
        {
            // The second click of a run activates; a third is a click again, not a second activation undoing it.
            Ask(clicks == 2 ? TreeAction.Activate : TreeAction.Select, row);
        }

        return true;
    }

    /// <inheritdoc/>
    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        bool ctrl = (modifiers & KeyModifiers.Ctrl) != 0;
        if ((modifiers & KeyModifiers.Alt) != 0)
        {
            return false;
        }

        if (RowForKey(key, _count) is { } target)
        {
            if (target >= 0 && !ctrl)
            {
                bool moved = Selected != target;
                Selected = target;
                Ask(TreeAction.Select, target);
                if (moved)
                {
                    Send();
                }

                MoveToRow(target);
            }

            return target < 0 || !ctrl;
        }

        int current = FocusedPart ?? Selected;
        if ((uint)current < (uint)_count && RowKey(key, current))
        {
            return true;
        }

        bool command = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        if (command || key <= Keys.Space || key >= 0x7F || _count == 0)
        {
            return false;
        }

        // Typing finds the next row whose label starts with what was typed.
        char letter = (char)key;
        if (RowTyped(new ReadOnlySpan<char>(in letter), _count) is { } found && found != current)
        {
            Select(found);
        }

        return true;
    }

    // Right opens a row, or goes to its first child; Left closes it, or goes to the row it's in.
    private bool RowKey(int key, int current)
    {
        TreeRow row = _rows[current];
        switch (key)
        {
            case Keys.Right:
                if (row.HasChildren && !row.Expanded)
                {
                    Ask(TreeAction.Expand, current);
                    Send();
                }
                else if (row.HasChildren && RowAt(current + 1).Depth > row.Depth)
                {
                    Select(current + 1);
                }

                return true;
            case Keys.Left:
                if (row.HasChildren && row.Expanded)
                {
                    Ask(TreeAction.Collapse, current);
                    Send();
                }
                else if (Above(current) is >= 0 and int parent)
                {
                    Select(parent);
                }

                return true;
            case Keys.Enter or Keys.KeypadEnter:
                Ask(TreeAction.Activate, current);
                Send();
                return true;
            case Keys.Space:
                return true;
        }

        return false;
    }

    // A screen reader opens and closes a row, as Right and Left do on it.
    /// <inheritdoc/>
    protected override bool OnExpand(int? part, bool expand)
    {
        if (part is not { } row || !RowAt(row).HasChildren)
        {
            return false;
        }

        if (RowAt(row).Expanded != expand)
        {
            Ask(expand ? TreeAction.Expand : TreeAction.Collapse, row);
            Send();
        }

        return true;
    }

    internal TreeRow RowAt(int row) => (uint)row < (uint)_count ? _rows[row] : default;

    // The row a row is in, or -1.
    private int Above(int row)
    {
        int above = row - 1;
        while (above >= 0 && _rows[above].Depth >= _rows[row].Depth)
        {
            above--;
        }

        return above;
    }

    private void Select(int row)
    {
        Selected = row;
        Ask(TreeAction.Select, row);
        Send();
        MoveToRow(row);
    }

    private void Ask(TreeAction action, int row)
    {
        Action = action;
        Target = row;
    }
}
