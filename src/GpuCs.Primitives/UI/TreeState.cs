using GpuCs.Imaging;

namespace GpuCs.UI;

/// <summary>
/// One visible row of a <see cref="Ui{TMsg}.TreeView"/>: the app flattens its hierarchy into these, in order, leaving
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

/// <summary>What the user asked a <see cref="Ui{TMsg}.TreeView"/> for: read it in the tree's message.</summary>
public enum TreeAction : byte
{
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
/// App-owned state of a <see cref="Ui{TMsg}.TreeView"/>: keep one instance per tree and pass it on every render. The
/// tree writes <see cref="Selected"/> and, with each message, <see cref="Action"/> and <see cref="Target"/>; the app
/// opens and closes rows in its own data and flattens it again.
/// </summary>
public sealed class TreeState(int selected = -1)
{

    /// <summary>The selected row (an index into the rows), or -1.</summary>
    public int Selected { get; set; } = selected;

    /// <summary>
    /// A click anywhere on a row with children selects it and opens or closes it, as in an editor's file tree. Off
    /// (the default), a click selects and only the chevron, or a double click, opens one.
    /// </summary>
    public bool OpenOnClick { get; set; }

    /// <summary>
    /// Each row's height in logical px, <see cref="Ui{TMsg}.ListRowHeight"/> by default; an editor's file tree, dense,
    /// has 22 or 24.
    /// </summary>
    public float RowHeight { get; set; } = Ui<int>.ListRowHeight;

    /// <summary>How far each level is set in from the one above, in logical px: 16 by default; a deep tree (an
    /// element inspector's) keeps its names in view with less.</summary>
    public float Indent { get; set; } = 16;

    /// <summary>What the last message asks for.</summary>
    public TreeAction Action { get; internal set; }

    /// <summary>The row the last message is about.</summary>
    public int Target { get; internal set; }

    // The rows of the last render (the app's array, not copied), for keys that reach rows not realised.
    internal TreeRow[] Rows = [];
    internal int Count;

    /// <summary>Binds the current render's visible rows and clamps <see cref="Selected"/>.</summary>
    public int BindRows(TreeRow[] rows, int count)
    {
        count = Math.Clamp(count, 0, rows.Length);
        Rows = rows;
        Count = count;
        if (Selected >= count)
        {
            Selected = count - 1;
        }

        return count;
    }

    internal readonly char[] Typed = new char[32];
    internal int TypedLength;
    internal double TypedAt = double.NegativeInfinity;

    internal void Ask(TreeAction action, int row)
    {
        Action = action;
        Target = row;
    }
}
