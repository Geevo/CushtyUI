using System.Numerics;
using CushtyUI.Platform;

namespace CushtyUI;

// The keyboard: who a key goes to, and text typed into a field, with the input method's window kept at its caret.
public abstract partial class UiApp<TMsg>
{
    // A key goes to the first that takes it, from what has the focus outwards, and to the app's OnKeyDown if none does.
    private void KeyPressed(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        bool remote = ui.WindowControls?.Remote ?? false;
        tree.ArrowsMoveFocus = remote;
        if (EscapeEndsDrag(ui, tree, in platformEvent)
            || OpensWindowMenu(ui, in platformEvent)
            || FocusTakesKey(ui, tree, in platformEvent)
            || ControlsTakeKey(ui, tree, in platformEvent)
            || WindowTakesKey(ui, tree, in platformEvent))
        {
            return;
        }

        CommandScope.Saved scope = CommandScope.Enter(ui, this, _sync, inCommand: true);
        try
        {
            OnKeyDown(ui, in platformEvent);
        }
        finally
        {
            CommandScope.Leave(scope);
        }

        // A remote's Back, as Escape, with nothing open to close: it leaves, as it does any TV app.
        if (remote && platformEvent.Key == Keys.Escape && !platformEvent.Repeat)
        {
            ui.CloseWindow();
        }
    }

    private readonly HeldKeys _heldKeys = new();

    /// <summary>
    /// Whether a key is down in this window now: <c>if (KeyHeld(Keys.Left)) { ... }</c>, in a command that
    /// <c>At(time, StepCommand)</c> runs for a game, or in <c>Render()</c>, which runs again when a key goes down or
    /// up. True whatever has the focus, a text field being typed in too, and false once the window loses the
    /// keyboard. The modifiers held are <see cref="Modifiers"/>; a command as a key is let go is <c>.OnKeyUp(key,
    /// command)</c> on an element.
    /// </summary>
    public bool KeyHeld(int key) => _heldKeys.IsHeld(key);

    private void KeyLetGo(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (_heldKeys.TryRelease(in platformEvent, out HeldKey released))
        {
            TellLetGo(ui, tree, in released);
        }

        // A Mac says nothing of a key let go while Command is held: with Command up, none of them is taken as down.
        bool command = Keys.IsModifier(platformEvent.Key) && (platformEvent.Modifiers & KeyModifiers.Ctrl) == 0;
        if (command && OperatingSystem.IsMacOS())
        {
            KeysLetGo(ui, tree, keepModifiers: true);
        }
    }

    // The window won't hear these keys let go.
    private void KeysLetGo(UiContext ui, ElementTree<TMsg> tree, bool keepModifiers)
    {
        while (_heldKeys.TryTakeAny(keepModifiers, out HeldKey released))
        {
            TellLetGo(ui, tree, in released);
        }
    }

    private void TellLetGo(UiContext ui, ElementTree<TMsg> tree, in HeldKey released)
    {
        _invalid |= _heldKeys.Asked;
        if (tree.TryKeyUp(in released, out TMsg message))
        {
            Dispatch(ui, message);
        }
    }

    private bool EscapeEndsDrag(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (platformEvent.Key != Keys.Escape)
        {
            return false;
        }

        if (tree.DragActive && !tree.DragExternal)
        {
            EndDrag(ui);
            tree.PointerMove(ui.HitTest(_pointerX, _pointerY), ui.Now);
            return true;
        }

        if (tree.DraggingElement)
        {
            CancelElementDrag(ui);
            return true;
        }

        return false;
    }

    // Alt+Space where the window's frame is drawn here: the system's own frame opens the menu at its title bar.
    private static bool OpensWindowMenu(UiContext ui, in PlatformEvent platformEvent)
    {
        if (platformEvent.Key != Keys.Space
            || platformEvent.Modifiers != KeyModifiers.Alt
            || platformEvent.Repeat
            || ui.Frame == WindowFrame.System)
        {
            return false;
        }

        ui.ShowWindowMenu(0, ui.FrameStyle.TitleBarHeight);
        return true;
    }

    // Fields' own keys (a number's steps, a calendar's days), a focused text field's (caret, selection, editing,
    // clipboard, undo), Escape for what it closes, the context menu's key, the handlers of the focused element and
    // what it's in, then the shortcuts.
    private bool FocusTakesKey(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (tree.FieldLetsArrowGo(platformEvent.Key))
        {
            return false;
        }

        if (tree.FieldKey(platformEvent.Key, platformEvent.Modifiers, ui.Now)
            || HeardFirst(ui, tree)
            || Edit(tree, ui, in platformEvent))
        {
            return true;
        }

        if (platformEvent.Key == Keys.Escape && tree.TryDismissTop(out TMsg dismiss))
        {
            Dispatch(ui, dismiss);
            return true;
        }

        if (!platformEvent.Repeat
            && IsContextMenuKey(in platformEvent)
            && tree.TryContextMenuFocused(out TMsg menu, out Vector2 at))
        {
            _ui.ContextPoint = at;
            Dispatch(ui, menu);
            return true;
        }

        return ElementKey(tree, ui, in platformEvent)
            || (!platformEvent.Repeat && Shortcut(tree, ui, in platformEvent));
    }

    // A field read what was typed in it and let the key go on, Enter in a date field: its command runs and the page is
    // described again before what the key does next, the default button's Save. True where that opened or closed a
    // dialog or popup, which the key wasn't pressed in.
    private bool HeardFirst(UiContext ui, ElementTree<TMsg> tree)
    {
        if (!tree.TryTakeMessage(out TMsg owed))
        {
            return false;
        }

        int over = tree.TopPopupVisualId;
        Dispatch(ui, owed);
        TakeTreeMessages(ui);
        Rebuild(ui, animate: true);
        return tree.TopPopupVisualId != over;
    }

    // What the tree's own controls do with a key: the focus moved by one, a slider's step, an open menu's, and the
    // arrows among a group's.
    private bool ControlsTakeKey(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        KeyModifiers modifiers = platformEvent.Modifiers;
        if (!platformEvent.Repeat && tree.MoveFocusByKey(platformEvent.Key, modifiers, ui.Now))
        {
            return true;
        }

        if (tree.SliderKey(platformEvent.Key, modifiers, out bool stepped, out TMsg stepMessage))
        {
            if (stepped)
            {
                Dispatch(ui, stepMessage);
            }

            return true;
        }

        if (tree.UnusedKey(platformEvent.Key, modifiers, ui.Now)
            || tree.MenuKey(platformEvent.Key, (modifiers & KeyModifiers.Shift) != 0, ui.Now))
        {
            return true;
        }

        if (tree.RovingKey(platformEvent.Key, modifiers, ui.Now, out bool moved, out TMsg rovingMessage))
        {
            if (moved)
            {
                Dispatch(ui, rovingMessage);
            }

            return true;
        }

        return false;
    }

    // A ContextMenu() a click opens goes where the click was: at the pointer, or under what a key clicked.
    private void PlaceMenuOfClick(ElementTree<TMsg> tree, Vector2? pointer)
    {
        if (tree.TryMenuPointOfClick(out Vector2 corner))
        {
            _ui.ContextPoint = pointer ?? corner;
        }
    }

    // What a key does in any window: Tab, Enter and Space on what has the focus, Enter on the default button, the
    // arrows to the nearest control their way with a remote, and the keys that scroll.
    private bool WindowTakesKey(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (platformEvent.Key == Keys.Tab)
        {
            tree.FocusNext((platformEvent.Modifiers & KeyModifiers.Shift) != 0, ui.Now);
            return true;
        }

        if (platformEvent.Key is Keys.Enter or Keys.Space
            && !platformEvent.Repeat
            && tree.TryActivateFocused(out TMsg activated, platformEvent.Key))
        {
            if (tree.ClickSends)
            {
                PlaceMenuOfClick(tree, pointer: null);
                Dispatch(ui, activated);
            }

            return true;
        }

        if (platformEvent.Key is Keys.Enter or Keys.KeypadEnter
            && !platformEvent.Repeat
            && tree.TryDefault(out TMsg pressed))
        {
            Dispatch(ui, pressed);
            return true;
        }

        if (tree.ArrowsMoveFocus && tree.FocusToward(platformEvent.Key, ui.Now))
        {
            return true;
        }

        if (tree.ScrollKey(platformEvent.Key, _pointerInside ? ui.HitTest(_pointerX, _pointerY) : -1, ui.Now))
        {
            // Home or End in a long document may go out of the rows laid out: they are described anew.
            _invalid |= tree.VirtualWindowsStale;
            return true;
        }

        return false;
    }

    private void TextTyped(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        if (tree.EditorText(in platformEvent, ui.Now) == EditResult.TextChanged)
        {
            FieldChanged(ui, tree);
        }
        else if (platformEvent.Kind == PlatformEventKind.TextInput)
        {
            // No field took it: an element with OnText (a terminal) does, or else a list of rows, choosing the one
            // named by what's typed.
            ReadOnlySpan<char> text = PlatformEvent.GetText(in platformEvent);
            if (tree.TryFocusedText(text, out TMsg typed))
            {
                Dispatch(ui, typed);
            }
            else
            {
                tree.RowsTyped(text, ui.Now);
            }
        }
    }

    // The focused field's text changed: it's drawn, and the app hears of it.
    private void FieldChanged(UiContext ui, ElementTree<TMsg> tree)
    {
        _invalid = true;
        if (tree.TryFocusedChange(out TMsg changed))
        {
            Dispatch(ui, changed);
        }
    }

    private static bool IsContextMenuKey(in PlatformEvent platformEvent) =>
        platformEvent.Key is Keys.Application or Keys.Menu ? platformEvent.Modifiers == KeyModifiers.None
        : platformEvent.Key == Keys.F10 && platformEvent.Modifiers == KeyModifiers.Shift;

    // Element shortcuts first (only the open menu's while one is open), then the window's own. A focused text
    // field keeps plain and shifted keys: only chords with Ctrl, Alt or Super, a function key, or Back and Forward
    // get past it.
    private bool Shortcut(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        if (tree.TextFocused
            && (platformEvent.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0
            && !Keys.IsFunctionKey(platformEvent.Key)
            && !Keys.IsBrowserKey(platformEvent.Key))
        {
            return false;
        }

        if (tree.TryShortcut(platformEvent.Key, platformEvent.Modifiers, out TMsg message, out bool menuOpen))
        {
            Dispatch(ui, message);
            return true;
        }

        if (menuOpen || !_ui.TryShortcut(platformEvent.Key, platformEvent.Modifiers, out message))
        {
            return false;
        }

        Dispatch(ui, message);
        return true;
    }

    private bool Edit(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        EditResult result = tree.EditorKey(in platformEvent, ui.TextInput, ui.Now);
        if (tree.TryTakeSelectionMessage(out TMsg selection))
        {
            Dispatch(ui, selection); // a Selectable() element's OnSelectAll or OnCopy
        }

        if (result == EditResult.TextChanged)
        {
            FieldChanged(ui, tree);
        }

        return result != EditResult.None;
    }

    // Element key handlers, innermost first: each OnKey (passed on when Handled is false), then OnStep.
    private bool ElementKey(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        int cursor = -1;
        bool taken = false;
        while (!taken && tree.NextKeyHandler(
            platformEvent.Key,
            platformEvent.Modifiers,
            platformEvent.Repeat,
            ref cursor,
            out bool deliver,
            out TMsg message,
            out KeyState? key))
        {
            if (deliver)
            {
                Dispatch(ui, message);
            }

            taken = key == null || key.Handled;
        }

        if (!platformEvent.Repeat && tree.KeyUpElement is >= 0 and int element)
        {
            _heldKeys.TellElement(platformEvent.Key, element, tree.Identity(element));
        }

        return taken;
    }

    private bool _textInputActive;
    private RectF _textInputArea;
    private float _textInputCaretX;

    /// <summary>
    /// Text input (and the IME) runs while a field has focus, with the candidate window kept at its caret.
    /// </summary>
    private void SyncTextInput(UiContext ui)
    {
        ITextInputHost? host = ui.TextInput;
        if (host == null)
        {
            return;
        }

        bool want = Tree.WantsTextInput;
        if (want != _textInputActive)
        {
            _textInputActive = want;
            if (want)
            {
                host.StartTextInput();
            }
            else
            {
                host.StopTextInput();
            }

            _textInputArea = default;
        }

        if (want && Tree.TryGetTextInputArea(ui.Snapshot, out RectF area, out float caretX)
            && (area != _textInputArea || caretX != _textInputCaretX))
        {
            _textInputArea = area;
            _textInputCaretX = caretX;
            host.SetTextInputArea(area, caretX);
        }
    }

    private char[] _primary = [];

    // A selection finished by this event is offered as the primary selection, the text a middle click pastes.
    private void OfferPrimarySelection(ElementTree<TMsg> tree, UiContext ui)
    {
        if (ui.TextInput == null)
        {
            return;
        }

        int length = tree.TakePrimarySelection(ref _primary);
        if (length > 0)
        {
            ui.TextInput.SetPrimarySelection(_primary.AsSpan(0, length));
        }
    }
}
