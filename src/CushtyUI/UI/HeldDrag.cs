using System.Numerics;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>What a held element's drag asks for as it moves: its message sent, the window described again.</summary>
internal readonly record struct DragReply(bool Sends, bool Redraws);

/// <summary>
/// The element with <c>OnDrag</c> that holds the pointer, a slider's knob or a divider, from its press to its release.
/// It fills in the app's <see cref="PointerDrag"/> and runs its hook.
/// </summary>
internal sealed class HeldDrag(OnScreen onScreen)
{
    // Kept to give the drag up after the element is gone.
    private PointerDrag? _drag;

    /// <summary>The element that holds the pointer, or -1.</summary>
    public int Node { get; private set; } = -1;

    public PointerButton Button => _drag?.Button ?? PointerButton.None;

    /// <summary>
    /// The pointer has gone far enough from the press for it to be a drag and no click, even if it comes back.
    /// </summary>
    public bool HasTravelled { get; private set; }

    /// <summary>A press on <paramref name="node"/>, which holds the pointer from now on.</summary>
    public DragReply Press(int node, PointerDrag drag, in PlatformEvent press)
    {
        Node = node;
        HasTravelled = false;
        _drag = drag;
        var point = new Vector2(press.X, press.Y);
        RectF bounds = onScreen.BoundsOf(node);
        drag.Phase = DragPhase.Down;
        drag.Bounds = bounds;
        drag.Size = new Vector2(bounds.Width, bounds.Height);
        drag.RightToLeft = onScreen.RightToLeft(node);
        drag.StartWindowPoint = point;
        MoveTo(point);
        drag.StartPoint = drag.Point;
        drag.Clicks = Math.Max(1, (int)press.Clicks);
        drag.Button = press.Button;
        drag.Modifiers = press.Modifiers;
        drag.Cancelled = false;
        return Run(drag);
    }

    /// <summary>The pointer moved with it held.</summary>
    public DragReply Move(Vector2 point)
    {
        _drag!.Phase = DragPhase.Move;
        MoveTo(point);
        HasTravelled |= Vector2.DistanceSquared(point, _drag.StartWindowPoint)
            >= DragDrop.Threshold * DragDrop.Threshold;
        return Run(_drag);
    }

    /// <summary>The button let go, or with null the drag was cancelled.</summary>
    public DragReply Release(Vector2? point)
    {
        PointerDrag drag = _drag!;
        drag.Phase = DragPhase.Up;
        drag.Cancelled = point is null;
        if (point is { } at)
        {
            MoveTo(at);
        }

        Node = -1;
        _drag = null;
        return Run(drag);
    }

    /// <summary>The element has another <see cref="PointerDrag"/> since a render.</summary>
    public void Take(PointerDrag drag)
    {
        drag.Button = Button;
        _drag = drag;
    }

    private void MoveTo(Vector2 point)
    {
        _drag!.WindowPoint = point;
        _drag.Point = onScreen.PointIn(Node, point);
    }

    private static DragReply Run(PointerDrag drag)
    {
        bool sends = drag.Fire(out bool redraws);
        return new DragReply(sends, redraws);
    }
}
