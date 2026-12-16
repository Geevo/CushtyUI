using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// A long document in a text field: its glyphs are placed as one layout, but only the lines near what's shown are sent,
// a screen's worth above and below, as a virtualised list realises the rows near its view. Scrolled past them, the
// field is marked and sent again at the next layout, as a list's new window of rows is described.
public sealed partial class ElementTree<TMsg>
{
    // Past this many glyphs a multiline field sends only the lines near what's shown.
    internal const int BandedGlyphs = 10_000;

    // The least reach of the lines sent beyond what's shown, above and below (logical px).
    private const float BandReach = 600;

    private readonly List<int> _bandedFields = [];

    /// <summary>
    /// The layout lines a field sends: all of them, or for a long multiline one those within its band, worked out
    /// again from what's shown.
    /// </summary>
    private (int First, int End) FieldBand(int index, TextLayout layout)
    {
        ref Node node = ref _nodes[index];
        bool banded = layout.GlyphCount > BandedGlyphs && _fields.At(index) is { Multiline: true };
        if (!banded)
        {
            node.Banded = false;
            return (0, layout.LineCount);
        }

        (float top, float bottom) = ShownBand(index);
        float reach = MathF.Max(bottom - top, BandReach);
        node.BandTop = top - reach;
        node.BandBottom = bottom + reach;
        if (!node.Banded)
        {
            node.Banded = true;
            _bandedFields.Add(index);
        }

        int first = layout.LineAt(node.BandTop);
        int end = Math.Min(layout.LineCount, layout.LineAt(node.BandBottom) + 1);
        return (first, end);
    }

    /// <summary>
    /// What's shown of a field's text, top to bottom in its layout's coordinates: the field as presented, cut by what
    /// clips it, its own scroll counted. Before it's presented, its own height from its scroll.
    /// </summary>
    private (float Top, float Bottom) ShownBand(int index)
    {
        ref Node node = ref _nodes[index];
        float scroll = ScrollOffset(index).Y;
        float padding = node.Layout.Padding.Top;
        if (Snapshot != null && Snapshot.TryGetEntry(index + 1, out PresentationSnapshot.Entry entry))
        {
            RectF shown = entry.Bounds.Intersect(entry.Clip);
            float origin = entry.Bounds.Y + padding - scroll;
            return shown.Height > 0 ? (shown.Y - origin, shown.Bottom - origin) : (scroll, scroll);
        }

        float window = _nodes[0].HasRect ? _nodes[0].Rect.Height : node.Rect.Height;
        return (scroll, scroll + MathF.Min(node.Rect.Height, window));
    }

    // Marks each long field scrolled past the lines it sent, and forgets those gone or no longer long.
    private void CheckFieldBands()
    {
        for (int i = _bandedFields.Count - 1; i >= 0; i--)
        {
            int index = _bandedFields[i];
            ref Node node = ref _nodes[index];
            if (!node.Alive || !node.Banded || _fields.At(index) == null)
            {
                node.Banded = false;
                _bandedFields.RemoveAt(i);
                continue;
            }

            (float top, float bottom) = ShownBand(index);
            if (!node.BandStale && (top < node.BandTop || bottom > node.BandBottom))
            {
                node.BandStale = true;
                MarkDirty(index);
            }
        }
    }

    /// <summary>Whether a long field was scrolled past the lines it sent: laid out, it sends those shown.</summary>
    private bool FieldBandsStale
    {
        get
        {
            foreach (int index in _bandedFields)
            {
                if (_nodes[index].BandStale)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
