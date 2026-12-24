using System.Numerics;
using CushtyUI.Platform;

namespace CushtyUI;

// Moving the focus by direction, as a TV's remote does: an arrow goes to the nearest control that way on the screen,
// not the next in Tab's order.
internal sealed partial class ElementTree<TMsg>
{
    // How much more a step along the arrow's way counts than one across it, in the score of a candidate: a control
    // straight below is nearer than one a little below and far to the side.
    private const float AlongWeight = 13;

    // What a candidate off to the side of the arrow's way adds to its score: any straight that way comes first.
    private const float OutsideBeam = 1e12f;

    /// <summary>
    /// The arrows move the focus to the nearest control their way, where what has the focus doesn't take them: a
    /// slider keeps left and right, a field its caret's keys, a list its rows', each up to its end. Radio buttons and
    /// tabs are each a stop, Enter choosing one, and a slider that takes all four arrows takes only those along it.
    /// For a window used from a distance, with a remote's D-pad (<c>IWindowControls.Remote</c>).
    /// </summary>
    public bool ArrowsMoveFocus { get; set; }

    /// <summary>
    /// Focuses the nearest control in the arrow's direction, by where each is on the screen, inside the open dialog or
    /// menu if there is one: first among those in what scrolls round the focus (a list's rows before what is past the
    /// list), then anywhere. Where that area scrolls the arrow's way and the nearest control there is out of view by
    /// more than a step, or there is none, the arrow scrolls it a step instead, and at its end goes on past it. A
    /// focus scrolled out of view moves from the edge it went past, to what came into view. With nothing focused, the
    /// first in Tab's order. False where there is nothing that way, nor anything to scroll.
    /// </summary>
    public bool FocusToward(int key, double now)
    {
        if (key is not (Keys.Up or Keys.Down or Keys.Left or Keys.Right))
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        int from = _focus.IsLive ? _focus.Node : -1;
        if (from < 0)
        {
            return FocusNext(backward: false, now);
        }

        int scope = _popups.TopModal >= 0 ? _popups.TopModal : _popups.Top;
        RectF source = WhereOnScreen(from);
        int first = IsBareScroller(from, overflowing: false) ? from : _scrollers.Above(_nodes[from].Parent);
        for (int scroller = first; scroller >= 0; scroller = _scrollers.Above(_nodes[scroller].Parent))
        {
            if (scope >= 0 && !_nodes.IsInside(scroller, scope))
            {
                break;
            }

            int axis = AxisOf(key);
            if (!ScrollsBySteps(scroller, axis))
            {
                continue;
            }

            // A scroll area with the focus itself doesn't move with what it scrolls.
            Vector2 lead = LeadOf(scroller);
            RectF view = WhereOnScreen(scroller);
            source = scroller == from ? source : FromEdge(MovedBy(source, lead), view, axis);
            int target = NearestToward(key, from, scroller, source, scroller, lead);
            float step = StepOf(view, axis);
            if (target >= 0 && PastView(key, MovedBy(WhereOnScreen(target), lead), view) <= step)
            {
                // Focusing it scrolls it into view from where the scroll is going, which a step no longer says.
                _steppedScroller = -1;
                Navigated();
                SetFocus(target);
                return true;
            }

            if (ScrollStep(scroller, key, axis, step))
            {
                Navigated();
                return true;
            }
        }

        // What scrolls round the focus first, unless only off to the side of it where something outside is straight
        // that way: Left from a page's control goes to the list beside the page, not down the page.
        int found = -1;
        float score = float.MaxValue;
        int inner = _scrollers.Above(_nodes[from].Parent);
        if (inner >= 0 && (scope < 0 || _nodes.IsInside(inner, scope)))
        {
            found = NearestToward(key, from, inner, source, -1, default, out score);
        }

        if (found < 0 || score >= OutsideBeam)
        {
            int anywhere = NearestToward(key, from, scope >= 0 ? scope : 0, source, -1, default, out float best);
            if (found < 0 || best < OutsideBeam)
            {
                found = anywhere;
            }
        }

        _steppedScroller = -1;
        Navigated();
        if (found < 0)
        {
            return false;
        }

        SetFocus(found);
        return true;
    }

    // The focusable element inside root nearest the arrow's way from source, or -1; those inside moved (a scroller
    // still on its way to where it was sent) shifted by lead.
    private int NearestToward(int key, int from, int root, RectF source, int moved, Vector2 lead) =>
        NearestToward(key, from, root, source, moved, lead, out _);

    private int NearestToward(int key, int from, int root, RectF source, int moved, Vector2 lead, out float score)
    {
        int end = root > 0 ? _nodes.NextOutside(root) : -1;
        int best = -1;
        float bestScore = float.MaxValue;
        for (int node = root; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (node == from || !IsFocusable(node) || TabIndexOf(node) < 0 || _nodes.IsInside(from, node))
            {
                continue;
            }

            RectF target = WhereOnScreen(node);
            if (moved >= 0 && _nodes.IsInside(node, moved))
            {
                target = MovedBy(target, lead);
            }

            if (target.Width <= 0 || target.Height <= 0 || !Toward(key, source, target)
                || !ShownInOtherScrollers(node, from, target))
            {
                continue;
            }

            float nearness = Score(key, source, target);
            if (nearness < bestScore)
            {
                bestScore = nearness;
                best = node;
            }
        }

        score = bestScore;
        return best;
    }

    // Whether a candidate is in view in each scroller round it that isn't round the focus too: the arrows go into
    // another scroll area where it shows, not to what it has scrolled out of view.
    private bool ShownInOtherScrollers(int node, int from, RectF target)
    {
        for (int scroller = _scrollers.Above(_nodes[node].Parent); scroller >= 0;
            scroller = _scrollers.Above(_nodes[scroller].Parent))
        {
            if (_nodes.IsInside(from, scroller))
            {
                return true;
            }

            RectF view = WhereOnScreen(scroller);
            bool overlaps = target.X < view.Right && target.Right > view.X
                && target.Y < view.Bottom && target.Bottom > view.Y;
            if (!overlaps)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// With the arrows moving the focus, a scroll area with nothing to focus in it (a code block, long text) is a stop
    /// of its own, which the arrows scroll; with <paramref name="overflowing"/>, only one with more than it shows.
    /// </summary>
    private bool IsBareScroller(int node, bool overflowing)
    {
        ref Node scroller = ref _nodes[node];
        if (!ArrowsMoveFocus || scroller.Layout.Scroll == ScrollMode.None || scroller.Virtual || node == 0)
        {
            return false;
        }

        bool more = scroller.HasSentExtent
            && (scroller.SentExtent.X > scroller.Rect.Width + 1 || scroller.SentExtent.Y > scroller.Rect.Height + 1);
        if (overflowing && !more)
        {
            return false;
        }

        int end = _nodes.NextOutside(node);
        for (int inside = _nodes.Next(node); inside >= 0 && inside != end; inside = _nodes.Next(inside))
        {
            if (IsFocusable(inside))
            {
                return false;
            }
        }

        return true;
    }

    // The first scroll area in a dialog with nothing to focus in it, which a remote's arrows scroll at once, or -1.
    private int BareScrollerIn(int dialog)
    {
        int end = _nodes.NextOutside(dialog);
        for (int node = dialog; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (IsBareScroller(node, overflowing: false))
            {
                return node;
            }
        }

        return -1;
    }

    // An arrow scrolls a third of what's shown at a press: what was at the far edge stays in view, and a held key
    // goes through a long page in a few seconds.
    private const float StepFraction = 1 / 3f;

    // The scroller last stepped, how far it was sent, and when: until it gets there, what's in it is taken to be
    // where it's going, so a held key doesn't step past a control the scroll is still bringing into view.
    private int _steppedScroller = -1;
    private Vector2 _steppedTo;
    private double _steppedAt;

    // How long a step's scroll is taken to be on its way at most: a wheel or a drag since may have moved it elsewhere.
    private const double StepSettleSeconds = 1;

    private static int AxisOf(int key) => key is Keys.Up or Keys.Down ? 1 : 0;

    private static float StepOf(RectF view, int axis) => (axis == 1 ? view.Height : view.Width) * StepFraction;

    // Whether the arrows step this scroller along the axis: one that scrolls that way, its rows not laid out a band
    // at a time (a virtual list's own keys move through it).
    private bool ScrollsBySteps(int scroller, int axis)
    {
        ScrollMode way = axis == 1 ? ScrollMode.Vertical : ScrollMode.Horizontal;
        return (_nodes[scroller].Layout.Scroll & way) != 0 && !_nodes[scroller].Virtual;
    }

    // How far the scroller's content has still to go to get where the last step sent it.
    private Vector2 LeadOf(int scroller)
    {
        if (scroller != _steppedScroller || Now - _steppedAt > StepSettleSeconds)
        {
            return default;
        }

        Vector2 lead = _onScreen.ScrollOf(scroller) - _steppedTo;
        return lead.LengthSquared() < 0.25f ? default : lead;
    }

    private static RectF MovedBy(RectF rect, Vector2 by) => rect with { X = rect.X + by.X, Y = rect.Y + by.Y };

    // A source out of the view along the axis becomes a line at the edge it went past, across as wide as it was: the
    // arrow then goes to what's in view nearest that edge.
    private static RectF FromEdge(RectF source, RectF view, int axis)
    {
        if (axis == 1)
        {
            if (source.Bottom <= view.Y)
            {
                return source with { Y = view.Y, Height = 0 };
            }

            return source.Y >= view.Bottom ? source with { Y = view.Bottom, Height = 0 } : source;
        }

        if (source.Right <= view.X)
        {
            return source with { X = view.X, Width = 0 };
        }

        return source.X >= view.Right ? source with { X = view.Right, Width = 0 } : source;
    }

    // How far past the view's edge the arrow's way the target starts: 0 or less when any of it is in view.
    private static float PastView(int key, RectF target, RectF view) => key switch
    {
        Keys.Down => target.Y - view.Bottom,
        Keys.Up => view.Y - target.Bottom,
        Keys.Right => target.X - view.Right,
        _ => view.X - target.Right,
    };

    // Scrolls the scroller a step the arrow's way; false at its end, where there is no more to scroll.
    private bool ScrollStep(int scroller, int key, int axis, float step)
    {
        ref Node node = ref _nodes[scroller];
        Vector2 at = _onScreen.ScrollOf(scroller) - LeadOf(scroller);
        float shown = axis == 1 ? node.Rect.Height : node.Rect.Width;
        float extent = axis == 1 ? node.SentExtent.Y : node.SentExtent.X;
        float most = MathF.Max(0, extent - shown);
        float from = axis == 1 ? at.Y : at.X;
        bool back = key is Keys.Up or Keys.Left;
        float to = Math.Clamp(back ? from - step : from + step, 0, most);
        if (MathF.Abs(to - from) < 0.5f)
        {
            return false;
        }

        _steppedScroller = scroller;
        _steppedTo = axis == 1 ? at with { Y = to } : at with { X = to };
        _steppedAt = Now;
        _scrollers.Step(scroller, axis, to - from);
        return true;
    }

    // Where an element is in the window now: its layout moved with what clips it, scrolling included. One whose clip
    // wasn't drawn (scrolled far out of view) is moved by what scrolls round it, not left where it was laid out.
    private RectF WhereOnScreen(int node)
    {
        RectF rect = _nodes[node].Rect;
        int clip = _nodes[node].SentClip;
        Vector2 shift;
        if (clip < 0 || _onScreen.Snapshot is not { } shown || shown.TryGetBounds(clip + 1, out _))
        {
            shift = _onScreen.ShiftIn(clip);
        }
        else
        {
            shift = default;
            for (int scroller = _scrollers.Above(_nodes[node].Parent); scroller >= 0;
                scroller = _scrollers.Above(_nodes[scroller].Parent))
            {
                shift -= _onScreen.ScrollOf(scroller);
            }
        }

        return MovedBy(rect, shift);
    }

    // The target is the arrow's way from the source: its centre past the source's edge that way, so one beside the
    // source and overlapping it a little across doesn't count.
    private static bool Toward(int key, RectF source, RectF target) => key switch
    {
        Keys.Down => target.Y + (target.Height / 2) > source.Bottom,
        Keys.Up => target.Y + (target.Height / 2) < source.Y,
        Keys.Right => target.X + (target.Width / 2) > source.Right,
        _ => target.X + (target.Width / 2) < source.X,
    };

    // Lower is nearer. One in the source's beam (overlapping it across the arrow's way) comes before any outside it;
    // then the gap along the way counts more than the distance between centres across it.
    private static float Score(int key, RectF source, RectF target)
    {
        bool vertical = key is Keys.Up or Keys.Down;
        float along = key switch
        {
            Keys.Down => target.Y - source.Bottom,
            Keys.Up => source.Y - target.Bottom,
            Keys.Right => target.X - source.Right,
            _ => source.X - target.Right,
        };
        along = MathF.Max(0, along);
        float across = vertical
            ? (target.X + (target.Width / 2)) - (source.X + (source.Width / 2))
            : (target.Y + (target.Height / 2)) - (source.Y + (source.Height / 2));
        bool inBeam = vertical
            ? target.X < source.Right && target.Right > source.X
            : target.Y < source.Bottom && target.Bottom > source.Y;
        float score = (AlongWeight * along * along) + (across * across);
        return inBeam ? score : score + OutsideBeam;
    }

    /// <summary>
    /// With the arrows moving the focus, the focused field lets this arrow go on to move it, nothing selected: left
    /// and up with the caret at its start, right and down at its end, and up and down in a one-line field.
    /// </summary>
    public bool FieldLetsArrowGo(int key)
    {
        if (!ArrowsMoveFocus || FocusedEditor is not { HasSelection: false } editor)
        {
            return false;
        }

        bool atStart = editor.Caret == 0;
        bool atEnd = editor.Caret == editor.Length;
        return key switch
        {
            Keys.Up => atStart || !editor.Multiline,
            Keys.Down => atEnd || !editor.Multiline,
            Keys.Left => atStart,
            Keys.Right => atEnd,
            _ => false,
        };
    }

    // The axis a step takes its keys on: with the arrows moving the focus, a control taking all four (0) takes only
    // left and right, the up and down arrows leaving it.
    private byte StepAxisOf(int node)
    {
        byte axis = _inputs[node].StepAxis;
        return ArrowsMoveFocus && axis == 0 ? (byte)1 : axis;
    }
}
