using System.Runtime.InteropServices;
using CushtyUI.Compositing;

namespace CushtyUI;

/// <summary>
/// Sections (Ui.RowsNearView): a column of keyed rows inside a scroller, of which only those near the view are
/// described, the rest standing as padding as tall as they were laid out. A row's height is kept by its key. One not
/// laid out yet stands at an estimate, and after a change of width at its old height; as it's laid out above the view,
/// the scroller moves by what it was out by, so nothing being read does.
/// </summary>
internal sealed class Sections(Nodes nodes, Sender sender, OnScreen onScreen)
{
    // A height for a row before any is laid out.
    private const float RowEstimate = 48;

    private readonly Dictionary<int, Section> _sections = new(2);
    private readonly Dictionary<long, int> _byPath = new(2);

    // How tall a row was laid out, and whether that was at the width it has now.
    private readonly record struct RowHeight(float Height, bool Current);

    private sealed class Section
    {
        public readonly Dictionary<long, RowHeight> Heights = [];
        public long[] Keys = [];
        public int Count;
        public double[] Tops = [0]; // where each row starts, from the first's top, gaps in; Tops[Count]: the end
        public bool TopsStale = true;
        public float Gap;
        public float Width = -1;
        public long Path;             // what a render asks for it by
        public int First, End;        // the rows its last render described
        public float Above;           // the padding it was given for the rows above them
        public float Estimate = RowEstimate;
        public double MovedFrom, MovedTo; // the scroller's offset, as it was moved
        public long MovedUntil;       // a snapshot frame: those before it may not have the move yet

        public void TakeKeys(ReadOnlySpan<long> keys, float gap)
        {
            if (gap != Gap)
            {
                Gap = gap;
                TopsStale = true;
            }

            if (keys.SequenceEqual(Keys.AsSpan(0, Count)))
            {
                return;
            }

            if (Keys.Length < keys.Length)
            {
                Keys = new long[Math.Max(keys.Length, Keys.Length * 2)];
            }

            keys.CopyTo(Keys);
            Count = keys.Length;
            TopsStale = true;
            // Rows gone: their heights go too, once there are as many again as there are rows.
            if (Heights.Count > 2 * Count + 64)
            {
                var kept = new Dictionary<long, RowHeight>(Count);
                foreach (long key in keys)
                {
                    if (Heights.TryGetValue(key, out RowHeight height))
                    {
                        kept[key] = height;
                    }
                }

                Heights.Clear();
                foreach (KeyValuePair<long, RowHeight> entry in kept)
                {
                    Heights[entry.Key] = entry.Value;
                }
            }
        }

        public void UpdateTops()
        {
            if (!TopsStale)
            {
                return;
            }

            TopsStale = false;
            if (Tops.Length < Count + 1)
            {
                Tops = new double[Math.Max(Count + 1, Tops.Length * 2)];
            }

            TakeEstimate();
            double top = 0;
            for (int row = 0; row < Count; row++)
            {
                Tops[row] = top;
                top += (Heights.TryGetValue(Keys[row], out RowHeight known) ? known.Height : Estimate) + Gap;
            }

            Tops[Count] = top;
        }

        // Rows not laid out stand at the average of those that were. Once one of them is above those described, the
        // estimate stays as it is, or what is in view would move with it.
        private void TakeEstimate()
        {
            if (Heights.Count == 0)
            {
                return;
            }

            for (int row = 0; row < Math.Min(First, Count); row++)
            {
                if (!Heights.ContainsKey(Keys[row]))
                {
                    return;
                }
            }

            double sum = 0;
            foreach (RowHeight known in Heights.Values)
            {
                sum += known.Height;
            }

            Estimate = (float)(sum / Heights.Count);
        }

        // A new width: the rows stand at the heights they had until they are laid out again.
        public void NewWidth(float width)
        {
            Width = width;
            foreach (long key in Heights.Keys)
            {
                CollectionsMarshal.GetValueRefOrNullRef(Heights, key) = new RowHeight(Heights[key].Height, false);
            }
        }

        // The row whose span holds y, from the first's top.
        public int RowAt(double y)
        {
            int low = 0, high = Count - 1;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (Tops[middle] <= y)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return Math.Max(0, low);
        }
    }

    /// <summary>The rows of a section to describe, and how tall those above and below them are.</summary>
    public VirtualWindow Rows(
        long path, ReadOnlySpan<long> keys, float gap, float viewportGuess, out float above, out float below)
    {
        if (!_byPath.TryGetValue(path, out int index) || !nodes[index].HasRect)
        {
            // Not laid out yet: from its top, a few screens' worth at the estimate.
            int end = Math.Min(keys.Length, (int)MathF.Ceiling(3 * viewportGuess / RowEstimate));
            above = 0;
            below = (keys.Length - end) * (RowEstimate + gap);
            return new VirtualWindow(0, end);
        }

        Section section = _sections[index];
        section.TakeKeys(keys, gap);
        return Window(index, section, out above, out below);
    }

    /// <summary>An element is a section, as its render described it, or one no longer (nothing described).</summary>
    public void Take(int index, in SectionDesc given, long[] renderKeys, float gap)
    {
        if (given.Path == 0)
        {
            Drop(index);
            return;
        }

        if (!_sections.TryGetValue(index, out Section? section))
        {
            _sections[index] = section = new Section();
        }

        if (section.Path != given.Path)
        {
            ForgetPath(index, section);
            section.Path = given.Path;
        }

        _byPath[given.Path] = index;
        section.TakeKeys(renderKeys.AsSpan(given.Start, given.Count), gap);
        section.First = given.First;
        section.End = given.End;
        section.Above = given.Above;
    }

    /// <summary>An element is a section no longer, or has gone. Nothing if it wasn't one.</summary>
    public void Drop(int index)
    {
        if (_sections.Remove(index, out Section? section))
        {
            ForgetPath(index, section);
        }
    }

    // Only where it is still this one's: another may have been given it since.
    private void ForgetPath(int index, Section section)
    {
        if (_byPath.TryGetValue(section.Path, out int owner) && owner == index)
        {
            _byPath.Remove(section.Path);
        }
    }

    /// <summary>
    /// After layout: each described row's height, by its key. Where one above the view stood at another height until
    /// now, the scroller is moved by the difference.
    /// </summary>
    public void Measure()
    {
        foreach (KeyValuePair<int, Section> entry in _sections)
        {
            ref Node node = ref nodes[entry.Key];
            Section section = entry.Value;
            if (!node.HasRect)
            {
                continue;
            }

            if (MathF.Abs(node.Rect.Width - section.Width) > 0.5f)
            {
                section.NewWidth(node.Rect.Width);
            }

            section.UpdateTops();
            double view = View(entry.Key, section).Top;
            double moved = 0;
            int row = section.First;
            for (int child = node.FirstChild; child >= 0 && row < section.End; child = nodes[child].NextSibling)
            {
                ref Node rowNode = ref nodes[child];
                if (rowNode.Overlay || rowNode.Layout.Absolute)
                {
                    continue;
                }

                long key = section.Keys[row];
                float height = rowNode.Rect.Height;
                RowHeight known = section.Heights.GetValueOrDefault(key);
                if (!known.Current && section.Tops[row + 1] <= view)
                {
                    moved += height - (section.Tops[row + 1] - section.Tops[row] - section.Gap);
                }

                if (!known.Current || known.Height != height)
                {
                    section.Heights[key] = new RowHeight(height, true);
                    section.TopsStale = true;
                }

                row++;
            }

            if (Math.Abs(moved) >= 0.01 && !ListHoldsPlace(entry.Key))
            {
                MoveView(entry.Key, section, (float)moved);
            }
        }
    }

    // A list of measured rows keeps the row at the top of its view in place, whatever those above it come to: a section
    // in one of those has been made up for, and one in the row at the top hasn't.
    private bool ListHoldsPlace(int index)
    {
        int scroller = ScrollerOf(index);
        if (scroller < 0 || nodes[scroller].VRows is not { } rows)
        {
            return false;
        }

        int row = index;
        while (nodes[row].Parent != scroller)
        {
            row = nodes[row].Parent;
        }

        return nodes[row].RowIndex < rows.AnchorRow;
    }

    // Moves the scroller a section is in, with any scroll in progress. Its new extent has gone before this, and kept
    // the offset within it.
    private void MoveView(int index, Section section, float by)
    {
        int scroller = ScrollerOf(index);
        if (scroller < 0)
        {
            return;
        }

        ref Node node = ref nodes[scroller];
        float offset = (float)OffsetOf(scroller, section);
        float end = MathF.Max(0, node.SentExtent.Y - node.Rect.Height);
        float to = Math.Clamp(offset + by, 0, end);
        float shift = to - MathF.Min(offset, end);
        if (shift == 0)
        {
            return;
        }

        sender.Send(CompositorCommand.ScrollShift(scroller + 1, 0, shift, sender.Now));
        section.MovedFrom = onScreen.ScrollOf(scroller).Y;
        section.MovedTo = to;
        section.MovedUntil = (onScreen.Snapshot?.Frame ?? 0) + 2;
    }

    // How far a scroller is scrolled: as last presented, or where it was just moved to if that isn't on screen yet.
    private double OffsetOf(int scroller, Section section)
    {
        double offset = onScreen.ScrollOf(scroller).Y;
        bool waiting = onScreen.Snapshot?.Frame < section.MovedUntil && offset == section.MovedFrom;
        return waiting ? section.MovedTo : offset;
    }

    /// <summary>
    /// Where row <paramref name="row"/> of the section <paramref name="index"/> is in the window, described or not: as
    /// it was laid out, or near it where it wasn't yet. False if <paramref name="index"/> is no section with that row.
    /// </summary>
    public bool TryPlaceOf(int index, int row, out RectF place)
    {
        place = default;
        if (!_sections.TryGetValue(index, out Section? section)
            || (uint)row >= (uint)section.Count
            || !nodes[index].HasRect)
        {
            return false;
        }

        section.UpdateTops();
        RectF rect = nodes[index].Rect;
        float y = (float)(Origin(index, section) + section.Tops[row]);
        float height = (float)(section.Tops[row + 1] - section.Tops[row]) - section.Gap;
        place = new RectF(rect.X, y, rect.Width, height);
        return true;
    }

    /// <summary>How many rows the section <paramref name="index"/> has, or 0 if it's none.</summary>
    public int RowCount(int index) => _sections.TryGetValue(index, out Section? section) ? section.Count : 0;

    /// <summary>The row of the section <paramref name="index"/> at <paramref name="y"/> in the window.</summary>
    public int RowAt(int index, float y)
    {
        Section section = _sections[index];
        section.UpdateTops();
        return section.RowAt(y - Origin(index, section));
    }

    // Where a section's first row starts in the window, the rows above those described counted.
    private double Origin(int index, Section section)
    {
        ref Node node = ref nodes[index];
        return node.Rect.Y + node.Layout.Padding.Top - section.Above;
    }

    // The rows of a section to describe: a screen above the view's down to two below it, from page boundaries so
    // scrolling within a screen needs none.
    private VirtualWindow Window(int index, Section section, out float above, out float below)
    {
        section.UpdateTops();
        int count = section.Count;
        if (count == 0)
        {
            above = below = 0;
            return default;
        }

        (double top, double height) = View(index, section);
        double page = Math.Floor(top / height);
        int first = section.RowAt((page - 1) * height);
        int end = Math.Min(count, section.RowAt((page + 3) * height) + 1);
        above = (float)section.Tops[first];
        below = (float)(section.Tops[count] - section.Tops[end]);
        return new VirtualWindow(first, end);
    }

    // What the nearest scroller (or the window) shows, as the top and height of a span in the section's rows, from the
    // top of its first row.
    private (double Top, double Height) View(int index, Section section)
    {
        int scroller = ScrollerOf(index);
        RectF view = scroller >= 0 ? nodes[scroller].Rect : nodes[0].Rect;
        double offset = scroller >= 0 ? OffsetOf(scroller, section) : 0;
        return (view.Y + offset - Origin(index, section), Math.Max(1, view.Height));
    }

    // The element itself may scroll, as an editor does, or what it's in. -1 where nothing does.
    private int ScrollerOf(int index)
    {
        int scroller = index;
        while (scroller >= 0
            && !nodes[scroller].Virtual
            && (nodes[scroller].Layout.Scroll & ScrollMode.Vertical) == 0)
        {
            scroller = nodes[scroller].Parent;
        }

        return scroller;
    }

    /// <summary>Whether a section needs other rows than it described, as it was scrolled a page.</summary>
    public bool Stale
    {
        get
        {
            foreach (KeyValuePair<int, Section> entry in _sections)
            {
                Section section = entry.Value;
                if (!nodes[entry.Key].HasRect)
                {
                    continue;
                }

                VirtualWindow window = Window(entry.Key, section, out _, out _);
                if (window.First != section.First || window.End != section.End)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
