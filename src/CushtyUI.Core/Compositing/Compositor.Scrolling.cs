using System.Numerics;
using CushtyUI.Motion;
using Channel = CushtyUI.Compositing.VisualChannels.Channel;
using Channels = CushtyUI.Compositing.VisualChannels.Channels;

namespace CushtyUI.Compositing;

// Scrolling: a step passed along a chain of scrollers, overscroll and its bounce back, a scroll to a place or to
// show an area.
internal sealed partial class Compositor
{
    private double MaxScroll(ref Visual visual, int axis)
    {
        Vector2 content = _details[visual.Detail].ScrollExtent;
        float extent = axis == 0 ? content.X : content.Y;
        double size = _tracks[visual.TrackSlot][axis == 0 ? Width : Height].Target;
        return Math.Max(0, extent - size);
    }

    /// <summary>
    /// Scroll chaining: the container under the pointer takes as much of the delta as it can without
    /// overscrolling, then the remainder moves to the next scrolling ancestor, and so on. Whatever is left
    /// at the ends of every container rubber-bands the innermost one. A container that is mid-bounce
    /// keeps the gesture.
    /// </summary>
    private void ScrollChain(int index, float dx, float dy, double time)
    {
        if (!_visuals[index].Scrollable)
        {
            return;
        }

        double remainingX = dx, remainingY = dy;
        for (int i = index; i >= 0 && (remainingX != 0 || remainingY != 0); i = ScrollParent(i))
        {
            ref Visual visual = ref _visuals[i];
            if (visual.Overscrolled)
            {
                break;
            }

            bool moved = Consume(ref visual, 0, ref remainingX, time);
            moved |= Consume(ref visual, 1, ref remainingY, time);
            if (moved)
            {
                visual.Live = true;
                _details[visual.Detail].LastScrollInput = time;
            }
        }

        if (remainingX != 0 || remainingY != 0)
        {
            ScrollBy(ref _visuals[index], (float)remainingX, (float)remainingY, time);
        }
    }

    private void ScrollWithin(int index, float dx, float dy, double time)
    {
        ref Visual visual = ref _visuals[index];
        if (!visual.Scrollable || visual.Overscrolled)
        {
            return;
        }

        double remainingX = dx;
        double remainingY = dy;
        bool moved = Consume(ref visual, 0, ref remainingX, time);
        moved |= Consume(ref visual, 1, ref remainingY, time);
        if (moved)
        {
            visual.Live = true;
            _details[visual.Detail].LastScrollInput = time;
        }
    }

    /// <summary>How fast a <see cref="LoopKind.Sweep"/> crosses the window, in px a second: the same over a wide
    /// window as a narrow one, so it passes over what it lights at one pace.</summary>
    public const float SweepSpeed = 900;

    /// <summary>
    /// Nearest scrollable ancestor (through the clip chain), or -1. The chain ends at a popup (a menu, a dialog): what
    /// the scrollers in it can't take rubber-bands them rather than scrolling the page under it, which would carry the
    /// popup, made in the page, away with it.
    /// </summary>
    private int ScrollParent(int index)
    {
        if (_visuals[index].Unclipped)
        {
            return -1;
        }

        int id = _visuals[index].ClipId;
        while (id != 0 && _indexById.TryGetValue(id, out int parent))
        {
            if (_visuals[parent].Scrollable)
            {
                return parent;
            }

            if (_visuals[parent].Unclipped)
            {
                return -1;
            }

            id = _visuals[parent].ClipId;
        }

        return -1;
    }

    /// <summary>Moves one axis within [0, max]; subtracts what was used from <paramref name="delta"/>.</summary>
    private bool Consume(ref Visual visual, int axis, ref double delta, double time)
    {
        if (delta == 0)
        {
            return false;
        }

        Channel track = _tracks[visual.TrackSlot][ScrollX + axis];
        double max = MaxScroll(ref visual, axis), target = track.Target;
        if (target < 0 || target > max)
        {
            return false;
        }

        double next = Math.Clamp(target + delta, 0, max);
        if (next == target)
        {
            return false;
        }

        track.AnimateTo(next, ScrollSpring, ScrollStart(track, time));
        if (track.IsActive)
        {
            ActiveTrackCount++;
        }

        delta -= next - target;
        if (Math.Abs(delta) < 1e-3)
        {
            delta = 0;
        }

        return true;
    }

    // One already moving goes on from where it is, at the speed it has.
    private static double ScrollStart(in Channel track, double time) =>
        track.IsActive ? time : time - ScrollHeadStart;

    private void ScrollBy(ref Visual visual, float dx, float dy, double time)
    {
        if (!visual.Scrollable)
        {
            return;
        }

        visual.Seeking = false;
        bool any = false;
        for (int axis = 0; axis < 2; axis++)
        {
            double delta = axis == 0 ? dx : dy;
            if (delta == 0)
            {
                continue;
            }

            Channel track = _tracks[visual.TrackSlot][ScrollX + axis];
            double max = MaxScroll(ref visual, axis);
            if (max <= 0 && track.Target == 0)
            {
                continue; // nothing to scroll on this axis
            }

            double target = track.Target, next = target + delta;
            // Only the part of the movement beyond an edge is resisted.
            if (next > max)
            {
                double from = Math.Max(target, max);
                next = from + ((next - from) * OverscrollResistance);
            }
            else if (next < 0)
            {
                double from = Math.Min(target, 0);
                next = from + ((next - from) * OverscrollResistance);
            }

            next = Math.Clamp(next, -MaxOverscroll, max + MaxOverscroll);
            track.AnimateTo(next, ScrollSpring, ScrollStart(track, time));
            if (track.IsActive)
            {
                ActiveTrackCount++;
            }

            if (next < 0 || next > max)
            {
                visual.Overscrolled = true;
            }

            any = true;
        }

        if (any)
        {
            _details[visual.Detail].LastScrollInput = time;
        }
    }

    private void Reveal(ref Visual visual, Vector4 area, double time, bool centred, in SpringSpec spring)
    {
        if (!visual.Scrollable)
        {
            return;
        }

        visual.Seeking = false;
        RevealAlong(ref visual, 0, area.X, area.Z, time, centred, again: false, spring);
        RevealAlong(ref visual, 1, area.Y, area.W, time, centred, again: false, spring);
    }

    // To a part whose place was estimated, and again as the place becomes known, unless scrolled otherwise since.
    private void Seek(ref Visual visual, Vector4 value, double time)
    {
        bool begins = value.W != 0;
        if (!visual.Scrollable || (!begins && !visual.Seeking))
        {
            return;
        }

        visual.Seeking = true;
        RevealAlong(ref visual, 1, value.X, value.Y, time, centred: value.Z != 0, again: !begins, ScrollSpring);
    }

    // again: it's to be in the middle though it's in view, on its way there.
    private void RevealAlong(
        ref Visual visual,
        int axis,
        double start,
        double length,
        double time,
        bool centred,
        bool again,
        in SpringSpec spring)
    {
        Channel track = _tracks[visual.TrackSlot][ScrollX + axis];
        double view = _tracks[visual.TrackSlot][axis == 0 ? Width : Height].Target;
        double end = start + length;
        double offset = track.Target;
        bool outOfView = end <= offset || start >= offset + view;
        if (centred && (outOfView || again) && length < view)
        {
            offset = ((start + end) / 2) - (view / 2);
        }
        else if (start < offset)
        {
            offset = start;
        }
        else if (end > offset + view)
        {
            offset = Math.Min(end - view, start); // taller than the view: its start, not flipping between ends
        }

        offset = Math.Clamp(offset, 0, MaxScroll(ref visual, axis));
        if (offset == track.Target)
        {
            return;
        }

        track.AnimateTo(offset, spring, time);
        if (track.IsActive)
        {
            ActiveTrackCount++;
        }
    }

    // CompositorCommand.NoScroll: the content goes back to where it lies, unclipped by a gutter, with no bars.
    private void StopScrolling(ref Visual visual)
    {
        if (visual.Scrollable)
        {
            _tracks[visual.TrackSlot][ScrollX].Snap(0);
            _tracks[visual.TrackSlot][ScrollY].Snap(0);
        }

        // Children are placed by the offset last presented, not the tracks: it goes with them.
        if (visual.Detail != 0)
        {
            ref Detail detail = ref _details[visual.Detail];
            detail.BaseScrollX = 0;
            detail.BaseScrollY = 0;
            detail.ScrollCarry = default;
            detail.ScrollExtent = default;
            detail.ScrollbarSize = 0;
        }

        visual.Scrollable = false;
        visual.StickToEnd = false;
        visual.Overscrolled = false;
        visual.ScrollbarDragging = false;
        if (visual.Extra != 0)
        {
            _extras[visual.Extra].Gutter = default;
        }
    }

    private void ScrollTo(ref Visual visual, Vector4 value, double time)
    {
        if (!visual.Scrollable)
        {
            return;
        }

        visual.Seeking = false;
        var mode = (ScrollToMode)(int)value.Z;
        visual.ScrollbarDragging = value.W != 0;
        for (int axis = 0; axis < 2; axis++)
        {
            Channel track = _tracks[visual.TrackSlot][ScrollX + axis];
            double max = MaxScroll(ref visual, axis);
            if (mode == ScrollToMode.Hold)
            {
                track.Snap(Math.Clamp(track.Value(time), 0, max));
                visual.Overscrolled = false;
                continue;
            }

            double amount = axis == 0 ? value.X : value.Y;
            if (double.IsNaN(amount))
            {
                continue;
            }

            double wanted = mode == ScrollToMode.AnimateBy ? Math.Clamp(track.Target, 0, max) + amount : amount;
            double target = Math.Clamp(wanted, 0, max);
            visual.Overscrolled = false;
            if (mode == ScrollToMode.Snap)
            {
                track.Snap(target);
                continue;
            }

            if (target == track.Target)
            {
                continue;
            }

            track.AnimateTo(target, ScrollSpring, ScrollStart(track, time));
            if (track.IsActive)
            {
                ActiveTrackCount++;
            }
        }
    }

    private void ClampScroll(ref Visual visual, double time, in SpringSpec spring)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            Channel track = _tracks[visual.TrackSlot][ScrollX + axis];
            double clamped = Math.Clamp(track.Target, 0, MaxScroll(ref visual, axis));
            if (clamped == track.Target)
            {
                continue;
            }

            track.AnimateTo(clamped, spring, time);
            if (track.IsActive)
            {
                ActiveTrackCount++;
            }
        }
    }

    private void SnapScrollIntoRange(ref Visual visual)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            Channel track = _tracks[visual.TrackSlot][ScrollX + axis];
            double clamped = Math.Clamp(track.Target, 0, MaxScroll(ref visual, axis));
            if (clamped != track.Target)
            {
                track.Snap(clamped);
            }
        }
    }

    /// <summary>Scroll offset (presented) of a scroll container.</summary>
    public Vector2 GetScrollOffset(int id, double time)
    {
        if (!_indexById.TryGetValue(id, out int index))
        {
            return default;
        }

        Channels tracks = _tracks[_visuals[index].TrackSlot];
        return new Vector2((float)tracks[ScrollX].Value(time), (float)tracks[ScrollY].Value(time));
    }
}
