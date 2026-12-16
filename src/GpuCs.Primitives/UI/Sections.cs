using System.Numerics;

namespace GpuCs.UI;

/// <summary>
/// Sections (Ui.RowsNearView): a column of keyed rows inside a scroller, of which only those near the view are
/// described, the rest standing as padding as tall as they were laid out. A row's height is kept by its key at the
/// width it was laid out at. Every row above those described has been laid out, so a height that changes is below what
/// is shown and nothing being read moves: a section first seen scrolled down, or laid out at a new width, describes all
/// its rows down to the view once. It reads where the elements were laid out, and how far a pane is scrolled from
/// <paramref name="scrollOffset"/>.
/// </summary>
internal sealed class Sections(Nodes nodes, Func<int, Vector2> scrollOffset)
{
    // A height for a row not yet laid out: the rows below the view stand at it until they are.
    private const float RowEstimate = 48;

    private readonly Dictionary<int, Section> _sections = new(2);
    private readonly Dictionary<long, int> _byPath = new(2);

    private sealed class Section
    {
        public readonly Dictionary<long, float> Heights = [];
        public long[] Keys = [];
        public int Count;
        public double[] Tops = [0]; // where each row starts, from the first's top, gaps in; Tops[Count]: the end
        public bool TopsStale = true;
        public float Gap;
        public float Width = -1;
        public long Path;             // what a render asks for it by
        public int First, End;        // the rows its last render described
        public float Above;           // the padding it was given for the rows above them
        public int FirstUnmeasured;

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
                var kept = new Dictionary<long, float>(Count);
                foreach (long key in keys)
                {
                    if (Heights.TryGetValue(key, out float height))
                    {
                        kept[key] = height;
                    }
                }

                Heights.Clear();
                foreach (KeyValuePair<long, float> entry in kept)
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

            // Rows not laid out stand at the average of those that were.
            double sum = 0;
            int measured = 0;
            foreach (float height in Heights.Values)
            {
                sum += height;
                measured++;
            }

            float estimate = measured > 0 ? (float)(sum / measured) : RowEstimate;
            FirstUnmeasured = Count;
            double top = 0;
            for (int row = 0; row < Count; row++)
            {
                Tops[row] = top;
                if (!Heights.TryGetValue(Keys[row], out float height))
                {
                    height = estimate;
                    FirstUnmeasured = Math.Min(FirstUnmeasured, row);
                }

                top += height + Gap;
            }

            Tops[Count] = top;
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

    /// <summary>After layout: each described row's height, by its key; all of them again at a new width.</summary>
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
                section.Heights.Clear();
                section.Width = node.Rect.Width;
                section.TopsStale = true;
            }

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
                if (!section.Heights.TryGetValue(key, out float was) || was != height)
                {
                    section.Heights[key] = height;
                    section.TopsStale = true;
                }

                row++;
            }
        }
    }

    // The rows of a section to describe: a screen above the view's down to two below it, from page boundaries so
    // scrolling within a screen needs none, and every row above those not yet laid out.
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
        first = Math.Min(Math.Min(first, section.FirstUnmeasured), end);
        above = (float)section.Tops[first];
        below = (float)(section.Tops[count] - section.Tops[end]);
        return new VirtualWindow(first, end);
    }

    // What the nearest scroller (or the window) shows, as the top and height of a span in the section's rows, from the
    // top of its first row.
    private (double Top, double Height) View(int index, Section section)
    {
        ref Node node = ref nodes[index];
        int scroller = node.Parent;
        while (scroller >= 0
            && !nodes[scroller].Virtual
            && (nodes[scroller].Layout.Scroll & ScrollMode.Vertical) == 0)
        {
            scroller = nodes[scroller].Parent;
        }

        RectF view = scroller >= 0 ? nodes[scroller].Rect : nodes[0].Rect;
        double offset = scroller >= 0 ? scrollOffset(scroller).Y : 0;
        double origin = node.Rect.Y + node.Layout.Padding.Top - section.Above;
        return (view.Y + offset - origin, Math.Max(1, view.Height));
    }

    /// <summary>
    /// Whether a section needs other rows than it described: scrolled a page, or rows above it newly to be laid out.
    /// </summary>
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
