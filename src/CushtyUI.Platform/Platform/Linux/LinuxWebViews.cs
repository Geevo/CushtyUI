using CushtyUI.Graphics.Vulkan;

namespace CushtyUI.Platform.Linux;

/// <summary>
/// Web views on Linux: WebKitGTK, drawing into a Wayland compositor of the app's own, its frames drawn in the scene.
/// <para>The engine is found at run time, never linked: WebKitGTK 6.0 (GTK 4), then 4.1 and 4.0 (GTK 3), and where
/// none is there the view says so and the app goes on. Its toolkit runs in the app on a thread of its own, pointed
/// at a compositor the app runs (<see cref="WebCompositor"/>) rather than at the desktop's: each page is an
/// undecorated window there the size of its element, and what the engine draws into it with the GPU comes as
/// dma-bufs the Vulkan renderer imports and draws in the element's hole as any image
/// (<see cref="NativeViewPresentation.Frames"/>), clipped, rounded, faded and covered as the scene is, with no seam
/// and nothing of the engine's on the screen. The same on a Wayland desktop and an X11 one: the desktop never sees
/// the page's window. The engine is told to draw its next frame once the window has presented this one, so it runs
/// at the window's pace and stops while the page isn't shown.</para>
/// <para>Input goes to the engine as its compositor's seat: pointer, wheel, keys and the input method's text, the
/// cursor it sets drawn by the window. Popups the engine opens (a select's list, its menu) are its compositor's
/// popups, drawn over the page.</para>
/// </summary>
internal sealed class LinuxWebViews(IPlatformWindow? window) : IWebViewHost
{
    // How each call of the engine contract maps to WebKitGTK (webkit_ calls; a WebKitNetworkSession in 6.0 where 4.1
    // and 4.0 have the WebKitWebContext). A signal that waits for the app holds its request (g_object_ref) till the
    // app answers.
    //
    // Navigate, ShowHtml, GoBack, GoForward, Reload, Stop: web_view_load_uri, load_html, go_back, go_forward, reload,
    //   stop_loading. RunScript: evaluate_javascript. PostMessage: the user content manager's script message handler
    //   named cushtyui one way, evaluate_javascript the other. SetDark: the GTK setting
    //   gtk-application-prefer-dark-theme of the toolkit's own display.
    // NavigationStarting: decide-policy with a navigation action; its navigation type gives the kind (BACK_FORWARD,
    //   RELOAD, the rest New) and is_user_gesture the person's doing. NewWindowRequested: decide-policy with a new
    //   window action, ignored, and create (a script's window.open) with no view made: the system's browser through
    //   Links.CanOpen, or nowhere. Address, title, loading and
    //   back or forward: notify::uri, notify::title, load-changed and load-failed, the back-forward list's changed.
    // Downloads: download-started, then the download's decide-destination (returning TRUE and holding it till
    //   SaveTo calls download_set_destination; Cancel is download_cancel), received-data and the response's content
    //   length for Received and Size, finished and failed for the end. A response the engine can't show is
    //   downloaded (policy_decision_download), as an attachment is.
    // Permissions: permission-request, the request's type saying which (a user media one is_for_audio_device or
    //   is_for_video_device, a geolocation, notification or clipboard one); permission_request_allow or deny.
    // CertificateError: load-failed-with-tls-errors with the certificate and its errors; GoOn is
    //   allow_tls_certificate_for_host and loading the address again. SignInRequested: authenticate, the
    //   authentication request answered with credential_new (for the session only) or cancel.
    // ContextMenuRequested: context-menu with a hit test result (context_is_link, _image, _media, _editable,
    //   _selection; get_link_uri, get_image_uri or get_media_uri; the selection read by a script), the menu's items
    //   and their stock actions as the commands; returning TRUE keeps the engine's from showing. Its items can't be
    //   run then, so Run does each stock action the view's way: load_uri, download_uri, an editing command, the
    //   window's clipboard. Those it has no way to (spelling, media controls, the inspector) aren't offered.
    // AppPages: register_uri_scheme for cushtyui-app, the security manager told it's secure and allows CORS; a scheme
    //   request answered with finish_with_response over a memory input stream. StartScript: a user script injected
    //   in the top frame at document start. UserAgent: settings_set_user_agent.
    // Find: the find controller's search (case insensitive unless asked, wrapping, highlighting all), search_next and
    //   search_previous, search_finish before each search and to stop; found-text gives the count (count_matches
    //   would leave marks of its own), and the active one is counted by the view as it steps.
    // Zoom: zoom_level, notify::zoom-level for ZoomChanged. SaveAsPdf: a print operation printed by the toolkit's
    //   printer for files (found by kind, its name translated) to the print settings' output URI as PDF. Print: that
    //   PDF passed to the desktop's print portal: PreparePrint shows its dialog, Print uses the token it gives;
    //   the toolkit's print dialog would be a window the app's compositor doesn't show.
    // Clipboard: the compositor's data device. A page's selection is read and put on the window's clipboard, then
    //   taken back; the page is offered the window's clipboard as it takes the keyboard and reads it as it pastes.
    // Mute: set_is_muted, notify::is-playing-audio. FullScreenChanged: enter-fullscreen and leave-fullscreen,
    //   returning TRUE so the app makes the view fill its window. FaviconChanged: notify::favicon, the image (a cairo
    //   surface, or a GdkTexture in 6.0) written as PNG.
    // Cookies: the cookie manager's get_all_cookies or get_cookies for an address, add_cookie and delete_cookie.
    //   ClearData: the website data manager's clear (cookies; disk and memory caches; local and session storage,
    //   IndexedDB, service workers).
    // History: the back-forward list is the engine's; the state follows the same events as elsewhere.
    // PageCrashed: web-process-terminated (crashed, or past its memory limit). WebKit starts its network process
    //   again by itself, so Failed is heard only when the engine can't be made.

    /// <summary>
    /// Whether the app's windows are drawn with Vulkan, the one renderer that draws an engine's frames: asked as a view
    /// is made, which can be before the first window's device is.
    /// </summary>
    public static Func<bool>? DrawnWithVulkan { get; set; }

    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        unavailable = null;
        if (window == null)
        {
            unavailable = "Web pages need CushtyUI's own window on Linux, not SDL's.";
            return null;
        }

        if (DrawnWithVulkan?.Invoke() == false)
        {
            unavailable = "Web pages need Vulkan on Linux: this window is drawn with OpenGL ES.";
            return null;
        }

        if (WebCompositor.Running == null)
        {
            VulkanRenderer.DrawHolePictures();
            if (VulkanRenderer.HoleFormats(out ulong device, out (uint, ulong)[] formats))
            {
                WebCompositor.Device = device;
                WebCompositor.Formats = formats;
            }
        }

        if (WebCompositor.Start() is not { } compositor)
        {
            unavailable = $"Web pages couldn't start: {WebCompositor.Failure}.";
            return null;
        }

        return new LinuxWebView(compositor, window, events, settings);
    }
}
