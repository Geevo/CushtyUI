using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>A column of a <c>Table</c>.</summary>
/// <param name="Header">The column's title.</param>
/// <param name="Width">Its starting width in logical px (the user can drag it wider or narrower).</param>
/// <param name="MinWidth">The narrowest the user can make it.</param>
/// <param name="Sortable">Clicking the title asks to sort by it.</param>
/// <param name="Align">How its cells' text is aligned (numbers read best at the end).</param>
/// <param name="Share">Takes this share of the room the columns leave in a table wider than they add up to, as
/// <c>Grow</c>: a Name column with <c>Share: 1</c> fills a card's width and the rest keep theirs.</param>
/// <param name="Tooltip">What the header's tooltip says: by default "Sort by {Header}" for a sortable column and
/// nothing for another; <c>""</c> for none.</param>
public readonly record struct TableColumn(
    string Header,
    float Width = 120,
    float MinWidth = 40,
    bool Sortable = true,
    TextAlign Align = TextAlign.Start,
    float Share = 0,
    string? Tooltip = null);

/// <summary>What the user asked a <c>Table</c> for: read it in the table's message.</summary>
public enum TableAction : byte
{
    /// <summary>Nothing.</summary>
    None,
    /// <summary>
    /// The selection changed (or the focus moved across rows, or across cells with
    /// <see cref="TableState.CellSelection"/>), or a selection box was let go
    /// (<see cref="TableState.Boxing"/> is false again).
    /// </summary>
    Select,
    /// <summary>
    /// Sort by <see cref="TableState.SortColumn"/>, <see cref="TableState.SortDescending"/> (already set).
    /// </summary>
    Sort,
    /// <summary>
    /// A column's width changed (<see cref="TableState.Widths"/>): its edge dragged, or double-clicked to fit what it
    /// shows.
    /// </summary>
    Resize,
    /// <summary>Enter, or a double click, on <see cref="TableState.FocusRow"/>.</summary>
    Activate,
    /// <summary>
    /// A column was dragged to another place (<see cref="TableState.MovableColumns"/>): <see cref="TableState.Target"/>
    /// is the column, and <see cref="TableState.ColumnOrder"/> already says where each now is.
    /// </summary>
    MoveColumn,
    /// <summary>
    /// The rows on screen came near the last of <see cref="TableState.Count"/> while
    /// <see cref="TableState.MoreToLoad"/>: <see cref="TableState.Target"/> is the count, and
    /// <see cref="TableState.Loading"/> is already true. Fetch the next rows, then add them and set Loading false.
    /// </summary>
    LoadMore,
}

/// <summary>What a double click on a column's edge does to the column's width.</summary>
public enum EdgeDoubleClick : byte
{
    /// <summary>Fits it to its title and the cells of the rows built, up to 1000 px.</summary>
    Fit,
    /// <summary>Puts back the width it was made with, <see cref="TableColumn.Width"/>.</summary>
    Reset,
}

/// <summary>
/// How close a <see cref="TableState"/>'s rows sit: their height, and the header's and the cells' padding.
/// </summary>
public enum TableDensity : byte
{
    /// <summary>Rows of 28 px, cells padded 8 px each side.</summary>
    Standard,
    /// <summary>Rows of 24 px, cells padded 6 px: more rows in the room, for a dense list.</summary>
    Compact,
    /// <summary>Rows of 40 px, cells padded 12 px: room for a control in a cell, or a touch screen.</summary>
    Large,
}

/// <summary>
/// App-owned state of a <c>Table</c>: keep one instance per table and pass it on every render. It holds
/// the columns and their widths, the sort the header shows, and which rows are selected (by index: when the app
/// sorts or filters, it decides what stays selected).
/// </summary>
public sealed class TableState : RowsState
{
    private bool[] _selected = new bool[64];
    private int _chosen = -1; // a row chosen that isn't there yet: the next render may bring it

    /// <summary>A table with these columns: make it once and keep it in a field.</summary>
    public TableState(params TableColumn[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        Columns = columns;
        Widths = new float[columns.Length];
        _headerTips = new string?[columns.Length];
        _headerTipsFor = new string?[columns.Length];
        _edges = new EdgeDrag?[columns.Length];
        _order = new int[columns.Length];
        _shownOrder = new int[columns.Length];
        for (int i = 0; i < columns.Length; i++)
        {
            Widths[i] = MathF.Max(columns[i].MinWidth, columns[i].Width);
            _order[i] = i;
        }
    }

    /// <summary>The columns, in the order they were given.</summary>
    public TableColumn[] Columns { get; }

    /// <summary>
    /// Space toggles the focused row's selection, as in a list of files to tick, rather than selecting it alone;
    /// Ctrl+Space toggles either way. Not with <see cref="CellSelection"/>, where Space keeps the chosen cell's row.
    /// </summary>
    public bool SpaceToggles { get; set; }

    // Each header's tooltip, made once for the header it was made for rather than each render.
    private readonly string?[] _headerTips;
    private readonly string?[] _headerTipsFor;

    /// <summary>Tooltip shown on the header cell for <paramref name="column"/>, if any.</summary>
    public string? HeaderTooltip(int column)
    {
        TableColumn definition = Columns[column];
        if (definition.Tooltip is { } tooltip)
        {
            return tooltip.Length == 0 ? null : tooltip;
        }

        if (!definition.Sortable)
        {
            return null;
        }

        if (!ReferenceEquals(_headerTipsFor[column], definition.Header))
        {
            _headerTipsFor[column] = definition.Header;
            _headerTips[column] = "Sort by " + definition.Header;
        }

        return _headerTips[column];
    }

    /// <summary>
    /// Each row's height in logical px, 28 by default: 48 or so for a cell of two
    /// lines, a name over an email.
    /// </summary>
    public float RowHeight { get; set; } = StandardRowHeight;

    /// <summary>
    /// How close the rows sit: setting it sets <see cref="RowHeight"/> (24, 28 or 40 px), and the header's height
    /// and the cells' side padding follow it. Set <see cref="RowHeight"/> after it for rows of another height.
    /// </summary>
    public TableDensity Density
    {
        get => _density;
        set
        {
            _density = value;
            RowHeight = value switch
            {
                TableDensity.Compact => CompactRowHeight,
                TableDensity.Large => LargeRowHeight,
                _ => StandardRowHeight,
            };
        }
    }

    internal const float StandardRowHeight = 28;
    private const float CompactRowHeight = 24, LargeRowHeight = 40;
    private TableDensity _density;

    // The header's height: as tall as a row of the density, 36 px at most.
    /// <summary>Header row height in logical px for the current density.</summary>
    public float HeaderHeight => _density switch
    {
        TableDensity.Compact => CompactRowHeight,
        TableDensity.Large => 36,
        _ => StandardRowHeight,
    };

    // Each side of a cell, and of a title, unless the cell is given its own padding.
    /// <summary>Horizontal cell padding in logical px for the current density.</summary>
    public float CellPadding => _density switch
    {
        TableDensity.Compact => 6,
        TableDensity.Large => 12,
        _ => 8,
    };

    /// <summary>
    /// Every other row has <see cref="Theme.Stripe"/> laid over it, the second, fourth and on, so a wide row is
    /// easy to follow across. A selected row keeps <see cref="Theme.Selection"/>. Off by default.
    /// </summary>
    public bool Striped { get; set; }

    /// <summary>
    /// The table is as tall as its header and rows, for a table on a page that scrolls (in a card, a settings page).
    /// Off by default: the table fills its parent and its rows scroll in it, for a long list in a pane.
    /// </summary>
    public bool FitRows { get; set; }

    /// <summary>
    /// Rows select from a click and the arrow keys (on by default). Off for a table that only shows things, whose rows
    /// hold their own buttons: no highlight follows the pointer and a click on a row does nothing.
    /// </summary>
    public bool Selectable { get; set; } = true;

    /// <summary>
    /// A press on a row anywhere but a control in it, or under the rows, that moves on draws a box and selects the rows
    /// it spans, scrolling them at their top or bottom edge; with Ctrl it adds them to what was selected (on by
    /// default, for a selectable table). A row the app drags itself (<c>onDrag:</c>, <c>draggable:</c>) keeps its drag:
    /// drag out from its name cell to have both. Off: a press and move does nothing more than the press.
    /// </summary>
    public bool SelectionBox { get; set; } = true;

    /// <summary>
    /// A selection box is held: each row it spans sends <see cref="TableAction.Select"/>, and letting it go sends one
    /// more with this false, so an app can wait for that to do what a row's focus starts (a preview).
    /// </summary>
    public bool Boxing => IsBoxing;

    /// <summary>Bounds of the active drag-selection box in the table's local coordinates.</summary>
    public RectF SelectionBoxBounds => Box;

    // A table that chooses cells chooses one: no box.
    /// <inheritdoc/>
    protected override bool DrawsBox => Selectable && SelectionBox && !CellSelection;

    private bool _boxAdds; // Ctrl was held: the box adds to the selection before it

    /// <inheritdoc/>
    protected override void OnBoxPress(bool onRow, KeyModifiers modifiers)
    {
        _boxAdds = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        KeepForBox();
        if (!onRow && !_boxAdds && SelectedCount > 0)
        {
            ClearSelection();
            Ask(TableAction.Select, -1);
            Send();
        }
    }

    /// <inheritdoc/>
    protected override void OnBox(int first, int last, bool up)
    {
        if (!SelectBox(first, last, _boxAdds))
        {
            return;
        }

        bool spans = last >= first;
        if (spans)
        {
            FocusRow = up ? first : last;
            Anchor = up ? last : first;
        }

        Ask(TableAction.Select, spans ? FocusRow : -1);
        Send();
    }

    // Its last change goes with it.
    /// <inheritdoc/>
    protected override void OnBoxEnd(bool cancelled)
    {
        if (!cancelled)
        {
            Ask(TableAction.Select, FocusRow);
            Send();
        }
    }

    // What was selected before the box.
    private bool[] _beforeBox = new bool[64];

    /// <summary>
    /// A row's name, for type-ahead: with it set, letters typed on the table select the first row from the current one
    /// whose name starts with them (typed within a second of each other, ignoring case), scroll it into view and show
    /// what was typed in a bubble at the table's corner; the same letter again steps to the next name it starts, as in
    /// a file manager. The row is in the table's order, as <c>TableRow</c> gets it. Null (the default): no
    /// type-ahead.
    /// </summary>
    public Func<int, string>? TypeAhead { get; set; }

    /// <summary>What has been typed on the table for type-ahead, while its bubble shows; empty otherwise.</summary>
    public ReadOnlySpan<char> Typed => IsTypeAheadShown ? TypedText : default;

    /// <summary>Whether the type-ahead overlay bubble is currently visible.</summary>
    public bool IsTypeAheadShown { get; private set; }

    /// <inheritdoc/>
    protected override bool TakesTyping => TypeAhead != null && Selectable;

    /// <inheritdoc/>
    protected override string? TextOfRow(int row) => TypeAhead?.Invoke(row);

    /// <inheritdoc/>
    protected override bool OnTyping(ReadOnlySpan<char> text)
    {
        // A space starts no name: it's the key that selects the focused row.
        if (text.IsWhiteSpace() && !StillTyping)
        {
            return false;
        }

        int? found = RowTyped(text, Count);
        IsTypeAheadShown = !TypedText.IsEmpty;
        Due = TypingEnds;
        Redraw(); // the bubble shows what was typed
        if (found is { } row)
        {
            Choose(row);
            Ask(TableAction.Select, row);
            Send();
            MoveToRow(row, centred: true);
        }

        return true;
    }

    // The bubble goes a second after the last letter.
    /// <inheritdoc/>
    protected override void OnTimer()
    {
        Due = double.PositiveInfinity;
        if (IsTypeAheadShown)
        {
            IsTypeAheadShown = false;
            Redraw();
        }
    }

    /// <inheritdoc/>
    protected override int CurrentRow => FocusRow;

    /// <inheritdoc/>
    protected override bool SelectsMany => Selectable && !CellSelection;

    // A press on one of several rows selected that may be dragged keeps them all, for the drag to carry; let go with
    // no drag, it selects that row alone.
    private bool _selectsOnRelease;

    // A press selects its row, Ctrl adds or takes it, Shift selects from the anchor to it, and a double click opens it.
    /// <inheritdoc/>
    protected override bool OnRowPress(int row, int cell, int clicks, KeyModifiers modifiers)
    {
        if (!Selectable)
        {
            return false;
        }

        if (CellSelection)
        {
            // One cell, so one row: Ctrl and Shift add none.
            modifiers = KeyModifiers.None;
            FocusColumn = (uint)cell < (uint)_order.Length ? _order[cell] : FocusColumn;
        }

        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        _selectsOnRelease = false;
        bool second = clicks == 2; // its first click did the selecting; this one opens the row
        if (shift && Anchor >= 0)
        {
            SelectRange(Anchor, row, add: ctrl);
        }
        else if (ctrl)
        {
            if (!second)
            {
                Select(row, !IsSelected(row));
            }

            Anchor = row;
        }
        else if (clicks >= 2 && IsSelected(row))
        {
            Anchor = row; // a double click keeps a range it lands in
        }
        else if (MayDragRow && SelectedCount > 1 && IsSelected(row))
        {
            _selectsOnRelease = true;
        }
        else
        {
            SelectOnly(row);
        }

        FocusRow = row;
        Ask(second ? TableAction.Activate : TableAction.Select, row);
        return true;
    }

    /// <inheritdoc/>
    protected override bool OnRowRelease(int row)
    {
        if (!_selectsOnRelease)
        {
            return false;
        }

        _selectsOnRelease = false;
        SelectOnly(row);
        FocusRow = row;
        Ask(TableAction.Select, row);
        return true;
    }

    /// <inheritdoc/>
    protected override bool OnUnusedKey(int key, KeyModifiers modifiers)
    {
        if (!Selectable || (modifiers & KeyModifiers.Alt) != 0)
        {
            return false;
        }

        if (RowForKey(key, Count) is not { } target)
        {
            return RowKey(key, modifiers);
        }

        if (target < 0)
        {
            return true; // no rows
        }

        if (CellSelection)
        {
            modifiers = KeyModifiers.None;
            FocusColumn = FocusColumn >= 0 ? FocusColumn : FirstShownColumn;
        }

        if ((modifiers & KeyModifiers.Shift) != 0)
        {
            if (Anchor < 0)
            {
                Anchor = Math.Max(0, FocusedPart ?? FocusRow);
            }

            SelectRange(Anchor, target);
        }
        else if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) == 0)
        {
            SelectOnly(target);
        }

        FocusRow = target;
        Ask(TableAction.Select, target);
        Send();
        MoveToRow(target);
        return true;
    }

    // A key that stays on the row: the cells beside, all of them, the row selected or opened.
    private bool RowKey(int key, KeyModifiers modifiers)
    {
        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        int row = FocusedPart ?? FocusRow;
        switch (key)
        {
            case Keys.Left or Keys.Right when CellSelection && Columns.Length > 0 && Count > 0:
                MoveCell(row, key == Keys.Left ? -1 : 1);
                return true;
            case Keys.A when ctrl && CellSelection:
                return true; // one cell is chosen at a time
            case Keys.A when ctrl:
                SelectAll();
                Ask(TableAction.Select, row);
                Send();
                return true;
            case Keys.Space when (uint)row < (uint)Count && !StillTyping:
                // One cell is chosen at a time, and its row with it: Space chooses it again rather than taking it off.
                if (!CellSelection && (ctrl || SpaceToggles))
                {
                    Select(row, !IsSelected(row));
                    Anchor = row;
                }
                else
                {
                    SelectOnly(row);
                }

                Ask(TableAction.Select, row);
                Send();
                return true;
            case Keys.Enter or Keys.KeypadEnter when (uint)row < (uint)Count:
                Ask(TableAction.Activate, row);
                Send();
                return true;
        }

        return false;
    }

    // The cell beside, in the order the columns are shown, scrolled into view; its row is chosen if none was.
    private void MoveCell(int row, int places)
    {
        row = Math.Clamp(row, 0, Count - 1);
        FocusColumn = FocusColumn >= 0 ? ColumnBeside(FocusColumn, places) : FirstShownColumn;
        SelectOnly(row);
        FocusRow = row;
        Ask(TableAction.Select, row);
        Send();
        MoveToRow(row, cell: _order.AsSpan().IndexOf(FocusColumn));
    }

    private void SelectOnly(int row)
    {
        ClearSelection();
        Select(row);
        Anchor = row;
    }

    /// <summary>Each column's width in logical px, as the user left it.</summary>
    public float[] Widths { get; }

    /// <summary>
    /// When the columns are wider than the table, its rows scroll sideways (Shift+wheel, a touchpad, the bar) and the
    /// header moves with them. Off by default: the columns then give way where the table is narrower than they add up
    /// to, each in proportion to its width and down to its <see cref="TableColumn.MinWidth"/>.
    /// </summary>
    public bool ScrollSideways { get; set; }

    /// <summary>
    /// What a double click on a column's edge does: fits the column to what it shows (the default), or puts back the
    /// width it was made with. Either sends <see cref="TableAction.Resize"/> if the width changes.
    /// </summary>
    public EdgeDoubleClick EdgeDoubleClick { get; set; }

    /// <summary>
    /// A title dragged sideways moves its column, the rows' cells with it, and the table's message says so
    /// (<see cref="TableAction.MoveColumn"/>). The app still describes each row's cells in the order of
    /// <see cref="Columns"/>; the table shows them in <see cref="ColumnOrder"/>. Off by default.
    /// </summary>
    public bool MovableColumns { get; set; }

    /// <summary>
    /// How many columns, the first in <see cref="ColumnOrder"/>, stay at the table's start while its rows scroll
    /// sideways (<see cref="ScrollSideways"/>), as a spreadsheet's frozen columns: the others scroll under them.
    /// </summary>
    public int PinnedAtStart { get; set; }

    /// <summary>How many columns, the last in <see cref="ColumnOrder"/>, stay at the table's end as its rows scroll
    /// sideways.</summary>
    public int PinnedAtEnd { get; set; }

    // The columns held still at the start and the end, as many as there are, only while the rows scroll sideways.
    /// <summary>Number of columns currently pinned at the start edge.</summary>
    public int PinsAtStart => ScrollSideways ? Math.Clamp(PinnedAtStart, 0, Widths.Length) : 0;

    /// <summary>Number of columns currently pinned at the end edge.</summary>
    public int PinsAtEnd => ScrollSideways ? Math.Clamp(PinnedAtEnd, 0, Widths.Length - PinsAtStart) : 0;

    /// <summary>
    /// Which column is shown at each place, left to right: indexes into <see cref="Columns"/>. Moving a column
    /// changes it; an app that keeps the user's order sets it back with <see cref="MoveColumn"/>.
    /// </summary>
    public ReadOnlySpan<int> ColumnOrder => _order;

    private readonly int[] _order;

    /// <summary>
    /// Shows <paramref name="column"/> at <paramref name="place"/> (0 the leftmost), the others in order.
    /// </summary>
    public void MoveColumn(int column, int place)
    {
        int from = Array.IndexOf(_order, column);
        if (from < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(column));
        }

        Reorder.Move(_order.AsSpan(), from, place);
    }

    // The order this render shows: ColumnOrder, or with the column being dragged at the place it would land.
    /// <summary>Display order of columns for the current render (accounting for a column drag).</summary>
    public ReadOnlySpan<int> ShownOrder => _shownOrder;
    private readonly int[] _shownOrder;

    /// <summary>Index of the column currently being dragged, or -1.</summary>
    public int MovingColumnIndex => DraggedPart is { } part ? ColumnOfTitle(part) : -1;

    // The parts of the header count down from -1, below the rows: each column's title, its edge, and what holds the
    // titles.
    internal static int TitlePart(int column) => ~column;

    private int ColumnOfTitle(int part) => part < 0 && ~part < Columns.Length ? ~part : -1;

    internal int EdgePart(int column) => ~(Columns.Length + column);

    internal int TitlesPart => ~(2 * Columns.Length);

    // A sortable column's title sorts by it, or the other way if it is the sorted one.
    /// <inheritdoc/>
    protected override void OnClick(int part)
    {
        int column = ColumnOfTitle(part);
        if (column < 0)
        {
            return;
        }

        SortDescending = SortColumn == column && !SortDescending;
        SortColumn = column;
        Ask(TableAction.Sort, column);
    }

    /// <inheritdoc/>
    protected override void OnDrop(int? part, int slot)
    {
        int column = MovingColumnIndex;
        if (part == TitlesPart && slot >= 0 && column >= 0)
        {
            MoveColumn(column, slot);
            Ask(TableAction.MoveColumn, column);
        }
    }

    private readonly EdgeDrag?[] _edges;
    private float _pressedWidth; // the column's width as shown when its edge was pressed

    // What drags a column's edge, made once for each.
    internal PointerDrag DragOfEdge(int column) => _edges[column] ??= new EdgeDrag(this, column);

    /// <inheritdoc/>
    protected override bool OnPress(int part)
    {
        int column = ~part - Columns.Length;
        if ((uint)column >= (uint)Columns.Length)
        {
            return false;
        }

        if (Clicks < 2)
        {
            _pressedWidth = BoundsOf(TitlePart(column)).Width;
            return false; // its drag takes it
        }

        float wanted = EdgeDoubleClick == EdgeDoubleClick.Reset ? Columns[column].Width : FitWidth(column);
        if (SetWidth(column, wanted))
        {
            Send();
        }

        return true;
    }

    // The widest a column's title or its cells in the rows built ask for.
    private float FitWidth(int column)
    {
        const float MaxFitWidth = 1000;
        float title = NaturalWidthOf(TitlePart(column));
        float cells = WidestCell(_shownOrder.AsSpan().IndexOf(column));
        return MathF.Ceiling(MathF.Min(MathF.Max(title, cells), MaxFitWidth));
    }

    private bool SetWidth(int column, float width)
    {
        width = MathF.Max(Columns[column].MinWidth, width);
        if (width == Widths[column])
        {
            return false;
        }

        Widths[column] = width;
        Ask(TableAction.Resize, column);
        return true;
    }

    // From the width and the pointer at the press: a column whose left edge moves as it widens (one left of it grows to
    // fill the table) would otherwise measure from a further edge each move and run away.
    private sealed class EdgeDrag(TableState table, int column) : PointerDrag
    {
        protected override bool OnDrag() =>
            Phase == DragPhase.Move && table.SetWidth(column, MathF.Round(table._pressedWidth + Travel.X));
    }

    /// <summary>
    /// Computes <see cref="ShownOrder"/> for a drag of <paramref name="moving"/> to <paramref name="slot"/>.
    /// </summary>
    public void OrderFor(int moving, int slot)
    {
        _order.CopyTo(_shownOrder, 0);
        if (moving < 0 || slot < 0)
        {
            return;
        }

        Reorder.Move(_shownOrder.AsSpan(), Array.IndexOf(_shownOrder, moving), slot);
    }

    /// <summary>The columns' widths added up, in logical px.</summary>
    public float TotalWidth
    {
        get
        {
            float sum = 0;
            for (int i = 0; i < Widths.Length; i++)
            {
                sum += Widths[i];
            }

            return sum;
        }
    }

    /// <summary>The column the header shows as sorted, or -1.</summary>
    public int SortColumn { get; set; } = -1;

    /// <summary>The sort runs from the largest down.</summary>
    public bool SortDescending { get; set; }

    /// <summary>
    /// The row the keyboard is on: Up and Down move from it, Enter activates it. -1 for none. Setting it leaves what is
    /// selected; <see cref="Choose"/> selects the row too.
    /// </summary>
    public int FocusRow { get; set; } = -1;

    /// <summary>
    /// Cells are chosen rather than rows, as in a spreadsheet: a click picks the cell under it, Left and Right move
    /// across the columns in the order they're shown and Up and Down along the rows, and the chosen cell, at
    /// <see cref="FocusRow"/> and <see cref="FocusColumn"/>, is filled with <see cref="Theme.Selection"/> and has the
    /// focus ring round it. One row is selected, the cell's: Ctrl and Shift don't add rows, and there's no selection
    /// box. Each move sends <see cref="TableAction.Select"/>, and Enter or a double click
    /// <see cref="TableAction.Activate"/>, the app reading the column from <see cref="FocusColumn"/>. Off by default.
    /// </summary>
    public bool CellSelection { get; set; }

    /// <summary>
    /// The column of the cell chosen with <see cref="CellSelection"/>, an index into <see cref="Columns"/>, or -1
    /// before one is.
    /// </summary>
    public int FocusColumn { get; set; } = -1;

    // The column shown this many places from the given one's (in ColumnOrder), the last or first if past the end.
    private int ColumnBeside(int column, int places)
    {
        if (_order.Length == 0)
        {
            return -1;
        }

        int place = Math.Max(0, _order.AsSpan().IndexOf(column));
        return _order[Math.Clamp(place + places, 0, _order.Length - 1)];
    }

    // The column shown first, where a cell is first chosen; -1 in a table of no columns, which has no cells.
    private int FirstShownColumn => _order.Length > 0 ? _order[0] : -1;

    /// <summary>Where a Shift range starts.</summary>
    public int Anchor { get; set; } = -1;

    /// <summary>What the last message asks for.</summary>
    public TableAction Action { get; private set; }

    /// <summary>The row (or, for a sort or resize, the column) the last message is about.</summary>
    public int Target { get; private set; }

    /// <summary>How many rows are selected.</summary>
    public int SelectedCount { get; private set; }

    // The row being described, whose cells are laid out as it closes.
    internal int RowMade;

    /// <summary>Rows in the table as last described.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// Whether the row is selected: loop over the rows for all that are. <c>TableRow</c> shows it by itself.
    /// </summary>
    public bool IsSelected(int row) => (uint)row < (uint)Count && _selected[row];

    /// <summary>Selects or deselects one row.</summary>
    public void Select(int row, bool selected = true)
    {
        if ((uint)row >= (uint)Count || _selected[row] == selected)
        {
            return;
        }

        _selected[row] = selected;
        SelectedCount += selected ? 1 : -1;
    }

    /// <summary>
    /// Selects only this row and makes it the one the keyboard is on and a Shift range starts from, as a click on it
    /// does. One the same command added is selected once the window is rendered with it; a row there isn't then changes
    /// nothing, and with <see cref="Selectable"/> off none is selected. It sends no message and takes no focus, so a
    /// search box being typed in keeps it: <c>Focus("table", row)</c> from a command also scrolls the row into view and
    /// gives it the keyboard focus.
    /// </summary>
    public override void Choose(int row)
    {
        _chosen = -1;
        if ((uint)row >= (uint)Count)
        {
            _chosen = row;
            return;
        }

        FocusRow = row;
        if (!Selectable)
        {
            return;
        }

        SelectOnly(row);
        if (CellSelection && FocusColumn < 0)
        {
            FocusColumn = FirstShownColumn;
        }
    }

    /// <summary>Deselects every row.</summary>
    public void ClearSelection()
    {
        _chosen = -1;
        if (SelectedCount == 0)
        {
            return;
        }

        Array.Clear(_selected, 0, Count);
        SelectedCount = 0;
    }

    /// <summary>
    /// Selects the rows from <paramref name="from"/> to <paramref name="to"/> (either order): only those, or with
    /// <paramref name="add"/> those as well as what is selected already (Ctrl+Shift+click).
    /// </summary>
    public void SelectRange(int from, int to, bool add = false)
    {
        if (!add)
        {
            ClearSelection();
        }

        if (Count == 0)
        {
            return;
        }

        int low = Math.Clamp(Math.Min(from, to), 0, Count - 1);
        int high = Math.Clamp(Math.Max(from, to), 0, Count - 1);
        for (int row = low; row <= high; row++)
        {
            Select(row);
        }
    }

    // Keeps what is selected, for a box drawn with Ctrl to add to.
    private void KeepForBox()
    {
        if (_beforeBox.Length < _selected.Length)
        {
            _beforeBox = new bool[_selected.Length];
        }

        Array.Copy(_selected, _beforeBox, Count);
    }

    // The rows a box spans, first to last (none when last is under first), selected and only those, or added to what
    // was selected before it. True if that changed the selection.
    private bool SelectBox(int first, int last, bool adds)
    {
        bool changed = false;
        int count = 0;
        for (int row = 0; row < Count; row++)
        {
            bool selected = (row >= first && row <= last) || (adds && _beforeBox[row]);
            if (_selected[row] != selected)
            {
                _selected[row] = selected;
                changed = true;
            }

            if (selected)
            {
                count++;
            }
        }

        SelectedCount = count;
        return changed;
    }

    /// <summary>Selects every row.</summary>
    public void SelectAll()
    {
        Array.Fill(_selected, true, 0, Count);
        SelectedCount = Count;
    }

    /// <summary>
    /// The rows were replaced (another folder, a filter): forgets the selection, the focus and the anchor, and
    /// takes the new row count now rather than at the next render, so <see cref="Select"/> reaches every row
    /// straight away. Use it to select again the rows that were selected before.
    /// </summary>
    public void Reset(int count)
    {
        ClearSelection();
        FocusRow = -1;
        Anchor = -1;
        SetCount(count);
    }

    // The builder sets the row count each render: rows past it are forgotten.
    /// <summary>Binds the current render's row count and clamps focus/selection state.</summary>
    public void SetCount(int count)
    {
        count = Math.Max(0, count);
        if (count < Count)
        {
            for (int row = count; row < Count; row++)
            {
                if (_selected[row])
                {
                    _selected[row] = false;
                    SelectedCount--;
                }
            }
        }
        else if (count > _selected.Length)
        {
            int size = _selected.Length;
            while (size < count)
            {
                size *= 2;
            }

            Array.Resize(ref _selected, size);
        }

        Count = count;
        if (FocusRow >= count)
        {
            FocusRow = count - 1;
        }

        if (Anchor >= count)
        {
            Anchor = count - 1;
        }

        int chosen = _chosen;
        _chosen = -1;
        if ((uint)chosen < (uint)count)
        {
            Choose(chosen);
        }
    }

    /// <summary>
    /// Whether there are rows past <see cref="Count"/> still to fetch, as for a list read a page at a time: the
    /// table then sends <see cref="TableAction.LoadMore"/> when the rows on screen come within
    /// <see cref="LoadAhead"/> of the last, once for each count. Set it false when a fetch brings nothing more.
    /// </summary>
    public bool MoreToLoad { get; set; }

    /// <summary>
    /// Whether rows are being fetched: a row with a spinner shows after the last, and no more are asked for. The
    /// table sets it as it sends <see cref="TableAction.LoadMore"/>; set it false when the rows have come (or the
    /// fetch failed).
    /// </summary>
    public bool Loading { get; set; }

    /// <summary>
    /// How many rows before the last the rows on screen reach for more to be asked for. 20 by default.
    /// </summary>
    public int LoadAhead { get; set; } = 20;

    // The count more rows were last asked for at: asked once for each.
    private int _askedAt = -1;

    // Rows on screen near enough the last ask for more.
    /// <inheritdoc/>
    protected override void OnRowsShown(int end)
    {
        // Fewer rows than when last asked: emptied for other rows (a new search, another folder), asked afresh.
        if (Count < _askedAt)
        {
            _askedAt = -1;
        }

        if (!MoreToLoad || Loading || _askedAt == Count || end < Count - LoadAhead)
        {
            return;
        }

        _askedAt = Count;
        Loading = true;
        Ask(TableAction.LoadMore, Count);
        Send();
    }

    private void Ask(TableAction action, int target)
    {
        Action = action;
        Target = target;
    }
}
