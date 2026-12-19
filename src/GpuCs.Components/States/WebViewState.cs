using GpuCs.Platform;

namespace GpuCs.UI;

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

/// <summary>
/// A web page for <c>WebView</c>, drawn by the browser engine the system has (WebView2 on Windows, WebKitGTK on
/// Linux): keep one per page shown and pass it on every render. Opening an address, going back and forward and
/// reloading are calls on it, and what the page shows (its address, title, loading and history) is read back from
/// it; the window renders again as they change, and the view's message runs. The page talks to the app in text:
/// <c>gpucs.postMessage(text)</c> in its script comes out of <see cref="TryTakeMessage"/>, and
/// <see cref="PostMessage"/> reaches its <c>gpucs.addEventListener('message', e => e.data)</c>.
/// <para>What the page shows is untrusted: a link it opens in a new window goes to the system's browser (an http,
/// https or mailto address only), <c>file:</c> and other schemes aren't opened unless the settings allow them, and a
/// download is refused. Dispose it when the page is gone for good: its engine's processes end.</para>
/// </summary>
public sealed class WebViewState : IWebViewEvents, IDisposable
{
    // Messages kept for the app to take: the oldest go past this many, as a page could send without end.
    private const int MaxMessages = 256;

    private readonly Queue<string> _messages = new();
    private IWebView? _engine;
    private (Kind What, string? Text) _asked; // what to show once the engine is up
    private bool? _dark;
    private bool _disposed;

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

    public void GoBack() => Running()?.GoBack();

    public void GoForward() => Running()?.GoForward();

    public void Reload() => Running()?.Reload();

    /// <summary>Stops the page loading.</summary>
    public void Stop() => Running()?.Stop();

    /// <summary>
    /// Sends <paramref name="text"/> to the page, heard by <c>gpucs.addEventListener('message', e => ...)</c> as
    /// <c>e.data</c>. Nothing happens while no page is running.
    /// </summary>
    public void PostMessage(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Running()?.PostMessage(text);
    }

    /// <summary>Runs <paramref name="script"/> in the page, not waiting for it. Nothing while none is running.</summary>
    public void RunScript(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        Running()?.RunScript(script);
    }

    /// <summary>
    /// The oldest message the page sent with <c>gpucs.postMessage</c> not yet taken: text the app parses, as any
    /// input from the page is untrusted. Take them in the view's message, as each comes.
    /// </summary>
    public bool TryTakeMessage(out string text) => _messages.TryDequeue(out text!);

    /// <summary>The engine for this state, made over the window as it's first shown there; null where there's none.
    /// </summary>
    internal IWebView? Start(IWebViewHost host, bool dark)
    {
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
    }

    bool IWebViewEvents.NavigationStarting(string address, bool byUser) =>
        AllowNavigation?.Invoke(address) ?? true;

    bool IWebViewEvents.NewWindowRequested(string address) => NewWindow?.Invoke(address) ?? false;

    void IWebViewEvents.AddressChanged(string address) => Address = address;

    void IWebViewEvents.TitleChanged(string title) => Title = title;

    void IWebViewEvents.LoadingChanged(bool loading, string? error)
    {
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

    /// <summary>Closes the engine: its page and processes go. The state shows nothing after.</summary>
    public void Dispose()
    {
        _disposed = true;
        _engine?.Dispose();
        _engine = null;
        Status = WebViewStatus.NotStarted;
    }
}
