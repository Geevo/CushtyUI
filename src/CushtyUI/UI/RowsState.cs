using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// A control that is a list of rows over the app's data, most of them not built: a file tree, a table. Give it to a
/// virtual list (<c>Virtualize</c>, <c>RovingFocus(Roving.List)</c>), or to what the list is made right in, with
/// <c>Control(state, message)</c>; and each row, made right in the list, has <c>ClickPart(row)</c>, a number from 0,
/// and an <c>OnClick</c>. The list is then one Tab stop, at
/// <see cref="CurrentRow"/>, and keeps the focus for a row that is scrolled out of sight until it comes back. A press
/// on a row, not on a control in it, is <see cref="OnRowPress"/>. A key with the focus on a row comes to
/// <c>OnUnusedKey</c>; one with the focus on a control in a row doesn't.
/// </summary>
public abstract class RowsState : ControlState
{
    private const double TypingPause = 1; // seconds after which a letter starts a new name

    private readonly char[] _typed = new char[64];
    private int _typedLength;
    private double _typedAt = double.NegativeInfinity;

    /// <summary>The row the keyboard is on, or -1 for none yet. The focus follows it when the app changes it.</summary>
    protected abstract int CurrentRow { get; }

    internal int RowNow => CurrentRow;

    /// <summary>
    /// For an <c>OnContextMenu</c> on the list itself: the row its menu was last asked for, by a right click or, with
    /// the Menu key, the one the keyboard is on; -1 for a right click under the rows.
    /// </summary>
    public int MenuRow { get; internal set; } = -1;

    /// <summary>
    /// For an <c>OnDrop</c> or <c>OnFileDrop</c> on the list itself: the row under the drag, while it's over the list
    /// and as its drop command runs; -1 under the rows, or with no drag. The row shows its <c>DragOverFill</c> and
    /// <c>DragOverBorder</c>, and <see cref="DragState.InUpperHalf"/> is about it.
    /// </summary>
    public int DropRow { get; internal set; } = -1;

    /// <summary>
    /// Makes a row the current one and, in a list that selects, the only one selected, as a click on it does; a row
    /// there isn't leaves things as they are. It sends no message and moves nothing on screen: from a command,
    /// <c>Focus("list", row)</c> does this, scrolls the row into view and gives it the keyboard focus.
    /// </summary>
    public abstract void Choose(int row);

    /// <summary>
    /// Whether several rows can be selected, with Ctrl and a click adding one or taking it off: a screen reader then
    /// does that too, by such a press.
    /// </summary>
    protected virtual bool SelectsMany => false;

    internal bool AddsRows => SelectsMany;

    /// <summary>
    /// A row was pressed, or clicked by a screen reader. Return true for a press the list takes: the row has the
    /// focus, without a ring, and its <c>OnClick</c> message is sent. False leaves it an ordinary press on the row.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="cell">
    /// Which of the elements in the row was pressed, or held what was, counted from 0; -1 for the row itself.
    /// </param>
    /// <param name="clicks">2 for the second press of a double click, 3 for the one after it.</param>
    /// <param name="modifiers">The keys held.</param>
    protected abstract bool OnRowPress(int row, int cell, int clicks, KeyModifiers modifiers);

    /// <summary>
    /// In <see cref="OnRowPress"/>: the row is <c>Draggable</c> where it was pressed, so a drag may follow, and
    /// <see cref="OnRowRelease"/> if none does. A list that drags every row selected keeps them selected until then.
    /// </summary>
    protected bool MayDragRow { get; private set; }

    /// <summary>
    /// A row pressed with <see cref="MayDragRow"/> was let go and not dragged. Return true to send its <c>OnClick</c>
    /// message again, for what the list put off at the press.
    /// </summary>
    protected virtual bool OnRowRelease(int row) => false;

    /// <summary>
    /// Whether text typed with the focus on a row comes to <c>OnTyping</c>, as a name to find a row by. Plain keys
    /// still come as keys first.
    /// </summary>
    protected virtual bool TakesTyping => false;

    internal bool WantsTyping => TakesTyping;

    /// <summary>
    /// Whether a press on a row, but not on a control in it, or under the rows, that moves on draws a box over the rows
    /// to select those it spans, which scroll at their top and bottom edge: <see cref="OnBox"/>. A press with Shift, a
    /// double click and a row that is dragged itself draw none.
    /// </summary>
    protected virtual bool DrawsBox => false;

    internal bool BoxesRows => DrawsBox;

    /// <summary>A box is being drawn over the rows.</summary>
    protected bool IsBoxing { get; private set; }

    /// <summary>The box being drawn, in the control's element, as much of it as is over the rows.</summary>
    protected RectF Box { get; private set; }

    /// <summary>
    /// A press that may draw a box, before <see cref="OnRowPress"/> if it's on a row: the rows selected now are those
    /// a box with Ctrl adds to.
    /// </summary>
    protected virtual void OnBoxPress(bool onRow, KeyModifiers modifiers)
    {
    }

    /// <summary>
    /// The pointer moved with a box, or its rows under it, which spans the rows from <paramref name="first"/> to
    /// <paramref name="last"/>, none when the last is before the first; <paramref name="up"/> when the pointer is above
    /// where it began. <see cref="Box"/> is where to draw it. The focus goes with <see cref="CurrentRow"/>.
    /// </summary>
    protected virtual void OnBox(int first, int last, bool up)
    {
    }

    /// <summary>
    /// The box was let go, or with <paramref name="cancelled"/> given up: the control turned off, a dialog opened.
    /// </summary>
    protected virtual void OnBoxEnd(bool cancelled)
    {
    }

    /// <summary>
    /// After a render and as the rows scroll: those on screen reach down to just before <paramref name="end"/>,
    /// counting only what shows of a list itself partly out of sight. A list near its last row asks for more here.
    /// </summary>
    protected virtual void OnRowsShown(int end)
    {
    }

    /// <summary>
    /// From a hook: how wide the widest of the elements at a place in the rows built, counted from 0, would be to show
    /// all that's in it on one line: a column fitted to what it shows.
    /// </summary>
    protected float WidestCell(int place) => Host?.WidestCell(Node, place) ?? 0;

    /// <summary>What a row starts with, for <see cref="RowTyped"/> to find it by.</summary>
    protected virtual string? TextOfRow(int row) => null;

    /// <summary>
    /// From a hook: moves the focus to a row and scrolls it into view, built or not, to the middle with
    /// <paramref name="centred"/>; and <paramref name="cell"/> of it, counted from 0, if the row is built.
    /// </summary>
    protected void MoveToRow(int row, int cell = -1, bool centred = false) => Host?.MoveToRow(Node, row, cell, centred);

    /// <summary>
    /// Where a key goes in a list of <paramref name="count"/> rows, from the one it's on: a row up or down, a page, or
    /// to either end. Null for a key that moves nowhere, -1 in a list of no rows.
    /// </summary>
    protected int? RowForKey(int key, int count)
    {
        int current = FocusedPart ?? CurrentRow;
        int page = Math.Max(1, (Host?.RowsInView(Node) ?? 1) - 1);
        int? row = key switch
        {
            Keys.Up => current < 0 ? count - 1 : current - 1,
            Keys.Down => current + 1,
            Keys.Home => 0,
            Keys.End => count - 1,
            Keys.PageUp => current - page,
            Keys.PageDown => current < 0 ? page : current + page,
            _ => null,
        };
        if (row is not { } target)
        {
            return null;
        }

        return count > 0 ? Math.Clamp(target, 0, count - 1) : -1;
    }

    /// <summary>What has been typed to find a row by, as of <see cref="RowTyped"/>.</summary>
    protected ReadOnlySpan<char> TypedText => _typed.AsSpan(0, _typedLength);

    /// <summary>Whether a letter typed now goes on with <see cref="TypedText"/> rather than starting anew.</summary>
    protected bool StillTyping => _typedLength > 0 && Now - _typedAt <= TypingPause;

    /// <summary>When <see cref="StillTyping"/> ends, or did.</summary>
    protected double TypingEnds => _typedAt + TypingPause;

    /// <summary>
    /// From a hook: adds text to what was typed, or starts anew after a second without any, and finds the next of
    /// <paramref name="count"/> rows whose <see cref="TextOfRow"/> starts with it, whatever its case, round from the
    /// last to the first. The same letter again steps to the next row it starts. Null where none does.
    /// </summary>
    protected int? RowTyped(ReadOnlySpan<char> text, int count)
    {
        if (!StillTyping)
        {
            _typedLength = 0;
        }

        _typedAt = Now;
        int room = Math.Min(text.Length, _typed.Length - _typedLength);
        text[..room].CopyTo(_typed.AsSpan(_typedLength));
        _typedLength += room;
        ReadOnlySpan<char> prefix = TypedText;
        if (prefix.IsEmpty)
        {
            return null;
        }

        bool repeats = prefix.Length > 1 && prefix.IndexOfAnyExcept(prefix[0]) < 0;
        if (repeats)
        {
            prefix = prefix[..1];
        }

        // One letter steps past the row it's on; more go on with the name already found.
        int current = FocusedPart ?? CurrentRow;
        int from = prefix.Length == 1 ? current + 1 : Math.Max(0, current);
        for (int step = 0; step < count; step++)
        {
            int row = (from + step) % count;
            if (TextOfRow(row).AsSpan().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return row;
            }
        }

        return null;
    }

    internal void FireBoxPress(IControlHost host, int node, bool onRow, KeyModifiers modifiers)
    {
        Begin(host, node);
        OnBoxPress(onRow, modifiers);
        End();
    }

    internal void FireBox(IControlHost host, int node, RectF box, int first, int last, bool up, bool ends)
    {
        Begin(host, node);
        if (!IsBoxing || Box != box)
        {
            Box = box;
            IsBoxing = true;
            Redraw();
        }

        OnBox(first, last, up);
        if (ends)
        {
            IsBoxing = false;
            Redraw();
            OnBoxEnd(cancelled: false);
        }

        End();
    }

    internal void FireBoxCancel(IControlHost host, int node)
    {
        Begin(host, node);
        IsBoxing = false;
        Redraw();
        OnBoxEnd(cancelled: true);
        End();
    }

    internal void FireRowsShown(IControlHost host, int node, int end)
    {
        Begin(host, node);
        OnRowsShown(end);
        End();
    }

    internal bool FireRowPress(
        IControlHost host, int node, int row, int cell, int clicks, KeyModifiers modifiers, bool mayDrag)
    {
        Begin(host, node);
        MayDragRow = mayDrag;
        bool taken = OnRowPress(row, cell, clicks, modifiers);
        MayDragRow = false;
        End();
        return taken;
    }

    internal bool FireRowRelease(IControlHost host, int node, int row)
    {
        Begin(host, node);
        bool acted = OnRowRelease(row);
        End();
        return acted;
    }
}
