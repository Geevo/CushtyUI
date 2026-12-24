using System.Numerics;
using CushtyUI.Compositing;

namespace CushtyUI;

/// <summary>
/// Scrolling a list by dragging something near or past its top or bottom edge, faster the further out.
/// </summary>
internal sealed class DragScroll(Nodes nodes, Sender sender, Scrollers scrollers, OnScreen onScreen, Popups popups)
{
    /// <summary>How fast it scrolls (logical px a second) with the pointer at the edge.</summary>
    public const float EdgeSpeed = 900;

    /// <summary>How far past the edge (logical px) the pointer goes for each <see cref="EdgeSpeed"/> more.</summary>
    public const float Ramp = 40;

    // The most it speeds up to, in EdgeSpeeds.
    private const float MostSpeeds = 4;

    // How far inside the edge it begins, at most (logical px).
    private const float Zone = 32;

    private int _scroller = -1; // what the drag was last over that scrolls down

    /// <summary>The drag is at <paramref name="point"/>, over <paramref name="hit"/>.</summary>
    public void Over(int hit, Vector2 point)
    {
        int over = scrollers.DownAbove(hit);
        if (over >= 0 && popups.IsUnderModal(over))
        {
            over = -1;
        }

        // Dragged out above or below the list being scrolled, the pointer is over what's around it (the page), and
        // the list goes on scrolling, faster the further out, until the pointer is over another scroller of its own.
        bool around = over < 0 || (_scroller >= 0 && nodes.IsInside(_scroller, over));
        if (!(around && IsPastEndOf(_scroller, point)))
        {
            _scroller = over;
        }
    }

    /// <summary>The drag began or ended, so it has been over nothing.</summary>
    public void Reset() => _scroller = -1;

    /// <summary>The element went.</summary>
    public void Forget(int node)
    {
        if (_scroller == node)
        {
            _scroller = -1;
        }
    }

    /// <summary>
    /// Scrolls by <paramref name="seconds"/> of it with the pointer at <paramref name="point"/>. False where it's away
    /// from the edges or there's no further to go that way: nothing to repeat.
    /// </summary>
    public bool Step(Vector2 point, float seconds)
    {
        // A list turned off, or behind a dialog opened, while the drag was held scrolls no more, as its drop is
        // turned down.
        if (_scroller < 0
            || !nodes[_scroller].Alive
            || nodes[_scroller].Disabled
            || nodes[_scroller].Inert
            || popups.IsUnderModal(_scroller)
            || onScreen.Snapshot is not { } snapshot
            || !snapshot.TryGetBounds(_scroller + 1, out RectF bounds))
        {
            return false;
        }

        point = onScreen.ToLocal(_scroller, point);
        if (point.X < bounds.X || point.X > bounds.Right)
        {
            return false;
        }

        float speeds = SpeedsAt(point.Y, bounds);
        float offset = onScreen.ScrollOf(_scroller).Y;
        float furthest = nodes[_scroller].HasSentExtent
            ? nodes[_scroller].SentExtent.Y - nodes[_scroller].Rect.Height
            : 0;
        bool atEnd = speeds < 0 ? offset <= 0.5f : offset >= furthest - 0.5f;
        if (speeds == 0 || atEnd)
        {
            return false;
        }

        // Only this container moves: at its end the rest of a step doesn't go on to the page around it.
        float by = speeds * EdgeSpeed * seconds;
        sender.Send(CompositorCommand.ScrollWithin(_scroller + 1, 0, by, sender.Now));
        return true;
    }

    // How fast it scrolls with the pointer here, in EdgeSpeeds, up negative: growing from none at the zone's start to
    // one at the edge, and past it with the distance, as in other apps.
    private static float SpeedsAt(float y, RectF bounds)
    {
        float zone = MathF.Min(Zone, bounds.Height / 4);
        float speeds;
        float past;
        if (y < bounds.Y + zone)
        {
            speeds = -(bounds.Y + zone - y) / zone;
            past = bounds.Y - y;
        }
        else if (y > bounds.Bottom - zone)
        {
            speeds = (y - (bounds.Bottom - zone)) / zone;
            past = y - bounds.Bottom;
        }
        else
        {
            return 0;
        }

        float most = MathF.Min(1 + (MathF.Max(past, 0) / Ramp), MostSpeeds);
        return Math.Clamp(speeds, -most, most);
    }

    // Whether the point is above or below the scroller, within its width: dragged out past its top or bottom.
    private bool IsPastEndOf(int scroller, Vector2 point)
    {
        if (scroller < 0
            || !nodes[scroller].Alive
            || onScreen.Snapshot is not { } snapshot
            || !snapshot.TryGetBounds(scroller + 1, out RectF bounds))
        {
            return false;
        }

        point = onScreen.ToLocal(scroller, point);
        return point.X >= bounds.X && point.X <= bounds.Right && (point.Y < bounds.Y || point.Y > bounds.Bottom);
    }
}
