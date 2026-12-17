using System.Numerics;

namespace GpuCs.UI;

/// <summary>The grids: their tracks, which cells their children are in and where those go.</summary>
internal sealed class Grids(Nodes nodes, ChildRoom room)
{
    private Track[]?[] _tracks = new Track[]?[256]; // by element: its columns, then its rows
    private float[]?[] _sizes = new float[]?[256]; // by element: its tracks' base sizes, then where each starts
    private bool[] _occupied = new bool[64]; // the cells taken, as children are placed

    /// <summary>Makes room for <paramref name="size"/> elements.</summary>
    public void Resize(int size)
    {
        Array.Resize(ref _tracks, size);
        Array.Resize(ref _sizes, size);
    }

    /// <summary>Gives a grid its tracks; true if they aren't those it had.</summary>
    public bool SetTracks(int index, ReadOnlySpan<Track> columns, ReadOnlySpan<Track> rows)
    {
        ref Node node = ref nodes[index];
        int count = columns.Length + rows.Length;
        Track[]? held = _tracks[index];
        if (node.GridColumns == columns.Length
            && node.GridRows == rows.Length
            && (count == 0
                || (columns.SequenceEqual(held.AsSpan(0, columns.Length))
                    && rows.SequenceEqual(held.AsSpan(columns.Length, rows.Length)))))
        {
            return false;
        }

        if (count > (held?.Length ?? 0))
        {
            _tracks[index] = held = new Track[Math.Max(8, count)];
        }

        columns.CopyTo(held.AsSpan());
        rows.CopyTo(held.AsSpan(columns.Length));
        node.GridColumns = columns.Length;
        node.GridRows = rows.Length;
        return true;
    }

    /// <summary>Puts a grid's children, measured by now, in their cells, and returns what its tracks need.</summary>
    public Vector2 Measure(int index)
    {
        PlaceChildren(index);
        return new Vector2(SizeTracks(index, columns: true), SizeTracks(index, columns: false));
    }

    /// <summary>Places a grid's tracks in the room it has, for <see cref="CellOf"/>.</summary>
    public void Place(int index, RectF inner)
    {
        ScrollMode scroll = nodes[index].Layout.Scroll;
        PlaceTracks(index, columns: true, inner.X, inner.Width, (scroll & ScrollMode.Horizontal) != 0);
        PlaceTracks(index, columns: false, inner.Y, inner.Height, (scroll & ScrollMode.Vertical) != 0);
    }

    /// <summary>Where a child of a grid goes: in its cells, by its size and the grid's alignment.</summary>
    public RectF CellOf(int index, int childIndex)
    {
        ref Node node = ref nodes[index];
        ref LayoutStyle layout = ref node.Layout;
        ref Node child = ref nodes[childIndex];
        ref LayoutStyle childLayout = ref child.Layout;
        int cols = node.GridColumnsN, rows = node.GridRowsN;
        float[] at = _sizes[index]!;
        int x0 = cols + rows, y0 = x0 + cols + 1;
        // The cell's columns and rows end where the next track after its span starts, less the gap.
        int columnEnd = Math.Min(cols, child.CellColumn + SpanOf(childLayout.ColumnSpan));
        int rowEnd = Math.Min(rows, child.CellRow + SpanOf(childLayout.RowSpan));
        float cellX = at[x0 + child.CellColumn];
        float cellWidth = MathF.Max(0, at[x0 + columnEnd] - layout.Gap - cellX);
        float cellY = at[y0 + child.CellRow];
        float cellHeight = MathF.Max(0, at[y0 + rowEnd] - layout.RowGap - cellY);
        bool wraps = room.WrapsAlong(childIndex, true);
        (float x, float width) = CellAxis(
            childLayout.Width,
            child.Measured.X,
            cellX,
            cellWidth,
            layout.AlignItems,
            wraps,
            childLayout.MinWidth,
            childLayout.MaxWidth);
        (float y, float height) = CellAxis(
            childLayout.Height,
            child.Measured.Y,
            cellY,
            cellHeight,
            layout.AlignItems,
            wraps: false,
            childLayout.MinHeight,
            childLayout.MaxHeight);
        return new RectF(x, y, width, height);
    }

    // A child laid out in its grid's cells (not taken out of flow, a popup or a text run).
    private bool InGrid(int child) => !nodes[child].Layout.Absolute && !nodes[child].Overlay && !nodes[child].IsSpan;

    private static int SpanOf(short span) => span < 1 ? 1 : span;

    private Track TrackAt(int index, bool columns, int track)
    {
        ref Node node = ref nodes[index];
        if (columns)
        {
            return track < node.GridColumns ? _tracks[index]![track] : Track.Auto;
        }

        return track < node.GridRows ? _tracks[index]![node.GridColumns + track] : Track.Auto;
    }

    /// <summary>
    /// Puts each child of a grid in its cells: those with a <c>Cell</c> first, then the rest in the next free cells
    /// that fit them, row by row, never going back (CSS's sparse auto-placement). Adds the columns a cell reaches past
    /// the last track and the rows the children need.
    /// </summary>
    private void PlaceChildren(int index)
    {
        ref Node node = ref nodes[index];
        int cols = Math.Max(1, node.GridColumns), rows = node.GridRows;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = nodes[childIndex].NextSibling)
        {
            ref LayoutStyle childLayout = ref nodes[childIndex].Layout;
            if (InGrid(childIndex) && childLayout.Column > 0)
            {
                cols = Math.Max(cols, childLayout.Column - 1 + SpanOf(childLayout.ColumnSpan));
            }
        }

        int occupiedRows = 0;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = nodes[childIndex].NextSibling)
        {
            ref Node child = ref nodes[childIndex];
            if (!InGrid(childIndex) || (child.Layout.Column == 0 && child.Layout.Row == 0))
            {
                continue;
            }

            int firstRow = Math.Max(0, child.Layout.Row - 1), firstColumn = Math.Max(0, child.Layout.Column - 1);
            int rowSpan = SpanOf(child.Layout.RowSpan), columnSpan = SpanOf(child.Layout.ColumnSpan);
            Occupy(firstRow, firstColumn, rowSpan, columnSpan, cols, ref occupiedRows);
            child.CellRow = firstRow;
            child.CellColumn = firstColumn;
            rows = Math.Max(rows, firstRow + rowSpan);
        }

        int freeRow = 0, freeColumn = 0;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = nodes[childIndex].NextSibling)
        {
            ref Node child = ref nodes[childIndex];
            if (!InGrid(childIndex) || child.Layout.Column != 0 || child.Layout.Row != 0)
            {
                continue;
            }

            int rowSpan = SpanOf(child.Layout.RowSpan), columnSpan = Math.Min(cols, SpanOf(child.Layout.ColumnSpan));
            while (true)
            {
                if (freeColumn + columnSpan > cols)
                {
                    freeColumn = 0;
                    freeRow++;
                    continue;
                }

                if (Free(freeRow, freeColumn, rowSpan, columnSpan, cols, ref occupiedRows))
                {
                    break;
                }

                freeColumn++;
            }

            Occupy(freeRow, freeColumn, rowSpan, columnSpan, cols, ref occupiedRows);
            child.CellRow = freeRow;
            child.CellColumn = freeColumn;
            rows = Math.Max(rows, freeRow + rowSpan);
            freeColumn += columnSpan;
        }

        node.GridColumnsN = cols;
        node.GridRowsN = rows;
    }

    private bool Free(int firstRow, int firstColumn, int rowSpan, int columnSpan, int cols, ref int occupiedRows)
    {
        EnsureOccupied(firstRow + rowSpan, cols, ref occupiedRows);
        for (int row = firstRow; row < firstRow + rowSpan; row++)
        {
            for (int column = firstColumn; column < firstColumn + columnSpan; column++)
            {
                if (_occupied[(row * cols) + column])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void Occupy(int firstRow, int firstColumn, int rowSpan, int columnSpan, int cols, ref int occupiedRows)
    {
        EnsureOccupied(firstRow + rowSpan, cols, ref occupiedRows);
        for (int row = firstRow; row < firstRow + rowSpan; row++)
        {
            for (int column = firstColumn; column < Math.Min(cols, firstColumn + columnSpan); column++)
            {
                _occupied[(row * cols) + column] = true;
            }
        }
    }

    // Grows the placement grid to cover rows, clearing the rows it adds (it is reused from grid to grid).
    private void EnsureOccupied(int rows, int cols, ref int occupiedRows)
    {
        if (rows <= occupiedRows)
        {
            return;
        }

        if (rows * cols > _occupied.Length)
        {
            Array.Resize(ref _occupied, Math.Max(_occupied.Length * 2, rows * cols));
        }

        Array.Clear(_occupied, occupiedRows * cols, (rows - occupiedRows) * cols);
        occupiedRows = rows;
    }

    private float[] SizesOf(int index)
    {
        ref Node node = ref nodes[index];
        int need = (2 * (node.GridColumnsN + node.GridRowsN)) + 2;
        float[]? sizes = _sizes[index];
        if (sizes == null || sizes.Length < need)
        {
            _sizes[index] = sizes = new float[Math.Max(16, need)];
        }

        return sizes;
    }

    /// <summary>
    /// A grid's tracks along one axis at their content size: fixed tracks as given; auto tracks fit the children
    /// in them (a spanning child's excess shared between the auto tracks it spans); fractional tracks at the
    /// smallest size per fraction that fits their children, spanning ones included. Stores the base sizes and
    /// returns their total with the gaps.
    /// </summary>
    private float SizeTracks(int index, bool columns)
    {
        ref Node node = ref nodes[index];
        float[] sizes = SizesOf(index);
        int count = columns ? node.GridColumnsN : node.GridRowsN;
        int firstTrack = columns ? 0 : node.GridColumnsN;
        float gap = columns ? node.Layout.Gap : node.Layout.RowGap;
        Span<float> size = sizes.AsSpan(firstTrack, count);
        for (int track = 0; track < count; track++)
        {
            Track sizing = TrackAt(index, columns, track);
            size[track] = sizing.Kind == TrackKind.Px ? sizing.Value : 0;
        }

        float unit = 0;
        // Children in one track.
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = nodes[childIndex].NextSibling)
        {
            if (!InGrid(childIndex))
            {
                continue;
            }

            ref Node child = ref nodes[childIndex];
            int start = columns ? child.CellColumn : child.CellRow;
            int span = Math.Min(count - start, SpanOf(columns ? child.Layout.ColumnSpan : child.Layout.RowSpan));
            if (span != 1)
            {
                continue;
            }

            float item = columns ? child.Measured.X : child.Measured.Y;
            Track sizing = TrackAt(index, columns, start);
            if (sizing.Kind == TrackKind.Auto)
            {
                size[start] = MathF.Max(size[start], item);
            }
            else if (sizing.Kind == TrackKind.Fr && sizing.Value > 0)
            {
                unit = MathF.Max(unit, item / sizing.Value);
            }
        }
        // Spanning children: over auto tracks only, the excess is shared between them; over fractional tracks, it
        // raises the size per fraction.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = nodes[childIndex].NextSibling)
            {
                if (!InGrid(childIndex))
                {
                    continue;
                }

                ref Node child = ref nodes[childIndex];
                int start = columns ? child.CellColumn : child.CellRow;
                int span = Math.Min(count - start, SpanOf(columns ? child.Layout.ColumnSpan : child.Layout.RowSpan));
                if (span < 2)
                {
                    continue;
                }

                float item = columns ? child.Measured.X : child.Measured.Y;
                float fixedPart = gap * (span - 1), fractions = 0;
                int autos = 0;
                for (int track = start; track < start + span; track++)
                {
                    Track sizing = TrackAt(index, columns, track);
                    if (sizing.Kind == TrackKind.Fr)
                    {
                        fractions += sizing.Value;
                    }
                    else
                    {
                        fixedPart += size[track];
                    }

                    if (sizing.Kind == TrackKind.Auto)
                    {
                        autos++;
                    }
                }

                if (pass == 0 && fractions == 0 && autos > 0 && item > fixedPart)
                {
                    float each = (item - fixedPart) / autos;
                    for (int track = start; track < start + span; track++)
                    {
                        if (TrackAt(index, columns, track).Kind == TrackKind.Auto)
                        {
                            size[track] += each;
                        }
                    }
                }
                else if (pass == 1 && fractions > 0)
                {
                    unit = MathF.Max(unit, (item - fixedPart) / fractions);
                }
            }
        }

        float total = count > 1 ? gap * (count - 1) : 0;
        for (int track = 0; track < count; track++)
        {
            Track sizing = TrackAt(index, columns, track);
            if (sizing.Kind == TrackKind.Fr)
            {
                size[track] = unit * sizing.Value;
            }

            total += size[track];
        }

        return total;
    }

    /// <summary>
    /// Where a grid's tracks start along one axis in <paramref name="available"/> space: fixed and auto tracks at their
    /// base size, fractional tracks sharing what is left by their fraction (none if nothing is: they can end smaller
    /// than their children); with no fractional tracks, the auto tracks share it equally. Along a scrolling axis
    /// every track keeps its content size.
    /// </summary>
    private void PlaceTracks(int index, bool columns, float origin, float available, bool scrolls)
    {
        ref Node node = ref nodes[index];
        float[] sizes = _sizes[index]!;
        int cols = node.GridColumnsN, rows = node.GridRowsN;
        int count = columns ? cols : rows;
        int firstTrack = columns ? 0 : cols;
        int at = cols + rows + (columns ? 0 : cols + 1);
        float gap = columns ? node.Layout.Gap : node.Layout.RowGap;
        float rest = available - (count > 1 ? gap * (count - 1) : 0), fractionTotal = 0;
        for (int track = 0; track < count; track++)
        {
            Track sizing = TrackAt(index, columns, track);
            if (sizing.Kind == TrackKind.Fr)
            {
                fractionTotal += sizing.Value;
            }
            else
            {
                rest -= sizes[firstTrack + track];
            }
        }

        float unit = fractionTotal > 0 ? MathF.Max(0, rest) / fractionTotal : 0;
        // With no fractional tracks, auto tracks share what is left (as CSS stretches them).
        int autos = 0;
        if (fractionTotal == 0 && rest > 0 && !scrolls)
        {
            for (int track = 0; track < count; track++)
            {
                if (TrackAt(index, columns, track).Kind == TrackKind.Auto)
                {
                    autos++;
                }
            }
        }

        float extra = autos > 0 ? rest / autos : 0;
        float pos = origin;
        for (int track = 0; track < count; track++)
        {
            sizes[at + track] = pos;
            Track sizing = TrackAt(index, columns, track);
            pos += sizing.Kind switch
            {
                TrackKind.Fr when !scrolls => unit * sizing.Value,
                TrackKind.Auto => sizes[firstTrack + track] + extra,
                _ => sizes[firstTrack + track],
            } + gap;
        }

        sizes[at + count] = pos;
    }

    // A grid child's place along one axis of its cell: stretched (auto size, Stretch) or filling it, else at its
    // own size aligned by the grid's AlignItems (wrapping text no wider than the cell).
    private static (float Pos, float Size) CellAxis(
        Length length, float measured, float start, float cell, Align align, bool wraps, float min, float max)
    {
        bool stretch = length.Kind == SizeKind.Fill || (length.Kind == SizeKind.Auto && align == Align.Stretch);
        float size;
        if (stretch)
        {
            size = cell;
        }
        else if (wraps)
        {
            size = MathF.Min(measured, cell);
        }
        else
        {
            size = measured;
        }

        size = LayoutRules.Clamp(size, min, max);
        float pos = align switch
        {
            Align.Center => start + ((cell - size) * 0.5f),
            Align.End => start + cell - size,
            _ => start,
        };
        return (pos, size);
    }
}
