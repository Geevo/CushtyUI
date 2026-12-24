namespace CushtyUI.Platform;

/// <summary>
/// How a native view's pixels reach the screen, which says what the window does round it. Each engine says which it
/// gives; one that can do better falls back to the next where the renderer or the system can't.
/// </summary>
public enum NativeViewPresentation
{
    /// <summary>
    /// A window of its own over the app's, moved and cut to what's shown with the popups over it cut out. The
    /// fallback everywhere: no rounded corners, fading or transforms, and the app's glass and shadows stop at its
    /// edge.
    /// </summary>
    Window,

    /// <summary>
    /// A layer the system composes between two of the window's: what the app draws before the element under it,
    /// what it draws after (popups, scrims, shadows) over it, the page clipped, faded and moved with the element.
    /// DirectComposition on Windows, Core Animation on macOS, Wayland subsurfaces on Linux.
    /// </summary>
    Layered,

    /// <summary>
    /// Each frame handed over as a GPU texture the renderer draws in the element's hole as any image: no seam at
    /// all, clipped, faded and covered as the scene is. A dma-buf imported into Vulkan, from WebKitGTK on Linux.
    /// </summary>
    Frames,
}

/// <summary>
/// A window of the system's own drawn in an element's place: a web page. It is placed after each layout, and each
/// frame its scrollers move it, on the app thread.
/// </summary>
public interface INativeView
{
    /// <summary>
    /// How it's drawn: for <see cref="NativeViewPresentation.Layered"/> the window splits its drawing at the
    /// element, the content after it drawn in a layer over the page.
    /// </summary>
    NativeViewPresentation Presentation => NativeViewPresentation.Window;

    /// <summary>
    /// Shows the view at <paramref name="bounds"/>, the element's box in the window in logical px, in place of the
    /// scene's visual <paramref name="visual"/> (its hole, for a layered view; 0 when hidden), cut to
    /// <paramref name="shown"/>, what its scrollers and clips leave of it, with <paramref name="covers"/> cut out of
    /// that, the popups and pinned elements drawn over it. Hidden when <paramref name="visible"/> is false: the
    /// element went, the window was minimized, or nothing of it is shown.
    /// </summary>
    void Place(int visual, RectF bounds, RectF shown, ReadOnlySpan<RectF> covers, bool visible);

    /// <summary>
    /// Whether a modal dialog is open over the view, after each <see cref="Place"/>: the view takes no clicks, wheel or
    /// keys till it closes. Only a view the system gives input to itself (macOS) needs it; where the window carries
    /// the input to the view, the dialog already holds it.
    /// </summary>
    void UnderModal(bool under)
    {
    }

    /// <summary>
    /// The focus came to the element: the view takes the keyboard, at its first part for <paramref name="forward"/>
    /// (Tab), its last for Shift+Tab.
    /// </summary>
    void TakeFocus(bool forward);

    /// <summary>The focus went from the element to another of the window's: the view gives up the keyboard.</summary>
    void GiveUpFocus();

    /// <summary>What the view asks of the window it's in, given as it's first placed.</summary>
    void UseSite(INativeViewSite site);

    /// <summary>
    /// What happened in the view since it was last asked, on the app thread, after it told its site it
    /// <see cref="INativeViewSite.HasNews"/> (or as it's first placed): the window renders again for any of it.
    /// </summary>
    NativeViewNews TakeNews();
}

/// <summary>
/// A native view drawn from its frames (<see cref="NativeViewPresentation.Frames"/>): its pixels are the window's own,
/// so the system sends it no input, and the window hands it the pointer while it's over the view (or was pressed in
/// it), and the keys and typing while it has the keyboard. On the app thread.
/// </summary>
public interface INativeViewInput
{
    /// <summary>
    /// The pointer moved, went down or up, or the wheel turned, at (<paramref name="x"/>, <paramref name="y"/>) in
    /// the view, logical px; or it left the view (<see cref="PlatformEventKind.PointerLeave"/>). Files or text from
    /// another app dragged over it come the same way, as the window has them: each position, then the pieces and
    /// the drop; a drag that leaves it, as the pointer leaving.
    /// </summary>
    void Pointer(in PlatformEvent input, float x, float y);

    /// <summary>A key went down or up, one the window has no shortcut for.</summary>
    void Key(in PlatformEvent input);

    /// <summary>Text typed (<see cref="PlatformEventKind.TextInput"/>) or the IME's composition so far.</summary>
    void Text(in PlatformEvent input);

    /// <summary>
    /// Whether a field in the page takes text now, so the window turns the system's input method on; and its caret,
    /// in the view, logical px, where the input method shows what's being composed. Asked as the view tells its site
    /// it has news.
    /// </summary>
    bool TakesText(out RectF caret);
}

/// <summary>What a native view asks of the window it's in, on the app thread.</summary>
public interface INativeViewSite
{
    /// <summary>
    /// Whether the window binds this key with these modifiers (a shortcut of the page, or of what holds the view): a
    /// key pressed in the view that is goes to the window instead.
    /// </summary>
    bool IsShortcut(int key, KeyModifiers modifiers);

    /// <summary>The view has news (<see cref="INativeView.TakeNews"/>): the window asks for it soon.</summary>
    void HasNews();
}

/// <summary>What a native view has to tell the window, since it was last asked.</summary>
[Flags]
public enum NativeViewNews : byte
{
    /// <summary>Nothing new.</summary>
    None = 0,
    /// <summary>What it shows changed (address, title, loading, history), or a message came: render again.</summary>
    Changed = 1,
    /// <summary>The keyboard went into the view (a click in it): the element is focused.</summary>
    Focused = 2,
    /// <summary>Tab left the view at its end: the focus goes on to the element after it.</summary>
    LeftForward = 4,
    /// <summary>Shift+Tab left the view at its start: the focus goes back to the element before it.</summary>
    LeftBackward = 8,
    /// <summary>
    /// It drew a new frame for its hole (<see cref="NativeViewPresentation.Frames"/>): the window draws again, and
    /// nothing is rendered for it.
    /// </summary>
    Drawn = 16,
}

/// <summary>
/// The window's web views: each made on the app thread over the window, drawn by the browser engine the system has
/// (WebView2 on Windows, WebKitGTK on Linux). A window without one (headless, the web host) has none.
/// </summary>
public interface IWebViewHost
{
    /// <summary>
    /// A web view telling <paramref name="events"/> what happens in it, or null with why in
    /// <paramref name="unavailable"/> where the system has no engine. It starts as the engine comes up, after.
    /// </summary>
    IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable);
}

/// <summary>What a web view lets its pages do. Untrusted content gets the defaults.</summary>
public sealed record WebViewSettings
{
    /// <summary>Pages may run scripts.</summary>
    public bool Scripts { get; init; } = true;

    /// <summary><c>file:</c> addresses may be opened, the page's links to them too.</summary>
    public bool Files { get; init; }

    /// <summary>
    /// The app's own schemes, as "myapp": a link to one is offered to the app (its navigation hook hears it) and never
    /// opened by the view or handed to the program the system has for it.
    /// </summary>
    public IReadOnlyList<string> Schemes { get; init; } = [];

    /// <summary>
    /// Downloads go to the user's downloads folder; without it, or <see cref="WebAsks.Downloads"/> for the app to say
    /// where, a download is refused.
    /// </summary>
    public bool Downloads { get; init; }

    /// <summary>The engine's developer tools, opened from its context menu or F12.</summary>
    public bool DevTools { get; init; }

    /// <summary>The engine's own context menu (copy, paste, back, reload).</summary>
    public bool ContextMenu { get; init; } = true;

    /// <summary>The page shown dark when the app is, light when it is light (CSS's prefers-color-scheme).</summary>
    public bool? Dark { get; init; }

    /// <summary>Where the engine keeps the app's cookies and cache; null for the app's own under local app data.
    /// </summary>
    public string? DataFolder { get; init; }

    /// <summary>
    /// What the app answers itself, its requests coming to the view's state; the rest the defaults do.
    /// </summary>
    public WebAsks Asks { get; init; }

    /// <summary>
    /// The permissions a page may ask for, each asked of the app with <see cref="WebAsks.Permissions"/> and given
    /// without it; any other is refused. None by default: a page's content is untrusted.
    /// </summary>
    public WebPermission Permissions { get; init; }

    /// <summary>
    /// The app's own pages, answered from C# on the app thread: a request under <see cref="AppOrigin"/> comes here,
    /// with its path, and null is a 404. The pages are a secure context, as https is.
    /// </summary>
    public Func<WebResourceRequest, WebResource?>? AppPages { get; init; }

    /// <summary>
    /// A script run in each page before the page's own, in the top frame only (not in the frames it holds), after
    /// the <c>cushtyui</c> bridge is there.
    /// </summary>
    public string? StartScript { get; init; }

    /// <summary>What the view says it is to sites in place of the engine's own (its User-Agent), or null.</summary>
    public string? UserAgent { get; init; }

    /// <summary>
    /// Where the app's own pages are (<see cref="AppPages"/>), a path after it: https://app.cushtyui.localhost/ on
    /// Windows, whose engine serves an app's pages only under an http or https address, cushtyui-app://app/ on macOS
    /// and Linux.
    /// </summary>
    public static string AppOrigin =>
        OperatingSystem.IsWindows() ? "https://app.cushtyui.localhost/" : "cushtyui-app://app/";

    /// <summary>The address of the app's own page at <paramref name="path"/> (index.html, css/site.css).</summary>
    public static string AppAddress(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return AppOrigin + path.TrimStart('/');
    }

    /// <summary>
    /// Whether <paramref name="address"/> may be shown in the view: http, https, about and data, and a <c>file:</c>
    /// address if <see cref="Files"/>. Any other scheme would start the program registered for it.
    /// </summary>
    public bool Allows(string address)
    {
        ReadOnlySpan<char> scheme = SchemeOf(address);
        if (IsAppPage(address))
        {
            return true;
        }

        if (scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("about", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("data", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Files && scheme.Equals("file", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether <paramref name="address"/> is one of the app's own pages, under <see cref="AppOrigin"/>.
    /// </summary>
    public bool IsAppPage(string address) =>
        AppPages != null && address.StartsWith(AppOrigin, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="address"/> is of one of the app's own <see cref="Schemes"/>.</summary>
    public bool IsOwnScheme(string address)
    {
        ReadOnlySpan<char> scheme = SchemeOf(address);
        foreach (string own in Schemes)
        {
            if (!scheme.IsEmpty && scheme.Equals(own, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // What comes before the first colon, letters, digits, + - and . after a letter; empty for no scheme.
    private static ReadOnlySpan<char> SchemeOf(string address)
    {
        int colon = address.IndexOf(':');
        if (colon <= 0 || !char.IsAsciiLetter(address[0]))
        {
            return default;
        }

        ReadOnlySpan<char> scheme = address.AsSpan(0, colon);
        foreach (char character in scheme)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('+' or '-' or '.'))
            {
                return default;
            }
        }

        return scheme;
    }
}

/// <summary>A web page in the window, drawn by the system's engine. Called on the app thread.</summary>
public interface IWebView : INativeView, IDisposable
{
    /// <summary>Opens <paramref name="address"/>.</summary>
    void Navigate(string address);

    /// <summary>Shows <paramref name="html"/>, a whole page, as if loaded from about:blank.</summary>
    void ShowHtml(string html);

    /// <summary>Goes to the page before in the history; nothing where there is none.</summary>
    void GoBack();

    /// <summary>Goes to the page after in the history; nothing where there is none.</summary>
    void GoForward();

    /// <summary>Loads the page again.</summary>
    void Reload();

    /// <summary>Stops loading the page.</summary>
    void Stop();

    /// <summary>Sends <paramref name="text"/> to the page's <c>cushtyui</c> object, heard as a message event.</summary>
    void PostMessage(ReadOnlySpan<char> text);

    /// <summary>Runs <paramref name="script"/> in the page; what it gives is not waited for.</summary>
    void RunScript(string script);

    /// <summary>The page shown dark or light from now on (prefers-color-scheme); null for the system's.</summary>
    void SetDark(bool? dark);

    /// <summary>What this engine can do beyond showing pages: a call for what it can't does nothing.</summary>
    WebViewFeatures Features { get; }

    /// <summary>
    /// Finds <paramref name="text"/> in the page, every match marked and the first shown; empty stops finding. The
    /// engine says how many it found (<see cref="IWebViewEvents.FindChanged"/>).
    /// </summary>
    void Find(string text, bool matchCase);

    /// <summary>Shows the next match of what's found, or the one before.</summary>
    void FindNext(bool forward);

    /// <summary>The page drawn this much larger (1 as it is), its text and boxes alike.</summary>
    void SetZoom(double zoom);

    /// <summary>The system's print dialog for the page.</summary>
    void Print();

    /// <summary>
    /// Saves the page as a PDF at <paramref name="path"/>: <see cref="IWebViewEvents.PdfSaved"/> after.
    /// </summary>
    void SaveAsPdf(string path);

    /// <summary>The page's sound off, or on again.</summary>
    void SetMuted(bool muted);

    /// <summary>The cookies sent to <paramref name="address"/> (all of them for null), told by
    /// <see cref="IWebViewEvents.CookiesRead"/>.</summary>
    void ReadCookies(string? address);

    /// <summary>Sets <paramref name="cookie"/>, adding it or changing the one of its name, domain and path.</summary>
    void SetCookie(WebCookie cookie);

    /// <summary>Deletes the cookie <paramref name="name"/> sent to <paramref name="address"/>; every cookie for
    /// null.</summary>
    void DeleteCookies(string? name, string? address);

    /// <summary>Clears what the engine keeps of <paramref name="data"/>: <see cref="IWebViewEvents.DataCleared"/>
    /// after.</summary>
    void ClearData(WebData data);
}

/// <summary>What a web view hears from its engine, on the app thread.</summary>
public interface IWebViewEvents
{
    /// <summary>The engine is up: what was asked of it before is done now.</summary>
    void Started();

    /// <summary>The engine couldn't start, or its process went: why, in words for the person.</summary>
    void Failed(string reason);

    /// <summary>
    /// A page is about to be opened, in the view or by a link: false stops it. <paramref name="byUser"/> is a click
    /// or typing rather than the page's own script.
    /// </summary>
    bool NavigationStarting(string address, bool byUser, WebNavigationKind kind);

    /// <summary>
    /// The page asked for a new window at <paramref name="address"/>, which isn't opened in the view: true when the
    /// app took it. Otherwise it goes to the system's browser if <see cref="Links.CanOpen"/> allows it.
    /// </summary>
    bool NewWindowRequested(string address);

    /// <summary>The view shows another address.</summary>
    void AddressChanged(string address);

    /// <summary>The page's title changed.</summary>
    void TitleChanged(string title);

    /// <summary>
    /// The page shows another pointer, for an engine drawn from its frames: the element shows it (an engine in a
    /// window of its own sets its own).
    /// </summary>
    void CursorChanged(PointerCursor cursor);

    /// <summary>
    /// A page began loading (<paramref name="loading"/>), or finished; <paramref name="error"/> says why it failed,
    /// null when it didn't.
    /// </summary>
    void LoadingChanged(bool loading, string? error);

    /// <summary>Back and forward may go somewhere, or no longer.</summary>
    void HistoryChanged(bool canGoBack, bool canGoForward);

    /// <summary>The page sent <paramref name="text"/> with <c>cushtyui.postMessage</c>.</summary>
    void MessageReceived(string text);

    /// <summary>A download began: <see cref="WebDownloadStatus.Asking"/> with <see cref="WebAsks.Downloads"/>,
    /// running otherwise.</summary>
    void DownloadStarted(WebDownload download);

    /// <summary>A download got further, finished or failed: its state says which.</summary>
    void DownloadChanged(WebDownload download);

    /// <summary>A page asks for a permission the app answers (<see cref="WebAsks.Permissions"/>).</summary>
    void PermissionRequested(WebPermissionRequest request);

    /// <summary>A site's certificate isn't valid, which the app answers (<see cref="WebAsks.CertificateErrors"/>).
    /// </summary>
    void CertificateError(WebCertificateError error);

    /// <summary>A site asks to sign in, which the app answers (<see cref="WebAsks.SignIn"/>).</summary>
    void SignInRequested(WebSignInRequest request);

    /// <summary>A right click, for the app's own menu (<see cref="WebAsks.ContextMenu"/>).</summary>
    void ContextMenuRequested(WebContextMenu menu);

    /// <summary>What's found in the page: how many matches, and which is shown (from 1; 0 for none).</summary>
    void FindChanged(int matches, int active);

    /// <summary>The page's zoom changed (Ctrl and the wheel, or the app).</summary>
    void ZoomChanged(double zoom);

    /// <summary>The page's sound was turned off or on, or it began or stopped playing some.</summary>
    void AudioChanged(bool muted, bool playing);

    /// <summary>
    /// An element of the page asks to fill the screen (a video), or no longer: the app makes the view and its window
    /// fill it, or leaves them.
    /// </summary>
    void FullScreenChanged(bool fullScreen);

    /// <summary>The page's icon changed: its address, and the image as PNG, or null for none.</summary>
    void FaviconChanged(string? address, byte[]? png);

    /// <summary>A PDF asked for with <see cref="IWebView.SaveAsPdf"/> was saved, or not.</summary>
    void PdfSaved(string path, bool saved);

    /// <summary>The cookies asked for with <see cref="IWebView.ReadCookies"/>.</summary>
    void CookiesRead(IReadOnlyList<WebCookie> cookies);

    /// <summary>What <see cref="IWebView.ClearData"/> was asked to clear is gone.</summary>
    void DataCleared();

    /// <summary>
    /// The page's content process ended (it crashed, or ran out of memory) and the engine is still there: the page
    /// shows nothing until it's reloaded.
    /// </summary>
    void PageCrashed();
}
