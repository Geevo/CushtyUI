using System.Numerics;
using System.Runtime.InteropServices;

namespace GpuCs.Platform.Cocoa;

/// <summary>
/// A WKWebView in an element's rectangle (<see cref="CocoaWebViews"/>): a view of the engine's own in a clipping
/// view of gpu-cs's, in the window's view. Called on the main thread, the app's, where WebKit's delegates answer too.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed unsafe partial class CocoaWebView : IWebView
{
    // Each object of gpu-cs's own a page has (its delegate, view, clip and key view edges): the page it's for.
    private static readonly Dictionary<nint, CocoaWebView> ByObject = [];
    private static nint s_delegateClass, s_viewClass, s_clipClass, s_edgeClass;

    private readonly CocoaWindow _window;
    private readonly IWebViewEvents _events;
    private readonly WebViewSettings _settings;
    private nint _webView, _clip, _delegate, _before, _after;
    private INativeViewSite? _site;
    private NativeViewNews _news;
    private bool _visible, _closed;
    private NSRect _shownFrame, _pageFrame;
    private int _coversHash;
    private RectF[] _covers = [];
    private Vector2 _placedAt;

    public CocoaWebView(CocoaWindow window, IWebViewEvents events, WebViewSettings settings)
    {
        _window = window;
        _events = events;
        _settings = settings;
        nint pool = Objc.PoolPush();
        try
        {
            Make();
        }
        finally
        {
            Objc.PoolPop(pool);
        }

        // Told once the view it's for has it, as the other systems' engines are.
        CocoaApp.RunSoon(() =>
        {
            if (!_closed)
            {
                _events.Started();
                Tell(NativeViewNews.Changed);
            }
        });
    }

    public NativeViewPresentation Presentation => NativeViewPresentation.Window;

    public WebViewFeatures Features
    {
        get
        {
            WebViewFeatures features = WebViewFeatures.Find | WebViewFeatures.Zoom | WebViewFeatures.Print
                | WebViewFeatures.SaveAsPdf | WebViewFeatures.Cookies | WebViewFeatures.ClearData
                | WebViewFeatures.Favicon;
            features |= (_settings.Asks & WebAsks.ContextMenu) != 0 ? WebViewFeatures.ContextMenu : 0;
            return _settings.AppPages != null ? features | WebViewFeatures.AppPages : features;
        }
    }

    private static CocoaWebView? Of(nint self) => ByObject.GetValueOrDefault(self);

    private static nint Sel(string name) => Objc.Sel(name);

    private void Make()
    {
        nint configuration = Objc.Send(Objc.Send(Objc.Class("WKWebViewConfiguration"), Sels.Alloc), Sels.Init);
        _delegate = Objc.Send(Objc.Send(DelegateClass(), Sels.Alloc), Sels.Init);
        ByObject[_delegate] = this;
        SetUpPage(configuration);
        nint preferences = Objc.Send(configuration, Sel("preferences"));
        if (Objc.SendBool(preferences, Sels.RespondsTo, Sel("setElementFullscreenEnabled:")))
        {
            Objc.Call(preferences, Sel("setElementFullscreenEnabled:"), 1);
        }

        Objc.Call(configuration, Sel("setWebsiteDataStore:"), DataStore());
        var make = (delegate* unmanaged<nint, nint, NSRect, nint, nint>)Objc.SendAddress;
        _webView = make(
            Objc.Send(ViewClass(), Sels.Alloc), Sel("initWithFrame:configuration:"), new NSRect(0, 0, 300, 150),
            configuration);
        Objc.Release(ref configuration);
        ByObject[_webView] = this;
        Objc.Call(_webView, Sel("setNavigationDelegate:"), _delegate);
        Objc.Call(_webView, Sel("setUIDelegate:"), _delegate);
        if (_settings.UserAgent is { } agent)
        {
            Objc.Call(_webView, Sel("setCustomUserAgent:"), Objc.String(agent));
        }

        if (_settings.DevTools && Objc.SendBool(_webView, Sels.RespondsTo, Sel("setInspectable:")))
        {
            Objc.Call(_webView, Sel("setInspectable:"), 1);
        }

        SetDark(_settings.Dark);
        Observe();

        // The clip holds the page where the element is shown, with the key view loop's two edges behind it: Tab
        // past the page's last field reaches the one after, Shift+Tab past its first the one before.
        _clip = Objc.Send(Objc.Send(ClipClass(), Sels.Alloc), Sel("initWithFrame:"), default(NSRect));
        ByObject[_clip] = this;
        Objc.Call(_clip, Sel("setWantsLayer:"), 1);
        if (Objc.SendBool(_clip, Sels.RespondsTo, Sel("setClipsToBounds:")))
        {
            Objc.Call(_clip, Sel("setClipsToBounds:"), 1);
        }

        _before = Edge();
        _after = Edge();
        Objc.Call(_clip, Sel("addSubview:"), _webView);
        Objc.Call(_before, Sel("setNextKeyView:"), _webView);
        Objc.Call(_webView, Sel("setNextKeyView:"), _after);
        Objc.Call(_clip, Sel("setHidden:"), 1);
        Objc.Call(_window.View, Sel("addSubview:"), _clip);
    }

    private nint Edge()
    {
        nint edge = Objc.Send(Objc.Send(EdgeClass(), Sels.Alloc), Sel("initWithFrame:"), new NSRect(0, 0, 1, 1));
        ByObject[edge] = this;
        Objc.Call(_clip, Sel("addSubview:"), edge);
        return edge;
    }

    // The app's own place for its pages' data (DataFolder), as one of the system's stores named by an identifier
    // made from the folder (macOS 14); the app's default store otherwise.
    private nint DataStore()
    {
        nint stores = Objc.Class("WKWebsiteDataStore");
        if (_settings.DataFolder is not { } folder
            || !Objc.SendBool(stores, Sels.RespondsTo, Sel("dataStoreForIdentifier:")))
        {
            return Objc.Send(stores, Sel("defaultDataStore"));
        }

        byte* bytes = stackalloc byte[16];
        ulong first = 14695981039346656037, second = 1099511628211;
        foreach (char character in Path.GetFullPath(folder))
        {
            first = (first ^ character) * 1099511628211;
            second = (second ^ character) * 14695981039346656037;
        }

        *(ulong*)bytes = first;
        *(ulong*)(bytes + 8) = second;
        nint identifier = Objc.Send(Objc.Class("NSUUID"), Sels.Alloc);
        identifier = Objc.Send(identifier, Sel("initWithUUIDBytes:"), (nint)bytes);
        nint store = Objc.Send(stores, Sel("dataStoreForIdentifier:"), identifier);
        Objc.Release(ref identifier);
        return store;
    }

    // ---- The element ---------------------------------------------------------------------------------------------

    public void UseSite(INativeViewSite site) => _site = site;

    public NativeViewNews TakeNews()
    {
        NativeViewNews news = _news;
        _news = NativeViewNews.None;
        return news;
    }

    // Something changed for the app: the element asks for it as the window goes round.
    private void Tell(NativeViewNews news)
    {
        _news |= news;
        _site?.HasNews();
        _window.WakePlain();
    }

    public void Place(int visual, RectF bounds, RectF shown, ReadOnlySpan<RectF> covers, bool visible)
    {
        _placedAt = new Vector2(bounds.X, bounds.Y);
        bool showing = visible && !_closed && shown.Width >= 1 && shown.Height >= 1;
        if (!showing)
        {
            Show(false);
            return;
        }

        // The clip is the part shown, in the window's view (flipped, in points: gpu-cs's logical pixels); the page
        // is the whole element, from the clip's corner.
        var shownFrame = new NSRect(shown.X, shown.Y, shown.Width, shown.Height);
        var pageFrame = new NSRect(bounds.X - shown.X, bounds.Y - shown.Y, bounds.Width, bounds.Height);
        bool moved = !Same(shownFrame, _shownFrame) || !Same(pageFrame, _pageFrame);
        int coversHash = HashOf(covers);
        if (moved)
        {
            _shownFrame = shownFrame;
            _pageFrame = pageFrame;
            _ = Objc.Send(_clip, Sel("setFrame:"), shownFrame);
            _ = Objc.Send(_webView, Sel("setFrame:"), pageFrame);
        }

        if (moved || coversHash != _coversHash)
        {
            _coversHash = coversHash;
            _covers = covers.ToArray();
            Cut(shown);
        }

        Show(true);
    }

    private void Show(bool visible)
    {
        if (visible == _visible || _clip == 0)
        {
            return;
        }

        _visible = visible;
        if (!visible)
        {
            GiveUpFocus();
        }

        Objc.Call(_clip, Sel("setHidden:"), visible ? 0 : 1);
    }

    // The app's popups over the page are holes in the clip's layer, the window's own drawing showing through; with
    // none, it's whole again.
    private void Cut(RectF shown)
    {
        nint layer = Objc.Send(_clip, Sel("layer"));
        if (layer == 0)
        {
            return;
        }

        if (_covers.Length == 0)
        {
            Objc.Call(layer, Sel("setMask:"), 0);
            return;
        }

        nint pool = Objc.PoolPush();
        nint path = Graphics.CreatePath();
        var whole = new NSRect(0, 0, shown.Width, shown.Height);
        bool flipped = Objc.SendBool(layer, Sel("isGeometryFlipped"));
        foreach (RectF cell in Uncovered(shown))
        {
            // The mask is laid out as the clip's sublayers are: from the top where the clip's geometry is flipped.
            double top = cell.Y - shown.Y;
            double y = flipped ? top : shown.Height - top - cell.Height;
            Graphics.AddRect(path, null, new NSRect(cell.X - shown.X, y, cell.Width, cell.Height));
        }

        nint mask = Objc.Send(Objc.Class("CAShapeLayer"), Sel("layer"));
        _ = Objc.Send(mask, Sel("setFrame:"), whole);
        Objc.Call(mask, Sel("setPath:"), path);
        Objc.Call(layer, Sel("setMask:"), mask);
        Graphics.Release(path);
        Objc.PoolPop(pool);
    }

    // The part shown less every cover, as cells of a grid on the covers' edges: covers overlap (a menu and its
    // list, a dialog and its card), so cut one by one an even-odd path would fill their overlap back in.
    private List<RectF> Uncovered(RectF shown)
    {
        var xs = new SortedSet<float> { shown.X, shown.Right };
        var ys = new SortedSet<float> { shown.Y, shown.Bottom };
        foreach (RectF cover in _covers)
        {
            xs.Add(Math.Clamp(cover.X, shown.X, shown.Right));
            xs.Add(Math.Clamp(cover.Right, shown.X, shown.Right));
            ys.Add(Math.Clamp(cover.Y, shown.Y, shown.Bottom));
            ys.Add(Math.Clamp(cover.Bottom, shown.Y, shown.Bottom));
        }

        float[] columns = [.. xs];
        float[] rows = [.. ys];
        var cells = new List<RectF>();
        for (int row = 0; row + 1 < rows.Length; row++)
        {
            for (int column = 0; column + 1 < columns.Length; column++)
            {
                var cell = new RectF(columns[column], rows[row], columns[column + 1] - columns[column],
                    rows[row + 1] - rows[row]);
                if (cell.Width > 0 && cell.Height > 0 && !CoveredAt(cell.Center))
                {
                    cells.Add(cell);
                }
            }
        }

        return cells;
    }

    private bool CoveredAt(Vector2 point)
    {
        foreach (RectF cover in _covers)
        {
            if (point.X > cover.X && point.X < cover.Right && point.Y > cover.Y && point.Y < cover.Bottom)
            {
                return true;
            }
        }

        return false;
    }

    private static int HashOf(ReadOnlySpan<RectF> covers)
    {
        var hash = new HashCode();
        hash.Add(covers.Length);
        foreach (RectF cover in covers)
        {
            hash.Add(cover);
        }

        return hash.ToHashCode();
    }

    private static bool Same(NSRect a, NSRect b) =>
        a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height;

    // Whether a point in the window's view is under one of the app's popups, where the page takes no click.
    private bool Covered(NSPoint point)
    {
        foreach (RectF cover in _covers)
        {
            if (point.X >= cover.X && point.X < cover.X + cover.Width && point.Y >= cover.Y
                && point.Y < cover.Y + cover.Height)
            {
                return true;
            }
        }

        return false;
    }

    // ---- The keyboard --------------------------------------------------------------------------------------------

    // Into the page as Tab or Shift+Tab goes: AppKit tells WebKit which way, and it focuses the first or last field.
    public void TakeFocus(bool forward)
    {
        if (_webView == 0 || !_visible)
        {
            return;
        }

        nint window = Objc.Send(_window.View, Sels.Window);
        if (forward)
        {
            Objc.Call(window, Sel("selectKeyViewFollowingView:"), _before);
        }
        else
        {
            Objc.Call(window, Sel("selectKeyViewPrecedingView:"), _after);
        }
    }

    public void GiveUpFocus()
    {
        if (_webView == 0)
        {
            return;
        }

        nint window = Objc.Send(_window.View, Sels.Window);
        nint focused = window == 0 ? 0 : Objc.Send(window, Sel("firstResponder"));
        bool inside = focused != 0 && Objc.SendBool(focused, Sel("isKindOfClass:"), Objc.Class("NSView"))
            && Objc.SendBool(focused, Sel("isDescendantOf:"), _clip);
        if (inside)
        {
            Objc.Call(window, Sel("makeFirstResponder:"), _window.View);
        }
    }

    // Tab went out of the page past its last field (the edge after) or Shift+Tab before its first: the window's view
    // takes the keys again, and the app its focus.
    private void LeftBy(nint edge)
    {
        Tell(edge == _after ? NativeViewNews.LeftForward : NativeViewNews.LeftBackward);
        CocoaApp.RunSoon(() =>
        {
            nint window = Objc.Send(_window.View, Sels.Window);
            if (window != 0 && Objc.Send(window, Sel("firstResponder")) == edge)
            {
                Objc.Call(window, Sel("makeFirstResponder:"), _window.View);
            }
        });
    }

    // ---- Gone ----------------------------------------------------------------------------------------------------

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        nint pool = Objc.PoolPush();
        GiveUpFocus();
        RefuseWaiting();
        StopObserving();
        nint content = Objc.Send(Objc.Send(_webView, Sel("configuration")), Sel("userContentController"));
        Objc.Call(content, Sel("removeAllScriptMessageHandlers"));
        Objc.Call(_webView, Sel("setNavigationDelegate:"), 0);
        Objc.Call(_webView, Sel("setUIDelegate:"), 0);
        Objc.Call(_webView, Sel("stopLoading"));
        Objc.Call(_clip, Sel("removeFromSuperview"));
        ByObject.Remove(_delegate);
        ByObject.Remove(_webView);
        ByObject.Remove(_clip);
        ByObject.Remove(_before);
        ByObject.Remove(_after);
        Objc.Release(ref _before);
        Objc.Release(ref _after);
        Objc.Release(ref _webView);
        Objc.Release(ref _clip);
        Objc.Release(ref _delegate);
        Objc.PoolPop(pool);
    }

    // ---- Classes of gpu-cs's own ---------------------------------------------------------------------------------

    // WKWebView, told as AppKit focuses it and as it opens its context menu.
    private static nint ViewClass()
    {
        if (s_viewClass != 0)
        {
            return s_viewClass;
        }

        nint type = Objc.NewClass("WKWebView", "GpuCsWebView");
        Objc.AddMethod(
            type, "willOpenMenu:withEvent:", (delegate* unmanaged<nint, nint, nint, nint, void>)&WillOpenMenu, "v@:@@");
        Objc.AddMethod(type, "becomeFirstResponder", (delegate* unmanaged<nint, nint, byte>)&BecameFocused, "c@:");
        Objc.AddMethod(type, "acceptsFirstMouse:", (delegate* unmanaged<nint, nint, nint, byte>)&Yes, "c@:@");
        Objc.Register(type);
        return s_viewClass = type;
    }

    [UnmanagedCallersOnly]
    private static byte BecameFocused(nint self, nint selector)
    {
        byte taken = (byte)Objc.SendSuper(self, Objc.Class("WKWebView"), selector);
        if (taken != 0 && Of(self) is { } page)
        {
            page.Tell(NativeViewNews.Focused);
        }

        return taken;
    }

    [UnmanagedCallersOnly]
    private static byte Yes(nint self, nint selector, nint argument) => 1;

    // The clip: flipped as the window's view is, and letting the clicks under the app's popups through to it.
    private static nint ClipClass()
    {
        if (s_clipClass != 0)
        {
            return s_clipClass;
        }

        nint type = Objc.NewClass("NSView", "GpuCsWebClip");
        Objc.AddMethod(type, "isFlipped", (delegate* unmanaged<nint, nint, byte>)&Always, "c@:");
        Objc.AddMethod(type, "hitTest:", (delegate* unmanaged<nint, nint, NSPoint, nint>)&HitTest, "@@:{CGPoint=dd}");
        Objc.Register(type);
        return s_clipClass = type;
    }

    [UnmanagedCallersOnly]
    private static byte Always(nint self, nint selector) => 1;

    // The point is in the window's view, the clip's superview, where the covers are.
    [UnmanagedCallersOnly]
    private static nint HitTest(nint self, nint selector, NSPoint point)
    {
        if (Of(self) is { } page && page.Covered(point))
        {
            return 0;
        }

        return Objc.SendSuper(self, Objc.Class("NSView"), selector, point);
    }

    // An edge of the page in the key view loop: reaching it is Tab going out of the page.
    private static nint EdgeClass()
    {
        if (s_edgeClass != 0)
        {
            return s_edgeClass;
        }

        nint type = Objc.NewClass("NSView", "GpuCsWebEdge");
        Objc.AddMethod(type, "acceptsFirstResponder", (delegate* unmanaged<nint, nint, byte>)&Always, "c@:");
        Objc.AddMethod(type, "canBecomeKeyView", (delegate* unmanaged<nint, nint, byte>)&Always, "c@:");
        Objc.AddMethod(type, "becomeFirstResponder", (delegate* unmanaged<nint, nint, byte>)&EdgeReached, "c@:");
        Objc.Register(type);
        return s_edgeClass = type;
    }

    [UnmanagedCallersOnly]
    private static byte EdgeReached(nint self, nint selector)
    {
        Of(self)?.LeftBy(self);
        return 1;
    }

    // CoreGraphics' paths, for the clip's mask.
    private static class Graphics
    {
        private static readonly nint Library =
            NativeLibrary.Load("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics");

        private static readonly delegate* unmanaged<nint> Create =
            (delegate* unmanaged<nint>)NativeLibrary.GetExport(Library, "CGPathCreateMutable");

        private static readonly delegate* unmanaged<nint, void*, NSRect, void> Add =
            (delegate* unmanaged<nint, void*, NSRect, void>)NativeLibrary.GetExport(Library, "CGPathAddRect");

        private static readonly delegate* unmanaged<nint, void> Free =
            (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(Library, "CGPathRelease");

        public static nint CreatePath() => Create();

        public static void AddRect(nint path, void* transform, NSRect rect) => Add(path, transform, rect);

        public static void Release(nint path) => Free(path);
    }
}
