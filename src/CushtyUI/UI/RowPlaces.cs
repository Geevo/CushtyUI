namespace CushtyUI;

/// <summary>
/// Where the rows of a virtualised list are, realised or not: all one height, some with a header above, or each its own
/// (<see cref="ListRows"/>); and which of them to realise for a view.
/// </summary>
internal static class RowPlaces
{
    /// <summary>
    /// How tall a part of a list of measured rows is laid out at a time, from <see cref="Node.VOrigin"/>: 2,097,152 px,
    /// where a float still counts a quarter of a pixel. A list no taller is laid out from 0, as any other.
    /// </summary>
    public const double BandLength = 1 << 21;

    /// <summary>
    /// Copies the description's header rows when they differ from the node's; true when they did.
    /// </summary>
    public static bool TakeHeaders(ref Node node, in ListDesc list)
    {
        int count = list.HeaderRows is null ? 0 : list.HeaderCount;
        float height = count > 0 ? list.HeaderHeight : 0;
        if (count == node.VHeaderCount && height == node.VHeaderHeight
            && (count == 0 || list.HeaderRows.AsSpan(0, count).SequenceEqual(node.VHeaders.AsSpan(0, count))))
        {
            return false;
        }

        if (count > 0)
        {
            if (node.VHeaders is null || node.VHeaders.Length < count)
            {
                node.VHeaders = new int[Math.Max(count, 2 * (node.VHeaders?.Length ?? 0))];
            }

            list.HeaderRows.AsSpan(0, count).CopyTo(node.VHeaders);
        }

        node.VHeaderCount = count;
        node.VHeaderHeight = height;
        return true;
    }

    /// <summary>Row's top, from the list's padding edge.</summary>
    public static float TopOf(ref Node node, int row)
    {
        if (node.VRows is { } rows)
        {
            return (float)(DocumentTop(ref node, row) - node.VOrigin);
        }

        float top = row * (node.VRowHeight + node.Layout.Gap);
        return node.VHeaderCount == 0 ? top : top + (node.VHeaderHeight * HeadersBefore(ref node, row));
    }

    /// <summary>Row's height: one row, and its header's room when it has one.</summary>
    public static float SlotOf(ref Node node, int row)
    {
        if (node.VRows is { } rows)
        {
            return rows.HeightOf(row);
        }

        return HasHeader(ref node, row) ? node.VRowHeight + node.VHeaderHeight : node.VRowHeight;
    }

    /// <summary>A virtual row's place in its list, from the list's padding edge: for scrolling it into view.</summary>
    public static RectF RectOf(ref Node node, int row)
    {
        return new RectF(0, node.Layout.Padding.Top + TopOf(ref node, row), node.Rect.Width, SlotOf(ref node, row));
    }

    /// <summary>
    /// What to show of a row scrolled to: the first and last take the list's padding with them, so revealing the newest
    /// message of a chat goes to the very end, where the list keeps to the end as messages come, not a padding's width
    /// short of it.
    /// </summary>
    public static RectF RevealedRect(ref Node node, int row)
    {
        RectF rect = RectOf(ref node, row);
        if (row == 0)
        {
            rect = new RectF(rect.X, 0, rect.Width, rect.Bottom);
        }

        if (row == node.VCount - 1)
        {
            rect = new RectF(rect.X, rect.Y, rect.Width, rect.Height + node.Layout.Padding.Bottom);
        }

        return rect;
    }

    /// <summary>The first count rows' height with their gaps (each row's gap after it).</summary>
    public static float RowsHeight(ref Node node, int count, float stride)
    {
        if (node.VRows != null)
        {
            // What is laid out: up to the band's end, where the document is longer than the band.
            return (float)(Math.Min(DocumentTop(ref node, count), node.VOrigin + BandLength) - node.VOrigin);
        }

        float headers = node.VHeaderCount == 0 ? 0 : node.VHeaderHeight * HeadersBefore(ref node, count);
        return (count * stride) + headers;
    }

    /// <summary>
    /// Row's top in the whole document of a list of measured rows, from its padding edge, gaps counted.
    /// </summary>
    public static double DocumentTop(ref Node node, int row) =>
        node.VRows!.TopOf(row) + ((double)Math.Clamp(row, 0, node.VRows.Count) * node.Layout.Gap);

    /// <summary>The document's height: every row and the gaps between them, and the padding.</summary>
    public static double DocumentHeight(ref Node node)
    {
        int count = Math.Min(node.VRows!.Count, node.VCount);
        double rows = DocumentTop(ref node, count) - (count > 0 ? node.Layout.Gap : 0);
        return rows + node.Layout.Padding.Vertical;
    }

    /// <summary>
    /// Where in the document the top of the view will be after this layout, as ListPlace.Hold will put it.
    /// </summary>
    public static double ViewTarget(ref Node node, int count, double document)
    {
        ListRows rows = node.VRows!;
        if (rows.WantRow >= 0)
        {
            return DocumentTop(ref node, Math.Min(rows.WantRow, Math.Max(0, count - 1))) + rows.WantWithin;
        }

        bool atEnd = node.Layout.StickToEnd && (rows.Fresh || rows.AtEnd);
        if (atEnd || (node.VRowsSwapped && (uint)rows.AnchorRow >= (uint)count))
        {
            return document;
        }

        if (rows.Fresh)
        {
            return 0;
        }

        if (node.VRowsSwapped || (uint)rows.AnchorRow < (uint)count)
        {
            return (uint)rows.AnchorRow < (uint)count ? DocumentTop(ref node, rows.AnchorRow) + rows.AnchorWithin : 0;
        }

        return node.VOrigin + node.ScrollY - node.Layout.Padding.Top;
    }

    /// <summary>
    /// The rows to realise: the page holding the top of the viewport, the next page (the viewport can
    /// span two), and one page of overscan either side. It only moves when the scroll crosses a page
    /// boundary, so steady scrolling re-renders once per page, not per frame.
    /// </summary>
    public static VirtualWindow WindowOf(ref Node node, int count, float stride)
    {
        if (node.VRows is { } rows)
        {
            return MeasuredWindow(ref node, rows, Math.Min(rows.Count, count));
        }

        float viewport = MathF.Max(stride, node.Rect.Height - node.Layout.Padding.Vertical);
        int page = Math.Max(1, (int)MathF.Ceiling(viewport / stride));
        // Clamped to the current extent: after the row count drops (a filter), the last presented offset
        // can lie past the end, which would otherwise ask for an empty window below the last row.
        float maxOffset = MathF.Max(0, RowsHeight(ref node, count, stride) - viewport);
        float offset = Math.Clamp(node.ScrollY - node.Layout.Padding.Top, 0, maxOffset);
        int at = (node.VHeaderCount > 0 ? RowAt(ref node, offset, stride) : (int)(offset / stride)) / page;
        int end = Math.Min(count, (at + 3) * page);
        int first = Math.Min(end, Math.Max(0, (at - 1) * page));
        return new VirtualWindow(first, end, offset, viewport);
    }

    /// <summary>
    /// The rows to realise of a list whose rows were read before and aren't laid out now: those round where they were
    /// left.
    /// </summary>
    public static VirtualWindow ReturnWindow(ListRows rows, float viewport)
    {
        int count = rows.Count;
        // The gap isn't known here; a window of four screens is wide enough without it.
        bool atEnd = rows.AtEnd || (uint)rows.AnchorRow >= (uint)count;
        double top = atEnd ? rows.Total - viewport : rows.TopOf(rows.AnchorRow);
        int first = rows.RowAt(Math.Max(0, top - viewport));
        int end = Math.Min(count, rows.RowAt(top + (3 * viewport)) + 1);
        return new VirtualWindow(Math.Min(first, end), end, (float)Math.Max(0, top), viewport);
    }

    // Rows of their own heights: the screens around the one holding the top of the view, by pixels.
    private static VirtualWindow MeasuredWindow(ref Node node, ListRows rows, int count)
    {
        if (count == 0)
        {
            return default;
        }

        double gap = node.Layout.Gap;
        double viewport = MathF.Max(rows.Estimate, node.Rect.Height - node.Layout.Padding.Vertical);
        double total = rows.TopOf(count) + (count * gap);
        int want = Math.Min(rows.WantRow, count - 1);
        double top = node.VOrigin + node.ScrollY - node.Layout.Padding.Top;
        if (want >= 0)
        {
            top = rows.TopOf(want) + (want * gap) + rows.WantWithin;
        }
        else if (rows.AnchorMoved && !rows.Fresh)
        {
            // Where the row being read is now, with the rows added above it: those stay, and the focus in one of them.
            top = ViewTarget(ref node, count, total);
        }

        double offset = Math.Clamp(top, 0, Math.Max(0, total - viewport));
        long at = (long)(offset / viewport);
        int first = at < 1 ? 0 : rows.RowAt((at - 1) * viewport, gap);
        int end = Math.Min(count, rows.RowAt((at + 3) * viewport, gap) + 1);
        return new VirtualWindow(Math.Min(first, end), end, (float)offset, (float)viewport);
    }

    // The last row whose top is at or above y.
    private static int RowAt(ref Node node, float y, float stride)
    {
        int lo = 0, hi = Math.Max(0, node.VCount - 1);
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if ((mid * stride) + (node.VHeaderHeight * HeadersBefore(ref node, mid)) <= y)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return lo;
    }

    private static bool HasHeader(ref Node node, int row)
    {
        if (node.VHeaderCount == 0)
        {
            return false;
        }

        int headers = HeadersBefore(ref node, row);
        return headers < node.VHeaderCount && node.VHeaders![headers] == row;
    }

    // How many header rows come before row (not counting the row's own).
    private static int HeadersBefore(ref Node node, int row)
    {
        int lo = 0, hi = node.VHeaderCount;
        int[] rows = node.VHeaders!;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (rows[mid] < row)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
