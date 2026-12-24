using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

/// <summary>The system's views in the window (a web page): made by the first, with all it does for them.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed unsafe partial class Win32Window
{
    /// <summary>
    /// A key pressed in a view of the system's in this window (a web page) that the app binds: it goes to the app as if
    /// pressed here.
    /// </summary>
    internal void TakeKey(nint virtualKey, nint lParam) => OnKey(MessageKeyDown, virtualKey, lParam);

    // The window the pointer is over a view of the system's in, drawn into its layers: the view sets the cursor there.
    private static nint s_pointerInView;

    /// <summary>
    /// A view of the system's in a child window of this one: the keyboard goes to it and comes back with the window's
    /// activation, and it hears the window move.
    /// </summary>
    internal void AddChild(IChildView view) => ChildViews.Of(this).Children.Add(view);

    /// <summary>The view in a child window is gone.</summary>
    internal void RemoveChild(IChildView view) => ChildViews.Of(this).Children.Remove(view);

    /// <summary>A view drawn into the window's layers from now on, given the input that falls on it.</summary>
    internal void AddComposed(IComposedView view)
    {
        ChildViews.Of(this).Composed.Add(view);
        ChildViews.TakeDrops(this);
    }

    /// <summary>The view is gone: input that would have gone to it goes to the window.</summary>
    internal void RemoveComposed(IComposedView view) => ChildViews.Of(this).Forget(view);

    /// <summary>What covers a view drawn in the window changed: the pointer may be over something else now.</summary>
    internal void CoversChanged() => ChildViews.Of(this).PointerStill();

    /// <summary>
    /// What a window does for the views of the system's in it (a web page), made by its first: the keyboard while one
    /// has it, the window moving, and the pointer, the cursor and drags over those drawn into the window's own layers,
    /// which have no window to take them. It takes them from the window's procedure and drop target, put in front of
    /// the window's own, so a window that never shows one runs none of it.
    /// </summary>

    private sealed class ChildViews(Win32Window window)
    {
        private static readonly Dictionary<nint, ChildViews> OfWindow = [];
        private nint _procedure; // the window's own, which what the views don't take goes on to
        public readonly List<IChildView> Children = [];

        // The window's, made by its first view: its procedure hands each message to them first.
        public static ChildViews Of(Win32Window window)
        {
            if (OfWindow.TryGetValue(window._hwnd, out ChildViews? views))
            {
                return views;
            }

            const int Procedure = -4; // GWLP_WNDPROC
            views = new ChildViews(window);
            OfWindow[window._hwnd] = views;
            nint own = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&ViewsFirst;
            views._procedure = Win32.SetWindowLongPtrW(window._hwnd, Procedure, own);
            return views;
        }

        [UnmanagedCallersOnly]
        private static nint ViewsFirst(nint hwnd, uint message, nint wParam, nint lParam)
        {
            const uint Destroyed = 0x0082; // WM_NCDESTROY, the window's last
            ChildViews views = OfWindow[hwnd];
            if (views.Handle(message, wParam, lParam, out nint taken))
            {
                return taken;
            }

            if (message == Destroyed)
            {
                OfWindow.Remove(hwnd);
                if (s_pointerInView == hwnd)
                {
                    s_pointerInView = 0;
                }
            }

            return CallWindowProcW(views._procedure, hwnd, message, wParam, lParam);
        }

        private const int MouseLeaveKind = 0x02A3; // COREWEBVIEW2_MOUSE_EVENT_KIND_LEAVE, WM_MOUSELEAVE's number
        private const int AnyButton = 0x1 | 0x2 | 0x10 | 0x20 | 0x40; // MK_LBUTTON, RBUTTON, MBUTTON, XBUTTON1, 2
        private const uint TouchDown = 2, TouchUp = 4; // TOUCHEVENTF_

        private const uint MessageActivate = 0x0006;

        private nint _keyboard; // the view's window with the keyboard, or 0
        private IComposedView? _hover; // the view the pointer is over
        private IComposedView? _held;    // the view a press began in, which has the pointer till the last button's up
        private IComposedView? _touched; // the view a touch began in, till the last finger's up
        private int _fingers;
        private IComposedView? _dragOver; // the view a drag is over
        private nint _dragData;           // the drag's data, held while it lasts, for the view or window it moves to
        // The last press in a view, so a second soon after near it is a double click, as the engine counts them.
        private int _lastKind, _lastX, _lastY;
        private long _lastPressAt;

        public readonly List<IComposedView> Composed = [];

        // The view the pointer is over: the window leaves the cursor to it.
        private IComposedView? Hover
        {
            get => _hover;
            set
            {
                _hover = value;
                if (value != null)
                {
                    s_pointerInView = window._hwnd;
                }
                else if (s_pointerInView == window._hwnd)
                {
                    s_pointerInView = 0;
                }
            }
        }


        public void Forget(IComposedView view)
        {
            Composed.Remove(view);
            if (ReferenceEquals(Hover, view))
            {
                Hover = null;
            }

            if (ReferenceEquals(_held, view))
            {
                _held = null;
                Win32.ReleaseCapture();
            }

            if (ReferenceEquals(_touched, view))
            {
                _touched = null;
            }

            if (ReferenceEquals(_dragOver, view))
            {
                _dragOver = null;
            }
        }

        // A message to the window, seen first: true if it went to a view (the focus moving into one, a pointer over
        // one, the cursor shown over one), with what the procedure returns.
        private bool Handle(uint message, nint wParam, nint lParam, out nint result)
        {
            result = 0;
            switch (message)
            {
                case MessageSetFocus:
                    _keyboard = 0; // the window has it itself
                    return false;
                case MessageMove:
                    Moved();
                    return false;
                case MessageKillFocus:
                    return KeyboardWentTo(wParam);
                case MessageActivate when _keyboard != 0:
                    result = Activate(wParam);
                    return true;
                case MessageSetCursor when (lParam & 0xFFFF) == HitClient:
                    result = 1;
                    return ShowCursor();
                default:
                    return TakeInput(message, wParam, lParam);
            }
        }

        // The window moved on the screen: each view hears it, so what it shows outside the window (a select's list,
        // the IME's window) comes up at the right place.
        private void Moved()
        {
            foreach (IChildView view in Children)
            {
                view.WindowMoved();
            }

            foreach (IComposedView view in Composed)
            {
                view.WindowMoved();
            }
        }

        // The keyboard went to a view's window in this one (a web page): the window is still active.
        private bool KeyboardWentTo(nint to)
        {
            if (to == 0 || Win32.IsChild(window._hwnd, to) == 0)
            {
                return false;
            }

            _keyboard = to;
            return true;
        }

        // The view's window has the focus messages: the app hears of the window's activation here, and the keyboard
        // goes back to the view as the window's activated, where Windows would give it to the window.
        private nint Activate(nint wParam)
        {
            const int Inactive = 0; // WA_INACTIVE
            if ((wParam & 0xFFFF) == Inactive)
            {
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.Deactivated, WindowId = window.Id });
                return 0;
            }

            if (Win32.IsChild(window._hwnd, _keyboard) == 0 || window._minimized)
            {
                _keyboard = 0;
                return Win32.DefWindowProcW(window._hwnd, MessageActivate, wParam, 0);
            }

            Win32.SetFocus(_keyboard);
            Enqueue(new PlatformEvent { Kind = PlatformEventKind.Activated, WindowId = window.Id });
            return 0;
        }

        // A press on the window's own content takes the keyboard back from a view.
        private void PressedOutside()
        {
            if (_keyboard != 0 && Win32.GetFocus() != window._hwnd)
            {
                Win32.SetFocus(window._hwnd);
            }
        }

        // What's over a view changed under a pointer that hasn't moved (a menu opened over the page): the pointer goes
        // to what's at it now, with its cursor, rather than at its next move.
        public void PointerStill()
        {
            var at = default(NativePoint);
            if (_held != null || window._buttonsDown != 0 || Win32.GetCursorPos(&at) == 0
                || Win32.WindowFromPoint(at) != window._hwnd)
            {
                return;
            }

            Win32.ScreenToClient(window._hwnd, &at);
            IComposedView? view = ViewAt(at.X, at.Y);
            if (ReferenceEquals(view, Hover))
            {
                return;
            }

            nint where = ((at.Y & 0xFFFF) << 16) | (at.X & 0xFFFF);
            _ = Win32.PostMessageW(window._hwnd, MessageMouseMove, 0, where);
            nint cursor = view?.Cursor ?? 0;
            Win32.SetCursor(cursor != 0 ? cursor : CursorHandle(s_cursor));
        }

        private IComposedView? ViewAt(int x, int y)
        {
            // The last placed is drawn over those before it.
            for (int i = Composed.Count - 1; i >= 0; i--)
            {
                if (Composed[i].Shows(x, y))
                {
                    return Composed[i];
                }
            }

            return null;
        }

        // A pointer or touch message: true if it went to a view drawn in the window.
        private bool TakeInput(uint message, nint wParam, nint lParam)
        {
            bool down = message is MessageLeftDown or MessageRightDown or MessageMiddleDown or MessageExtraDown;
            if (Composed.Count == 0)
            {
                if (down)
                {
                    PressedOutside(); // a child window's view gives the keyboard back
                }

                return false;
            }

            if (message == MessageTouch)
            {
                return TakeTouch(wParam, lParam);
            }

            if (message == MessageMouseLeave)
            {
                LeaveView();
                return false; // the window hears it too
            }

            bool wheel = message is MessageWheel or MessageHorizontalWheel;
            bool mouse = message is >= MessageMouseMove and <= 0x020D || wheel;
            if (!mouse || IsFromTouch())
            {
                return false;
            }

            var at = new NativePoint { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
            if (wheel)
            {
                Win32.ScreenToClient(window._hwnd, &at); // the wheel's messages are in screen coordinates
            }

            // A press that began on the window's own content keeps the pointer there till it's let go.
            IComposedView? view = _held ?? (window._buttonsDown == 0 ? ViewAt(at.X, at.Y) : null);
            if (view == null)
            {
                LeaveView();
                if (down)
                {
                    PressedOutside();
                }

                return false;
            }

            if (!ReferenceEquals(view, Hover))
            {
                LeaveView();
                Hover = view;
                // The window's content no longer has the pointer: what was under it stops being hovered.
                Enqueue(new PlatformEvent { Kind = PlatformEventKind.PointerLeave, WindowId = window.Id });
            }

            TrackLeaving();
            int kind = (int)message;
            int keys = (int)(wParam & 0xFFFF);
            int data = wheel || message is 0x020B or 0x020C or 0x020D ? (short)((wParam >> 16) & 0xFFFF) : 0;
            if (down)
            {
                kind = CountClick(kind, at.X, at.Y);
                if (_held == null)
                {
                    _held = view;
                    Win32.SetCapture(window._hwnd);
                }

                view.Pressed();
            }

            view.SendMouse(kind, keys, data, at.X, at.Y);
            bool up = message is MessageLeftUp or MessageRightUp or MessageMiddleUp or MessageExtraUp;
            if (up && (keys & AnyButton) == 0 && _held != null)
            {
                _held = null;
                Win32.ReleaseCapture();
            }

            return true;
        }

        // A press of the same button soon after the last near it: the double click's own kind, as a window of the
        // system's with double clicks on would be sent.
        private int CountClick(int kind, int x, int y)
        {
            long now = Environment.TickCount64;
            int nearX = Win32.GetSystemMetrics(MetricDoubleClickWidth) / 2;
            int nearY = Win32.GetSystemMetrics(MetricDoubleClickHeight) / 2;
            bool again = kind == _lastKind && now - _lastPressAt <= Win32.GetDoubleClickTime()
                && Math.Abs(x - _lastX) <= nearX && Math.Abs(y - _lastY) <= nearY;
            (_lastKind, _lastX, _lastY, _lastPressAt) = again ? (0, x, y, 0L) : (kind, x, y, now);
            return again ? kind + 2 : kind; // WM_LBUTTONDBLCLK is WM_LBUTTONDOWN + 2, and so on
        }

        private void TrackLeaving()
        {
            if (window._tracking)
            {
                return;
            }

            const uint Leave = 2; // TME_LEAVE
            var track = new TrackMouse { Size = (uint)sizeof(TrackMouse), Flags = Leave, Window = window._hwnd };
            window._tracking = Win32.TrackMouseEvent(&track) != 0;
        }

        private void LeaveView()
        {
            if (Hover != null && _held == null)
            {
                Hover.SendMouse(MouseLeaveKind, 0, 0, 0, 0);
                Hover = null;
            }
        }

        // Touches that begin on a view go to it, till the last is lifted; the window takes the rest.
        private bool TakeTouch(nint wParam, nint lParam)
        {
            const uint Move = 1;
            int count = Math.Min((int)(wParam & 0xFFFF), window._touches.Length);
            fixed (TouchInput* inputs = window._touches)
            {
                if (Win32.GetTouchInputInfo(lParam, (uint)count, inputs, sizeof(TouchInput)) == 0)
                {
                    return false;
                }
            }

            if (_touched == null)
            {
                ref TouchInput first = ref window._touches[0];
                var at = new NativePoint { X = first.X / 100, Y = first.Y / 100 };
                Win32.ScreenToClient(window._hwnd, &at);
                if (window._touching || (first.Flags & TouchDown) == 0 || ViewAt(at.X, at.Y) is not { } view)
                {
                    return false;
                }

                _touched = view;
                view.Pressed();
            }

            for (int i = 0; i < count; i++)
            {
                ref TouchInput touch = ref window._touches[i];
                var at = new NativePoint { X = touch.X / 100, Y = touch.Y / 100 };
                Win32.ScreenToClient(window._hwnd, &at);
                const int PointerDown = 0x0246, PointerUpdate = 0x0245, PointerUp = 0x0247; // WM_POINTER*
                int kind = PointerUpdate;
                if ((touch.Flags & TouchDown) != 0)
                {
                    kind = PointerDown;
                    _fingers++;
                }
                else if ((touch.Flags & TouchUp) != 0)
                {
                    kind = PointerUp;
                    _fingers--;
                }
                else if ((touch.Flags & Move) == 0)
                {
                    continue;
                }

                _touched?.SendTouch(kind, touch.Id, at.X, at.Y, touch.Time);
            }

            if (_fingers <= 0)
            {
                _fingers = 0;
                _touched = null;
            }

            Win32.CloseTouchInputHandle(lParam);
            return true;
        }

        // Asked before the move that brings the pointer is heard, so the view is the one where it is now.
        public bool ShowCursor()
        {
            if (Composed.Count == 0)
            {
                return false;
            }

            var at = default(NativePoint);
            _ = Win32.GetCursorPos(&at);
            Win32.ScreenToClient(window._hwnd, &at);
            IComposedView? view = _held ?? ViewAt(at.X, at.Y);
            nint cursor = view?.Cursor ?? 0;
            if (cursor == 0)
            {
                return false;
            }

            Win32.SetCursor(cursor);
            return true;
        }

        // Drags: the window's drop target hears them here first once a view is drawn in it, its own methods swapped
        // for these, which hand what isn't over a view to the window's.
        private static nint* s_viewDrops;

        public static void TakeDrops(Win32Window window)
        {
            if (window._dropTarget == null || window._dropTarget->Methods != s_dropMethods)
            {
                return;
            }

            if (s_viewDrops == null)
            {
                s_viewDrops = (nint*)NativeMemory.Alloc((nuint)(7 * sizeof(nint)));
                for (int i = 0; i < 3; i++)
                {
                    s_viewDrops[i] = s_dropMethods[i]; // QueryInterface, AddRef, Release
                }

                s_viewDrops[3] = (nint)(delegate* unmanaged<DropTarget*, nint, uint, long, uint*, int>)&ViewDragEnter;
                s_viewDrops[4] = (nint)(delegate* unmanaged<DropTarget*, uint, long, uint*, int>)&ViewDragOver;
                s_viewDrops[5] = (nint)(delegate* unmanaged<DropTarget*, int>)&ViewDragLeave;
                s_viewDrops[6] = (nint)(delegate* unmanaged<DropTarget*, nint, uint, long, uint*, int>)&ViewDrop;
            }

            window._dropTarget->Methods = s_viewDrops;
        }

        private static ChildViews? ViewsOf(DropTarget* target) =>
            DropWindow(target) is { } window ? OfWindow.GetValueOrDefault(window._hwnd) : null;

        [UnmanagedCallersOnly]
        private static int ViewDragEnter(DropTarget* target, nint data, uint keys, long point, uint* effect) =>
            ViewsOf(target) is { } views && views.DragEnter(data, keys, point, effect)
                ? 0
                : ((delegate* unmanaged<DropTarget*, nint, uint, long, uint*, int>)s_dropMethods[3])(
                    target, data, keys, point, effect);

        [UnmanagedCallersOnly]
        private static int ViewDragOver(DropTarget* target, uint keys, long point, uint* effect) =>
            ViewsOf(target) is { } views && views.DragOver(target, keys, point, effect)
                ? 0
                : ((delegate* unmanaged<DropTarget*, uint, long, uint*, int>)s_dropMethods[4])(
                    target, keys, point, effect);

        [UnmanagedCallersOnly]
        private static int ViewDragLeave(DropTarget* target) =>
            ViewsOf(target) is { } views && views.DragLeave()
                ? 0
                : ((delegate* unmanaged<DropTarget*, int>)s_dropMethods[5])(target);

        [UnmanagedCallersOnly]
        private static int ViewDrop(DropTarget* target, nint data, uint keys, long point, uint* effect) =>
            ViewsOf(target) is { } views && views.Drop(data, keys, point, effect)
                ? 0
                : ((delegate* unmanaged<DropTarget*, nint, uint, long, uint*, int>)s_dropMethods[6])(
                    target, data, keys, point, effect);

        // A drag came in: true if it's over a view, which said what it would do.
        private bool DragEnter(nint data, uint keys, long point, uint* effect)
        {
            if (Composed.Count == 0)
            {
                return false;
            }

            _dragData = data;
            Native.AddRef(data);
            (int x, int y) = ClientPoint(point);
            _dragOver = ViewAt(x, y);
            if (_dragOver == null)
            {
                return false;
            }

            *effect = _dragOver.Drag(DragStep.Enter, data, keys, x, y);
            return true;
        }

        private bool DragOver(DropTarget* target, uint keys, long point, uint* effect)
        {
            if (_dragData == 0)
            {
                return false;
            }

            (int x, int y) = ClientPoint(point);
            IComposedView? view = ViewAt(x, y);
            if (!ReferenceEquals(view, _dragOver))
            {
                if (_dragOver != null)
                {
                    _dragOver.Drag(DragStep.Leave, 0, keys, x, y);
                }
                else
                {
                    _ = ((delegate* unmanaged<DropTarget*, int>)s_dropMethods[5])(target); // off the window's content
                }

                _dragOver = view;
                if (view == null)
                {
                    // Onto the window's content: it hears the drag come in, as if from the system.
                    _ = ((delegate* unmanaged<DropTarget*, nint, uint, long, uint*, int>)s_dropMethods[3])(
                        target, _dragData, keys, point, effect);
                    return true;
                }

                *effect = view.Drag(DragStep.Enter, _dragData, keys, x, y);
                return true;
            }

            if (view == null)
            {
                return false;
            }

            *effect = view.Drag(DragStep.Over, 0, keys, x, y);
            return true;
        }

        private bool DragLeave()
        {
            IComposedView? view = _dragOver;
            EndDrag();
            if (view == null)
            {
                return false;
            }

            view.Drag(DragStep.Leave, 0, 0, 0, 0);
            return true;
        }

        private bool Drop(nint data, uint keys, long point, uint* effect)
        {
            IComposedView? view = _dragOver;
            EndDrag();
            if (view == null)
            {
                return false;
            }

            (int x, int y) = ClientPoint(point);
            *effect = view.Drag(DragStep.Drop, data, keys, x, y);
            return true;
        }

        private void EndDrag()
        {
            _dragOver = null;
            if (_dragData != 0)
            {
                Native.Release(_dragData);
                _dragData = 0;
            }
        }

        private (int X, int Y) ClientPoint(long point)
        {
            var at = new NativePoint { X = (int)(point & 0xFFFFFFFF), Y = (int)(point >> 32) };
            Win32.ScreenToClient(window._hwnd, &at);
            return (at.X, at.Y);
        }

        // COM's reference counts, on the drag's data.
        private static class Native
        {
            public static void AddRef(nint instance) =>
                ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 1))(instance);

            public static void Release(nint instance) =>
                ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint CallWindowProcW(nint procedure, nint window, uint message, nint wParam, nint lParam);
}
