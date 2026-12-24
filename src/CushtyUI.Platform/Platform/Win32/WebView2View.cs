using System.Numerics;
using System.Runtime.InteropServices;
using static CushtyUI.Platform.Win32.WebView2Com;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// A web page in a window of CushtyUI's own, drawn by WebView2 in one of two ways.
/// <para>Into the window's layers (<see cref="CompositionLayers"/>), with WebView2's composition controller: the page
/// is a visual between what the window draws under it and what it draws over it, clipped to the element's rounded
/// corners and its scrollers, faded and moved with it frame by frame, so popups, their shadows and a dialog's scrim
/// show over it. The window carries the mouse, touch, the cursor and drags to it (<see cref="IComposedView"/>); the
/// keyboard and the input method reach the engine's own window, which takes the focus as a child window does.</para>
/// <para>Or, where the renderer can't draw into layers, in a child window: its own, placed where the element is and
/// cut to what its scrollers leave and round the popups over it, with WebView2's controller inside, the page sized to
/// the whole element. Input, the focus, the input method and drag and drop are the system's there.</para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed unsafe partial class WebView2View : IWebView, IComposedView, IChildView
{
    public NativeViewPresentation Presentation =>
        _layers != null ? NativeViewPresentation.Layered : NativeViewPresentation.Window;

    // IIDs of the interfaces asked for, and of the handlers made (each answers to its own).
    private static readonly Guid ControllerCompleted = new("6c4819f3-c9b7-4260-8127-c9f5bde7f68c");
    private static readonly Guid Controller2 = new("c979903e-d4ca-4228-92eb-47ee3fa96eab");
    private static readonly Guid WebView4 = new("20d02d59-6df2-42dc-bd06-f98a694b1302");
    private static readonly Guid WebView13 = new("f75f09a8-667e-4983-88d6-c8773f315e84");
    private static readonly Guid WebView18 = new("7a626017-28be-49b2-b865-3ba2b3522d90");
    private static readonly Guid NavigationStartingHandler = new("9adbe429-f36d-432b-9ddc-f8881fbd76e3");
    private static readonly Guid NavigationCompletedHandler = new("d33a35bf-1c49-4f98-93ab-006e0533fe1c");
    private static readonly Guid SourceChangedHandler = new("3c067f9f-5388-4772-8b48-79f7ef1ab37c");
    private static readonly Guid HistoryChangedHandler = new("c79a420c-efd9-4058-9295-3e8b4bcab645");
    private static readonly Guid TitleChangedHandler = new("f5f2b923-953e-4042-9f95-f3a118e1afd4");
    private static readonly Guid MessageHandler = new("57213f19-00e6-49fa-8e07-898ea01ecbd2");
    private static readonly Guid NewWindowHandler = new("d4c185fe-c81c-4989-97af-2d3fa7ab5651");
    private static readonly Guid MoveFocusHandler = new("69035451-6dc7-4cb8-9bce-b2bd70ad289f");
    private static readonly Guid FocusHandler = new("05ea24bd-6452-4926-9014-4b82b498135d");
    private static readonly Guid AcceleratorHandler = new("b29c7e28-fa79-41a8-8e44-65811c76dcb2");
    private static readonly Guid ProcessFailedHandler = new("79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1");
    private static readonly Guid DownloadHandler = new("efedc989-c396-41ca-83f7-07f845a55724");
    private static readonly Guid ExternalSchemeHandler = new("74f712e0-8165-43a9-a13f-0cce597e75df");
    private static readonly Guid ScriptAddedHandler = new("b99369f3-9b11-47b5-bc6f-8e7895fcea17");
    private static readonly Guid ScriptRunHandler = new("49511172-cc67-4bca-9923-137112f4c4cc");

    // Slots, as WebView2.idl lays each interface out.
    private const int CreateControllerSlot = 3; // ICoreWebView2Environment
    private const int PutVisibleSlot = 4, PutBoundsSlot = 6, MoveFocusSlot = 12, AddMoveFocusSlot = 13; // Controller
    private const int AddGotFocusSlot = 15, AddAcceleratorSlot = 19, PositionChangedSlot = 23, CloseSlot = 24;
    private const int GetWebViewSlot = 25, PutBackgroundSlot = 27; // Controller, Controller2
    private const int GetSettingsSlot = 3, GetSourceSlot = 4, NavigateSlot = 5, NavigateToStringSlot = 6; // WebView
    private const int AddNavigationStartingSlot = 7, AddSourceChangedSlot = 11, AddHistoryChangedSlot = 13;
    private const int AddNavigationCompletedSlot = 15, AddProcessFailedSlot = 25, AddScriptSlot = 27;
    private const int RunScriptSlot = 29, ReloadSlot = 31, PostStringSlot = 33, AddMessageSlot = 34;
    private const int CanGoBackSlot = 38, CanGoForwardSlot = 39, GoBackSlot = 40, GoForwardSlot = 41, StopSlot = 43;
    private const int AddNewWindowSlot = 44, AddTitleChangedSlot = 46, GetTitleSlot = 48;
    private const int AddDownloadSlot = 75, GetProfileSlot = 105, AddExternalSchemeSlot = 117; // WebView 4, 13, 18
    private const int PutColorSchemeSlot = 9; // Profile
    private const int PutScriptsSlot = 4, PutMessagesSlot = 6, PutStatusBarSlot = 10, PutDevToolsSlot = 12; // Settings
    private const int PutContextMenusSlot = 14, PutHostObjectsSlot = 16;

    // The page's side of the message bridge: cushtyui.postMessage(text) and cushtyui's message events, over WebView2's
    // own.
    private const string Bridge = """
        (() => {
          const host = window.chrome && window.chrome.webview;
          if (!host || window.cushtyui) return;
          const target = new EventTarget();
          const cushtyui = {
            postMessage: text => host.postMessage(String(text)),
            addEventListener: (type, listener) => target.addEventListener(type, listener),
            removeEventListener: (type, listener) => target.removeEventListener(type, listener),
            onmessage: null,
          };
          host.addEventListener('message', event => {
            const message = new MessageEvent('message', { data: event.data });
            target.dispatchEvent(message);
            if (typeof cushtyui.onmessage === 'function') cushtyui.onmessage(message);
          });
          Object.defineProperty(window, 'cushtyui', { value: Object.freeze(cushtyui) });
        })();
        """;

    private static readonly Dictionary<nint, WebView2View> Containers = [];
    private static ushort s_class;

    private readonly Win32Window _window;
    private readonly IWebViewEvents _events;
    private readonly WebViewSettings _settings;
    private nint _container; // the child window the controller is in, when not drawn in the window's layers
    private CompositionLayers? _layers; // the window's layers it's drawn in, or null for a child window
    private nint _controller;
    private nint _webView;
    private INativeViewSite? _site;
    private NativeViewNews _news;
    private bool _closed;
    private nint _environment; // the process's, kept by the runtime: a busy start is tried again from it
    private int _tries;
    private bool? _dark;
    private string? _failedAddress, _failedError; // the last page that failed, and why
    // As the engine last said, each read again with none made while unchanged.
    private string? _starting, _address, _title, _message;

    // What was last placed, in the window's pixels, so an unchanged place does nothing.
    private NativeRect _shown, _page;
    private int _coversHash;
    private bool _visible;

    public WebView2View(
        Win32Window window, IWebViewEvents events, WebViewSettings settings, string library, CompositionLayers? layers)
    {
        _window = window;
        _events = events;
        _settings = settings;
        _dark = settings.Dark;
        if (layers != null)
        {
            _layers = layers;
            _pageVisual = layers.AddView(this);
            window.AddComposed(this);
        }
        else
        {
            MakeWindow();
        }

        string folder = settings.DataFolder ?? WebView2Runtime.DefaultDataFolder();
        WebView2Runtime.WhenStarted(library, folder, EnvironmentReady);
    }

    private void EnvironmentReady(nint environment, string? failed)
    {
        if (_closed)
        {
            return;
        }

        if (environment == 0)
        {
            Fail(failed ?? "The WebView2 runtime didn't start.");
            return;
        }

        _environment = environment;
        MakeController();
    }

    private void MakeController()
    {
        nint environment = _environment;
        if (_layers != null && MakeComposed(environment))
        {
            return;
        }

        nint handler = NewHandler(ControllerCompleted, ControllerMade);
        int result = CallPointers(environment, CreateControllerSlot, _container, handler);
        Release(handler);
        if (result != Ok)
        {
            Fail($"The web view couldn't be made (0x{result:X8}).");
        }
    }

    private int ControllerMade(nint result, nint controller)
    {
        if ((int)result != Ok || controller == 0)
        {
            FailToMake((int)result);
            return Ok;
        }

        if (_closed)
        {
            _ = Call(controller, CloseSlot);
            return Ok;
        }

        AddRef(controller);
        _controller = controller;
        Begin();
        return Ok;
    }

    // The controller is made: the page set up and shown where it was last placed.
    private void Begin()
    {
        _webView = GetPointer(_controller, GetWebViewSlot);
        if (_webView == 0)
        {
            Fail("The web view couldn't be made.");
            return;
        }

        Configure();
        Listen();
        PlaceContainer(_visible, force: true); // placed as last asked, now there's a controller to place
        Tell(NativeViewNews.Changed);
        _events.Started();
    }

    // What untrusted content may do: scripts as the app says, the bridge, no host objects, the status bar off, the
    // developer tools and the context menu as the app says, the page dark or light as the app is.
    private void Configure()
    {
        nint settings = GetPointer(_webView, GetSettingsSlot);
        if (settings != 0)
        {
            _ = CallInt(settings, PutScriptsSlot, _settings.Scripts ? 1 : 0);
            _ = CallInt(settings, PutMessagesSlot, 1);
            _ = CallInt(settings, PutStatusBarSlot, 0);
            _ = CallInt(settings, PutDevToolsSlot, _settings.DevTools ? 1 : 0);
            _ = CallInt(settings, PutContextMenusSlot, _settings.ContextMenu ? 1 : 0);
            _ = CallInt(settings, PutHostObjectsSlot, 0);
            UseUserAgent(settings);
            Release(settings);
        }

        nint added = NewHandler(ScriptAddedHandler, static (_, _) => Ok);
        _ = CallTextHandler(_webView, AddScriptSlot, Bridge, added);
        Release(added);
        AddStartScript();
        UseColorScheme();
    }

    private void UseColorScheme()
    {
        nint webView13 = Query(_webView, WebView13);
        if (webView13 == 0)
        {
            return;
        }

        nint profile = GetPointer(webView13, GetProfileSlot);
        if (profile != 0)
        {
            const int Auto = 0, Light = 1, Dark = 2;
            int scheme = _dark switch
            {
                true => Dark,
                false => Light,
                null => Auto,
            };
            _ = CallInt(profile, PutColorSchemeSlot, scheme);
            Release(profile);
        }

        Release(webView13);
    }

    private void Listen()
    {
        AddHandler(_webView, AddNavigationStartingSlot, NavigationStartingHandler, NavigationStarting);
        AddHandler(_webView, AddNavigationCompletedSlot, NavigationCompletedHandler, NavigationCompleted);
        AddHandler(_webView, AddSourceChangedSlot, SourceChangedHandler, (_, _) => AddressChanged());
        AddHandler(_webView, AddHistoryChangedSlot, HistoryChangedHandler, (_, _) => HistoryChanged());
        AddHandler(_webView, AddTitleChangedSlot, TitleChangedHandler, (_, _) => TitleChanged());
        AddHandler(_webView, AddMessageSlot, MessageHandler, MessageReceived);
        AddHandler(_webView, AddNewWindowSlot, NewWindowHandler, NewWindowRequested);
        AddHandler(_webView, AddProcessFailedSlot, ProcessFailedHandler, ProcessFailed);
        AddHandler(_controller, AddMoveFocusSlot, MoveFocusHandler, MoveFocusRequested);
        AddHandler(_controller, AddGotFocusSlot, FocusHandler, GotFocus);
        AddHandler(_controller, AddAcceleratorSlot, AcceleratorHandler, AcceleratorKeyPressed);
        nint webView4 = Query(_webView, WebView4);
        if (webView4 != 0)
        {
            AddHandler(webView4, AddDownloadSlot, DownloadHandler, DownloadStarting);
            Release(webView4);
        }

        nint webView18 = Query(_webView, WebView18);
        if (webView18 != 0)
        {
            AddHandler(webView18, AddExternalSchemeSlot, ExternalSchemeHandler, ExternalSchemeLaunching);
            Release(webView18);
        }

        ListenForRequests();
    }

    // What the page does -------------------------------------------------------------------------------------------

    private int NavigationStarting(nint sender, nint args)
    {
        const int UriSlot = 3, ByUserSlot = 4, CancelSlot = 8;
        string address = GetText(args, UriSlot, _starting) ?? ""; // a page of text comes as its data: address
        _starting = address;
        bool byUser = GetInt(args, ByUserSlot) != 0;
        bool allowed = _settings.Allows(address);
        bool asked = allowed || _settings.IsOwnScheme(address);
        if (!asked || !_events.NavigationStarting(address, byUser, NavigationKindOf(args)) || !allowed)
        {
            _ = CallInt(args, CancelSlot, 1);
            if (!asked && byUser && address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                Win32Urls.Open(address); // a mail link clicked goes to the mail app
            }

            return Ok;
        }

        _downloaded = false;
        _events.LoadingChanged(true, null);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private int NavigationCompleted(nint sender, nint args)
    {
        const int SuccessSlot = 3, StatusSlot = 4;
        const int Aborted = 9;
        bool success = GetInt(args, SuccessSlot) != 0;
        int status = GetInt(args, StatusSlot);
        string? address = Source();
        _address = address;
        string? error = success || _downloaded ? null : ErrorText(status); // a link to a file ends as a download
        _downloaded = false;

        // The engine's error page tries a site it couldn't reach again by itself, each try cut short: what went
        // wrong is still what the first try said.
        bool retried = !success && status == Aborted && _failedAddress != null && _failedAddress == address;
        if (retried)
        {
            error = _failedError;
        }

        _failedAddress = success ? null : address;
        _failedError = error;
        _events.LoadingChanged(false, error);
        HistoryChanged();
        return Ok;
    }

    // COREWEBVIEW2_WEB_ERROR_STATUS in words; a navigation stopped (by the app, Stop, or another) is no error.
    private static string? ErrorText(int status) => status switch
    {
        >= 1 and <= 5 => "The site's certificate isn't valid.",
        6 or 12 => "The site can't be reached.",
        7 => "The site took too long to answer.",
        9 or 10 or 11 => "The connection was lost.",
        13 => "The site's address wasn't found.",
        14 => null,
        17 or 18 => "The site asks to sign in.",
        _ => "The page couldn't be loaded.",
    };

    private int AddressChanged()
    {
        if (Source() is { } address)
        {
            _address = address;
            _events.AddressChanged(address);
            Tell(NativeViewNews.Changed);
        }

        return Ok;
    }

    // The page's address; a page shown from text, which the engine gives none once reloaded, at about:blank.
    private string? Source()
    {
        string? address = GetText(_webView, GetSourceSlot, _address);
        return address is { Length: 0 } ? "about:blank" : address;
    }

    private int HistoryChanged()
    {
        bool back = GetInt(_webView, CanGoBackSlot) != 0;
        bool forward = GetInt(_webView, CanGoForwardSlot) != 0;
        _events.HistoryChanged(back, forward);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private int TitleChanged()
    {
        _title = GetText(_webView, GetTitleSlot, _title) ?? "";
        _events.TitleChanged(_title);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private int MessageReceived(nint sender, nint args)
    {
        const int TextSlot = 5;
        if (GetText(args, TextSlot, _message) is { } text)
        {
            _message = text; // a page saying the same again makes no new string
            _events.MessageReceived(text);
            Tell(NativeViewNews.Changed);
        }

        return Ok;
    }

    // A new window is never opened: the app takes it, or a web or mail address the person clicked goes to the
    // system's browser.
    private int NewWindowRequested(nint sender, nint args)
    {
        const int UriSlot = 3, HandledSlot = 6, ByUserSlot = 8;
        string address = GetText(args, UriSlot) ?? "";
        bool byUser = GetInt(args, ByUserSlot) != 0;
        _ = CallInt(args, HandledSlot, 1);
        if (!_events.NewWindowRequested(address) && byUser && Links.CanOpen(address))
        {
            Win32Urls.Open(address);
        }

        Tell(NativeViewNews.Changed);
        return Ok;
    }

    // A scheme the system would hand to another program (an iframe's or a script's): never, unless the app named it.
    private int ExternalSchemeLaunching(nint sender, nint args)
    {
        const int UriSlot = 3, CancelSlot = 7;
        string address = GetText(args, UriSlot) ?? "";
        _ = CallInt(args, CancelSlot, 1);
        if (_settings.IsOwnScheme(address))
        {
            _ = _events.NavigationStarting(address, byUser: true, WebNavigationKind.New);
            Tell(NativeViewNews.Changed);
        }

        return Ok;
    }

    private int ProcessFailed(nint sender, nint args)
    {
        const int KindSlot = 3;
        const int BrowserExited = 0;
        if (GetInt(args, KindSlot) == BrowserExited)
        {
            Fail("The web view's engine stopped.");
            return Ok;
        }

        const int RenderExited = 1, RenderUnresponsive = 2;
        if (GetInt(args, KindSlot) is RenderExited or RenderUnresponsive)
        {
            _events.PageCrashed();
            Tell(NativeViewNews.Changed);
        }

        return Ok;
    }

    // Tab or Shift+Tab past the page's ends: the keyboard comes back to the window, which moves the focus on.
    private int MoveFocusRequested(nint sender, nint args)
    {
        const int ReasonSlot = 3, HandledSlot = 5;
        const int Next = 1, Previous = 2;
        int reason = GetInt(args, ReasonSlot);
        if (reason is not (Next or Previous))
        {
            return Ok;
        }

        _ = CallInt(args, HandledSlot, 1);
        Win32.SetFocus(_window.NativeHandle);
        Tell(reason == Next ? NativeViewNews.LeftForward : NativeViewNews.LeftBackward);
        return Ok;
    }

    // A key the window binds (a shortcut of the app's, Ctrl+L to the address, say) goes to the window, not the page.
    private int AcceleratorKeyPressed(nint sender, nint args)
    {
        const int KindSlot = 3, KeySlot = 4, ParameterSlot = 5, HandledSlot = 8;
        const int KeyDown = 0, SystemKeyDown = 2;
        int kind = GetInt(args, KindSlot, -1);
        if (_site == null || kind is not (KeyDown or SystemKeyDown))
        {
            return Ok;
        }

        int virtualKey = GetInt(args, KeySlot);
        nint parameter = GetInt(args, ParameterSlot);
        int key = Win32Keys.FromVirtualKey(virtualKey, parameter);
        KeyModifiers modifiers = Win32Keys.Modifiers();
        if (key != 0 && _site.IsShortcut(key, modifiers))
        {
            _ = CallInt(args, HandledSlot, 1);
            _window.TakeKey(virtualKey, parameter);
        }

        return Ok;
    }

    private int GotFocus(nint sender, nint args)
    {
        Tell(NativeViewNews.Focused);
        return Ok;
    }

    // The engine wouldn't make the view. Busy is the data folder still held by the processes of an app just closed
    // (or killed), which go within seconds: tried again each half second for twenty.
    private void FailToMake(int result)
    {
        const int Busy = unchecked((int)0x800700AA); // HRESULT_FROM_WIN32(ERROR_BUSY)
        const int Tries = 40;
        if (result == Busy && _tries < Tries && !_closed)
        {
            _tries++;
            BusyViews.TryAgain(this);
            return;
        }

        Fail($"The web view couldn't be made (0x{result:X8}).");
    }

    // A half-second timer of the app thread's for each view to make again, which a message loop runs.
    private static class BusyViews
    {
        private static readonly Dictionary<nuint, WebView2View> Waiting = [];

        public static void TryAgain(WebView2View view)
        {
            const uint HalfSecond = 500;
            nuint timer = SetTimer(0, 0, HalfSecond, &Due);
            if (timer != 0)
            {
                Waiting[timer] = view;
            }
            else
            {
                view.Fail("The web view couldn't be made: its data folder is in use.");
            }
        }

        [UnmanagedCallersOnly]
        private static void Due(nint window, uint message, nuint timer, uint time)
        {
            _ = KillTimer(0, timer);
            if (Waiting.Remove(timer, out WebView2View? view) && !view._closed)
            {
                view.MakeController();
            }
        }
    }

    private void Fail(string reason)
    {
        _events.Failed(reason);
        Tell(NativeViewNews.Changed);
        if (_container != 0)
        {
            _ = Win32.ShowWindow(_container, 0);
        }

        LeaveLayers(); // the window drawn by its renderer alone again
    }

    // On the app thread, in the window's message loop: the window asks for the news as it goes round.
    private void Tell(NativeViewNews news)
    {
        _news |= news;
        _site?.HasNews();
        _window.WakePlain();
    }

    // What the app asks ---------------------------------------------------------------------------------------------

    public void Navigate(string address)
    {
        if (_webView != 0)
        {
            _ = CallText(_webView, NavigateSlot, address);
        }
    }

    public void ShowHtml(string html)
    {
        if (_webView != 0)
        {
            _ = CallText(_webView, NavigateToStringSlot, html);
        }
    }

    public void GoBack() => CallIfMade(GoBackSlot);

    public void GoForward() => CallIfMade(GoForwardSlot);

    public void Reload() => CallIfMade(ReloadSlot);

    public void Stop() => CallIfMade(StopSlot);

    private void CallIfMade(int slot)
    {
        if (_webView != 0)
        {
            _ = Call(_webView, slot);
        }
    }

    public void PostMessage(ReadOnlySpan<char> text)
    {
        if (_webView != 0)
        {
            _ = CallText(_webView, PostStringSlot, text);
        }
    }

    public void RunScript(string script)
    {
        if (_webView == 0)
        {
            return;
        }

        nint done = NewHandler(ScriptRunHandler, static (_, _) => Ok);
        _ = CallTextHandler(_webView, RunScriptSlot, script, done);
        Release(done);
    }

    public void SetDark(bool? dark)
    {
        _dark = dark;
        if (_webView != 0)
        {
            UseColorScheme();
        }
    }

    public NativeViewNews TakeNews()
    {
        NativeViewNews news = _news;
        _news = NativeViewNews.None;
        return news;
    }

    public void UseSite(INativeViewSite site) => _site = site;

    // Where it is -----------------------------------------------------------------------------------------------------

    public void Place(int visual, RectF bounds, RectF shown, ReadOnlySpan<RectF> covers, bool visible)
    {
        _placedAt = new Vector2(bounds.X, bounds.Y);
        if (_layers != null)
        {
            PlaceComposed(visual, bounds, shown, covers, visible);
            return;
        }

        float scale = _window.Scale;
        NativeRect shownPixels = Pixels(shown, scale);
        bool showing = visible && !_closed && shownPixels.Right > shownPixels.Left
            && shownPixels.Bottom > shownPixels.Top;
        if (!showing)
        {
            PlaceContainer(false, force: false);
            return;
        }

        // The page is the whole element, from the child window's corner, which is where its shown part starts.
        NativeRect page = Pixels(bounds, scale);
        page = new NativeRect
        {
            Left = page.Left - shownPixels.Left,
            Top = page.Top - shownPixels.Top,
            Right = page.Right - shownPixels.Left,
            Bottom = page.Bottom - shownPixels.Top,
        };
        int coversHash = HashOf(covers, scale);
        bool moved = !Same(shownPixels, _shown) || !Same(page, _page);
        bool recut = coversHash != _coversHash;
        _shown = shownPixels;
        _page = page;
        _coversHash = coversHash;
        if (moved || !_visible)
        {
            const uint NoZOrder = 0x4, NoActivate = 0x10, ShowWindow = 0x40, NoCopyBits = 0x100;
            _ = Win32.SetWindowPos(
                _container,
                0,
                shownPixels.Left,
                shownPixels.Top,
                shownPixels.Right - shownPixels.Left,
                shownPixels.Bottom - shownPixels.Top,
                NoZOrder | NoActivate | ShowWindow | NoCopyBits);
        }

        if (recut || moved)
        {
            Cut(covers, scale, shownPixels);
        }

        if (_controller != 0 && moved)
        {
            _ = PutBounds(_controller, page);
        }

        PlaceContainer(true, force: false);
    }

    private static int PutBounds(nint controller, NativeRect bounds) =>
        ((delegate* unmanaged[Stdcall]<nint, NativeRect, int>)Slot(controller, PutBoundsSlot))(controller, bounds);

    // Shown or hidden: the child window, and the controller, which stops drawing and its timers slow while hidden.
    private void PlaceContainer(bool visible, bool force)
    {
        if (visible == _visible && !force)
        {
            return;
        }

        _visible = visible;
        if (!visible && _container != 0)
        {
            _ = Win32.ShowWindow(_container, 0); // SW_HIDE
        }

        if (_controller != 0)
        {
            if (visible)
            {
                _ = PutBounds(_controller, _page);
            }

            _ = CallInt(_controller, PutVisibleSlot, visible ? 1 : 0);
        }
    }

    // The popups over the page are cut out of the child window, so they show; with none, it's whole again.
    private void Cut(ReadOnlySpan<RectF> covers, float scale, NativeRect shown)
    {
        if (covers.IsEmpty)
        {
            _ = SetWindowRgn(_container, 0, 1);
            return;
        }

        nint region = CreateRectRgn(0, 0, shown.Right - shown.Left, shown.Bottom - shown.Top);
        foreach (RectF cover in covers)
        {
            NativeRect pixels = Pixels(cover, scale);
            nint hole = CreateRectRgn(
                pixels.Left - shown.Left, pixels.Top - shown.Top, pixels.Right - shown.Left, pixels.Bottom - shown.Top);
            const int Difference = 4; // RGN_DIFF
            _ = CombineRgn(region, region, hole, Difference);
            _ = DeleteObject(hole);
        }

        _ = SetWindowRgn(_container, region, 1); // the window owns the region now
    }

    private static int HashOf(ReadOnlySpan<RectF> covers, float scale)
    {
        var hash = new HashCode();
        hash.Add(covers.Length);
        foreach (RectF cover in covers)
        {
            NativeRect pixels = Pixels(cover, scale);
            hash.Add(pixels.Left);
            hash.Add(pixels.Top);
            hash.Add(pixels.Right);
            hash.Add(pixels.Bottom);
        }

        return hash.ToHashCode();
    }

    // A rectangle in logical px in the window's pixels: its edges rounded, so two that meet still meet.
    private static NativeRect Pixels(RectF rect, float scale) => new()
    {
        Left = (int)MathF.Round(rect.X * scale),
        Top = (int)MathF.Round(rect.Y * scale),
        Right = (int)MathF.Round((rect.X + rect.Width) * scale),
        Bottom = (int)MathF.Round((rect.Y + rect.Height) * scale),
    };

    private static bool Same(NativeRect rect, NativeRect other) =>
        rect.Left == other.Left && rect.Top == other.Top && rect.Right == other.Right && rect.Bottom == other.Bottom;

    // The keyboard ---------------------------------------------------------------------------------------------------

    public void TakeFocus(bool forward)
    {
        const int Next = 1, Previous = 2;
        if (_controller != 0 && _visible)
        {
            _ = CallInt(_controller, MoveFocusSlot, forward ? Next : Previous);
        }
    }

    public void GiveUpFocus()
    {
        nint focused = Win32.GetFocus();
        nint holder = _container != 0 ? _container : _window.NativeHandle; // the engine's window is in it
        bool inside = focused == holder || (focused != 0 && Win32.IsChild(holder, focused) != 0);
        if (focused != _window.NativeHandle && inside)
        {
            Win32.SetFocus(_window.NativeHandle);
        }
    }

    public void WindowMoved()
    {
        if (_controller != 0)
        {
            _ = Call(_controller, PositionChangedSlot);
        }
    }

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        GiveUpFocus();
        Close();
        if (_container != 0)
        {
            _window.RemoveChild(this);
            _ = Win32.DestroyWindow(_container);
        }
    }

    // The controller closed and let go, as the app disposes of the view or its window closes round it.
    private void Close()
    {
        _closed = true;
        if (_controller != 0)
        {
            _ = Call(_controller, CloseSlot);
        }

        ReleaseRequests();
        Release(_webView);
        Release(_controller);
        _webView = _controller = 0;
        Containers.Remove(_container);
        LeaveLayers();
    }

    // The child window ---------------------------------------------------------------------------------------------

    private void MakeWindow()
    {
        _container = MakeContainer(_window.NativeHandle);
        Containers[_container] = this;
        _window.AddChild(this); // the keyboard in it, back to it with the window's activation, and the window moving
    }

    private static nint MakeContainer(nint parent)
    {
        const uint Child = 0x40000000, ClipChildren = 0x02000000, ClipSiblings = 0x04000000;
        nint instance = Win32.GetModuleHandleW(null);
        if (s_class == 0)
        {
            fixed (char* name = "CushtyUI web view")
            {
                var windowClass = new WindowClass
                {
                    Size = (uint)sizeof(WindowClass),
                    Procedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&ContainerProcedure,
                    Instance = instance,
                    ClassName = (nint)name,
                };
                s_class = Win32.RegisterClassExW(&windowClass);
            }
        }

        nint container = Win32.CreateWindowExW(
            0, s_class, null, Child | ClipChildren | ClipSiblings, 0, 0, 0, 0, parent, 0, instance, 0);
        if (container == 0)
        {
            throw new InvalidOperationException($"CreateWindowExW failed: error {Marshal.GetLastPInvokeError()}");
        }

        return container;
    }

    // The keyboard given to the child window itself goes on into the page.
    [UnmanagedCallersOnly]
    private static nint ContainerProcedure(nint window, uint message, nint wParam, nint lParam)
    {
        const uint SetFocusMessage = 0x0007;
        const uint Destroy = 0x0002;
        const uint EraseBackground = 0x0014;
        if (!Containers.TryGetValue(window, out WebView2View? view))
        {
            return Win32.DefWindowProcW(window, message, wParam, lParam);
        }

        if (message == SetFocusMessage && view._controller != 0)
        {
            const int Programmatic = 0;
            _ = CallInt(view._controller, MoveFocusSlot, Programmatic);
            return 0;
        }

        if (message == Destroy)
        {
            view.Close(); // the window it's in closed
        }

        if (message == EraseBackground)
        {
            return 1; // the page draws all of it
        }

        return Win32.DefWindowProcW(window, message, wParam, lParam);
    }

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    private static partial int CombineRgn(nint destination, nint first, nint second, int mode);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint handle);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowRgn(nint window, nint region, int redraw);

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(
        nint window, nuint id, uint milliseconds, delegate* unmanaged<nint, uint, nuint, uint, void> due);

    [LibraryImport("user32.dll")]
    private static partial int KillTimer(nint window, nuint id);
}
