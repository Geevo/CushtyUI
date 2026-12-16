namespace GpuCs.UI;

// Sections (Ui.RowsNearView): a column of keyed rows inside a scroller, of which only those near the view are
// described, the rest standing as padding as tall as they were laid out. A row's height is kept by its key at the
// width it was laid out at. Every row above those described has been laid out, so a height that changes is below what
// is shown and nothing being read moves: a section first seen scrolled down, or laid out at a new width, describes all
// its rows down to the view once.
public sealed partial class ElementTree<TMsg>
{
    // A height for a row not yet laid out: the rows below the view stand at it until they are.
    private const float SectionEstimate = 48;

    private readonly Dictionary<int, Section> _sections = new(2);
    private readonly Dictionary<long, int> _sectionsByPath = new(2);
    private long[] _sectionKeyBuffer = [];

    private sealed class Section
    {
        public readonly Dictionary<long, float> Heights = [];
        public long[] Keys = [];
        public int Count;
        public double[] Tops = [0]; // where each row starts, from the first's top, gaps in; Tops[Count]: the end
        public bool TopsStale = true;
        public float Gap;
        public float Width = -1;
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

            float estimate = measured > 0 ? (float)(sum / measured) : SectionEstimate;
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

    VirtualWindow IVirtualWindows.SectionRows(
        long path, ReadOnlySpan<long> keys, float gap, float viewportGuess, out float above, out float below)
    {
        if (!_sectionsByPath.TryGetValue(path, out int index) || !_nodes[index].HasRect)
        {
            // Not laid out yet: from its top, a few screens' worth at the estimate.
            int end = Math.Min(keys.Length, (int)MathF.Ceiling(3 * viewportGuess / SectionEstimate));
            above = 0;
            below = (keys.Length - end) * (SectionEstimate + gap);
            return new VirtualWindow(0, end);
        }

        Section section = _sections[index];
        section.TakeKeys(keys, gap);
        return SectionWindow(index, section, out above, out below);
    }

    // The rows of a section to describe: a screen above the view's down to two below it, from page boundaries so
    // scrolling within a screen needs none, and every row above those not yet laid out.
    private VirtualWindow SectionWindow(int index, Section section, out float above, out float below)
    {
        section.UpdateTops();
        int count = section.Count;
        if (count == 0)
        {
            above = below = 0;
            return default;
        }

        (double top, double height) = SectionView(index);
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
    private (double Top, double Height) SectionView(int index)
    {
        ref Node node = ref _nodes[index];
        int scroller = node.Parent;
        while (scroller >= 0
            && !_nodes[scroller].Virtual
            && (_nodes[scroller].Layout.Scroll & ScrollMode.Vertical) == 0)
        {
            scroller = _nodes[scroller].Parent;
        }

        RectF view = scroller >= 0 ? _nodes[scroller].Rect : _nodes[0].Rect;
        double offset = scroller >= 0 ? ScrollOffset(scroller).Y : 0;
        double origin = node.Rect.Y + node.Layout.Padding.Top - node.SectionAbove;
        return (view.Y + offset - origin, Math.Max(1, view.Height));
    }

    private void TakeSection(int index, ref Node node, ref ElementDesc<TMsg> desc)
    {
        ref readonly SectionDesc section = ref _render.Sections[desc.Section];
        if (desc.Section == 0)
        {
            if (node.IsSection)
            {
                DropSection(index, ref node);
            }

            return;
        }

        if (!node.IsSection)
        {
            node.IsSection = true;
            _sections[index] = new Section();
        }

        if (!_sectionsByPath.TryGetValue(section.Path, out int owner) || owner != index)
        {
            if (_sectionsByPath.TryGetValue(node.SectionPath, out int was) && was == index)
            {
                _sectionsByPath.Remove(node.SectionPath);
            }

            node.SectionPath = section.Path;
            _sectionsByPath[node.SectionPath] = index;
        }

        ReadOnlySpan<long> keys = _sectionKeyBuffer.AsSpan(section.Start, section.Count);
        _sections[index].TakeKeys(keys, desc.Layout.Gap);
        node.SectionFirst = section.First;
        node.SectionEnd = section.End;
        node.SectionAbove = section.Above;
    }

    private void DropSection(int index, ref Node node)
    {
        node.IsSection = false;
        _sections.Remove(index);
        if (_sectionsByPath.TryGetValue(node.SectionPath, out int owner) && owner == index)
        {
            _sectionsByPath.Remove(node.SectionPath);
        }
    }

    // After layout: each described row's height, by its key; all of them again at a new width.
    private void MeasureSections()
    {
        foreach (KeyValuePair<int, Section> entry in _sections)
        {
            ref Node node = ref _nodes[entry.Key];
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

            int row = node.SectionFirst;
            for (int child = node.FirstChild; child >= 0 && row < node.SectionEnd; child = _nodes[child].NextSibling)
            {
                ref Node rowNode = ref _nodes[child];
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

    // Whether a section needs other rows than it described: scrolled a page, or rows above it newly to be laid out.
    private bool SectionsStale
    {
        get
        {
            foreach (KeyValuePair<int, Section> entry in _sections)
            {
                ref Node node = ref _nodes[entry.Key];
                if (!node.HasRect)
                {
                    continue;
                }

                VirtualWindow window = SectionWindow(entry.Key, entry.Value, out _, out _);
                if (window.First != node.SectionFirst || window.End != node.SectionEnd)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
