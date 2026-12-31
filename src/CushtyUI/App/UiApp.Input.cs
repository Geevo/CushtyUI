using System.ComponentModel;
using CushtyUI.Platform;

namespace CushtyUI;

// What the app does with its window's events: each kind has a method, the pointer's and the keyboard's in files of
// their own (UiApp.Pointer.cs, UiApp.Keyboard.cs).
public abstract partial class UiApp<TMsg>
{
    private readonly TouchGestures _touch = new();
    private int _touchedHit = -1; // what was under the finger as it went down
    private uint _touchedIdentity; //   and which element that was, its id being used again once it's gone
    private readonly PlatformEvent[] _touchMade = new PlatformEvent[4];

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed override void OnEvent(UiContext ui, in PlatformEvent platformEvent)
    {
        ElementTree<TMsg> tree = Tree;
        if (InspectorToggled(in platformEvent))
        {
            return;
        }

        if (platformEvent.Kind is >= PlatformEventKind.TouchDown and <= PlatformEventKind.TouchCancel)
        {
            Touched(ui, tree, in platformEvent);
            return;
        }

        if (platformEvent.Kind == PlatformEventKind.KeyUp)
        {
            _eventModifiers = platformEvent.Modifiers;
            KeyLetGo(ui, tree, in platformEvent);
        }

        if (ui.DragOutBegun)
        {
            HandOffPress(ui);
        }

        if (PressRecounted(ui, tree, in platformEvent))
        {
            return;
        }

        if (DevTools.IsEnabled && _inspector != null && InspectorPick(ui, in platformEvent))
        {
            return;
        }

        NoteInput(tree, in platformEvent);
        if (tree.MiddleScroll.Active && MiddleScrollEvent(ui, tree, in platformEvent))
        {
            return;
        }

        if (tree.NativeViews?.Input(ui, in platformEvent) != true)
        {
            Handle(ui, tree, in platformEvent); // a web page drawn in the window took what it didn't pass on
        }

        AfterEvent(ui, tree, in platformEvent);
    }

    private void Handle(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        switch (platformEvent.Kind)
        {
            case PlatformEventKind.SystemThemeChanged:
                _invalid |= _theme.FollowsSystem;
                break;
            case PlatformEventKind.SystemPreferencesChanged: // text sizes are the render's, times the OS's
            case PlatformEventKind.FontsChanged: // characters drawn as boxes may have a font now
                _invalid = true;
                break;
            case PlatformEventKind.PresentationChanged:
                Presented(ui, tree);
                break;
            case PlatformEventKind.Deactivated:
                KeysLetGo(ui, tree, keepModifiers: false);
                FocusLost(ui, tree);
                break;
            case PlatformEventKind.PointerMove:
                PointerMoved(ui, tree, in platformEvent);
                break;
            case PlatformEventKind.PointerDown:
                PointerPressed(ui, tree, in platformEvent);
                break;
            case PlatformEventKind.PointerUp when tree.DraggingElement && tree.DragButton != PointerButton.Left:
                if (platformEvent.Button == tree.DragButton)
                {
                    ElementReleased(ui, tree, platformEvent.X, platformEvent.Y);
                }

                break;
            case PlatformEventKind.PointerUp when platformEvent.Button == PointerButton.Left:
                LeftReleased(ui, tree, in platformEvent);
                break;
            case PlatformEventKind.PointerLeave:
                PointerLeft(ui, tree);
                break;
            case PlatformEventKind.Wheel:
                WheelTurned(ui, tree, in platformEvent);
                break;
            case PlatformEventKind.TextInput or PlatformEventKind.TextEditing:
                TextTyped(ui, tree, in platformEvent);
                break;
            case PlatformEventKind.KeyDown:
                KeyPressed(ui, tree, in platformEvent);
                break;
            case PlatformEventKind.DropBegin:
                FileDragEnter(ui, tree);
                tree.ExternalDragBegin();
                _dropLength = 0;
                break;
            case PlatformEventKind.DropPosition:
                FileDragEnter(ui, tree);
                tree.ExternalDragBegin();
                tree.ExternalDragMove(platformEvent.X, platformEvent.Y);
                _dragPending = true;
                break;
            case PlatformEventKind.DropFile or PlatformEventKind.DropText:
                DropPiece(ui, tree, in platformEvent);
                break;
            case PlatformEventKind.DropComplete:
                DropComplete(ui, tree);
                break;
        }
    }

    // What follows an event, whatever it did: the tooltip, the cursor, what the tree owes, and a render if one is
    // needed.
    private void AfterEvent(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        PlatformEventKind kind = platformEvent.Kind;
        if (kind == PlatformEventKind.KeyDown)
        {
            HideTooltip(ui);
        }

        if (kind is PlatformEventKind.PointerMove or PlatformEventKind.PointerDown or PlatformEventKind.PointerUp)
        {
            SyncCursor(ui, platformEvent.X, platformEvent.Y);
        }

        TrackTooltip(ui);
        Tree.ControlsHover(ui.Now); // a title or submenu the pointer came to
        TakeTreeMessages(ui);
        if (_invalid)
        {
            Rebuild(ui, animate: true);
        }

        SyncTextInput(ui);
        if (kind is PlatformEventKind.PointerDown or PlatformEventKind.PointerUp or PlatformEventKind.KeyDown)
        {
            OfferPrimarySelection(tree, ui);
        }
    }

    // Ctrl+Shift+I opens the inspector on this window, and closes it.
    private bool InspectorToggled(in PlatformEvent platformEvent)
    {
        const KeyModifiers AnyModifier = KeyModifiers.Ctrl | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta;
        if (DevTools.IsEnabled
            && platformEvent.Kind == PlatformEventKind.KeyDown
            && !platformEvent.Repeat
            && InspectorShortcut
            && platformEvent.Key == Keys.I
            && (platformEvent.Modifiers & AnyModifier) == (KeyModifiers.Ctrl | KeyModifiers.Shift))
        {
            if (_inspector != null)
            {
                CloseInspector();
            }
            else
            {
                OpenInspector();
            }

            return true;
        }

        return false;
    }

    // A tap comes as a click and a pan as a scroll; a touch on a fling holds the list where it is.
    private void Touched(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (platformEvent.Kind == PlatformEventKind.TouchDown)
        {
            if (_touch.Flinging)
            {
                tree.HoldScroll(ui.HitTest(platformEvent.X, platformEvent.Y), ui.Now);
            }

            _touchedHit = PointerHit(tree, ui, platformEvent.X, platformEvent.Y);
            _touchedIdentity = tree.Identity(_touchedHit);
        }

        int made = _touch.Touch(in platformEvent, ui.Now, _touchMade);
        bool stale = false;
        for (int i = 0; i < made; i++)
        {
            // A tap is pressed as it lifts: on what the finger went down on, and not at all if something else came
            // there since (a dialog opened while the finger was down, a row moved under it), its visual id too when
            // the one it went down on went and another took its id.
            PlatformEventKind kind = _touchMade[i].Kind;
            if (kind == PlatformEventKind.PointerDown)
            {
                int hit = PointerHit(tree, ui, _touchMade[i].X, _touchMade[i].Y);
                stale = hit != _touchedHit || tree.Identity(hit) != _touchedIdentity;
            }

            if (stale && kind is PlatformEventKind.PointerDown or PlatformEventKind.PointerUp)
            {
                continue;
            }

            OnEvent(ui, in _touchMade[i]);
        }
    }

    // What an event says whatever it then does: the modifiers held, where the pointer is, and whether the keys or the
    // pointer lead, which the focus ring goes by.
    private void NoteInput(ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        PlatformEventKind kind = platformEvent.Kind;
        bool button = kind is PlatformEventKind.PointerDown or PlatformEventKind.PointerUp;
        if (button || kind is PlatformEventKind.KeyDown or PlatformEventKind.Wheel)
        {
            _eventModifiers = platformEvent.Modifiers;
        }

        if (kind == PlatformEventKind.KeyDown)
        {
            _invalid |= _heldKeys.Press(in platformEvent) && _heldKeys.Asked;
        }

        // The focus ring shows once a key has moved the focus and not after a press, as Windows' focus cues: what the
        // app or a dialog focuses after a navigation key rings, after a click or a shortcut doesn't. Tab is counted
        // where it moves the focus (Navigated), arrows not while they move a text field's caret.
        bool caretKey = platformEvent.Key is not (Keys.F6 or Keys.F10 or Keys.Application or Keys.Menu)
            && !Keys.IsModifier(platformEvent.Key);
        if (kind == PlatformEventKind.KeyDown
            && Keys.IsNavigation(platformEvent.Key)
            && !(caretKey && tree.TextFocused))
        {
            tree.Navigated();
        }
        else if (kind == PlatformEventKind.PointerDown) // a touch comes here as a press
        {
            tree.PointerLed = true;
        }

        if (button || kind is PlatformEventKind.PointerMove or PlatformEventKind.Wheel)
        {
            _pointerX = platformEvent.X;
            _pointerY = platformEvent.Y;
            _pointerInside = true;
        }
    }

    // The render thread has shown a frame in which something moved.
    private void Presented(UiContext ui, ElementTree<TMsg> tree)
    {
        // The frame a render that asked for the next one made is under way: the next is made now.
        if (_nextFrameTick >= 0 && ui.PaceTick != _nextFrameTick)
        {
            _nextFrameTick = -1;
            _invalid = true;
        }

        if (DevTools.IsEnabled && _inspector != null)
        {
            tree.RefreshHighlight(); // the outlined element scrolled or moved
        }

        tree.NativeViews?.Place(ui); // a web view in a scroller moves with it
        // A virtualised list scrolled past a page boundary: describe its new window of rows.
        tree.SyncScrollOffsets(ui.Snapshot);
        if (tree.VirtualWindowsStale)
        {
            _invalid = true;
            RenderStats.WindowShifts++;
        }

        // A table scrolled near its end asked for more rows.
        TakeTreeMessages(ui);
        // Content scrolled under a drag (autoscroll): its target is tracked again at the next flush.
        if (tree.DragActive)
        {
            _dragPending = true;
            return;
        }

        // Content scrolled or rendered under a still pointer: hover follows what is now under it.
        if (!_pointerInside)
        {
            return;
        }

        int hovered = tree.HoveredVisualId;
        tree.PointerMove(ui.HitTest(_pointerX, _pointerY), ui.Now, still: true);
        RenderStats.HoverRefreshes++;
        if (tree.HoveredVisualId != hovered)
        {
            RenderStats.HoverChangesFromScroll++;
        }

        // And the cursor, for content scrolled under it and an element a render put there (Rebuild).
        SyncCursor(ui, _pointerX, _pointerY);
    }

    // A drag under way is given up with the window's focus, as with Escape.
    private void FocusLost(UiContext ui, ElementTree<TMsg> tree)
    {
        if (tree.DragActive && !tree.DragExternal)
        {
            EndDrag();
        }
        else if (tree.DraggingElement)
        {
            CancelElementDrag(ui);
        }
    }

    // A file or some text dropped from another app, which comes in pieces: all but the last are Continued.
    private void DropPiece(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        FileDragEnter(ui, tree);
        tree.ExternalDragBegin();
        ReadOnlySpan<char> piece = PlatformEvent.GetText(in platformEvent);
        if (_dropChars.Length < _dropLength + piece.Length)
        {
            Array.Resize(ref _dropChars, Math.Max(256, (_dropLength + piece.Length) * 2));
        }

        piece.CopyTo(_dropChars.AsSpan(_dropLength));
        _dropLength += piece.Length;

        // A platform can hand over an empty item (seen from a GTK source offering a uri-list and text together).
        if (platformEvent.Continued || _dropLength == 0)
        {
            return;
        }

        string item = new(_dropChars, 0, _dropLength);
        _dropLength = 0;
        if (platformEvent.Kind == PlatformEventKind.DropFile)
        {
            tree.ExternalDropFile(item);
        }
        else
        {
            tree.ExternalDropText(item);
        }
    }

    private void DropComplete(UiContext ui, ElementTree<TMsg> tree)
    {
        if (tree.DragExternal)
        {
            Drop(ui);
        }

        if (_fileDragIn)
        {
            _fileDragIn = false;
            if (_ui.HasFileDrag)
            {
                Dispatch(ui, _ui.FileDragLeave);
            }
        }
    }

    // A drag from another app arriving: the page's OnFileDrag enter message, once a drag.
    private void FileDragEnter(UiContext ui, ElementTree<TMsg> tree)
    {
        if (_fileDragIn || (tree.DragActive && !tree.DragExternal))
        {
            return;
        }

        _fileDragIn = true;
        if (_ui.HasFileDrag)
        {
            Dispatch(ui, _ui.FileDragEnter);
        }
    }
}
