using static GpuCs.Platform.Win32.WebView2Com;

namespace GpuCs.Platform.Win32;

// The page drawn into the window's layers, with WebView2's composition controller: where it is, and the input the
// window carries to it.
internal sealed unsafe partial class WebView2View
{
    private static readonly Guid Environment3 = new("80a22ae3-be7c-4ce2-afe1-5a50056cdeeb");
    private static readonly Guid CompositionCompleted = new("02fab84b-1428-4fb7-ad45-1b2e64736184");
    private static readonly Guid ControllerId = new("4d00c0d1-9434-4eb6-8078-8697a560334f");
    private static readonly Guid CompositionController3 = new("9570570e-4d76-4361-9ee1-f04d0dbdfb1e");
    private static readonly Guid CursorChangedHandler = new("9da43ccc-26e1-4dad-b56c-d8961c94c571");

    private const int CreateCompositionSlot = 9, CreatePointerInfoSlot = 10; // ICoreWebView2Environment3
    private const int PutRootVisualSlot = 4, SendMouseSlot = 5, SendPointerSlot = 6; // CompositionController
    private const int GetCursorSlot = 7, AddCursorChangedSlot = 9;
    // ICoreWebView2CompositionController3
    private const int DragEnterSlot = 12, DragLeaveSlot = 13, DragOverSlot = 14, DropSlot = 15;

    private nint _pageVisual; // the window's visual the engine draws the page into
    private nint _composition, _composition3; // the composition controller, and its drag and drop
    private nint _environment3; // for touches' pointer infos
    private nint _cursor;
    private int _visual;
    // Where the page is and what of it shows, in the window's pixels, and the popups over it.
    private NativeRect _pageOnWindow, _shownOnWindow;
    private readonly List<NativeRect> _coversOnWindow = [];
    private uint _touchFrame;

    // The composition controller asked for, the page's visual its root: false where the runtime has none (too old),
    // and the page goes into a child window instead.
    private bool MakeComposed(nint environment)
    {
        nint environment3 = Query(environment, Environment3);
        if (environment3 == 0)
        {
            LeaveLayers();
            MakeWindow();
            return false;
        }

        Release(_environment3); // a second try's
        _environment3 = environment3;
        nint handler = NewHandler(CompositionCompleted, CompositionMade);
        int result = CallPointers(environment3, CreateCompositionSlot, _window.NativeHandle, handler);
        Release(handler);
        if (result != Ok)
        {
            Fail($"The web view couldn't be made (0x{result:X8}).");
        }

        return true;
    }

    private int CompositionMade(nint result, nint composition)
    {
        if ((int)result != Ok || composition == 0)
        {
            FailToMake((int)result);
            return Ok;
        }

        nint controller = Query(composition, ControllerId);
        if (_closed || controller == 0)
        {
            if (controller != 0)
            {
                _ = Call(controller, CloseSlot);
                Release(controller);
            }

            return Ok;
        }

        AddRef(composition);
        _composition = composition;
        _composition3 = Query(composition, CompositionController3);
        _controller = controller;
        _ = CallPointer(composition, PutRootVisualSlot, _pageVisual);
        AddHandler(composition, AddCursorChangedSlot, CursorChangedHandler, CursorChanged);
        Begin();
        return Ok;
    }

    // The page asks for another cursor: shown at once if the pointer is over it.
    private int CursorChanged(nint sender, nint args)
    {
        nint cursor;
        if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(_composition, GetCursorSlot))(
            _composition, &cursor) == Ok)
        {
            _cursor = cursor;
            var at = default(NativePoint);
            if (Win32.GetCursorPos(&at) != 0)
            {
                Win32.ScreenToClient(_window.NativeHandle, &at);
                if (Shows(at.X, at.Y))
                {
                    Win32.SetCursor(cursor);
                }
            }
        }

        return Ok;
    }

    private void PlaceComposed(int visual, RectF bounds, RectF shown, ReadOnlySpan<RectF> covers, bool visible)
    {
        float scale = _window.Scale;
        NativeRect shownPixels = Pixels(shown, scale);
        bool showing = visible && !_closed && shownPixels.Right > shownPixels.Left
            && shownPixels.Bottom > shownPixels.Top;
        _visual = showing ? visual : 0;
        _layers?.Place(this, _visual);
        _shownOnWindow = shownPixels;
        _coversOnWindow.Clear();
        foreach (RectF cover in covers)
        {
            _coversOnWindow.Add(Pixels(cover, scale));
        }

        NativeRect page = Pixels(bounds, scale);
        bool resized = page.Right - page.Left != _page.Right || page.Bottom - page.Top != _page.Bottom;
        _pageOnWindow = page;
        _page = new NativeRect { Right = page.Right - page.Left, Bottom = page.Bottom - page.Top }; // its own pixels
        if (_controller != 0 && resized && showing)
        {
            _ = PutBounds(_controller, _page);
        }

        PlaceContainer(showing, force: false);
    }

    // The window's layers let go of: the view is gone, or it went into a child window.
    private void LeaveLayers()
    {
        if (_layers == null)
        {
            return;
        }

        _window.RemoveComposed(this);
        _layers.RemoveView(this);
        _layers = null;
        _pageVisual = 0;
        Release(_composition3);
        Release(_composition);
        Release(_environment3);
        _composition = _composition3 = _environment3 = 0;
    }

    // The input the window carries to it ---------------------------------------------------------------------------

    public nint Cursor => _cursor;

    public bool Shows(int x, int y)
    {
        if (!_visible || _composition == 0 || !Holds(_shownOnWindow, x, y))
        {
            return false;
        }

        foreach (NativeRect cover in _coversOnWindow)
        {
            if (Holds(cover, x, y))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Holds(NativeRect rect, int x, int y) =>
        x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;

    // A point in the window's pixels as the page's, the POINT the engine takes by value.
    private long PagePoint(int x, int y) =>
        (uint)(x - _pageOnWindow.Left) | ((long)(y - _pageOnWindow.Top) << 32);

    public void SendMouse(int kind, int keys, int data, int x, int y)
    {
        if (_composition == 0)
        {
            return;
        }

        const int Leave = 0x02A3;
        long point = kind == Leave ? 0 : PagePoint(x, y);
        _ = ((delegate* unmanaged[Stdcall]<nint, int, int, uint, long, int>)Slot(_composition, SendMouseSlot))(
            _composition, kind, keys, (uint)data, point);
    }

    public void Pressed()
    {
        const int Programmatic = 0;
        nint focused = Win32.GetFocus();
        bool inPage = focused != 0 && focused != _window.NativeHandle
            && Win32.IsChild(_window.NativeHandle, focused) != 0;
        if (_controller != 0 && !inPage)
        {
            _ = CallInt(_controller, MoveFocusSlot, Programmatic);
        }
    }

    // A touch as a pointer: the engine's pointer info filled in as the system's own pointer messages would.
    public void SendTouch(int kind, uint id, int x, int y, uint time)
    {
        if (_composition == 0 || _environment3 == 0)
        {
            return;
        }

        nint info = GetPointer(_environment3, CreatePointerInfoSlot);
        if (info == 0)
        {
            return;
        }

        const int Down = 0x0246, Up = 0x0247;
        const uint InRange = 0x2, InContact = 0x4, FirstButton = 0x10, Primary = 0x2000; // POINTER_FLAG_
        const uint FlagDown = 0x10000, FlagUpdate = 0x20000, FlagUp = 0x40000;
        uint flags = kind switch
        {
            Down => InRange | InContact | FirstButton | Primary | FlagDown,
            Up => Primary | FlagUp,
            _ => InRange | InContact | FirstButton | Primary | FlagUpdate,
        };
        const int Touch = 2; // PT_TOUCH
        long point = PagePoint(x, y);
        _ = CallInt(info, 4, Touch);
        _ = CallInt(info, 6, (int)id);
        _ = CallInt(info, 8, (int)++_touchFrame);
        _ = CallInt(info, 10, (int)flags);
        _ = PutPoint(info, 16, point); // PixelLocation
        _ = PutPoint(info, 20, point); // PixelLocationRaw
        _ = CallInt(info, 24, (int)time);
        const uint ContactMask = 0x1; // TOUCH_MASK_CONTACTAREA
        _ = CallInt(info, 50, (int)ContactMask);
        int left = x - _pageOnWindow.Left, top = y - _pageOnWindow.Top;
        var contact = new NativeRect { Left = left - 2, Top = top - 2, Right = left + 2, Bottom = top + 2 };
        _ = PutRect(info, 52, contact); // TouchContact
        _ = PutRect(info, 54, contact); // TouchContactRaw
        _ = ((delegate* unmanaged[Stdcall]<nint, int, nint, int>)Slot(_composition, SendPointerSlot))(
            _composition, kind, info);
        Release(info);
    }

    private static int PutPoint(nint instance, int slot, long point) =>
        ((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(instance, slot))(instance, point);

    private static int PutRect(nint instance, int slot, NativeRect rect) =>
        ((delegate* unmanaged[Stdcall]<nint, NativeRect, int>)Slot(instance, slot))(instance, rect);

    public uint Drag(DragStep step, nint data, uint keys, int x, int y)
    {
        if (_composition3 == 0)
        {
            return 0;
        }

        long point = PagePoint(x, y);
        uint effect = 0;
        switch (step)
        {
            case DragStep.Enter:
                _ = ((delegate* unmanaged[Stdcall]<nint, nint, uint, long, uint*, int>)
                    Slot(_composition3, DragEnterSlot))(_composition3, data, keys, point, &effect);
                break;
            case DragStep.Over:
                _ = ((delegate* unmanaged[Stdcall]<nint, uint, long, uint*, int>)
                    Slot(_composition3, DragOverSlot))(_composition3, keys, point, &effect);
                break;
            case DragStep.Leave:
                _ = Call(_composition3, DragLeaveSlot);
                break;
            case DragStep.Drop:
                _ = ((delegate* unmanaged[Stdcall]<nint, nint, uint, long, uint*, int>)
                    Slot(_composition3, DropSlot))(_composition3, data, keys, point, &effect);
                break;
        }

        return effect;
    }
}
