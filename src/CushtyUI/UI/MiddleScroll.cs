using System.Numerics;

namespace CushtyUI;

/// <summary>
/// Scrolling with the middle button, as Windows apps do: a middle press over something that scrolls marks where it was
/// pressed, and the farther the pointer goes from there the faster it scrolls that way, each frame, until a click, a
/// key or the wheel. Held while moved, it ends when let go. It knows the press and the pointer, and the tree what
/// scrolls.
/// </summary>
internal sealed class MiddleScroll
{
    /// <summary>How far the pointer goes from where it was pressed before anything scrolls (logical px).</summary>
    public const float DeadZone = 12;

    private Vector2 _pointer;
    private bool _held;    // the button is still down
    private bool _dragged; // and the pointer went past the dead zone with it down

    /// <summary>Whether a middle press is scrolling something.</summary>
    public bool Active => Scroller >= 0;

    /// <summary>Where the middle button went down (window, logical px).</summary>
    public Vector2 Origin { get; private set; }

    /// <summary>The axes it scrolls: those its scroller scrolls and has more content along.</summary>
    public ScrollMode Axes { get; private set; }

    /// <summary>The tree's index of what it scrolls, -1 for none.</summary>
    internal int Scroller { get; private set; } = -1;

    /// <summary>The key of the element there when it began: another may have taken its place since.</summary>
    internal long ScrollerKey { get; private set; }

    /// <summary>How fast it scrolls with the pointer where it is, along each axis (logical px a second).</summary>
    internal Vector2 Speed
    {
        get
        {
            Vector2 away = _pointer - Origin;
            return new Vector2(
                (Axes & ScrollMode.Horizontal) != 0 ? SpeedAt(away.X) : 0,
                (Axes & ScrollMode.Vertical) != 0 ? SpeedAt(away.Y) : 0);
        }
    }

    internal void Start(int scroller, long key, ScrollMode axes, Vector2 origin)
    {
        Scroller = scroller;
        ScrollerKey = key;
        Axes = axes;
        Origin = _pointer = origin;
        _held = true;
        _dragged = false;
    }

    /// <summary>The pointer moved while it scrolls.</summary>
    public void Move(float x, float y)
    {
        _pointer = new Vector2(x, y);
        if (_held && Vector2.Distance(_pointer, Origin) > DeadZone)
        {
            _dragged = true;
        }
    }

    /// <summary>
    /// The middle button let go: dragged while held, the scrolling ends; pressed and let go where it was, it goes on
    /// until a click. True if it ended.
    /// </summary>
    public bool Release()
    {
        _held = false;
        if (!Active || !_dragged)
        {
            return false;
        }

        End();
        return true;
    }

    /// <summary>Ends it.</summary>
    public void End()
    {
        Scroller = -1;
        _held = _dragged = false;
    }

    // None in the dead zone, then quicker the farther past it, about 400 a second 50 px past and 2,800 at 200.
    private static float SpeedAt(float distance)
    {
        float past = MathF.Abs(distance) - DeadZone;
        if (past <= 0)
        {
            return 0;
        }

        return MathF.Sign(distance) * past * 6 * (1 + (past / 150));
    }
}
