using System.Numerics;
using GpuCs.Platform;

namespace GpuCs.UI;

// Moving the focus by direction, as a TV's remote does: an arrow goes to the nearest control that way on the screen,
// not the next in Tab's order.
public sealed partial class ElementTree<TMsg>
{
    // How much more a step along the arrow's way counts than one across it, in the score of a candidate: a control
    // straight below is nearer than one a little below and far to the side.
    private const float AlongWeight = 13;

    /// <summary>
    /// The arrows move the focus to the nearest control their way, where what has the focus doesn't take them: a
    /// slider keeps left and right, a field its caret's keys, a list its rows', each up to its end. Radio buttons and
    /// tabs are each a stop, Enter choosing one, and a slider that takes all four arrows takes only those along it.
    /// For a window used from a distance, with a remote's D-pad (<c>IWindowControls.Remote</c>).
    /// </summary>
    public bool ArrowsMoveFocus { get; set; }

    /// <summary>
    /// Focuses the nearest control in the arrow's direction, by where each is on the screen now, inside the open
    /// dialog or menu if there is one: first among those in what scrolls round the focus (a list's rows before what
    /// is past the list), then anywhere. With nothing focused, the first in Tab's order. False where there is none
    /// that way, so the arrow can scroll instead.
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
        int scroller = _scrollers.Above(_nodes[from].Parent);
        int target = -1;
        if (scroller >= 0 && (scope < 0 || _nodes.IsInside(scroller, scope)))
        {
            target = NearestToward(key, from, scroller);
        }

        if (target < 0)
        {
            target = NearestToward(key, from, scope >= 0 ? scope : 0);
        }

        Navigated();
        if (target < 0)
        {
            return false;
        }

        SetFocus(target);
        return true;
    }

    // The focusable element inside root nearest the arrow's way from the focus, or -1.
    private int NearestToward(int key, int from, int root)
    {
        int end = root > 0 ? _nodes.NextOutside(root) : -1;
        RectF source = WhereOnScreen(from);
        int best = -1;
        float bestScore = float.MaxValue;
        for (int node = root; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (node == from || !IsFocusable(node) || TabIndexOf(node) < 0 || _nodes.IsInside(from, node))
            {
                continue;
            }

            RectF target = WhereOnScreen(node);
            if (target.Width <= 0 || target.Height <= 0 || !Toward(key, source, target))
            {
                continue;
            }

            float score = Score(key, source, target);
            if (score < bestScore)
            {
                bestScore = score;
                best = node;
            }
        }

        return best;
    }

    // Where an element is in the window now: its layout moved with what clips it, scrolling included.
    private RectF WhereOnScreen(int node)
    {
        RectF rect = _nodes[node].Rect;
        Vector2 shift = _onScreen.ShiftIn(_nodes[node].SentClip);
        return rect with { X = rect.X + shift.X, Y = rect.Y + shift.Y };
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
        return inBeam ? score : score + 1e12f;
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
