using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

// What the view shows besides the page: its history, why a load failed, what's found in it, its zoom, its sound and
// its asking to fill the screen.
internal sealed unsafe partial class LinuxWebView
{
    // The toolkit's thread only.
    private nint _find;
    private string _findText = "";
    private int _findMatches, _findActive;
    private string? _loadError; // why the load under way failed, told as it finishes
    private bool _errorPage; // the engine's page saying why is loading: not a load of the page's

    private void HearFeatures()
    {
        nint webkit = WebKitGtk.WebKit;
        nint history = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "webkit_web_view_get_back_forward_list"))(_view);
        Connect(history, "changed", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&HistoryChanged);
        Connect(_view, "load-failed", (nint)(delegate* unmanaged<nint, int, nint, nint, nint, int>)&LoadFailed);
        _find = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_web_view_get_find_controller"))(
            _view);
        Connect(_find, "found-text", (nint)(delegate* unmanaged<nint, uint, nint, void>)&Counted);
        Connect(_find, "failed-to-find-text", (nint)(delegate* unmanaged<nint, nint, void>)&NotFound);
        Connect(_view, "notify::zoom-level", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ZoomChanged);
        Connect(_view, "notify::is-playing-audio", (nint)(delegate* unmanaged<nint, nint, nint, void>)&AudioChanged);
        Connect(_view, "notify::is-muted", (nint)(delegate* unmanaged<nint, nint, nint, void>)&AudioChanged);
        Connect(_view, "enter-fullscreen", (nint)(delegate* unmanaged<nint, nint, int>)&EnterFullScreen);
        Connect(_view, "leave-fullscreen", (nint)(delegate* unmanaged<nint, nint, int>)&LeaveFullScreen);
        UseDark(_settings.Dark);
    }

    private static bool Ask(string function, nint view) =>
        ((delegate* unmanaged<nint, int>)WebKitGtk.Export(WebKitGtk.WebKit, function))(view) != 0;

    // Back and forward, after each change to the history and each page loaded.
    private void TellHistory()
    {
        bool back = Ask("webkit_web_view_can_go_back", _view);
        bool forward = Ask("webkit_web_view_can_go_forward", _view);
        OnApp(view => view._events.HistoryChanged(back, forward));
    }

    [UnmanagedCallersOnly]
    private static void HistoryChanged(nint list, nint added, nint removed, nint self)
    {
        if (Of(self) is { _view: not 0 } page)
        {
            page.TellHistory();
        }
    }

    // A load failed: why, told as it finishes. One the app or the gate stopped, or the person did, is no failure.
    [UnmanagedCallersOnly]
    private static int LoadFailed(nint view, int loadEvent, nint address, nint error, nint self)
    {
        const int InterruptedByPolicy = 102, Cancelled = 302;
        if (Of(self) is not { } page || error == 0)
        {
            return 0;
        }

        uint domain = *(uint*)error; // a GError: its domain, code and message
        int code = *(int*)(error + 4);
        string message = Marshal.PtrToStringUTF8(*(nint*)(error + 8)) ?? "";
        nint webkit = WebKitGtk.WebKit;
        uint policy = ((delegate* unmanaged<uint>)WebKitGtk.Export(webkit, "webkit_policy_error_quark"))();
        uint network = ((delegate* unmanaged<uint>)WebKitGtk.Export(webkit, "webkit_network_error_quark"))();
        bool stopped = (domain == policy && code == InterruptedByPolicy) || (domain == network && code == Cancelled);
        page._loadError = stopped ? null : message;
        return 0; // the engine's own page says it too
    }

    // ---- Find ----------------------------------------------------------------

    public void Find(string text, bool matchCase) => OnView(_ =>
    {
        const uint CaseInsensitive = 1, WrapAround = 16, MostMatches = 1000;
        nint webkit = WebKitGtk.WebKit;
        bool searched = _findText.Length > 0;
        _findText = text;
        _findMatches = _findActive = 0;

        // The last search's marks go first. Its count comes with what it found: count_matches would mark the page
        // too, and its marks stay through the next search's, a letter's worth at a time as the text is typed.
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "webkit_find_controller_search_finish"))(_find);
        if (text.Length == 0)
        {
            if (searched)
            {
                RunScriptNow("getSelection().removeAllRanges();"); // the match shown last stays selected otherwise
            }

            OnApp(view => view._events.FindChanged(0, 0));
            return;
        }

        uint options = WrapAround | (matchCase ? 0 : CaseInsensitive);
        fixed (byte* term = Utf8(text))
        {
            ((delegate* unmanaged<nint, byte*, uint, uint, void>)WebKitGtk.Export(
                webkit, "webkit_find_controller_search"))(_find, term, options, MostMatches);
        }
    });

    // The engine says no more than which is shown: the view counts it as it steps, wrapping round.
    public void FindNext(bool forward) => OnView(_ =>
    {
        if (_findText.Length == 0 || _findMatches == 0)
        {
            return;
        }

        string function = forward ? "webkit_find_controller_search_next" : "webkit_find_controller_search_previous";
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.WebKit, function))(_find);
        int next = forward ? _findActive : _findActive + _findMatches - 2; // from 0, before wrapping round
        _findActive = (next % _findMatches) + 1;
        TellFound();
    });

    private void TellFound()
    {
        int matches = _findMatches, active = _findActive;
        OnApp(view => view._events.FindChanged(matches, active));
    }

    [UnmanagedCallersOnly]
    private static void Counted(nint controller, uint matches, nint self)
    {
        if (Of(self) is { _findText.Length: > 0 } page)
        {
            page._findMatches = (int)matches;
            page._findActive = matches == 0 ? 0 : Math.Clamp(page._findActive, 1, (int)matches);
            page.TellFound();
        }
    }

    [UnmanagedCallersOnly]
    private static void NotFound(nint controller, nint self)
    {
        if (Of(self) is { } page)
        {
            page._findMatches = page._findActive = 0;
            page.TellFound();
        }
    }

    // ---- Zoom, sound, the screen and dark ------------------------------------

    public void SetZoom(double zoom) => OnView(view =>
        ((delegate* unmanaged<nint, double, void>)WebKitGtk.Export(WebKitGtk.WebKit, "webkit_web_view_set_zoom_level"))(
            view, zoom));

    [UnmanagedCallersOnly]
    private static void ZoomChanged(nint view, nint spec, nint self)
    {
        if (Of(self) is { } page)
        {
            double zoom = ((delegate* unmanaged<nint, double>)WebKitGtk.Export(
                WebKitGtk.WebKit, "webkit_web_view_get_zoom_level"))(view);
            page.OnApp(view => view._events.ZoomChanged(zoom));
        }
    }

    public void SetMuted(bool muted) => OnView(view =>
        ((delegate* unmanaged<nint, int, void>)WebKitGtk.Export(WebKitGtk.WebKit, "webkit_web_view_set_is_muted"))(
            view, muted ? 1 : 0));

    [UnmanagedCallersOnly]
    private static void AudioChanged(nint view, nint spec, nint self)
    {
        if (Of(self) is { } page)
        {
            bool muted = Ask("webkit_web_view_get_is_muted", view);
            bool playing = Ask("webkit_web_view_is_playing_audio", view);
            page.OnApp(view => view._events.AudioChanged(muted, playing));
        }
    }

    // A video asks to fill the screen: the app makes the view fill its window (handled, so the engine's toolkit
    // window, which isn't on the screen, isn't made full screen), and the page fills the view.
    [UnmanagedCallersOnly]
    private static int EnterFullScreen(nint view, nint self)
    {
        Of(self)?.OnApp(view => view._events.FullScreenChanged(true));
        return 1;
    }

    [UnmanagedCallersOnly]
    private static int LeaveFullScreen(nint view, nint self)
    {
        Of(self)?.OnApp(view => view._events.FullScreenChanged(false));
        return 1;
    }

    public void SetDark(bool? dark) => WebKitGtk.Invoke(() => UseDark(dark));

    // Pages see prefers-color-scheme from the toolkit's theme: dark when asked, light otherwise. The toolkit's, so
    // every view of the app's alike, as the app's theme is.
    private static void UseDark(bool? dark)
    {
        if (WebKitGtk.Failure != null)
        {
            return;
        }

        nint settings = ((delegate* unmanaged<nint>)WebKitGtk.Export(WebKitGtk.Gtk, "gtk_settings_get_default"))();
        if (settings == 0)
        {
            return;
        }

        fixed (byte* property = "gtk-application-prefer-dark-theme\0"u8)
        {
            ((delegate* unmanaged<nint, byte*, int, nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_object_set"))(
                settings, property, dark == true ? 1 : 0, 0);
        }
    }
}
