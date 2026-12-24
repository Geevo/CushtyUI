using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using CushtyUI.Rendering;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// A WebKitGTK page drawn in an element's hole: a window of the engine's toolkit in the app's compositor, its frames
/// the renderer draws (<see cref="NativeViewPresentation.Frames"/>). Called on the app thread; the toolkit's calls are
/// made on its thread, and what the engine says comes back to the app's.
/// </summary>
internal sealed unsafe partial class LinuxWebView : IWebView, INativeViewInput
{
    private static int s_count;

    private readonly IPlatformWindow _window;
    private readonly IWebViewEvents _events;
    private readonly WebViewSettings _settings;
    private readonly SynchronizationContext? _app;
    private readonly WebCompositor _compositor;
    private readonly WebSurface _surface;
    private readonly nint _windowKey;
    private readonly nint _self;
    private INativeViewSite? _site;
    private int _news; // NativeViewNews, set from any thread
    private int _posted;
    private int _hole;
    private bool _disposed;
    private string _title = ""; // the page's, on the app's thread

    // The toolkit's thread only.
    private nint _gtkWindow, _view;

    public LinuxWebView(WebCompositor compositor, IPlatformWindow window, IWebViewEvents events,
        WebViewSettings settings)
    {
        _window = window;
        _events = events;
        _settings = settings;
        _app = SynchronizationContext.Current;
        _windowKey = window.GetNativeSurface().Window;
        _self = (nint)GCHandle.Alloc(this, GCHandleType.Weak);
        string token = $"CushtyUI page {Interlocked.Increment(ref s_count)}";
        _compositor = compositor;
        _surface = new WebSurface(compositor, token, FrameArrived)
        {
            CursorAsked = AskedForCursor,
            TextAsked = AskedForText,
            ClipboardSet = PageCopied,
            ClipboardAsked = PagePastes,
        };
        _surface.Size = (300, 150, Math.Max(1, (int)MathF.Ceiling(window.Scale)));
        WebKitGtk.Start(compositor);
        WebKitGtk.Invoke(() => Make(compositor));
    }

    public NativeViewPresentation Presentation => NativeViewPresentation.Frames;

    public WebViewFeatures Features
    {
        get
        {
            WebViewFeatures features = WebViewFeatures.Find | WebViewFeatures.Zoom | WebViewFeatures.Mute
                | WebViewFeatures.SaveAsPdf | WebViewFeatures.Cookies | WebViewFeatures.ClearData
                | WebViewFeatures.Favicon | WebViewFeatures.Print;
            features |= (_settings.Asks & WebAsks.ContextMenu) != 0 ? WebViewFeatures.ContextMenu : 0;
            return _settings.AppPages != null ? features | WebViewFeatures.AppPages : features;
        }
    }

    // ---- The toolkit's thread ------------------------------------------------

    private void Make(WebCompositor compositor)
    {
        if (WebKitGtk.Failure is { } failure)
        {
            OnApp(view => view._events.Failed(failure));
            return;
        }

        if (_disposed)
        {
            return;
        }

        nint gtk = WebKitGtk.Gtk;
        compositor.Expect(_surface);
        _gtkWindow = WebKitGtk.GtkVersion == 4
            ? ((delegate* unmanaged<nint>)WebKitGtk.Export(gtk, "gtk_window_new"))()
            : ((delegate* unmanaged<int, nint>)WebKitGtk.Export(gtk, "gtk_window_new"))(0);
        fixed (byte* title = Utf8(_surface.Token))
        {
            ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(gtk, "gtk_window_set_title"))(_gtkWindow, title);
        }

        ((delegate* unmanaged<nint, int, void>)WebKitGtk.Export(gtk, "gtk_window_set_decorated"))(_gtkWindow, 0);
        (int width, int height, _) = _surface.Size;
        ((delegate* unmanaged<nint, int, int, void>)WebKitGtk.Export(gtk, "gtk_window_set_default_size"))(
            _gtkWindow, width, height);
        _view = NewView();
        if (WebKitGtk.GtkVersion == 4)
        {
            ((delegate* unmanaged<nint, nint, void>)WebKitGtk.Export(gtk, "gtk_window_set_child"))(_gtkWindow, _view);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(gtk, "gtk_window_present"))(_gtkWindow);
        }
        else
        {
            ((delegate* unmanaged<nint, nint, void>)WebKitGtk.Export(gtk, "gtk_container_add"))(_gtkWindow, _view);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(gtk, "gtk_widget_show_all"))(_gtkWindow);
        }

        WebKitGtk.Focus(_view);
        SetUp();
        HearFeatures();
        HearDownloads();
        HearRequests();
        HearData();
        Connect(_view, "load-changed", (nint)(delegate* unmanaged<nint, int, nint, void>)&LoadChanged);
        Connect(_view, "notify::title", (nint)(delegate* unmanaged<nint, nint, nint, void>)&TitleChanged);
        Connect(_view, "notify::uri", (nint)(delegate* unmanaged<nint, nint, nint, void>)&AddressChanged);
        OnApp(view => view._events.Started());
    }

    private static LinuxWebView? Of(nint self) => GCHandle.FromIntPtr(self).Target as LinuxWebView;

    [UnmanagedCallersOnly]
    private static void LoadChanged(nint view, int loadEvent, nint self)
    {
        const int Started = 0, Finished = 3;
        if (Of(self) is not { } page || loadEvent is not (Started or Finished))
        {
            return;
        }

        bool loading = loadEvent == Started;
        if (page._errorPage)
        {
            page._errorPage = loading; // its start and finish are the engine's, the failure already told
            return;
        }

        string? error = loading ? null : page._loadError;
        page._errorPage = error != null;
        page._loadError = null;
        page.OnApp(view => view._events.LoadingChanged(loading, error));
        if (!loading)
        {
            page.TellHistory();
        }
    }

    [UnmanagedCallersOnly]
    private static void TitleChanged(nint view, nint spec, nint self)
    {
        if (Of(self) is { } page)
        {
            string title = Text(WebKitGtk.WebKit, "webkit_web_view_get_title", view);
            page.OnApp(view =>
            {
                view._title = title;
                view._events.TitleChanged(title);
            });
        }
    }

    [UnmanagedCallersOnly]
    private static void AddressChanged(nint view, nint spec, nint self)
    {
        if (Of(self) is { } page)
        {
            string address = Text(WebKitGtk.WebKit, "webkit_web_view_get_uri", view);
            page.OnApp(view => view._events.AddressChanged(address));
        }
    }

    private static string Text(nint library, string function, nint view) =>
        Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)WebKitGtk.Export(library, function))(view)) ?? "";

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    // Calls the view's engine on its thread, once it's made.
    private void OnView(Action<nint> call) => WebKitGtk.Invoke(() =>
    {
        if (_view != 0 && !_disposed)
        {
            call(_view);
        }
    });

    private void CallText(string function, string text) => OnView(view =>
    {
        fixed (byte* utf8 = Utf8(text))
        {
            ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(WebKitGtk.WebKit, function))(view, utf8);
        }
    });

    private void Call(string function) =>
        OnView(view => ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.WebKit, function))(view));

    // ---- Back to the app's thread --------------------------------------------

    private void OnApp(Action<LinuxWebView> work)
    {
        if (_app == null)
        {
            work(this);
            return;
        }

        Action run = () =>
        {
            if (!_disposed)
            {
                work(this);
                Tell(NativeViewNews.Changed); // the element's message, and a render
            }
        };
        _app.Post(static state => ((Action)state!)(), run);
    }

    // A frame came in the compositor: the window draws again, and nothing is rendered for it.
    private void FrameArrived()
    {
        Interlocked.Or(ref _news, (int)NativeViewNews.Drawn);
        if (Interlocked.Exchange(ref _posted, 1) == 0 && _app != null)
        {
            _app.Post(static state => ((LinuxWebView)state!).TellSite(), this);
        }
    }

    private void TellSite()
    {
        Volatile.Write(ref _posted, 0);
        _site?.HasNews();
    }

    // ---- The element ---------------------------------------------------------

    public void UseSite(INativeViewSite site) => _site = site;

    public NativeViewNews TakeNews() => (NativeViewNews)Interlocked.Exchange(ref _news, 0);

    public void Place(int visual, RectF bounds, RectF shown, ReadOnlySpan<RectF> covers, bool visible)
    {
        int hole = visible ? visual : 0;
        if (hole != _hole)
        {
            if (_hole != 0)
            {
                HolePictures.Show(_windowKey, _hole, null);
            }

            if (hole != 0)
            {
                HolePictures.Show(_windowKey, hole, _surface);
            }

            _hole = hole;
        }

        _placedAt = new Vector2(bounds.X, bounds.Y);
        if (hole != 0)
        {
            int scale = Math.Max(1, (int)MathF.Ceiling(_window.Scale));
            _surface.Size = ((int)MathF.Round(bounds.Width), (int)MathF.Round(bounds.Height), scale);
        }
    }

    public void TakeFocus(bool forward) => _compositor.Input(_surface, new PageInput(PageInputKind.Focus, Down: true));

    public void GiveUpFocus()
    {
        ReleaseKeys();
        _compositor.Input(_surface, new PageInput(PageInputKind.Focus, Down: false));
    }

    // ---- What the app asks ---------------------------------------------------

    public void Navigate(string address) => CallText("webkit_web_view_load_uri", address);

    public void ShowHtml(string html) => OnView(view =>
    {
        fixed (byte* text = Utf8(html))
        {
            var load = (delegate* unmanaged<nint, byte*, byte*, void>)
                WebKitGtk.Export(WebKitGtk.WebKit, "webkit_web_view_load_html");
            load(view, text, null);
        }
    });

    public void GoBack() => Call("webkit_web_view_go_back");

    public void GoForward() => Call("webkit_web_view_go_forward");

    public void Reload() => Call("webkit_web_view_reload");

    public void Stop() => Call("webkit_web_view_stop_loading");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hole != 0)
        {
            HolePictures.Show(_windowKey, _hole, null);
            _hole = 0;
        }

        WebKitGtk.Invoke(() =>
        {
            StopHearingDownloads();
            ForgetView();
            if (_gtkWindow != 0)
            {
                string destroy = WebKitGtk.GtkVersion == 4 ? "gtk_window_destroy" : "gtk_widget_destroy";
                ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.Gtk, destroy))(_gtkWindow);
                _gtkWindow = _view = 0;
            }

            GCHandle.FromIntPtr(_self).Free();
        });
    }
}
