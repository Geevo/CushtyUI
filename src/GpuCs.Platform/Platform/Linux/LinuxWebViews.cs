using System.Runtime.InteropServices;

namespace GpuCs.Platform.Linux;

/// <summary>
/// Web views on Linux: not shown yet. Each says what engine it found and the app goes on.
/// <para>The design. WPE WebKit (libWPEWebKit, found at run time, never linked) renders off screen and hands each
/// frame over as a dma-buf: imported into the Vulkan renderer as a texture (VK_EXT_external_memory_dma_buf), the page
/// is drawn in the scene as an image is (<see cref="NativeViewPresentation.Frames"/>), clipped, faded and blurred
/// under glass with no seam, on Wayland and X11 alike. Where the import fails (a driver without the extension, a
/// format it can't sample) Wayland falls back to subsurfaces (<see cref="NativeViewPresentation.Layered"/>): the
/// app's surface under, the page's buffer in a subsurface, a second subsurface of the app's over it with the popups;
/// X11 has no such fallback and reports the web view unavailable.</para>
/// <para>Input goes to the engine by hand, as for WebView2's composition controller: pointer, wheel, touch and keys
/// as WPE's input events, the cursor it asks for set by the window, the input method through the window's
/// text-input; its accessibility tree joined to the window's AT-SPI tree as a child of the element. A thread of its
/// own runs the engine's main loop; calls reach it by g_main_context_invoke and its signals come back queued,
/// waking the app's thread.</para>
/// <para>WebKitGTK (libwebkit2gtk-4.1, 4.0 or 6.0), which distributions ship more often, needs a GTK window of its
/// own: a child window (<see cref="NativeViewPresentation.Window"/>) on X11 only, so it's what's reported when WPE
/// isn't there.</para>
/// </summary>
public sealed class LinuxWebViews : IWebViewHost
{
    // How each call of the engine contract maps to WebKit, the same API in WPE WebKit and WebKitGTK (webkit_ calls;
    // a WebKitNetworkSession in the 2.0 and 6.0 APIs where the older ones have the WebKitWebContext), for when it's
    // written. A signal that waits for the app holds its request (g_object_ref) till the app answers.
    //
    // Navigate, ShowHtml, GoBack, GoForward, Reload, Stop: web_view_load_uri, load_html, go_back, go_forward, reload,
    //   stop_loading. RunScript: evaluate_javascript. PostMessage: the user content manager's script message handler
    //   named gpucs one way, evaluate_javascript the other. SetDark: WebKitGTK follows the GTK setting
    //   gtk-application-prefer-dark-theme; WPE's page is told by the bridge script's color-scheme.
    // NavigationStarting: decide-policy with a navigation action; its navigation type gives the kind (BACK_FORWARD,
    //   RELOAD, the rest New) and is_user_gesture the person's doing. NewWindowRequested: decide-policy with a new
    //   window action, ignored (the system's browser through Links.CanOpen, or nowhere). Address, title, loading and
    //   back or forward: notify::uri, notify::title, load-changed and load-failed, the back-forward list's changed.
    // Downloads: download-started, then the download's decide-destination (returning TRUE and holding it till
    //   SaveTo calls download_set_destination; Cancel is download_cancel), received-data and the response's content
    //   length for Received and Size, finished and failed for the end.
    // Permissions: permission-request, the request's type saying which (a user media one is_for_audio_device or
    //   is_for_video_device, a geolocation, notification or clipboard one); permission_request_allow or deny.
    // CertificateError: load-failed-with-tls-errors with the certificate and its errors; GoOn is
    //   allow_tls_certificate_for_host and loading the address again. SignInRequested: authenticate, the
    //   authentication request answered with credential_new (for the session only) or cancel.
    // ContextMenuRequested: context-menu with a hit test result (context_is_link, _image, _media, _editable,
    //   _selection; get_link_uri, get_image_uri or get_media_uri), the menu's items and their stock actions as the
    //   commands; returning TRUE keeps the engine's from showing, and Run activates the item's action.
    // AppPages: register_uri_scheme for gpucs-app, the security manager told it's secure and allows CORS; a scheme
    //   request answered with finish_with_response over a memory input stream. StartScript: a user script injected
    //   in the top frame at document start. UserAgent: settings_set_user_agent.
    // Find: the find controller's search (case insensitive unless asked, wrapping, highlighting all), search_next and
    //   search_previous, search_finish to stop; counted-matches gives the count, and the active one is counted by
    //   the view as it steps.
    // Zoom: zoom_level, notify::zoom-level for ZoomChanged. Print and SaveAsPdf (WebKitGTK): a print operation, run
    //   with its dialog, or printed to a file (the print settings' output URI, PDF format) for SaveAsPdf; WPE has no
    //   printing, so Features leaves both out there.
    // Mute: set_is_muted, notify::is-playing-audio. FullScreenChanged: enter-fullscreen and leave-fullscreen,
    //   returning TRUE so the app makes the view fill its window. FaviconChanged (WebKitGTK): notify::favicon, the
    //   image (a cairo surface, or a GdkTexture in 6.0) written as PNG; on WPE the bridge script reports the page's
    //   icon as on macOS.
    // Cookies: the cookie manager's get_all_cookies or get_cookies for an address, add_cookie and delete_cookie.
    //   ClearData: the website data manager's clear (cookies; disk and memory caches; local and session storage,
    //   IndexedDB, service workers).
    // History: the back-forward list is the engine's; the state follows the same events as elsewhere, and GoTo is
    //   go_to_back_forward_list_item.
    // PageCrashed: web-process-terminated (crashed, or past its memory limit). WebKit starts its network process
    //   again by itself, so Failed is heard only when the engine can't be made.
    // WPE WebKit (the 2.0 API, then 1.1), then WebKitGTK for GTK 3 (libsoup 3, then 2) and GTK 4, as distributions
    // name them.
    private static readonly string[] Engines =
    [
        "libWPEWebKit-2.0.so.1",
        "libWPEWebKit-1.1.so.0",
        "libwebkit2gtk-4.1.so.0",
        "libwebkit2gtk-4.0.so.37",
        "libwebkitgtk-6.0.so.4",
    ];

    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        unavailable = Find() is { } engine
            ? $"WebKit ({engine}) is installed, but showing it in a window isn't done on Linux yet."
            : "Web pages need WPE WebKit or WebKitGTK (libwebkit2gtk-4.1), and neither is installed.";
        return null;
    }

    private static string? Find()
    {
        foreach (string name in Engines)
        {
            if (NativeLibrary.TryLoad(name, out nint library))
            {
                NativeLibrary.Free(library);
                return name;
            }
        }

        return null;
    }
}
