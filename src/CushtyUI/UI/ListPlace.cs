using CushtyUI.Compositing;

namespace CushtyUI;

/// <summary>
/// Keeps a list of measured rows (<see cref="ListRows"/>) where it's being read: as rows are added, measured or taken
/// away above, as it's shown again, and at its end where it sticks to that.
/// </summary>
/// <param name="nodes">The elements.</param>
/// <param name="sender">Where the offsets go.</param>
/// <param name="onScreen">Which frame was last presented: one drawn before an offset was sent doesn't have it.</param>
/// <param name="topRowChanged">Hears of a list with another row at the top of its view.</param>
/// <param name="edgesChanged">Hears of a list that came to its start or its end, or left it.</param>
internal sealed class ListPlace(
    Nodes nodes, Sender sender, OnScreen onScreen, Action<int> topRowChanged, Action<int> edgesChanged)
{
    /// <summary>
    /// Before a list of measured rows is laid out: where the view will be is kept in the middle half of the band laid
    /// out, moving the band's origin when it isn't, and the offset with it so nothing in view moves.
    /// </summary>
    public void Rebase(int index)
    {
        ref Node node = ref nodes[index];
        ListRows rows = node.VRows!;
        int count = Math.Min(rows.Count, node.VCount);
        double document = RowPlaces.DocumentTop(ref node, count);
        double origin = node.VOrigin;
        if (document <= RowPlaces.BandLength)
        {
            origin = 0;
        }
        else
        {
            double target = RowPlaces.ViewTarget(ref node, count, document);
            const double Step = 64; // whole pixels at any scale, so the shift is exact
            const double Quarter = RowPlaces.BandLength / 4;
            double last = Math.Ceiling((document - RowPlaces.BandLength) / Step) * Step;
            bool inside = target >= origin + Quarter && target <= origin + (3 * Quarter);
            if (!inside || origin > last)
            {
                origin = Math.Clamp(Math.Floor((target - (2 * Quarter)) / Step) * Step, 0, last);
            }
        }

        double shift = node.VOrigin - origin;
        if (shift == 0)
        {
            return;
        }

        node.VOrigin = origin;
        if (node.HasSentExtent)
        {
            sender.Send(CompositorCommand.ScrollShift(index + 1, 0, (float)shift, sender.Now));
            node.ScrollY += (float)shift;
            Shifted(index);
        }
    }

    /// <summary>
    /// After a list of measured rows is laid out: the first time, it starts at its end if it sticks to it; after that,
    /// the row that was at the top of the view goes back there, so rows inserted or resized above it don't move what
    /// is being read. At the end of a list that sticks to it, the compositor follows the end instead.
    /// </summary>
    public void Hold(int index)
    {
        Keep(index);
        Aim(index, start: false);
    }

    /// <summary>
    /// Scrolls to <paramref name="row"/>, going on to where it proves to be as the rows on the way are measured, until
    /// it's there or the list is scrolled otherwise.
    /// </summary>
    public void Seek(int index, int row, bool centred)
    {
        ListRows rows = nodes[index].VRows!;
        rows.SeekRow = row;
        rows.SeekCentred = centred;
        Aim(index, start: true);
    }

    /// <summary>The list was presented at rest: a row it was on its way to that is measured has been reached.</summary>
    public void Rested(int index)
    {
        ref Node node = ref nodes[index];
        ListRows rows = node.VRows!;
        int row = rows.SeekRow;
        if (row >= node.VFirst && row < node.VEnd && rows.IsMeasured(row))
        {
            rows.SeekRow = -1;
        }
    }

    private void Aim(int index, bool start)
    {
        ref Node node = ref nodes[index];
        ListRows rows = node.VRows!;
        if (rows.SeekRow < 0 || rows.SeekRow >= node.VCount)
        {
            return;
        }

        RectF area = RowPlaces.RevealedRect(ref node, rows.SeekRow);
        sender.Send(CompositorCommand.Seek(index + 1, area.Y, area.Height, rows.SeekCentred, start, sender.Now));
    }

    private void Keep(int index)
    {
        ref Node node = ref nodes[index];
        ListRows rows = node.VRows!;
        rows.AnchorMoved = false;
        bool inserted = rows.InsertedAbove;
        rows.InsertedAbove = false;
        float max = MathF.Max(0, node.SentExtent.Y - node.Rect.Height);
        if (rows.WantRow >= 0)
        {
            // ShowAtTop: the row asked for at the top, as far into it as asked, or as near as the end allows.
            int asked = Math.Min(rows.WantRow, Math.Max(0, rows.Count - 1));
            rows.Fresh = false;
            node.VRowsSwapped = false;
            rows.AnchorRow = rows.Count == 0 ? -1 : asked;
            rows.AnchorWithin = rows.WantWithin;
            rows.WantRow = -1;
            float top = node.Layout.Padding.Top + RowPlaces.TopOf(ref node, asked);
            Jump(index, MathF.Min(max, top + rows.AnchorWithin));
            TellEdges(index);
            return;
        }

        if (rows.Fresh)
        {
            // Shown for the first time: at its end if it sticks to it, else at its start, wherever the list's last rows
            // were.
            rows.Fresh = false;
            node.VRowsSwapped = false;
            Jump(index, node.Layout.StickToEnd ? max : 0);
            Anchor(index);
            return;
        }

        if (node.VRowsSwapped)
        {
            // Back to rows read before: at the end if they were left there, else with the same row at the top.
            node.VRowsSwapped = false;
            int anchor = rows.AnchorRow;
            Jump(index, node.Layout.StickToEnd && rows.AtEnd || (uint)anchor >= (uint)rows.Count ? max
                : MathF.Min(max, node.Layout.Padding.Top + RowPlaces.TopOf(ref node, anchor) + rows.AnchorWithin));
            TellEdges(index);
            return;
        }

        if (node.Layout.StickToEnd && rows.AtEnd)
        {
            return;
        }

        int anchorRow = rows.AnchorRow;
        if (anchorRow < 0 || anchorRow >= rows.Count)
        {
            Anchor(index); // the first rows of a list that had none, or fewer than there were
            return;
        }

        if (node.ScrollY > max)
        {
            // Rows measured shorter than estimated: the render thread has put it at the new end by itself.
            node.ScrollY = max;
            Shifted(index);
        }

        float want = node.Layout.Padding.Top + RowPlaces.TopOf(ref node, anchorRow) + rows.AnchorWithin;
        float delta = MathF.Min(want, max) - node.ScrollY;
        if (MathF.Abs(delta) < 0.01f)
        {
            TellEdges(index); // rows added below move its end
            return;
        }

        sender.Send(CompositorCommand.ScrollShift(index + 1, 0, delta, sender.Now, toTop: !inserted));
        node.ScrollY += delta;
        Shifted(index);
        // The anchor stays as it was (the offset may be clamped short of it); the edges move with the offset.
        TellEdges(index);
    }

    /// <summary>Puts the list at y at once.</summary>
    public void Jump(int index, float y)
    {
        ref Node node = ref nodes[index];
        if (MathF.Abs(node.ScrollY - y) < 0.01f)
        {
            return;
        }

        sender.Send(CompositorCommand.ScrollTo(index + 1, float.NaN, y, ScrollToMode.Snap, sender.Now));
        node.ScrollY = y;
        Shifted(index);
    }

    /// <summary>
    /// The offset was just moved here: snapshots taken before the render thread applies it would put it back.
    /// </summary>
    public void Shifted(int node) => nodes[node].ShiftedUntil = (onScreen.Snapshot?.Frame ?? 0) + 2;

    /// <summary>
    /// The row at the top of the view at the list's offset, and the edges it is near; the edges message when they
    /// change.
    /// </summary>
    public void Anchor(int index)
    {
        ref Node node = ref nodes[index];
        ListRows rows = node.VRows!;
        // Before the first row at the very top, in the list's padding: a row's top less than nothing into the view.
        double y = node.VOrigin + node.ScrollY - node.Layout.Padding.Top;
        int anchor = rows.RowAt(y, node.Layout.Gap), was = rows.AnchorRow;
        rows.AnchorRow = rows.Count == 0 ? -1 : anchor;
        rows.AnchorWithin = (float)(y - RowPlaces.DocumentTop(ref node, anchor));
        if (rows.AnchorRow != was)
        {
            topRowChanged(index);
        }

        TellEdges(index);
    }

    // Whether the list is at its end, and near it or its start, at its offset; the edges message when one changes.
    private void TellEdges(int index)
    {
        ref Node node = ref nodes[index];
        ListRows rows = node.VRows!;
        float view = node.Rect.Height;
        // In the whole document: a list laid out from an origin is at its band's end long before the document's.
        double extent = node.SentDocExtent > 0 ? node.SentDocExtent : node.SentExtent.Y;
        double offset = node.VOrigin + node.ScrollY, max = Math.Max(0, extent - view);
        // A third of a screen of slack: a list following its end is a little short of it while it springs there.
        bool atEnd = offset >= max - MathF.Max(2, view / 3), nearStart = offset <= view, nearEnd = offset >= max - view;
        // Rows added below that don't fill the screen leave it near its end: the app hears again, to load more.
        bool stillNear = nearEnd && rows.Count > rows.ToldCount && !node.Layout.StickToEnd;
        if (atEnd == rows.AtEnd && nearStart == rows.NearStart && nearEnd == rows.NearEnd && !stillNear)
        {
            return;
        }

        rows.AtEnd = atEnd;
        rows.NearStart = nearStart;
        rows.NearEnd = nearEnd;
        rows.ToldCount = rows.Count;
        edgesChanged(index);
    }
}
