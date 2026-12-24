using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// A WKWebView in an element's rectangle (<see cref="CocoaWebViews"/>): a view of the engine's own in a clipping
/// view of CushtyUI's, in the window's view between its layers (<see cref="CocoaLayers"/>), so what the app draws over
/// the page (popups, a dialog's scrim, shadows) shows over it. Called on the main thread, the app's, where WebKit's
/// delegates answer too.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed unsafe partial class CocoaWebView : IWebView
{
    // Each object of CushtyUI's own a page has (its delegate, view, clip and key view edges): the page it's for.
    private static readonly Dictionary<nint, CocoaWebView> ByObject = [];
    private static nint s_delegateClass, s_viewClass, s_clipClass, s_edgeClass;

    private readonly CocoaWindow _window;
    private readonly IWebViewEvents _events;
    private readonly WebViewSettings _settings;
    private nint _webView, _clip, _delegate, _before, _after;
    private INativeViewSite? _site;
    private NativeViewNews _news;
    private bool _visible, _closed, _underModal;
    private NSRect _shownFrame, _pageFrame;
    private int _coversHash;
    private RectF[] _covers = [];
    private Vector2 _placedAt;
    private nint[] _tracking = []; // WebKit's tracking areas, taken off the page while a dialog is over it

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

    public NativeViewPresentation Presentation => NativeViewPresentation.Layered;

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
        CocoaLayers layers = CocoaLayers.For(_window);
        const nint Below = -1; // NSWindowBelow
        Objc.Call(_window.View, Sel("addSubview:positioned:relativeTo:"), _clip, Below, layers.Over);
        layers.AddView();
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

        // The clip is the part shown, in the window's view (flipped, in points: CushtyUI's logical pixels); the page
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

        if (coversHash != _coversHash)
        {
            _coversHash = coversHash;
            _covers = covers.ToArray(); // where the page takes no click
        }

        Show(true);
    }

    // A dialog over the page holds the input: AppKit's clicks and wheel go to the window's view (the hit test), and
    // the keyboard leaves the page.
    public void UnderModal(bool under)
    {
        if (under == _underModal)
        {
            return;
        }

        _underModal = under;
        if (_webView == 0)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        if (under)
        {
            GiveUpFocus();
            PointerGone();
            TakeTracking();
        }
        else
        {
            GiveTrackingBack();
        }

        Objc.PoolPop(pool);
    }

    // WebKit follows the pointer by tracking areas of its own, which the hit test doesn't stop: it's told the pointer
    // moved off the page and left it, so nothing in it stays hovered.
    private void PointerGone()
    {
        nint window = Objc.Send(_window.View, Sels.Window);
        if (window == 0)
        {
            return;
        }

        nint number = Objc.Send(window, Sel("windowNumber"));
        var away = new NSPoint(-10000, -10000);
        var mouse = (delegate* unmanaged<nint, nint, nint, NSPoint, nuint, double, nint, nint, nint, nint, float, nint>)
            Objc.SendAddress;
        const nint Moved = 5; // NSEventTypeMouseMoved
        nint moved = mouse(
            Objc.Class("NSEvent"),
            Sel("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:"
                + "pressure:"),
            Moved, away, 0, 0, number, 0, 0, 0, 0);
        if (moved != 0)
        {
            Objc.Call(_webView, Sel("mouseMoved:"), moved);
        }

        var enterExit = (delegate* unmanaged<nint, nint, nint, NSPoint, nuint, double, nint, nint, nint, nint, nint,
            nint>)Objc.SendAddress;
        const nint Exited = 9; // NSEventTypeMouseExited
        nint exited = enterExit(
            Objc.Class("NSEvent"),
            Sel("enterExitEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:"
                + "trackingNumber:userData:"),
            Exited, away, 0, 0, number, 0, 0, 0, 0);
        if (exited != 0)
        {
            Objc.Call(_webView, Sel("mouseExited:"), exited);
        }
    }

    // The page's tracking areas off it till the dialog closes, so no move, entry or exit reaches WebKit; then back.
    private void TakeTracking()
    {
        nint areas = Objc.Send(_webView, Sel("trackingAreas"));
        int count = (int)Objc.Send(areas, Sel("count"));
        _tracking = new nint[count];
        for (int i = 0; i < count; i++)
        {
            _tracking[i] = Objc.Retain(Objc.Send(areas, Sel("objectAtIndex:"), i));
        }

        foreach (nint area in _tracking)
        {
            Objc.Call(_webView, Sel("removeTrackingArea:"), area);
        }
    }

    private void GiveTrackingBack()
    {
        for (int i = 0; i < _tracking.Length; i++)
        {
            Objc.Call(_webView, Sel("addTrackingArea:"), _tracking[i]);
            Objc.Release(ref _tracking[i]);
        }

        _tracking = [];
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

    private static bool Same(NSRect rect, NSRect other) =>
        rect.X == other.X && rect.Y == other.Y && rect.Width == other.Width && rect.Height == other.Height;

    // Whether a point in the window's view is under one of the app's popups, or anywhere while a dialog is open over
    // the page: the page takes no click or wheel there.
    private bool Covered(NSPoint point)
    {
        if (_underModal)
        {
            return true;
        }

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
        if (_webView == 0 || !_visible || _underModal)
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
        GiveTrackingBack();
        Objc.Call(_clip, Sel("removeFromSuperview"));
        _window.Layers?.RemoveView();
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

    // ---- Classes of CushtyUI's own ---------------------------------------------------------------------------------

    // WKWebView, told as AppKit focuses it and as it opens its context menu.
    private static nint ViewClass()
    {
        if (s_viewClass != 0)
        {
            return s_viewClass;
        }

        nint type = Objc.NewClass("WKWebView", "CushtyWebView");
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

        nint type = Objc.NewClass("NSView", "CushtyWebClip");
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

        nint type = Objc.NewClass("NSView", "CushtyWebEdge");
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
}
