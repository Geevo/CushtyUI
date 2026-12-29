using System.Numerics;
using CushtyUI.Platform;

namespace CushtyUI;

// The pointer: its moves, presses, releases and wheel, the drags it makes, and the tooltip and cursor of what it's on.
public abstract partial class UiApp<TMsg>
{
    private void PointerMoved(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (tree.DragExternal)
        {
            EndDrag(); // pointer events again: the external drag left without a drop
        }

        if (_titlePress)
        {
            TitleBarMoved(ui, in platformEvent);
            return;
        }

        // A press on a Draggable that moved far enough, or a drag going on.
        if (_leftDown && tree.DragMove(platformEvent.X, platformEvent.Y))
        {
            HideTooltip(ui);
            _dragPending = true;
            PaceFrom(in platformEvent);
            return;
        }

        // A held thumb owns the pointer; flushed in OnEventsHandled.
        if (tree.ScrollbarDragTo(platformEvent.X, platformEvent.Y))
        {
            if (tree.ScrollbarDragPending)
            {
                PaceFrom(in platformEvent);
            }

            return;
        }

        if (tree.EditorPointerMove(platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now))
        {
            // So does a selection drag, which scrolls what it is in when it goes past its edge.
            if (tree.SelectionDragging && double.IsPositiveInfinity(_autoScrollAt))
            {
                StartAutoScroll(ui);
            }

            return;
        }

        // A box over a list's rows, which scrolls them at their top or bottom edge.
        if (tree.RowBoxMove(platformEvent.X, platformEvent.Y))
        {
            if (tree.RowBoxAtEdge && double.IsPositiveInfinity(_autoScrollAt))
            {
                StartAutoScroll(ui);
            }

            return;
        }

        // And an element with OnDrag, paced like the thumb.
        if (tree.ElementPointerMove(platformEvent.X, platformEvent.Y, out bool dragged, out TMsg dragMessage))
        {
            if (dragged)
            {
                _slidePending = true;
                _slideMessage = dragMessage;
                PaceFrom(in platformEvent);
            }

            return;
        }

        int over = PointerHit(tree, ui, platformEvent.X, platformEvent.Y);
        tree.ScrollbarHover(over, platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now);
        tree.PointerMove(over, ui.Now);
        if (tree.WantsHover(over))
        {
            _hoverPending = true;
        }
    }

    // A press on the title bar that moves far enough moves the window: the system does it from here, and keeps the
    // release, so the press ends now.
    private void TitleBarMoved(UiContext ui, in PlatformEvent platformEvent)
    {
        if (MathF.Abs(platformEvent.X - _titleX) < TitleDragDistance
            && MathF.Abs(platformEvent.Y - _titleY) < TitleDragDistance)
        {
            return;
        }

        _titlePress = false;
        _leftDown = false;
        ui.BeginWindowMove();
    }

    // Latency is measured from the oldest move not yet sent.
    private void PaceFrom(in PlatformEvent platformEvent)
    {
        if (_pacedInputStamp == 0)
        {
            _pacedInputStamp = platformEvent.Timestamp;
        }
    }

    private void StartAutoScroll(UiContext ui)
    {
        _autoScrollAt = ui.Now;
        _lastAutoScroll = ui.Now - (1.0 / 60);
    }

    private void PointerPressed(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (tree.DraggingElement)
        {
            return; // the button that started the drag keeps the pointer
        }

        HideTooltip(ui);
        if (tree.DragActive)
        {
            EndDrag(); // a second button during a drag (or a stale external one) cancels it
        }

        if (platformEvent.Button == PointerButton.Left)
        {
            _leftDown = true;
            _dragOutRelease = false; // a new press: no release is the system's now
        }

        int hit = PointerHit(tree, ui, platformEvent.X, platformEvent.Y);
        // A press outside an open popup closes it; outside a context menu or in a submenu's parent it goes on to what
        // it hit.
        if (tree.PressedOutsideControl(hit))
        {
            return;
        }

        bool rightClickGoesOn = platformEvent.Button == PointerButton.Right && RightClickGoesOnPastMenus;
        if (tree.TryDismissOutside(hit, out TMsg dismiss, out bool goesOn, rightClickGoesOn))
        {
            Dispatch(ui, dismiss);
            if (!goesOn)
            {
                return;
            }
        }

        // On a dialog's scrim, or the title bar.
        if (tree.ModalBlocks(hit) || TitleBarPress(tree, ui, in platformEvent, hit))
        {
            return;
        }

        if (platformEvent.Button != PointerButton.Left && !_leftDown && TryElementDrag(ui, tree, in platformEvent, hit))
        {
            return;
        }

        switch (platformEvent.Button)
        {
            case PointerButton.Left:
                LeftPressed(ui, tree, in platformEvent, hit);
                break;
            case PointerButton.Right:
                RightPressed(ui, tree, in platformEvent, hit);
                break;
            case PointerButton.Middle:
                MiddlePressed(ui, tree, in platformEvent, hit);
                break;
            case PointerButton.Back or PointerButton.Forward:
                SidePressed(ui, tree, in platformEvent);
                break;
        }
    }

    // The first that takes the press has it: a scrollbar, a field's own parts, its text, a list's box, an element that
    // hears presses, a list's row, then whatever can be clicked or dragged.
    private void LeftPressed(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent, int hit)
    {
        float x = platformEvent.X;
        float y = platformEvent.Y;
        byte clicks = platformEvent.Clicks;
        KeyModifiers modifiers = platformEvent.Modifiers;
        if (tree.ScrollbarPointerDown(hit, x, y, ui.Snapshot, ui.Now))
        {
            return;
        }

        tree.PointerMove(hit, ui.Now);
        // A stepper, a suggestion; then a field's text.
        if (tree.FieldPointerDown(hit, ui.Now, clicks)
            || tree.EditorPointerDown(hit, x, y, clicks, modifiers, ui.Snapshot, ui.Now))
        {
            return;
        }

        if (clicks >= 2 && tree.ElementDoubleClick(hit, out TMsg doubleClick))
        {
            Dispatch(ui, doubleClick);
        }

        // A press on a list's row (not a control in it) or under its rows, which may draw a box.
        if (tree.RowBoxPress(hit, x, y, modifiers, clicks, ui.Now, out bool boxDeliver, out TMsg boxMessage))
        {
            if (boxDeliver)
            {
                Dispatch(ui, boxMessage);
            }

            return;
        }

        if (TryElementDrag(ui, tree, in platformEvent, hit))
        {
            if (tree.HeldHasClick)
            {
                tree.PointerDown(hit, ui.Now); // it can be clicked too
            }

            return;
        }

        if (tree.ListPointerDown(hit, modifiers, clicks, ui.Now, out TMsg listMessage))
        {
            tree.DragPress(hit, x, y);
            Dispatch(ui, listMessage);
            return;
        }

        tree.PointerDown(hit, ui.Now);
        tree.DragPress(hit, x, y);
    }

    private bool TryElementDrag(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent press, int hit)
    {
        if (!tree.ElementPointerDown(hit, in press, ui.Now, out bool deliver, out TMsg message))
        {
            return false;
        }

        if (deliver)
        {
            Dispatch(ui, message);
        }

        return true;
    }

    private void RightPressed(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent, int hit)
    {
        // The caret to the word pressed.
        tree.EditorContextPress(hit, platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now);
        if (tree.TryContextMenu(hit, out TMsg menu))
        {
            _ui.ContextPoint = new Vector2(platformEvent.X, platformEvent.Y);
            tree.MenuAskedOn(hit);
            Dispatch(ui, menu);
        }
    }

    private void MiddlePressed(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent, int hit)
    {
        if (tree.TryMiddleClick(hit, out TMsg middle))
        {
            Dispatch(ui, middle);
            return;
        }

        // Over a field: the caret there and the primary selection pasted (Linux).
        EditResult pasted = tree.PastePrimary(
            hit, platformEvent.X, platformEvent.Y, ui.TextInput, ui.Snapshot, ui.Now);
        if (pasted == EditResult.TextChanged)
        {
            FieldChanged(ui, tree);
        }
        // Over what scrolls (Windows): it scrolls towards the pointer until a click.
        else if (MiddleClickScrolls && tree.MiddleScrollStart(hit, platformEvent.X, platformEvent.Y, ui.Snapshot))
        {
            _invalid = true; // the mark where it was pressed
            StartAutoScroll(ui);
            SyncCursor(ui, platformEvent.X, platformEvent.Y);
        }
    }

    // A side button is the key of the same name, so one shortcut takes both.
    private void SidePressed(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        var key = new PlatformEvent
        {
            Kind = PlatformEventKind.KeyDown,
            Key = platformEvent.Button == PointerButton.Back ? Keys.BrowserBack : Keys.BrowserForward,
            Modifiers = platformEvent.Modifiers,
        };
        Shortcut(tree, ui, in key);
    }

    // The release goes to what took the press.
    private void LeftReleased(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (_dragOutRelease)
        {
            _dragOutRelease = false;
            return;
        }

        _leftDown = false;
        if (_titlePress)
        {
            _titlePress = false;
            return;
        }

        float x = platformEvent.X;
        float y = platformEvent.Y;
        if (tree.DragActive && !tree.DragExternal)
        {
            tree.DragMove(x, y);
            Drop(ui);
            tree.PointerMove(ui.HitTest(x, y), ui.Now);
            return;
        }

        if (tree.ListPointerUp(ui.Now, out TMsg rowMessage))
        {
            Dispatch(ui, rowMessage);
        }

        tree.DragEnd(); // forgets a press on a Draggable that never moved
        tree.FieldPointerUp(); // a held stepper stops
        if (tree.RowBoxRelease())
        {
            tree.PointerMove(ui.HitTest(x, y), ui.Now);
            return;
        }

        if (tree.ScrollbarPointerUp(ui.Now))
        {
            // Let go off the bar, the thumb goes back to rest; over it, it stays wide.
            tree.ScrollbarHover(ui.HitTest(x, y), x, y, ui.Snapshot, ui.Now);
            return;
        }

        if (tree.EditorPointerUp())
        {
            return;
        }

        if (tree.DraggingElement)
        {
            ElementReleased(ui, tree, x, y);
        }
        else if (tree.PointerUp(PointerHit(tree, ui, x, y), ui.Now, out TMsg message))
        {
            PlaceMenuOfClick(tree, new Vector2(x, y));
            Dispatch(ui, message);
        }
    }

    // An element with OnDrag let go: its last move, its release, then its click if it was one too.
    private void ElementReleased(UiContext ui, ElementTree<TMsg> tree, float x, float y)
    {
        if (_slidePending) // the last move is delivered now, before the release
        {
            _slidePending = false;
            Dispatch(ui, _slideMessage);
        }

        TMsg clickMessage = default;
        bool click = tree.DragButton == PointerButton.Left
            && tree.PointerUp(ui.HitTest(x, y), ui.Now, out clickMessage);
        if (tree.ElementPointerUp(x, y, cancelled: false, out bool deliver, out TMsg message) && deliver)
        {
            Dispatch(ui, message);
        }

        if (click)
        {
            PlaceMenuOfClick(tree, new Vector2(x, y));
            Dispatch(ui, clickMessage);
        }

        tree.PointerMove(ui.HitTest(x, y), ui.Now);
    }

    private void PointerLeft(UiContext ui, ElementTree<TMsg> tree)
    {
        _pointerInside = false;
        if (tree.DragActive)
        {
            return; // the drag keeps its target until the button is released
        }

        tree.PointerLeave(ui.Now);
        tree.ScrollbarHoverLeave(ui.Now);
        if (tree.WantsHover(-1))
        {
            _hoverPending = true;
        }
    }

    // Each step looks again at what's under the pointer, which the message of the one before may have changed.
    private void WheelTurned(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        float x = platformEvent.X;
        float y = platformEvent.Y;
        HideTooltip(ui);
        if (!tree.PressedOutsideControl(ui.HitTest(x, y))
            && tree.TryDismissOutside(ui.HitTest(x, y), out TMsg dismiss, out _, wheel: true))
        {
            Dispatch(ui, dismiss); // a select's list or a picker closes itself; a menu is told to
        }

        if (tree.ModalBlocks(ui.HitTest(x, y)))
        {
            return;
        }

        float dx = platformEvent.DeltaX;
        float dy = platformEvent.DeltaY;
        KeyModifiers modifiers = platformEvent.Modifiers;
        if (tree.ElementWheel(
            ui.HitTest(x, y), x, y, dx, dy, modifiers, ui.Now, out bool wheeled, out TMsg wheelMessage))
        {
            if (wheeled)
            {
                Dispatch(ui, wheelMessage);
            }

            return;
        }

        if ((modifiers & KeyModifiers.Shift) != 0 && dx == 0)
        {
            (dx, dy) = (dy, 0);
        }

        tree.Wheel(ui.HitTest(x, y), dx, dy, ui.Now);
    }

    // The pointer moved onto (or off) an element with a tooltip: hide the shown one and time the next.
    // Right after one hides, the next shows without the full delay, so scanning a toolbar stays quick.
    private void TrackTooltip(UiContext ui)
    {
        int owner = Tree.TooltipOwnerVisualId;
        if (owner == _tooltipOwner)
        {
            return;
        }

        _tooltipOwner = owner;
        bool warm = RenderStats.TooltipShownFor > 0 || ui.Now - _tooltipHiddenAt < 0.5;
        HideTooltip(ui);
        if (owner > 0)
        {
            // One shown a moment ago: the next comes almost at once.
            double delay = warm ? 0.05 : TooltipDelay;
            _tooltipDue = ui.Now + delay;
        }
        else
        {
            _tooltipDue = double.PositiveInfinity;
        }
    }

    // Presses, keys and wheel hide the tooltip until the pointer moves to another element.
    private void HideTooltip(UiContext ui)
    {
        _tooltipDue = double.PositiveInfinity;
        if (RenderStats.TooltipShownFor < 0)
        {
            return;
        }

        RenderStats.TooltipShownFor = -1;
        _tooltipText = null;
        _tooltipImage = null;
        _tooltipHiddenAt = ui.Now;
        _invalid = true;
    }

    // The drag ends over its current target (tracked at the release point): the target's message goes to Update
    // with Drag describing the drop, then the drag is cleared and the window described without it.
    private void Drop(UiContext ui)
    {
        ElementTree<TMsg> tree = Tree;
        Vector2 at = _ui.Drag.Point;
        tree.DragTrack(ui.HitTest(at.X, at.Y, tree.NoHitVisualIds));
        if (tree.TryDrop(out TMsg message))
        {
            Dispatch(ui, message);
        }

        EndDrag();
    }

    private void EndDrag()
    {
        if (Tree.DragEnd())
        {
            _invalid = true;
        }

        _dragPending = false;
        _autoScrollAt = double.PositiveInfinity;
        _dropLength = 0;
    }

    // An element's OnDrag given up (Escape, the window losing focus): its last move, then the cancelled release.
    private void CancelElementDrag(UiContext ui)
    {
        if (_slidePending)
        {
            _slidePending = false;
            Dispatch(ui, _slideMessage);
        }

        if (Tree.ElementDragCancel(out bool deliver, out TMsg message) && deliver)
        {
            Dispatch(ui, message);
        }

        if (_pointerInside)
        {
            Tree.PointerMove(ui.HitTest(_pointerX, _pointerY), ui.Now);
        }
    }

    // The system counts a double click by time and a few px, so two quick presses on neighbouring rows were one: a
    // press is the next of a run only on what the last one pressed (ElementTree.PressTarget), and starts a new run
    // anywhere else. A last press longer ago than any system's double-click time wasn't counted by it either.
    private const double ClickRunSeconds = 2;
    private (int Node, long Key) _pressTarget = (-1, 0);
    private byte _pressClicks;
    private double _pressAt = double.NegativeInfinity;
    private bool _countingClicks;

    private byte CountClicks(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        (int Node, long Key) target = tree.PressTarget(ui.HitTest(platformEvent.X, platformEvent.Y));
        bool recent = ui.Now - _pressAt < ClickRunSeconds;
        byte clicks = platformEvent.Clicks;
        if (clicks >= 2 && recent)
        {
            clicks = target == _pressTarget ? (byte)Math.Min(clicks, _pressClicks + 1) : (byte)1;
        }

        _pressTarget = target;
        _pressClicks = Math.Max(clicks, (byte)1);
        _pressAt = ui.Now;
        return clicks;
    }

    // Whether a left press is one of another count of clicks than the system gave it: handled here again, with that.
    private bool PressRecounted(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (platformEvent.Kind != PlatformEventKind.PointerDown
            || platformEvent.Button != PointerButton.Left
            || _countingClicks)
        {
            return false;
        }

        byte clicks = CountClicks(tree, ui, in platformEvent);
        if (clicks == platformEvent.Clicks)
        {
            return false;
        }

        PlatformEvent counted = platformEvent with { Clicks = clicks };
        _countingClicks = true;
        try
        {
            OnEvent(ui, in counted);
        }
        finally
        {
            _countingClicks = false;
        }

        return true;
    }

    private PointerCursor _cursor;

    /// <summary>
    /// The pointer over anything that acts on a click and asks for no cursor of its own (<c>cursor:</c>): the arrow,
    /// as a desktop app's buttons, or <see cref="PointerCursor.Pointer"/>, the hand a web page's buttons, links and
    /// menu items show, for an app that looks like one. A disabled control keeps the arrow.
    /// </summary>
    protected PointerCursor ClickCursor { get; set; }

    // An event while the middle button scrolls: the pointer moving steers it; a press, a key, the wheel or the window
    // losing focus ends it, as does the middle button let go after a drag. True if the event is done with: a press or
    // Escape only ends it, and a move only steers it.
    private bool MiddleScrollEvent(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        switch (platformEvent.Kind)
        {
            case PlatformEventKind.PointerMove:
                tree.MiddleScroll.Move(platformEvent.X, platformEvent.Y);
                return true;
            case PlatformEventKind.PointerUp when platformEvent.Button == PointerButton.Middle:
                if (tree.MiddleScroll.Release())
                {
                    EndMiddleScroll(ui);
                }

                return true;
            case PlatformEventKind.PointerDown:
                EndMiddleScroll(ui);
                return true;
            case PlatformEventKind.KeyDown:
                EndMiddleScroll(ui);
                return platformEvent.Key == Keys.Escape;
            case PlatformEventKind.Wheel or PlatformEventKind.Deactivated or PlatformEventKind.PointerLeave:
                EndMiddleScroll(ui);
                return false;
            default:
                return false;
        }
    }

    private void EndMiddleScroll(UiContext ui)
    {
        Tree.MiddleScroll.End();
        _invalid = true; // the mark goes
        SyncCursor(ui, _pointerX, _pointerY);
    }

    // Resize arrows over a divider or column edge, an I-beam over a text field, the arrow on a scrollbar.
    private void SyncCursor(UiContext ui, float x, float y)
    {
        int hit = ui.HitTest(x, y);
        bool arrow = Tree.DragActive || (ui.Snapshot is { } snapshot && Tree.OverScrollbar(hit, x, y, snapshot));
        PointerCursor cursor = arrow ? PointerCursor.Default : Tree.CursorAt(hit, ClickCursor);
        if (Tree.MiddleScroll.Active)
        {
            cursor = Tree.MiddleScroll.Axes switch
            {
                ScrollMode.Vertical => PointerCursor.ResizeVertical,
                ScrollMode.Horizontal => PointerCursor.ResizeHorizontal,
                _ => PointerCursor.Move,
            };
        }

        if (cursor == _cursor || ui.TextInput is not { } host)
        {
            return;
        }

        _cursor = cursor;
        host.SetCursor(cursor);
    }
}
