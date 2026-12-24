using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

// The window's content view, CushtyUI's own NSView: backed by the CAMetalLayer the renderer draws into, flipped so its
// y goes down as CushtyUI's does, and the first responder for the mouse, the trackpad and the keyboard.
internal sealed unsafe partial class CocoaWindow
{
    private static nint s_viewClass;
    private static readonly Dictionary<nint, CocoaWindow> ByView = [];

    private nint _view, _trackingArea;
    private nint _lastPress; // the last mouse-down, retained: what AppKit moves the window or starts a drag from
    private bool _leftHeld;
    private PointerButton _leftAs = PointerButton.Left; // a Control-click is a right click, down and up

    /// <summary>The CAMetalLayer the renderer draws into.</summary>
    internal nint Layer => _layer;

    /// <summary>The layers its web pages are drawn between, once the first is shown.</summary>
    internal CocoaLayers? Layers { get; set; }

    private void MakeView()
    {
        NSRect bounds = Objc.SendRect(Objc.Send(_window, Objc.Sel("contentView")), Sels.Bounds);
        _view = Objc.Send(Objc.Send(ViewClass(), Sels.Alloc), Objc.Sel("initWithFrame:"), bounds);
        ByView[_view] = this;
        Objc.Call(_view, Objc.Sel("setWantsLayer:"), 1);
        _layer = Objc.Send(_view, Objc.Sel("layer"));
        // A frame of the size before stays where it is while the window grows, rather than stretched to it.
        nint topLeft = Objc.Constant(Objc.QuartzCore, "kCAGravityTopLeft");
        if (topLeft != 0)
        {
            Objc.Call(_layer, Objc.Sel("setContentsGravity:"), topLeft);
        }

        const nint RedrawNever = 0; // NSViewLayerContentsRedrawNever: the renderer draws, AppKit never does
        Objc.Call(_view, Objc.Sel("setLayerContentsRedrawPolicy:"), RedrawNever);
        Objc.Call(_layer, Objc.Sel("setContentsScale:"), Objc.SendDouble(_window, Sels.BackingScaleFactor));
        Objc.Call(_window, Objc.Sel("setContentView:"), _view);
        Objc.Call(_window, Objc.Sel("makeFirstResponder:"), _view);
        RegisterDrops();
    }

    private void DisposeView()
    {
        ByView.Remove(_view);
        Objc.Release(ref _lastPress);
        Objc.Release(ref _trackingArea);
        Objc.Release(ref _view);
    }

    private static CocoaWindow? ViewOf(nint self) => ByView.GetValueOrDefault(self);

    private static nint ViewClass()
    {
        if (s_viewClass != 0)
        {
            return s_viewClass;
        }

        nint type = Objc.NewClass("NSView", "CushtyView");
        Objc.AddMethod(type, "makeBackingLayer", (delegate* unmanaged<nint, nint, nint>)&MakeBackingLayer, "@@:");
        Objc.AddMethod(type, "isFlipped", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.AddMethod(type, "isOpaque", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.AddMethod(type, "acceptsFirstResponder", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.AddMethod(type, "wantsUpdateLayer", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.AddMethod(type, "updateLayer", (delegate* unmanaged<nint, nint, void>)&Nothing, "v@:");
        Objc.AddMethod(type, "updateTrackingAreas", (delegate* unmanaged<nint, nint, void>)&UpdateTracking, "v@:");
        Objc.AddMethod(
            type, "viewDidChangeBackingProperties", (delegate* unmanaged<nint, nint, void>)&BackingChanged, "v@:");
        AddEvent(type, "mouseDown:", &MouseDown);
        AddEvent(type, "mouseUp:", &MouseUp);
        AddEvent(type, "rightMouseDown:", &MouseDown);
        AddEvent(type, "rightMouseUp:", &MouseUp);
        AddEvent(type, "otherMouseDown:", &MouseDown);
        AddEvent(type, "otherMouseUp:", &MouseUp);
        AddEvent(type, "mouseMoved:", &MouseMoved);
        AddEvent(type, "mouseDragged:", &MouseMoved);
        AddEvent(type, "rightMouseDragged:", &MouseMoved);
        AddEvent(type, "otherMouseDragged:", &MouseMoved);
        AddEvent(type, "mouseEntered:", &MouseEntered);
        AddEvent(type, "mouseExited:", &MouseExited);
        AddEvent(type, "cursorUpdate:", &CursorUpdate);
        AddEvent(type, "scrollWheel:", &ScrollWheel);
        AddEvent(type, "magnifyWithEvent:", &Magnify);
        AddEvent(type, "keyDown:", &KeyDown);
        AddEvent(type, "keyUp:", &KeyUp);
        AddEvent(type, "flagsChanged:", &FlagsChanged);
        AddEditActions(type);
        AddTextInputClient(type);
        AddDragging(type);
        AddAccessibility(type);
        Objc.Register(type);
        return s_viewClass = type;
    }

    private static void AddEvent(nint type, string selector, delegate* unmanaged<nint, nint, nint, void> method) =>
        Objc.AddMethod(type, selector, method, "v@:@");

    [UnmanagedCallersOnly]
    private static void Nothing(nint self, nint selector)
    {
    }

    [UnmanagedCallersOnly]
    private static nint MakeBackingLayer(nint self, nint selector)
    {
        nint layer = Objc.Send(Objc.Class("CAMetalLayer"), Objc.Sel("layer"));
        return Objc.Retain(layer);
    }

    [UnmanagedCallersOnly]
    private static void BackingChanged(nint self, nint selector) => ViewOf(self)?.OnBackingChanged();

    // The pointer is followed over the whole view, entering, leaving and moving, while the app is active or not.
    [UnmanagedCallersOnly]
    private static void UpdateTracking(nint self, nint selector)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        if (window._trackingArea != 0)
        {
            Objc.Call(self, Objc.Sel("removeTrackingArea:"), window._trackingArea);
            Objc.Release(ref window._trackingArea);
        }

        const nint EnteredAndExited = 0x01, Moved = 0x02, CursorUpdates = 0x04, ActiveAlways = 0x80;
        const nint InVisibleRect = 0x200, DuringDrag = 0x400;
        nint options = EnteredAndExited | Moved | CursorUpdates | ActiveAlways | InVisibleRect | DuringDrag;
        nint area = Objc.Send(Objc.Class("NSTrackingArea"), Sels.Alloc);
        area = Objc.Send(
            area, Objc.Sel("initWithRect:options:owner:userInfo:"), default(NSRect), options, self, 0);
        Objc.Call(self, Objc.Sel("addTrackingArea:"), area);
        window._trackingArea = area;
    }

    // ---- The mouse and the trackpad -------------------------------------------------------------------------------

    // Where an event is in the view, in points from its top-left: CushtyUI's logical pixels.
    private (float X, float Y) InView(nint cocoaEvent)
    {
        NSPoint inWindow = Objc.SendPoint(cocoaEvent, Sels.LocationInWindow);
        NSPoint inView = Objc.SendPoint(_view, Sels.ConvertPointFromView, inWindow, 0);
        return ((float)inView.X, (float)inView.Y);
    }

    private PlatformEvent PointerEvent(PlatformEventKind kind, nint cocoaEvent)
    {
        (float x, float y) = InView(cocoaEvent);
        return new PlatformEvent
        {
            Kind = kind,
            X = x,
            Y = y,
            Modifiers = CocoaKeys.Modifiers((ulong)Objc.Send(cocoaEvent, Sels.ModifierFlags)),
        };
    }

    private static PointerButton ButtonOf(nint cocoaEvent) => Objc.Send(cocoaEvent, Sels.ButtonNumber) switch
    {
        0 => PointerButton.Left,
        1 => PointerButton.Right,
        2 => PointerButton.Middle,
        3 => PointerButton.Back,
        4 => PointerButton.Forward,
        _ => PointerButton.None,
    };

    [UnmanagedCallersOnly]
    private static void MouseDown(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        PlatformEvent down = window.PointerEvent(PlatformEventKind.PointerDown, cocoaEvent);
        down.Button = ButtonOf(cocoaEvent);
        if (down.Button == PointerButton.Left)
        {
            // A Control-click is the Mac's right click, for a one-button mouse or trackpad.
            bool controlClick = (down.Modifiers & KeyModifiers.Meta) != 0;
            window._leftAs = controlClick ? PointerButton.Right : PointerButton.Left;
            down.Button = window._leftAs;
            window._leftHeld = true;
        }

        if (down.Button == PointerButton.None)
        {
            return;
        }

        down.Clicks = (byte)Math.Clamp(Objc.Send(cocoaEvent, Sels.ClickCount), 1, 255);
        Objc.Release(ref window._lastPress);
        window._lastPress = Objc.Retain(cocoaEvent);
        window.Enqueue(down);
    }

    [UnmanagedCallersOnly]
    private static void MouseUp(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        PlatformEvent up = window.PointerEvent(PlatformEventKind.PointerUp, cocoaEvent);
        up.Button = ButtonOf(cocoaEvent);
        if (up.Button == PointerButton.Left)
        {
            up.Button = window._leftAs;
            window._leftHeld = false;
        }

        if (up.Button != PointerButton.None)
        {
            window.Enqueue(up);
        }
    }

    [UnmanagedCallersOnly]
    private static void MouseMoved(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is { } window)
        {
            window.Enqueue(window.PointerEvent(PlatformEventKind.PointerMove, cocoaEvent));
        }
    }

    [UnmanagedCallersOnly]
    private static void MouseEntered(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is { } window)
        {
            CocoaApp.ApplyCursor();
            window.Enqueue(window.PointerEvent(PlatformEventKind.PointerMove, cocoaEvent));
        }
    }

    [UnmanagedCallersOnly]
    private static void MouseExited(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is { } window)
        {
            window.Enqueue(PlatformEventKind.PointerLeave);
        }
    }

    [UnmanagedCallersOnly]
    private static void CursorUpdate(nint self, nint selector, nint cocoaEvent) => CocoaApp.ApplyCursor();

    // A trackpad's precise deltas are points, as they are; a wheel's are lines, a notch each.
    [UnmanagedCallersOnly]
    private static void ScrollWheel(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        double across = Objc.SendDouble(cocoaEvent, Sels.ScrollingDeltaX);
        double down = Objc.SendDouble(cocoaEvent, Sels.ScrollingDeltaY);
        if (across == 0 && down == 0)
        {
            return;
        }

        float perUnit = Objc.SendBool(cocoaEvent, Sels.HasPreciseScrollingDeltas)
            ? 1
            : WheelStep.NotchPixels(WheelStep.DefaultLines, 0);
        PlatformEvent wheel = window.PointerEvent(PlatformEventKind.Wheel, cocoaEvent);
        // AppKit's deltas are how far the content moves, down and right positive; CushtyUI's how far it scrolls.
        wheel.DeltaX = (float)(-across * perUnit);
        wheel.DeltaY = (float)(-down * perUnit);
        window.Enqueue(wheel);
    }

    // A pinch on the trackpad comes as the wheel with Ctrl held, as a pinch on a PC's touchpad does and as an app
    // zooms on: spread apart zooms in (the wheel turned up), each event's change in scale a fraction of a notch.
    [UnmanagedCallersOnly]
    private static void Magnify(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        double magnification = Objc.SendDouble(cocoaEvent, Objc.Sel("magnification"));
        if (magnification == 0)
        {
            return;
        }

        PlatformEvent wheel = window.PointerEvent(PlatformEventKind.Wheel, cocoaEvent);
        wheel.Modifiers |= KeyModifiers.Ctrl;
        wheel.DeltaY = (float)(-magnification * WheelStep.NotchPixels(WheelStep.DefaultLines, 0));
        window.Enqueue(wheel);
    }

    // ---- The keyboard ----------------------------------------------------------------------------------------------

    private bool _textInput, _inKeyDown, _composedInKey;
    private string _marked = "";
    private RectF _textArea;
    private float _caretX;
    private readonly List<PlatformEvent> _typed = [];

    private PlatformEvent KeyEvent(PlatformEventKind kind, nint cocoaEvent)
    {
        ushort code = (ushort)Objc.Send(cocoaEvent, Sels.KeyCode);
        char unmodified = '\0';
        if (CocoaKeys.Named(code) == 0)
        {
            nint characters = Objc.Send(cocoaEvent, Sels.CharactersByApplyingModifiers, 0);
            if (characters != 0 && Objc.Send(characters, Sels.Length) > 0)
            {
                unmodified = (char)Objc.Send(characters, Objc.Sel("characterAtIndex:"), 0);
            }
        }

        return new PlatformEvent
        {
            Kind = kind,
            Key = CocoaKeys.Key(code, unmodified),
            Modifiers = CocoaKeys.Modifiers((ulong)Objc.Send(cocoaEvent, Sels.ModifierFlags)),
            Repeat = kind == PlatformEventKind.KeyDown && Objc.SendBool(cocoaEvent, Sels.IsARepeat),
        };
    }

    [UnmanagedCallersOnly]
    private static void KeyDown(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        PlatformEvent key = window.KeyEvent(PlatformEventKind.KeyDown, cocoaEvent);
        bool command = (key.Modifiers & KeyModifiers.Ctrl) != 0;
        bool composing = window._marked.Length > 0;
        if (window._textInput && !command)
        {
            // The input method first: it may compose (marked text), commit text, or leave the key to the app.
            window._inKeyDown = true;
            window._composedInKey = false;
            window._typed.Clear();
            nint pool = Objc.PoolPush();
            nint events = Objc.Send(Objc.Class("NSArray"), Sels.ArrayWithObject, cocoaEvent);
            Objc.Call(self, Sels.InterpretKeyEvents, events);
            Objc.PoolPop(pool);
            window._inKeyDown = false;
            if (!composing && !window._composedInKey && key.Key != 0)
            {
                window.Enqueue(key);
            }

            foreach (PlatformEvent typed in window._typed)
            {
                window.Enqueue(typed);
            }

            window._typed.Clear();
            return;
        }

        if (key.Key != 0)
        {
            window.Enqueue(key);
        }
    }

    [UnmanagedCallersOnly]
    private static void KeyUp(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is { } window)
        {
            PlatformEvent key = window.KeyEvent(PlatformEventKind.KeyUp, cocoaEvent);
            if (key.Key != 0)
            {
                window.Enqueue(key);
            }
        }
    }

    // A modifier key alone: down where its own flag is now set, up where it's clear.
    [UnmanagedCallersOnly]
    private static void FlagsChanged(nint self, nint selector, nint cocoaEvent)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        ushort code = (ushort)Objc.Send(cocoaEvent, Sels.KeyCode);
        int key = CocoaKeys.Named(code);
        if (!Keys.IsModifier(key))
        {
            return;
        }

        ulong flags = (ulong)Objc.Send(cocoaEvent, Sels.ModifierFlags);
        bool down = CocoaKeys.ModifierDown(code, flags);
        window.Enqueue(new PlatformEvent
        {
            Kind = down ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp,
            Key = key,
            Modifiers = CocoaKeys.Modifiers(flags),
        });
    }

    // The Edit menu's items (and the system's text services) send these to the view: each comes to the app as the
    // shortcut it is, ⌘ and its letter.
    private static void AddEditActions(nint type)
    {
        Objc.AddMethod(type, "copy:", (delegate* unmanaged<nint, nint, nint, void>)&Copy, "v@:@");
        Objc.AddMethod(type, "cut:", (delegate* unmanaged<nint, nint, nint, void>)&Cut, "v@:@");
        Objc.AddMethod(type, "paste:", (delegate* unmanaged<nint, nint, nint, void>)&Paste, "v@:@");
        Objc.AddMethod(type, "selectAll:", (delegate* unmanaged<nint, nint, nint, void>)&SelectAll, "v@:@");
        Objc.AddMethod(type, "undo:", (delegate* unmanaged<nint, nint, nint, void>)&Undo, "v@:@");
        Objc.AddMethod(type, "redo:", (delegate* unmanaged<nint, nint, nint, void>)&Redo, "v@:@");
    }

    private static void Shortcut(nint self, int key, KeyModifiers modifiers)
    {
        if (ViewOf(self) is { } window)
        {
            window.Enqueue(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers });
            window.Enqueue(new PlatformEvent { Kind = PlatformEventKind.KeyUp, Key = key, Modifiers = modifiers });
        }
    }

    [UnmanagedCallersOnly]
    private static void Copy(nint self, nint selector, nint sender) => Shortcut(self, Keys.C, KeyModifiers.Ctrl);

    [UnmanagedCallersOnly]
    private static void Cut(nint self, nint selector, nint sender) => Shortcut(self, Keys.X, KeyModifiers.Ctrl);

    [UnmanagedCallersOnly]
    private static void Paste(nint self, nint selector, nint sender) => Shortcut(self, Keys.V, KeyModifiers.Ctrl);

    [UnmanagedCallersOnly]
    private static void SelectAll(nint self, nint selector, nint sender) =>
        Shortcut(self, Keys.A, KeyModifiers.Ctrl);

    [UnmanagedCallersOnly]
    private static void Undo(nint self, nint selector, nint sender) => Shortcut(self, Keys.Z, KeyModifiers.Ctrl);

    [UnmanagedCallersOnly]
    private static void Redo(nint self, nint selector, nint sender) =>
        Shortcut(self, Keys.Z, KeyModifiers.Ctrl | KeyModifiers.Shift);

    // ---- Text input: NSTextInputClient ------------------------------------------------------------------------------

    public void StartTextInput() => _textInput = true;

    public void StopTextInput()
    {
        _textInput = false;
        if (_marked.Length > 0)
        {
            _marked = "";
            nint context = Objc.Send(_view, Objc.Sel("inputContext"));
            if (context != 0)
            {
                Objc.Call(context, Objc.Sel("discardMarkedText"));
            }

            Typed(PlatformEventKind.TextEditing, "", -1);
        }
    }

    public void SetTextInputArea(RectF area, float caretX)
    {
        _textArea = area;
        _caretX = caretX;
    }

    // Text the input method gave: kept until the key's own event is queued, if it came from a key.
    private void Typed(PlatformEventKind kind, string text, int cursor)
    {
        int at = 0;
        do
        {
            var typed = new PlatformEvent { Kind = kind, EditCursor = cursor };
            int taken = typed.SetText(text.AsSpan(at));
            at += Math.Max(taken, 1);
            typed.WindowId = Id;
            typed.Timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_inKeyDown)
            {
                _typed.Add(typed);
            }
            else
            {
                CocoaApp.Pending.Enqueue(typed);
            }
        }
        while (at < text.Length);
    }

    private static void AddTextInputClient(nint type)
    {
        Objc.AddProtocol(type, "NSTextInputClient");
        Objc.AddMethod(
            type, "insertText:replacementRange:", (delegate* unmanaged<nint, nint, nint, NSRange, void>)&InsertText,
            "v@:@{_NSRange=QQ}");
        Objc.AddMethod(
            type, "setMarkedText:selectedRange:replacementRange:",
            (delegate* unmanaged<nint, nint, nint, NSRange, NSRange, void>)&SetMarkedText,
            "v@:@{_NSRange=QQ}{_NSRange=QQ}");
        Objc.AddMethod(type, "unmarkText", (delegate* unmanaged<nint, nint, void>)&UnmarkText, "v@:");
        Objc.AddMethod(type, "hasMarkedText", (delegate* unmanaged<nint, nint, byte>)&HasMarkedText, "c@:");
        Objc.AddMethod(type, "markedRange", (delegate* unmanaged<nint, nint, NSRange>)&MarkedRange, "{_NSRange=QQ}@:");
        Objc.AddMethod(
            type, "selectedRange", (delegate* unmanaged<nint, nint, NSRange>)&SelectedRange, "{_NSRange=QQ}@:");
        Objc.AddMethod(
            type, "validAttributesForMarkedText", (delegate* unmanaged<nint, nint, nint>)&NoAttributes, "@@:");
        Objc.AddMethod(
            type, "attributedSubstringForProposedRange:actualRange:",
            (delegate* unmanaged<nint, nint, NSRange, nint, nint>)&NoSubstring, "@@:{_NSRange=QQ}^{_NSRange=QQ}");
        Objc.AddMethod(
            type, "firstRectForCharacterRange:actualRange:",
            (delegate* unmanaged<nint, nint, NSRange, nint, NSRect>)&FirstRect,
            "{CGRect={CGPoint=dd}{CGSize=dd}}@:{_NSRange=QQ}^{_NSRange=QQ}");
        Objc.AddMethod(
            type, "characterIndexForPoint:", (delegate* unmanaged<nint, nint, NSPoint, nuint>)&CharacterAt,
            "Q@:{CGPoint=dd}");
        Objc.AddMethod(
            type, "doCommandBySelector:", (delegate* unmanaged<nint, nint, nint, void>)&DoCommand, "v@::");
    }

    [UnmanagedCallersOnly]
    private static void InsertText(nint self, nint selector, nint text, NSRange replacement)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        string typed = Objc.Text(text);
        if (window._marked.Length > 0)
        {
            window._marked = "";
            window._composedInKey = true;
            window.Typed(PlatformEventKind.TextEditing, "", -1);
        }

        if (typed.Length > 0 && window._textInput)
        {
            window.Typed(PlatformEventKind.TextInput, typed, -1);
        }
    }

    [UnmanagedCallersOnly]
    private static void SetMarkedText(nint self, nint selector, nint text, NSRange selected, NSRange replacement)
    {
        if (ViewOf(self) is not { } window)
        {
            return;
        }

        window._marked = Objc.Text(text);
        window._composedInKey = true;
        int cursor = selected.Location == NSRange.NotFound ? -1 : (int)selected.Location;
        window.Typed(PlatformEventKind.TextEditing, window._marked, cursor);
    }

    [UnmanagedCallersOnly]
    private static void UnmarkText(nint self, nint selector)
    {
        if (ViewOf(self) is { } window && window._marked.Length > 0)
        {
            string committed = window._marked;
            window._marked = "";
            window.Typed(PlatformEventKind.TextEditing, "", -1);
            window.Typed(PlatformEventKind.TextInput, committed, -1);
        }
    }

    [UnmanagedCallersOnly]
    private static byte HasMarkedText(nint self, nint selector) =>
        ViewOf(self) is { _marked.Length: > 0 } ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static NSRange MarkedRange(nint self, nint selector) => ViewOf(self) is { _marked.Length: > 0 } window
        ? new NSRange(0, (nuint)window._marked.Length)
        : new NSRange(NSRange.NotFound, 0);

    [UnmanagedCallersOnly]
    private static NSRange SelectedRange(nint self, nint selector) => ViewOf(self) is { _marked.Length: > 0 } window
        ? new NSRange((nuint)window._marked.Length, 0)
        : new NSRange(0, 0);

    [UnmanagedCallersOnly]
    private static nint NoAttributes(nint self, nint selector) => Objc.Send(Objc.Class("NSArray"), Objc.Sel("array"));

    [UnmanagedCallersOnly]
    private static nint NoSubstring(nint self, nint selector, NSRange range, nint actual) => 0;

    [UnmanagedCallersOnly]
    private static nuint CharacterAt(nint self, nint selector, NSPoint point) => NSRange.NotFound;

    [UnmanagedCallersOnly]
    private static void DoCommand(nint self, nint selector, nint command)
    {
        // The keys' own events do what the command would (moving, deleting): the app has them already.
    }

    // Where the input method puts its candidates: under the caret in the focused field, on the screen.
    [UnmanagedCallersOnly]
    private static NSRect FirstRect(nint self, nint selector, NSRange range, nint actual)
    {
        if (ViewOf(self) is not { } window)
        {
            return default;
        }

        RectF area = window._textArea;
        var inView = new NSRect(area.X + window._caretX, area.Y, 1, area.Height);
        NSRect inWindow = Objc.SendRect(self, Objc.Sel("convertRect:toView:"), inView, 0);
        return Objc.SendRect(window._window, Objc.Sel("convertRectToScreen:"), inWindow);
    }
}
