using System.ComponentModel;
using System.Runtime.CompilerServices;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>Where a web view's engine is.</summary>
public enum WebViewStatus : byte
{
    /// <summary>Not shown yet, or shown where there is no engine to ask for (headless): it shows its address.</summary>
    NotStarted,
    /// <summary>The system's engine is coming up; what's asked meanwhile is done once it's up.</summary>
    Starting,
    /// <summary>The page is drawn by the engine.</summary>
    Running,
    /// <summary>The system has no engine, it failed to start, or its process went: <see
    /// cref="WebViewState.Problem"/> says why.</summary>
    Unavailable,
}

/// <summary>Where a PDF asked for with <see cref="WebViewState.SaveAsPdf"/> is.</summary>
public enum WebPdfStatus : byte
{
    /// <summary>None was asked for.</summary>
    None,
    /// <summary>It's being written.</summary>
    Saving,
    /// <summary>The file is written.</summary>
    Saved,
    /// <summary>It couldn't be written.</summary>
    Failed,
}

/// <summary>
/// A web page for <c>WebView</c>, drawn by the browser engine the system has (WebView2 on Windows, WebKitGTK on
/// Linux): keep one per page shown and pass it on every render. Opening an address, going back and forward and
/// reloading are calls on it, and what the page shows (its address, title, loading and history) is read back from
/// it; the window renders again as they change, and the view's message runs. The page talks to the app in text:
/// <c>cushtyui.postMessage(text)</c> in its script comes out of <see cref="TryTakeMessage"/>, and
/// <see cref="PostMessage(ReadOnlySpan{char})"/> reaches its <c>cushtyui.addEventListener('message', e => e.data)</c>.
/// <para>What the page shows is untrusted: a link it opens in a new window goes to the system's browser (an http,
/// https or mailto address only), <c>file:</c> and other schemes aren't opened unless the settings allow them, and a
/// download is refused. Dispose it when the page is gone for good: its engine's processes end.</para>
/// <para>What the page asks of the app comes to the state to answer as the app likes, each named in the settings'
/// <see cref="WebViewSettings.Asks"/>: <see cref="Downloads"/> waiting for a place, <see cref="PermissionRequests"/>,
/// a <see cref="CertificateError"/>, a <see cref="SignIn"/> and a <see cref="ContextMenu"/>. What the app asks of
/// the page are calls: <see cref="Find"/>, <see cref="SetZoom"/>, <see cref="Print"/>, <see cref="SaveAsPdf"/>,
/// <see cref="SetMuted"/>, the cookies and <see cref="ClearData"/>. The same on every system; what the engine there
/// can't do is missing from <see cref="Features"/> and does nothing.</para>
/// </summary>
public sealed class WebViewState : IWebViewEvents, IDisposable
{
    // Messages kept for the app to take: the oldest go past this many, as a page could send without end.
    private const int MaxMessages = 256;

    private readonly Queue<string> _messages = new();
    private readonly List<WebDownload> _downloads = [];
    private readonly List<WebPermissionRequest> _permissions = [];
    private readonly List<WebHistoryEntry> _history = [];
    private IReadOnlyList<WebCookie> _cookies = [];
    private int _historyIndex = -1;
    private bool _reloadAsked; // and the engine hasn't begun it
    private WebNavigationKind? _starting; // how the page now opening came to be, till its address shows
    private int _goingBy; // the steps through the history the app asked for, till the page shows
    private IWebView? _engine;
    private (Kind What, string? Text) _asked; // what to show once the engine is up
    private bool? _dark;
    private bool _disposed;
    private bool _noHost; // unavailable only for want of an engine where it was shown

    private enum Kind : byte
    {
        None,
        Address,
        Html,
    }

    /// <summary>A web view opening <paramref name="address"/> as it's first shown (none: a blank page).</summary>
    public WebViewState(string? address = null, WebViewSettings? settings = null)
    {
        Settings = settings ?? new WebViewSettings();
        if (address != null)
        {
            Address = address;
            _asked = (Kind.Address, address);
        }
    }

    /// <summary>What the page may do: scripts, files, other schemes, downloads, developer tools.</summary>
    public WebViewSettings Settings { get; }

    /// <summary>The address the view shows, or was last asked to open; empty for a blank page.</summary>
    public string Address { get; private set; } = "";

    /// <summary>The page's title; empty while it has none.</summary>
    public string Title { get; private set; } = "";

    /// <summary>A page is loading.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>Back has a page to go to.</summary>
    public bool CanGoBack { get; private set; }

    /// <summary>Forward has a page to go to.</summary>
    public bool CanGoForward { get; private set; }

    /// <summary>Why the last page failed to load (no connection, a name not found), or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Where the engine is: starting, running, or not there.</summary>
    public WebViewStatus Status { get; private set; }

    /// <summary>Why there is no page to show (no engine on the system, its process ended), or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Asked before the view opens a page, the page's own links and redirects too: false keeps it from opening. Not
    /// asked for an address the settings refuse, which is never opened.
    /// </summary>
    public Func<string, bool>? AllowNavigation { get; set; }

    /// <summary>
    /// Asked for a page the page opens in a new window: true when the app took it (opened it in a tab of its own).
    /// Unset, or false, it goes to the system's browser if it's a web or mail address, and nowhere otherwise.
    /// </summary>
    public Func<string, bool>? NewWindow { get; set; }

    /// <summary>The engine drawing the page, once one was made; null headless and where there's none.</summary>
    internal IWebView? Engine => _engine;

    /// <summary>What the engine here can do beyond showing pages; none till it's running.</summary>
    public WebViewFeatures Features => Running()?.Features ?? WebViewFeatures.None;

    /// <summary>The pages visited, oldest first, the one shown at <see cref="HistoryIndex"/>.</summary>
    public IReadOnlyList<WebHistoryEntry> History => _history;

    /// <summary>Where the page shown is in <see cref="History"/>; -1 before the first.</summary>
    public int HistoryIndex => _historyIndex;

    /// <summary>The page's content process ended: it shows nothing till <see cref="Reload"/>.</summary>
    public bool IsCrashed { get; private set; }

    /// <summary>The downloads of this view, oldest first, done ones too till <see cref="ForgetDownload"/>.</summary>
    public IReadOnlyList<WebDownload> Downloads => _downloads;

    /// <summary>The permissions pages ask for, waiting for the app (<see cref="WebAsks.Permissions"/>).</summary>
    public IReadOnlyList<WebPermissionRequest> PermissionRequests
    {
        get
        {
            _permissions.RemoveAll(static request => request.IsAnswered);
            return _permissions;
        }
    }

    /// <summary>A site whose certificate isn't valid, waiting for the app (<see cref="WebAsks.CertificateErrors"/>).
    /// </summary>
    public WebCertificateError? CertificateError => _certificateError is { IsAnswered: false } error ? error : null;

    /// <summary>A site asking to sign in, waiting for the app (<see cref="WebAsks.SignIn"/>).</summary>
    public WebSignInRequest? SignIn => _signIn is { IsAnswered: false } request ? request : null;

    /// <summary>A right click waiting for the app's own menu (<see cref="WebAsks.ContextMenu"/>), at its
    /// <see cref="WebContextMenu.X"/> and <see cref="WebContextMenu.Y"/> in the view.</summary>
    public WebContextMenu? ContextMenu => _contextMenu is { IsAnswered: false } menu ? menu : null;

    private WebCertificateError? _certificateError;
    private WebSignInRequest? _signIn;
    private WebContextMenu? _contextMenu;

    /// <summary>What's being found in the page, empty for nothing.</summary>
    public string FindText { get; private set; } = "";

    /// <summary>How many matches of <see cref="FindText"/> the page has.</summary>
    public int FindMatches { get; private set; }

    /// <summary>Which match is shown, from 1; 0 for none.</summary>
    public int FindActive { get; private set; }

    /// <summary>How much larger the page is drawn: 1 as it is.</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>Whether its sound is off.</summary>
    public bool IsMuted { get; private set; }

    /// <summary>The page is playing sound.</summary>
    public bool IsPlayingAudio { get; private set; }

    /// <summary>
    /// An element of the page asks to fill the screen (a video playing full screen): the app makes the view fill
    /// its window, and the window the screen, till it's false again.
    /// </summary>
    public bool IsFullScreen { get; private set; }

    /// <summary>The page's icon's address, or null.</summary>
    public string? FaviconAddress { get; private set; }

    /// <summary>The page's icon as PNG, or null.</summary>
    public byte[]? Favicon { get; private set; }

    /// <summary>Where the last PDF asked for is.</summary>
    public WebPdfStatus PdfStatus { get; private set; }

    /// <summary>The cookies <see cref="ReadCookies"/> last read.</summary>
    public IReadOnlyList<WebCookie> Cookies => _cookies;

    /// <summary>Data asked to be cleared isn't gone yet.</summary>
    public bool IsClearingData { get; private set; }

    /// <summary>Opens <paramref name="address"/>.</summary>
    public void Navigate(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        Address = address;
        Error = null;
        if (Status == WebViewStatus.Running)
        {
            _engine!.Navigate(address);
            return;
        }

        _asked = (Kind.Address, address);
    }

    /// <summary>Shows <paramref name="html"/>, a whole page of the app's own, at about:blank.</summary>
    public void ShowHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        Address = "about:blank";
        Error = null;
        if (Status == WebViewStatus.Running)
        {
            _engine!.ShowHtml(html);
            return;
        }

        _asked = (Kind.Html, html);
    }

    /// <summary>Goes back a page.</summary>
    public void GoBack()
    {
        if (Running() is { } engine)
        {
            _goingBy = -1;
            engine.GoBack();
        }
    }

    /// <summary>Goes forward a page.</summary>
    public void GoForward()
    {
        if (Running() is { } engine)
        {
            _goingBy = 1;
            engine.GoForward();
        }
    }

    /// <summary>Goes to the page at <paramref name="index"/> in <see cref="History"/>.</summary>
    public void GoTo(int index)
    {
        if (Running() is not { } engine || index < 0 || index >= _history.Count || index == _historyIndex)
        {
            return;
        }

        _goingBy = index - _historyIndex;
        engine.RunScript(string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"history.go({_goingBy})"));
    }

    /// <summary>Loads the page again; after a crash, brings it back.</summary>
    public void Reload()
    {
        IsCrashed = false;
        if (Running() is { } engine)
        {
            _reloadAsked = true;
            engine.Reload();
        }
    }

    /// <summary>
    /// Starts the engine again after its process went (<see cref="WebViewStatus.Unavailable"/>), at the address it
    /// showed: the next render makes it.
    /// </summary>
    public void Restart()
    {
        if (_disposed)
        {
            return;
        }

        DropRequests();
        _engine?.Dispose();
        _engine = null;
        Status = WebViewStatus.NotStarted;
        Problem = null;
        IsCrashed = false;
        if (Address.Length > 0 && _asked.What == Kind.None)
        {
            _asked = (Kind.Address, Address);
        }
    }

    /// <summary>Finds <paramref name="text"/> in the page, every match marked and the first shown.</summary>
    public void Find(string text, bool matchCase = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        FindText = text;
        if (text.Length == 0)
        {
            FindMatches = 0;
            FindActive = 0;
        }

        Running()?.Find(text, matchCase);
    }

    /// <summary>Goes to the next match of what was last searched for.</summary>
    public void FindNext() => FindStep(true);

    /// <summary>Goes to the match before.</summary>
    public void FindPrevious() => FindStep(false);

    private void FindStep(bool forward)
    {
        if (FindText.Length > 0)
        {
            Running()?.FindNext(forward);
        }
    }

    /// <summary>Stops finding: the marks go.</summary>
    public void StopFinding() => Find("");

    /// <summary>Draws the page <paramref name="zoom"/> times as large, from a quarter to five times.</summary>
    public void SetZoom(double zoom)
    {
        Zoom = Math.Clamp(zoom, 0.25, 5);
        Running()?.SetZoom(Zoom);
    }

    /// <summary>The system's print dialog for the page.</summary>
    public void Print() => Running()?.Print();

    /// <summary>
    /// Saves the page as a PDF at <paramref name="path"/>: <see cref="PdfStatus"/> says when it's done.
    /// </summary>
    public void SaveAsPdf(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Running() is { } engine && (engine.Features & WebViewFeatures.SaveAsPdf) != 0)
        {
            PdfStatus = WebPdfStatus.Saving;
            engine.SaveAsPdf(path);
        }
    }

    /// <summary>Turns its sound off or on.</summary>
    public void SetMuted(bool muted)
    {
        if (Running() is { } engine)
        {
            IsMuted = muted;
            engine.SetMuted(muted);
        }
    }

    /// <summary>Reads the cookies sent to <paramref name="address"/>, all of them for null, into
    /// <see cref="Cookies"/>.</summary>
    public void ReadCookies(string? address = null) => Running()?.ReadCookies(address);

    /// <summary>Adds a cookie, or replaces the one with its name.</summary>
    public void SetCookie(WebCookie cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        Running()?.SetCookie(cookie);
    }

    /// <summary>Deletes the cookie <paramref name="name"/> sent to <paramref name="address"/>.</summary>
    public void DeleteCookie(string name, string address)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(address);
        Running()?.DeleteCookies(name, address);
    }

    /// <summary>Deletes every cookie the page's profile holds.</summary>
    public void DeleteAllCookies() => Running()?.DeleteCookies(null, null);

    /// <summary>Clears what the engine keeps of <paramref name="data"/>, for every page of the app's data folder.
    /// </summary>
    public void ClearData(WebData data = WebData.All)
    {
        if (Running() is { } engine)
        {
            IsClearingData = true;
            engine.ClearData(data);
        }
    }

    /// <summary>Takes a download done, failed or cancelled off <see cref="Downloads"/>.</summary>
    public void ForgetDownload(WebDownload download)
    {
        ArgumentNullException.ThrowIfNull(download);
        if (download.Status is not (WebDownloadStatus.Asking or WebDownloadStatus.Running))
        {
            _downloads.Remove(download);
        }
    }

    // The engine goes: what waits for the app is answered as if it said no.
    private void DropRequests()
    {
        foreach (WebPermissionRequest request in _permissions)
        {
            request.Refuse();
        }

        _permissions.Clear();
        _certificateError?.Refuse();
        _signIn?.Cancel();
        _contextMenu?.Close();
        foreach (WebDownload download in _downloads)
        {
            download.Cancel();
        }
    }

    /// <summary>Stops the page loading.</summary>
    public void Stop() => Running()?.Stop();

    /// <summary>
    /// Sends <paramref name="text"/> to the page, heard by <c>cushtyui.addEventListener('message', e => ...)</c> as
    /// <c>e.data</c>. Nothing happens while no page is running.
    /// </summary>
    public void PostMessage(ReadOnlySpan<char> text) => Running()?.PostMessage(text);

    /// <summary>
    /// Sends the text <c>PostMessage($"Heard you {count} times")</c> formats to the page, written into a buffer the
    /// view keeps: no string is made.
    /// </summary>
    public void PostMessage([InterpolatedStringHandlerArgument("")] ref WebMessageText text) =>
        Running()?.PostMessage(text.Written);

    // What PostMessage formats a message into, kept for the next.
    internal char[] Outgoing = new char[64];

    /// <summary>Runs <paramref name="script"/> in the page, not waiting for it; nothing while none runs.</summary>
    public void RunScript(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        Running()?.RunScript(script);
    }

    /// <summary>
    /// The oldest message the page sent with <c>cushtyui.postMessage</c> not yet taken: text the app parses, as any
    /// input from the page is untrusted. Take them in the view's message, as each comes.
    /// </summary>
    public bool TryTakeMessage(out string text) => _messages.TryDequeue(out text!);

    /// <summary>
    /// There's no engine to ask where the view is shown (a browser app, a headless window): it's unavailable, and
    /// <paramref name="reason"/> says why, as where the system has none, till it's shown where there is one.
    /// </summary>
    internal void NoHost(string reason)
    {
        if (Status == WebViewStatus.NotStarted)
        {
            Status = WebViewStatus.Unavailable;
            Problem = reason;
            _noHost = true;
        }
    }

    /// <summary>The engine for this state, made over the window as it's first shown there; null where there's none.
    /// </summary>
    internal IWebView? Start(IWebViewHost host, bool dark)
    {
        if (_noHost)
        {
            _noHost = false;
            Status = WebViewStatus.NotStarted;
            Problem = null;
        }

        if (_engine != null || Status == WebViewStatus.Unavailable || _disposed)
        {
            UseDark(dark);
            return _engine;
        }

        WebViewSettings settings = Settings.Dark == null ? Settings with { Dark = dark } : Settings;
        _dark = settings.Dark;
        Status = WebViewStatus.Starting; // an engine that fails as it's made says so meanwhile
        _engine = host.CreateWebView(this, settings, out string? unavailable);
        if (_engine == null)
        {
            Status = WebViewStatus.Unavailable;
            Problem = unavailable;
        }

        return _engine;
    }

    // The page follows the app's light or dark, where the app didn't pick one for it.
    private void UseDark(bool dark)
    {
        if (_engine == null || Settings.Dark != null || _dark == dark)
        {
            return;
        }

        _dark = dark;
        _engine.SetDark(dark);
    }

    private IWebView? Running() => Status == WebViewStatus.Running ? _engine : null;

    void IWebViewEvents.Started()
    {
        Status = WebViewStatus.Running;
        Problem = null;
        (Kind what, string? text) = _asked;
        _asked = default;
        switch (what)
        {
            case Kind.Address:
                _engine!.Navigate(text!);
                break;
            case Kind.Html:
                _engine!.ShowHtml(text!);
                break;
        }
    }

    void IWebViewEvents.Failed(string reason)
    {
        Status = WebViewStatus.Unavailable;
        Problem = reason;
        IsLoading = false;
        DropRequests();
    }

    bool IWebViewEvents.NavigationStarting(string address, bool byUser, WebNavigationKind kind)
    {
        bool allowed = AllowNavigation?.Invoke(address) ?? true;
        if (allowed)
        {
            _starting = kind;
            _reloadAsked = false;
            IsCrashed = false;
        }

        return allowed;
    }

    bool IWebViewEvents.NewWindowRequested(string address) => NewWindow?.Invoke(address) ?? false;

    void IWebViewEvents.AddressChanged(string address)
    {
        Address = address;
        WebNavigationKind kind = _starting ?? (_goingBy != 0 ? WebNavigationKind.BackOrForward : WebNavigationKind.New);
        _starting = null;
        int by = _goingBy;
        _goingBy = 0;
        Visited(address, kind, by);
    }

    // The history as the engine goes through it: a new page drops those after the one shown, back and forward move
    // along it. An engine that keeps no list of its own (WebView2) is followed the same way as one that does.
    private void Visited(string address, WebNavigationKind kind, int by)
    {
        bool same = _historyIndex >= 0 && _history[_historyIndex].Address == address;
        if (kind == WebNavigationKind.Reload || same)
        {
            return;
        }

        if (kind == WebNavigationKind.BackOrForward)
        {
            int to = StepTo(address, by);
            if (to >= 0)
            {
                _historyIndex = to;
                return;
            }
        }

        _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        _history.Add(new WebHistoryEntry(address, ""));
        _historyIndex = _history.Count - 1;
    }

    // Where a step back or forward went: as far as the app asked, else the nearest entry of that address.
    private int StepTo(string address, int by)
    {
        int asked = _historyIndex + by;
        if (by != 0 && asked >= 0 && asked < _history.Count && _history[asked].Address == address)
        {
            return asked;
        }

        for (int distance = 1; distance < _history.Count; distance++)
        {
            foreach (int at in (ReadOnlySpan<int>)[_historyIndex - distance, _historyIndex + distance])
            {
                if (at >= 0 && at < _history.Count && _history[at].Address == address)
                {
                    return at;
                }
            }
        }

        return -1;
    }

    /// <summary>The pointer the page shows, where its engine says (one drawn from frames); null where not.</summary>
    internal PointerCursor? PageCursor { get; private set; }

    void IWebViewEvents.CursorChanged(PointerCursor cursor) => PageCursor = cursor;

    void IWebViewEvents.TitleChanged(string title)
    {
        Title = title;
        if (_historyIndex >= 0)
        {
            _history[_historyIndex] = _history[_historyIndex] with { Title = title };
        }
    }

    void IWebViewEvents.LoadingChanged(bool loading, string? error)
    {
        _reloadAsked = false;
        IsLoading = loading;
        Error = error;
    }

    void IWebViewEvents.HistoryChanged(bool canGoBack, bool canGoForward)
    {
        CanGoBack = canGoBack;
        CanGoForward = canGoForward;
    }

    void IWebViewEvents.MessageReceived(string text)
    {
        if (_messages.Count == MaxMessages)
        {
            _messages.Dequeue();
        }

        _messages.Enqueue(text);
    }

    void IWebViewEvents.DownloadStarted(WebDownload download) => _downloads.Add(download);

    void IWebViewEvents.DownloadChanged(WebDownload download)
    {
    }

    void IWebViewEvents.PermissionRequested(WebPermissionRequest request)
    {
        _permissions.RemoveAll(static waiting => waiting.IsAnswered);
        _permissions.Add(request);
    }

    void IWebViewEvents.CertificateError(WebCertificateError error)
    {
        _certificateError?.Refuse();
        _certificateError = error;
    }

    void IWebViewEvents.SignInRequested(WebSignInRequest request)
    {
        _signIn?.Cancel();
        _signIn = request;
    }

    void IWebViewEvents.ContextMenuRequested(WebContextMenu menu)
    {
        _contextMenu?.Close();
        _contextMenu = menu;
    }

    void IWebViewEvents.FindChanged(int matches, int active)
    {
        FindMatches = matches;
        FindActive = active;
    }

    void IWebViewEvents.ZoomChanged(double zoom) => Zoom = zoom;

    void IWebViewEvents.AudioChanged(bool muted, bool playing)
    {
        IsMuted = muted;
        IsPlayingAudio = playing;
    }

    void IWebViewEvents.FullScreenChanged(bool fullScreen) => IsFullScreen = fullScreen;

    void IWebViewEvents.FaviconChanged(string? address, byte[]? png)
    {
        FaviconAddress = address;
        Favicon = png;
    }

    void IWebViewEvents.PdfSaved(string path, bool saved) =>
        PdfStatus = saved ? WebPdfStatus.Saved : WebPdfStatus.Failed;

    void IWebViewEvents.CookiesRead(IReadOnlyList<WebCookie> cookies) => _cookies = cookies;

    void IWebViewEvents.DataCleared() => IsClearingData = false;

    void IWebViewEvents.PageCrashed()
    {
        if (_reloadAsked)
        {
            // Reloaded between the crash and its being told, which is seconds on a Linux that writes a core dump: the
            // page had stopped, and the reload went to the process that was ending.
            _reloadAsked = false;
            IsLoading = false;
            _engine?.Reload();
            return;
        }

        IsCrashed = true;
        IsLoading = false;
        Error = CushtyWords.PageCrashed;
    }

    /// <summary>Closes the engine: its page and processes go. The state shows nothing after.</summary>
    public void Dispose()
    {
        _disposed = true;
        DropRequests();
        _engine?.Dispose();
        _engine = null;
        Status = WebViewStatus.NotStarted;
    }
}

/// <summary>
/// Formats <c>state.PostMessage($"...")</c> into the web view's own buffer, numbers and dates in the language shown.
/// </summary>
[InterpolatedStringHandler]
public ref struct WebMessageText
{
    private readonly WebViewState _state;
    private int _length;

    /// <summary>Called by the compiler for a <c>$"..."</c> given as a message.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public WebMessageText(int literalLength, int formattedCount, WebViewState state)
    {
        _state = state;
        Room(literalLength + (formattedCount * 8));
    }

    internal readonly ReadOnlySpan<char> Written => _state.Outgoing.AsSpan(0, _length);

    /// <summary>Called by the compiler for the words between holes.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendLiteral(string value) => AppendFormatted(value.AsSpan());

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(string? value) => AppendFormatted(value.AsSpan());

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(ReadOnlySpan<char> value)
    {
        Room(value.Length);
        value.CopyTo(_state.Outgoing.AsSpan(_length));
        _length += value.Length;
    }

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AppendFormatted<T>(T value) => AppendFormatted(value, null);

    // AggressiveOptimization: the `is ISpanFormattable` test boxes a number in unoptimised JIT code.
    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AppendFormatted<T>(T value, string? format)
    {
        // Numbers, dates and the rest written in place, none boxed; anything else as its text.
        if (value is ISpanFormattable)
        {
            int written;
            while (!((ISpanFormattable)value).TryFormat(
                _state.Outgoing.AsSpan(_length), out written, format, AppLanguage.Culture))
            {
                Grow();
            }

            _length += written;
            return;
        }

        AppendFormatted(value is IFormattable formattable
            ? formattable.ToString(format, AppLanguage.Culture)
            : value?.ToString());
    }

    private readonly void Room(int more)
    {
        while (_state.Outgoing.Length - _length < more)
        {
            Grow();
        }
    }

    private readonly void Grow() => Array.Resize(ref _state.Outgoing, _state.Outgoing.Length * 2);
}
