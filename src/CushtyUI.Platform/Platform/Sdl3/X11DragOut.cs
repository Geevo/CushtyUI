using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// A drag out of the window to another app on X11 (<see cref="IWindowControls.BeginDragOut"/>): an XDND source.
/// <para>SDL has no drag source, so this is one, on a display connection of its own so that SDL's event loop never
/// sees what the drag hears: the pointer, the targets' answers and their requests for the data. It takes the pointer
/// from SDL's window (the press's own grab, given up) and holds it until the release, sending the window under the
/// pointer that says it takes drops (<c>XdndAware</c>) an enter, positions and at the release a drop, and gives the
/// target the files or text it asks for through the <c>XdndSelection</c>. A thread reads the connection while the
/// drag lasts and, at <c>XdndFinished</c>, a release over nothing that takes it or Escape, says how it ended.</para>
/// </summary>
internal static unsafe class X11DragOut
{
    private const string X11Lib = "libX11.so.6";
    private const string LibC = "libc";

    // Event types and masks (X.h).
    private const int KeyPress = 2, ButtonRelease = 5, MotionNotify = 6, SelectionRequest = 30, SelectionNotify = 31;
    private const int ClientMessage = 33;
    private const nint ButtonReleaseMask = 1 << 3, PointerMotionMask = 1 << 6;
    private const uint ShiftMask = 1, Button1Mask = 1 << 8;
    private const int GrabModeAsync = 1, GrabSuccess = 0, PropModeReplace = 0, InputOnly = 2;
    private const nint AtomType = 4; // XA_ATOM
    private const nint StringType = 31; // XA_STRING
    private const nint EscapeKey = 0xff1b; // XK_Escape
    private const int LeftPointerCursor = 68; // XC_left_ptr
    private const int XdndVersion = 5;
    private const int EventSize = 192; // sizeof(XEvent) on 64-bit

    // Where a field of an event is, in bytes, on 64-bit: each event starts type, serial, send_event, display, window.
    private const int WindowField = 32;
    private const int MotionTime = 56, MotionRootX = 72, MotionRootY = 76, MotionState = 80;
    private const int ButtonNumber = 84;
    private const int MessageType = 40, MessageData = 56;
    private const int RequestRequestor = 40, RequestSelection = 48, RequestTarget = 56, RequestProperty = 64;
    private const int RequestTime = 72;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [DllImport(X11Lib)]
    private static extern nint XDisplayString(nint display);

    [DllImport(X11Lib)]
    private static extern nint XOpenDisplay(nint name);

    [DllImport(X11Lib)]
    private static extern int XCloseDisplay(nint display);

    [DllImport(X11Lib)]
    private static extern int XConnectionNumber(nint display);

    [DllImport(X11Lib)]
    private static extern nint XDefaultRootWindow(nint display);

    [DllImport(X11Lib)]
    private static extern nint XInternAtom(nint display, byte* name, int onlyIfExists);

    [DllImport(X11Lib)]
    private static extern nint XCreateWindow(nint display, nint parent, int x, int y, uint width, uint height,
        uint borderWidth, int depth, uint windowClass, nint visual, nuint valueMask, nint attributes);

    [DllImport(X11Lib)]
    private static extern int XDestroyWindow(nint display, nint window);

    [DllImport(X11Lib)]
    private static extern nint XCreateFontCursor(nint display, uint shape);

    [DllImport(X11Lib)]
    private static extern int XFreeCursor(nint display, nint cursor);

    [DllImport(X11Lib)]
    private static extern int XQueryPointer(nint display, nint window, nint* root, nint* child, int* rootX, int* rootY,
        int* windowX, int* windowY, uint* mask);

    [DllImport(X11Lib)]
    private static extern int XGrabPointer(nint display, nint window, int ownerEvents, uint eventMask, int pointerMode,
        int keyboardMode, nint confineTo, nint cursor, nint time);

    [DllImport(X11Lib)]
    private static extern int XUngrabPointer(nint display, nint time);

    [DllImport(X11Lib)]
    private static extern int XGrabKeyboard(nint display, nint window, int ownerEvents, int pointerMode,
        int keyboardMode, nint time);

    [DllImport(X11Lib)]
    private static extern int XUngrabKeyboard(nint display, nint time);

    [DllImport(X11Lib)]
    private static extern int XSetSelectionOwner(nint display, nint selection, nint owner, nint time);

    [DllImport(X11Lib)]
    private static extern int XChangeProperty(nint display, nint window, nint property, nint type, int format,
        int mode, byte* data, int count);

    [DllImport(X11Lib)]
    private static extern int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length,
        int delete, nint requestedType, nint* actualType, int* actualFormat, nuint* count, nuint* bytesAfter,
        byte** data);

    [DllImport(X11Lib)]
    private static extern int XFree(void* data);

    [DllImport(X11Lib)]
    private static extern int XTranslateCoordinates(nint display, nint source, nint destination, int x, int y,
        int* destinationX, int* destinationY, nint* child);

    [DllImport(X11Lib)]
    private static extern int XSendEvent(nint display, nint window, int propagate, nint mask, byte* xEvent);

    [DllImport(X11Lib)]
    private static extern int XPending(nint display);

    [DllImport(X11Lib)]
    private static extern int XNextEvent(nint display, byte* xEvent);

    [DllImport(X11Lib)]
    private static extern nint XLookupKeysym(byte* keyEvent, int index);

    [DllImport(X11Lib)]
    private static extern int XFlush(nint display);

    [DllImport(X11Lib)]
    private static extern int XSync(nint display, int discard);

    [DllImport(LibC, SetLastError = true)]
    private static extern int poll(PollFd* fds, nuint count, int timeout);

    // One drag at a time.
    private static volatile bool s_active;

    /// <summary>The atoms the drag speaks in, on its own connection.</summary>
    private sealed class Atoms
    {
        public nint Aware, Selection, Enter, Position, Status, Leave, Drop, Finished, TypeList;
        public nint ActionCopy, ActionMove, Targets, UriList, Utf8Text, PlainText, Utf8String, Text;
    }

    /// <summary>What one drag holds: its connection, its window, what it carries and where it has got to.</summary>
    private sealed class Drag
    {
        public nint Display, Root, Window, Cursor;
        public nint SdlWindow; // the app's, told of the release SDL never saw
        public required Atoms Atom;
        public required nint[] Types;
        public byte[] UriList = [], Text = [];
        public DragOutActions Actions;

        public nint Target; // the window under the pointer that takes drops, or 0
        public int TargetVersion;
        public bool AwaitingStatus, Accepted, PositionPending, Released, Dropped, Served;
        public nint AcceptedAction;
        public int RootX, RootY;
        public nint Time;
        public uint State;
        public long ReleasedAt, DroppedAt;
        public DragOutResult? Result;
    }

    /// <summary>
    /// Starts the drag from <paramref name="sdlWindow"/> on SDL's connection <paramref name="sdlDisplay"/>. False
    /// where it can't: the button already up, the pointer not to be had, or a drag going on.
    /// </summary>
    private static int s_libraryFound; // 0 not looked for yet, 1 found, -1 not there

    /// <summary>libX11 is there to drag with (SDL may have found its X11 functions another way).</summary>
    public static bool Available
    {
        get
        {
            if (s_libraryFound == 0)
            {
                bool found = NativeLibrary.TryLoad(X11Lib, out nint library);
                if (found)
                {
                    NativeLibrary.Free(library);
                }

                s_libraryFound = found ? 1 : -1;
            }

            return s_libraryFound > 0;
        }
    }

    public static bool Begin(nint sdlDisplay, nint sdlWindow, DragOutData data, Action<DragOutResult> ended)
    {
        if (s_active || sdlDisplay == 0 || sdlWindow == 0)
        {
            return false;
        }

        try
        {
            return Start(sdlDisplay, sdlWindow, data, ended);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool Start(nint sdlDisplay, nint sdlWindow, DragOutData data, Action<DragOutResult> ended)
    {
        nint display = XOpenDisplay(XDisplayString(sdlDisplay));
        if (display == 0)
        {
            return false;
        }

        nint root = XDefaultRootWindow(display);
        nint rootReturn, child;
        int rootX, rootY, windowX, windowY;
        uint mask;
        XQueryPointer(display, root, &rootReturn, &child, &rootX, &rootY, &windowX, &windowY, &mask);
        if ((mask & Button1Mask) == 0)
        {
            XCloseDisplay(display); // let go already: nothing to drag
            return false;
        }

        Atoms atom = InternAtoms(display);
        var drag = new Drag
        {
            Display = display,
            Root = root,
            SdlWindow = sdlWindow,
            Atom = atom,
            Types = data.Files.Count > 0
                ? [atom.UriList, atom.Utf8Text, atom.PlainText, atom.Utf8String]
                : [atom.Utf8Text, atom.PlainText, atom.Utf8String],
            UriList = data.Files.Count > 0 ? Encoding.UTF8.GetBytes(data.UriList()) : [],
            Text = Encoding.UTF8.GetBytes(data.PlainText()),
            Actions = data.Actions,
            RootX = rootX,
            RootY = rootY,
            State = mask,
        };
        drag.Window = XCreateWindow(display, root, -100, -100, 1, 1, 0, 0, InputOnly, 0, 0, 0);
        drag.Cursor = XCreateFontCursor(display, LeftPointerCursor);
        fixed (nint* types = drag.Types)
        {
            XChangeProperty(display, drag.Window, atom.TypeList, AtomType, 32, PropModeReplace, (byte*)types,
                drag.Types.Length);
        }

        XSetSelectionOwner(display, atom.Selection, drag.Window, 0);

        // The press's own grab is SDL's; given up, the pointer is ours while the button stays down.
        XUngrabPointer(sdlDisplay, 0);
        XFlush(sdlDisplay);
        if (!GrabPointer(drag))
        {
            Close(drag);
            return false;
        }

        XGrabKeyboard(display, root, 0, GrabModeAsync, GrabModeAsync, 0); // for Escape; the drag goes on without
        XFlush(display);
        s_active = true;
        var worker = new Thread(() => Serve(drag, ended)) { IsBackground = true, Name = "CushtyUI drag out" };
        worker.Start();
        return true;
    }

    private static bool GrabPointer(Drag drag)
    {
        // SDL's ungrab and our grab are on two connections: the server may take ours first, so try a few times.
        uint events = (uint)(ButtonReleaseMask | PointerMotionMask);
        for (int attempt = 0; attempt < 20; attempt++)
        {
            int status = XGrabPointer(drag.Display, drag.Root, 0, events, GrabModeAsync, GrabModeAsync, 0,
                drag.Cursor, 0);
            if (status == GrabSuccess)
            {
                return true;
            }

            Thread.Sleep(5);
        }

        return false;
    }

    private static Atoms InternAtoms(nint display) => new()
    {
        Aware = Intern(display, "XdndAware\0"u8),
        Selection = Intern(display, "XdndSelection\0"u8),
        Enter = Intern(display, "XdndEnter\0"u8),
        Position = Intern(display, "XdndPosition\0"u8),
        Status = Intern(display, "XdndStatus\0"u8),
        Leave = Intern(display, "XdndLeave\0"u8),
        Drop = Intern(display, "XdndDrop\0"u8),
        Finished = Intern(display, "XdndFinished\0"u8),
        TypeList = Intern(display, "XdndTypeList\0"u8),
        ActionCopy = Intern(display, "XdndActionCopy\0"u8),
        ActionMove = Intern(display, "XdndActionMove\0"u8),
        Targets = Intern(display, "TARGETS\0"u8),
        UriList = Intern(display, "text/uri-list\0"u8),
        Utf8Text = Intern(display, "text/plain;charset=utf-8\0"u8),
        PlainText = Intern(display, "text/plain\0"u8),
        Utf8String = Intern(display, "UTF8_STRING\0"u8),
        Text = Intern(display, "TEXT\0"u8),
    };

    private static nint Intern(nint display, ReadOnlySpan<byte> name)
    {
        fixed (byte* text = name)
        {
            return XInternAtom(display, text, 0);
        }
    }

    private static void Serve(Drag drag, Action<DragOutResult> ended)
    {
        const int WaitForStatusMs = 1000; // a release while the target hasn't answered: how long it has to
        const int WaitForFinishMs = 10_000; // a drop: how long the target has to take the data and say so
        byte* xEvent = stackalloc byte[EventSize];
        var pollFd = new PollFd { Fd = XConnectionNumber(drag.Display), Events = 1 }; // POLLIN
        try
        {
            while (drag.Result is null)
            {
                while (XPending(drag.Display) > 0 && drag.Result is null)
                {
                    XNextEvent(drag.Display, xEvent);
                    Handle(drag, xEvent);
                }

                if (drag.Result is not null)
                {
                    break;
                }

                long now = Environment.TickCount64;
                if (drag.Released && !drag.Dropped && now - drag.ReleasedAt > WaitForStatusMs)
                {
                    Decide(drag); // the target never answered: as though it refused
                    continue;
                }

                if (drag.Dropped && now - drag.DroppedAt > WaitForFinishMs)
                {
                    drag.Result = drag.Served ? DragOutResult.Copied : DragOutResult.Cancelled;
                    break;
                }

                if (!drag.Released && drag.PositionPending && !drag.AwaitingStatus && drag.Target != 0)
                {
                    SendPosition(drag);
                }

                XFlush(drag.Display);
                poll(&pollFd, 1, 50);
            }
        }
        finally
        {
            ReleaseInApp(drag);
            Close(drag);
            s_active = false;
        }

        ended(drag.Result ?? DragOutResult.Cancelled);
    }

    private static void Handle(Drag drag, byte* xEvent)
    {
        switch (*(int*)xEvent)
        {
            case MotionNotify when !drag.Released:
                drag.RootX = *(int*)(xEvent + MotionRootX);
                drag.RootY = *(int*)(xEvent + MotionRootY);
                drag.Time = *(nint*)(xEvent + MotionTime);
                drag.State = *(uint*)(xEvent + MotionState);
                Move(drag);
                break;

            case ButtonRelease when !drag.Released && *(uint*)(xEvent + ButtonNumber) == 1:
                drag.Released = true;
                drag.ReleasedAt = Environment.TickCount64;
                drag.Time = *(nint*)(xEvent + MotionTime);
                XUngrabPointer(drag.Display, 0);
                XUngrabKeyboard(drag.Display, 0);
                if (!drag.AwaitingStatus)
                {
                    Decide(drag);
                }

                break;

            case KeyPress when !drag.Released && XLookupKeysym(xEvent, 0) == EscapeKey:
                Leave(drag);
                drag.Result = DragOutResult.Cancelled;
                break;

            case ClientMessage:
                Answer(drag, xEvent);
                break;

            case SelectionRequest:
                Give(drag, xEvent);
                break;
        }
    }

    // The pointer moved: the window under it now, told it came in if it's new, and its position when it's answered.
    private static void Move(Drag drag)
    {
        (nint target, int version) = TargetAt(drag, drag.RootX, drag.RootY);
        if (target != drag.Target)
        {
            Leave(drag);
            drag.Target = target;
            drag.TargetVersion = version;
            if (target != 0)
            {
                int moreThanThree = drag.Types.Length > 3 ? 1 : 0;
                nint third = drag.Types.Length > 2 ? drag.Types[2] : 0;
                Send(drag, drag.Atom.Enter, (Math.Min(version, XdndVersion) << 24) | moreThanThree, drag.Types[0],
                    drag.Types.Length > 1 ? drag.Types[1] : 0, third);
            }
        }

        drag.PositionPending = target != 0;
    }

    private static void SendPosition(Drag drag)
    {
        Send(drag, drag.Atom.Position, 0, ((nint)drag.RootX << 16) | (drag.RootY & 0xffff), drag.Time,
            ProposedAction(drag));
        drag.PositionPending = false;
        drag.AwaitingStatus = true;
    }

    // Move where the app allows only that, or with Shift held where it allows it; copy otherwise.
    private static nint ProposedAction(Drag drag)
    {
        bool moveAllowed = (drag.Actions & DragOutActions.Move) != 0;
        bool copyAllowed = (drag.Actions & DragOutActions.Copy) != 0;
        bool move = moveAllowed && (!copyAllowed || (drag.State & ShiftMask) != 0);
        return move ? drag.Atom.ActionMove : drag.Atom.ActionCopy;
    }

    private static void Leave(Drag drag)
    {
        if (drag.Target != 0)
        {
            Send(drag, drag.Atom.Leave, 0, 0, 0, 0);
        }

        drag.Target = 0;
        drag.AwaitingStatus = false;
        drag.Accepted = false;
        drag.PositionPending = false;
    }

    // The button is up and the target has answered (or never will): drop where it takes it, else it's given up.
    private static void Decide(Drag drag)
    {
        if (drag.Target != 0 && drag.Accepted)
        {
            Send(drag, drag.Atom.Drop, 0, drag.Time, 0, 0);
            drag.Dropped = true;
            drag.DroppedAt = Environment.TickCount64;
            return;
        }

        Leave(drag);
        drag.Result = DragOutResult.Cancelled;
    }

    private static void Answer(Drag drag, byte* xEvent)
    {
        nint type = *(nint*)(xEvent + MessageType);
        nint* data = (nint*)(xEvent + MessageData);
        if (data[0] != drag.Target || drag.Target == 0)
        {
            return; // from a window the pointer has left
        }

        if (type == drag.Atom.Status && !drag.Dropped)
        {
            drag.AwaitingStatus = false;
            drag.Accepted = (data[1] & 1) != 0;
            drag.AcceptedAction = data[4];
            if (drag.Released)
            {
                Decide(drag);
            }

            return;
        }

        if (type == drag.Atom.Finished && drag.Dropped)
        {
            bool took = drag.TargetVersion < 5 || (data[1] & 1) != 0;
            nint action = drag.TargetVersion < 5 ? drag.AcceptedAction : data[2];
            drag.Result = !took ? DragOutResult.Cancelled
                : action == drag.Atom.ActionMove ? DragOutResult.Moved : DragOutResult.Copied;
        }
    }

    // A target asks for the data in one of the types offered: it's put on the property it names, and it's told.
    private static void Give(Drag drag, byte* xEvent)
    {
        nint requestor = *(nint*)(xEvent + RequestRequestor);
        nint selection = *(nint*)(xEvent + RequestSelection);
        nint target = *(nint*)(xEvent + RequestTarget);
        nint property = *(nint*)(xEvent + RequestProperty);
        nint time = *(nint*)(xEvent + RequestTime);
        if (property == 0)
        {
            property = target; // an old requestor
        }

        Atoms atom = drag.Atom;
        bool given = true;
        if (target == atom.Targets)
        {
            nint[] targets = [atom.Targets, .. drag.Types];
            fixed (nint* list = targets)
            {
                XChangeProperty(drag.Display, requestor, property, AtomType, 32, PropModeReplace, (byte*)list,
                    targets.Length);
            }
        }
        else if (target == atom.UriList && drag.UriList.Length > 0)
        {
            Put(drag, requestor, property, target, drag.UriList);
        }
        else if (target == atom.Utf8Text || target == atom.PlainText || target == atom.Utf8String
            || target == atom.Text || target == StringType)
        {
            nint type = target == atom.Text ? atom.Utf8String : target;
            Put(drag, requestor, property, type, drag.Text);
        }
        else
        {
            given = false;
        }

        drag.Served |= given && target != atom.Targets;
        byte* notify = stackalloc byte[EventSize];
        new Span<byte>(notify, EventSize).Clear();
        *(int*)notify = SelectionNotify;
        *(nint*)(notify + 32) = requestor; // requestor, selection, target, property, time
        *(nint*)(notify + 40) = selection;
        *(nint*)(notify + 48) = target;
        *(nint*)(notify + 56) = given ? property : 0;
        *(nint*)(notify + 64) = time;
        XSendEvent(drag.Display, requestor, 0, 0, notify);
        XFlush(drag.Display);
    }

    private static void Put(Drag drag, nint requestor, nint property, nint type, byte[] bytes)
    {
        fixed (byte* data = bytes)
        {
            XChangeProperty(drag.Display, requestor, property, type, 8, PropModeReplace, data, bytes.Length);
        }
    }

    private static void Send(Drag drag, nint type, nint second, nint third, nint fourth, nint fifth)
    {
        byte* message = stackalloc byte[EventSize];
        new Span<byte>(message, EventSize).Clear();
        *(int*)message = ClientMessage;
        *(nint*)(message + WindowField) = drag.Target;
        *(nint*)(message + MessageType) = type;
        *(int*)(message + 48) = 32; // format
        nint* data = (nint*)(message + MessageData);
        data[0] = drag.Window;
        data[1] = second;
        data[2] = third;
        data[3] = fourth;
        data[4] = fifth;
        XSendEvent(drag.Display, drag.Target, 0, 0, message);
    }

    // From the root down through the windows under the point, the first that says it takes drops, and its version.
    private static (nint Window, int Version) TargetAt(Drag drag, int rootX, int rootY)
    {
        const int MostLevels = 16;
        nint window = drag.Root;
        for (int level = 0; level < MostLevels; level++)
        {
            int x, y;
            nint child;
            if (XTranslateCoordinates(drag.Display, drag.Root, window, rootX, rootY, &x, &y, &child) == 0
                || child == 0)
            {
                return (0, 0);
            }

            window = child;
            int version = AwareVersion(drag, window);
            if (version >= 3)
            {
                return (window, version);
            }
        }

        return (0, 0);
    }

    private static int AwareVersion(Drag drag, nint window)
    {
        nint type;
        int format;
        nuint count, after;
        byte* value = null;
        int status = XGetWindowProperty(drag.Display, window, drag.Atom.Aware, 0, 1, 0, AtomType, &type, &format,
            &count, &after, &value);
        int version = status == 0 && type == AtomType && count == 1 && value != null ? (int)*(nint*)value : 0;
        if (value != null)
        {
            XFree(value);
        }

        return version;
    }

    // SDL's window had the press but never hears its release, which came to the drag's grab, and SDL would take the
    // next press for one it already has. It's told of a release where the pointer is, as SDL tells the app on Wayland
    // when the compositor takes the pointer; the app knows the press is gone and takes it as nothing.
    private static void ReleaseInApp(Drag drag)
    {
        int x, y;
        nint child;
        XTranslateCoordinates(drag.Display, drag.Root, drag.SdlWindow, drag.RootX, drag.RootY, &x, &y, &child);
        byte* release = stackalloc byte[EventSize];
        new Span<byte>(release, EventSize).Clear();
        *(int*)release = ButtonRelease;
        *(nint*)(release + WindowField) = drag.SdlWindow;
        *(nint*)(release + 40) = drag.Root;
        *(nint*)(release + MotionTime) = drag.Time;
        *(int*)(release + 64) = x;
        *(int*)(release + 68) = y;
        *(int*)(release + MotionRootX) = drag.RootX;
        *(int*)(release + MotionRootY) = drag.RootY;
        *(uint*)(release + MotionState) = Button1Mask;
        *(uint*)(release + ButtonNumber) = 1;
        *(int*)(release + 88) = 1; // same_screen
        XSendEvent(drag.Display, drag.SdlWindow, 0, 0, release);
    }

    private static void Close(Drag drag)
    {
        XUngrabPointer(drag.Display, 0);
        XUngrabKeyboard(drag.Display, 0);
        if (drag.Cursor != 0)
        {
            XFreeCursor(drag.Display, drag.Cursor);
        }

        if (drag.Window != 0)
        {
            XDestroyWindow(drag.Display, drag.Window);
        }

        XSync(drag.Display, 0);
        XCloseDisplay(drag.Display);
    }
}
