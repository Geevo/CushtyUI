using System.Numerics;
using CushtyUI.Compositing;

namespace CushtyUI;

/// <summary>Tells the compositor how much there is to scroll in each element that does, as it's laid out.</summary>
internal sealed class ScrollExtents(Nodes nodes, Sender sender, Fields fields, ListPlace place, PinnedCells pinned)
{
    /// <summary>
    /// Every layout that can scroll ends here: a box that scrolls sends its extent, and one that has stopped (or now
    /// scrolls itself) has its offset, bars and gutter taken away, whichever way it lays out its children.
    /// </summary>
    public void Sync(int index)
    {
        if (nodes[index].Layout.Scroll != ScrollMode.None)
        {
            SendExtent(index);
        }
        else if (nodes[index].HasSentExtent)
        {
            Stop(index);
        }
    }

    /// <summary>An element that scrolls tells the compositor how much there is to scroll.</summary>
    public void SendExtent(int index)
    {
        ref Node node = ref nodes[index];
        if (node.Parent >= 0 && nodes[node.Parent].HasFollower)
        {
            pinned.Follow(index);
        }

        if (node.Virtual)
        {
            pinned.PinRows(index);
        }

        float right = node.Rect.X, bottom = node.Rect.Y;
        for (int child = node.FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            Edges margin = nodes[child].Layout.Margin;
            right = MathF.Max(right, nodes[child].Rect.Right + margin.End);
            bottom = MathF.Max(bottom, nodes[child].Rect.Bottom + margin.Bottom);
        }

        // A multi-line field: its own text is what scrolls.
        if (fields.At(index) != null && nodes[index].TextLayout is { } text)
        {
            bottom = MathF.Max(bottom, node.Rect.Y + node.Layout.Padding.Top + text.Height);
            // Not wrapped, as wide as its longest line, and the caret after it.
            right = MathF.Max(right, node.Rect.X + node.Layout.Padding.Start + text.Width + (1 / sender.PixelScale));
        }

        if (node.Virtual && node.VCount > 0) // every row counts, realised or not
        {
            float rowsHeight = RowPlaces.RowsHeight(ref node, node.VCount, node.VRowHeight + node.Layout.Gap);
            bottom = node.Rect.Y + node.Layout.Padding.Top + rowsHeight - node.Layout.Gap;
        }
        // Snapped edge by edge, as the bounds are: content that just fits is exactly as wide as the snapped box, and a
        // box at half a pixel gets no bar from a whole-size rounding that the box's own edges didn't make.
        RectF snapped = sender.Snap(new RectF(node.Rect.X, node.Rect.Y,
            right + node.Layout.Padding.End - node.Rect.X, bottom + node.Layout.Padding.Bottom - node.Rect.Y));
        // An axis it doesn't scroll has nothing to scroll, however wide the content: no bar is drawn or pressed there,
        // and nothing pages it along (a vertical list's track clicked sideways moved it 180 px). Its extent is 0, not
        // the box's size, which a box still widening to it (its presented size short of it) would overflow.
        float width = (node.Layout.Scroll & ScrollMode.Horizontal) != 0 ? snapped.Width : 0;
        float height = (node.Layout.Scroll & ScrollMode.Vertical) != 0 ? snapped.Height : 0;
        var extent = new Vector2(width, height);
        float turned = node.Mirrors && width > 0 ? MathF.Max(0, node.TurnsWithin - node.Rect.Width) : 0;
        float moved = turned - node.SentTurnedOver;
        node.SentTurnedOver = turned;
        if (moved < 0)
        {
            sender.Send(CompositorCommand.ScrollShift(index + 1, moved, 0, sender.Now));
        }

        float bar = node.Layout.Scrollbar;
        bool stick = node.Layout.StickToEnd;
        if (node.Gutter != node.SentGutter)
        {
            // The content is clipped short of the strip kept for the bars, so a long line stops before them.
            node.SentGutter = node.Gutter;
            var strip = new Vector4(node.Gutter.X, node.Gutter.Y, 0, 0);
            sender.Send(CompositorCommand.Set(index + 1, VisualProperty.ScrollGutter, strip, sender.Now));
        }

        if (node.HasSentExtent && node.SentExtent == extent && node.SentScrollbar == bar && node.SentStick == stick)
        {
            // The band laid out is as long as it was, but the document it's part of, or where it starts in it, may
            // not be: rows measured or added past the band, or the band moved along.
            KeepFromStart(index, moved);
            SendRange(index);
            return;
        }

        bool first = !node.HasSentExtent;
        node.HasSentExtent = true;
        node.SentExtent = extent;
        node.SentScrollbar = bar;
        node.SentStick = stick;
        sender.Send(CompositorCommand.ScrollExtent(index + 1, extent.X, extent.Y, sender.Now, bar, stick));
        KeepFromStart(index, moved);
        SendRange(index);
        // A scrolled box that keeps to its end (a chat's messages, a log) opens at its end, as a list of measured
        // rows does in ListPlace.Hold; from then on the compositor follows the end while it's there.
        if (first && stick && node.VRows == null)
        {
            place.Jump(index, MathF.Max(0, extent.Y - node.Rect.Height));
        }
    }

    // Tabs right to left start at their right end, the furthest offset: as that moves, with a tab added or the window
    // narrowed, the offset goes with it, so what's in view stays. Before a shorter extent, after a longer one, or the
    // render thread keeps the offset within the old one.
    private void KeepFromStart(int index, float moved)
    {
        if (moved > 0)
        {
            sender.Send(CompositorCommand.ScrollShift(index + 1, moved, 0, sender.Now));
        }
    }

    // A scroller that no longer scrolls, or now scrolls itself: its offset, bars and gutter are taken away with it,
    // or its content stayed where it was scrolled to and clipped short of the gutter.
    private void Stop(int index)
    {
        ref Node node = ref nodes[index];
        node.HasSentExtent = false;
        node.SentExtent = default;
        node.SentGutter = default;
        node.Gutter = default;
        node.ScrollY = 0;
        node.SentTurnedOver = 0;
        sender.Send(CompositorCommand.NoScroll(index + 1, sender.Now));
    }

    // A list of measured rows longer than its band tells the compositor where the band starts in the document, and
    // how long the document is, for its scrollbar.
    private void SendRange(int index)
    {
        ref Node node = ref nodes[index];
        bool banded = node.VRows != null
            && node.Virtual
            && RowPlaces.DocumentTop(ref node, node.VCount) > RowPlaces.BandLength;
        float height = banded ? (float)RowPlaces.DocumentHeight(ref node) : 0;
        double document = sender.Snap(new RectF(0, 0, 0, height)).Height;
        double origin = banded ? node.VOrigin : 0;
        if (document == node.SentDocExtent && origin == node.SentOrigin)
        {
            return;
        }

        node.SentDocExtent = document;
        node.SentOrigin = origin;
        sender.Send(CompositorCommand.ScrollRange(index + 1, origin, document, sender.Now));
    }
}
