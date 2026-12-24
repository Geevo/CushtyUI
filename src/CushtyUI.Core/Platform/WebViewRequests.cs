namespace CushtyUI.Platform;

// What a page asks of the app, and what the app asks of the page's engine, the same on every system. Each engine fills
// these from its own calls (see WebView2View, MacWebViews and LinuxWebViews for how each maps); what an engine can't do
// says so (WebViewFeatures) rather than doing nothing.

/// <summary>
/// What the app answers itself rather than leaving to the engine's defaults, chosen as the view is made.
/// </summary>
[Flags]
public enum WebAsks : byte
{
    /// <summary>The defaults: downloads saved where the engine puts them (if allowed), permissions refused, a site with
    /// a certificate that isn't valid refused, sign-in by the engine's own prompt, the engine's own context
    /// menu.</summary>
    None = 0,
    /// <summary>Each download waits for the app to say where it goes (<see cref="WebDownload.SaveTo"/>) or cancel it.
    /// </summary>
    Downloads = 1,
    /// <summary>
    /// The kinds in <see cref="WebViewSettings.Permissions"/> wait for the app to allow or refuse them.
    /// </summary>
    Permissions = 2,
    /// <summary>A site whose certificate isn't valid waits for the app to go on to it or refuse it.</summary>
    CertificateErrors = 4,
    /// <summary>
    /// A site asking to sign in (HTTP basic or digest) waits for the app's name and password, or none.
    /// </summary>
    SignIn = 8,
    /// <summary>A right click waits for the app's own menu (<see cref="WebContextMenu"/>) in place of the engine's.
    /// </summary>
    ContextMenu = 16,
}

/// <summary>What a page may ask permission for.</summary>
[Flags]
public enum WebPermission : byte
{
    /// <summary>Nothing.</summary>
    None = 0,
    /// <summary>Seeing through the camera.</summary>
    Camera = 1,
    /// <summary>Hearing through the microphone.</summary>
    Microphone = 2,
    /// <summary>Where the device is (geolocation).</summary>
    Location = 4,
    /// <summary>Showing the system's notifications.</summary>
    Notifications = 8,
    /// <summary>Reading the clipboard from script.</summary>
    ClipboardRead = 16,
    /// <summary>Anything else (MIDI, local fonts, window management): refused unless the app asks for these.</summary>
    Other = 32,
}

/// <summary>Where a download is.</summary>
public enum WebDownloadStatus : byte
{
    /// <summary>Waiting for the app to say where it goes (<see cref="WebAsks.Downloads"/>).</summary>
    Asking,
    /// <summary>The bytes are coming.</summary>
    Running,
    /// <summary>The whole file is saved.</summary>
    Done,
    /// <summary>It stopped before its end: the connection, the site or the disk.</summary>
    Failed,
    /// <summary>The app or the person stopped it.</summary>
    Cancelled,
}

/// <summary>
/// A file the page downloads: where it goes, how far it got. The engine updates it, on the app thread, and the view
/// renders again as it does.
/// </summary>
public sealed class WebDownload
{
    internal WebDownload(string address, string name, string? mimeType, long? size, string path)
    {
        Address = address;
        Name = name;
        MimeType = mimeType;
        Size = size;
        Path = path;
    }

    /// <summary>Where it comes from.</summary>
    public string Address { get; }

    /// <summary>The file's name, as the site suggests it.</summary>
    public string Name { get; }

    /// <summary>What it is, as the site says (text/csv), or null.</summary>
    public string? MimeType { get; }

    /// <summary>Its size in bytes, or null while the site hasn't said.</summary>
    public long? Size { get; internal set; }

    /// <summary>The bytes come so far.</summary>
    public long Received { get; internal set; }

    /// <summary>Where it's saved: the engine's choice until the app gives another.</summary>
    public string Path { get; internal set; }

    /// <summary>Whether it's waiting, running or how it ended.</summary>
    public WebDownloadStatus Status { get; internal set; }

    /// <summary>Why it failed, in words for the person, or null.</summary>
    public string? Error { get; internal set; }

    // The engine's: where it goes (null cancels it while asking), and cancelling it after.
    internal Action<WebDownload, string?>? Answer;
    internal Action<WebDownload>? Cancelling;

    /// <summary>Saves it to <paramref name="path"/>, while it's <see cref="WebDownloadStatus.Asking"/>.</summary>
    public void SaveTo(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Status != WebDownloadStatus.Asking)
        {
            return;
        }

        Path = path;
        Status = WebDownloadStatus.Running;
        TakeAnswer()?.Invoke(this, path);
    }

    /// <summary>Stops it: asked or running, it's cancelled and what came of it deleted.</summary>
    public void Cancel()
    {
        switch (Status)
        {
            case WebDownloadStatus.Asking:
                Status = WebDownloadStatus.Cancelled;
                TakeAnswer()?.Invoke(this, null);
                break;
            case WebDownloadStatus.Running:
                Status = WebDownloadStatus.Cancelled;
                Cancelling?.Invoke(this);
                break;
        }
    }

    private Action<WebDownload, string?>? TakeAnswer()
    {
        Action<WebDownload, string?>? answer = Answer;
        Answer = null;
        return answer;
    }
}

/// <summary>A page asking for a permission, waiting for <see cref="Allow"/> or <see cref="Refuse"/>.</summary>
public sealed class WebPermissionRequest
{
    private Action<bool>? _answer;

    internal WebPermissionRequest(string origin, WebPermission kind, bool byUser, Action<bool> answer)
    {
        Origin = origin;
        Kind = kind;
        ByUser = byUser;
        _answer = answer;
    }

    /// <summary>The address of the page asking.</summary>
    public string Origin { get; }

    /// <summary>What the page asks for.</summary>
    public WebPermission Kind { get; }

    /// <summary>The person did something that asked for it (a click), rather than the page by itself.</summary>
    public bool ByUser { get; }

    /// <summary>It was answered, or dropped with its page.</summary>
    public bool IsAnswered => _answer == null;

    /// <summary>Gives the page what it asked for.</summary>
    public void Allow() => Answer(true);

    /// <summary>Tells the page no.</summary>
    public void Refuse() => Answer(false);

    internal void Answer(bool allow)
    {
        Action<bool>? answer = _answer;
        _answer = null;
        answer?.Invoke(allow);
    }
}

/// <summary>A site whose certificate isn't valid, waiting for <see cref="GoOn"/> or <see cref="Refuse"/>.</summary>
public sealed class WebCertificateError
{
    private Action<bool>? _answer;

    internal WebCertificateError(string address, string problem, string? subject, string? issuer, Action<bool> answer)
    {
        Address = address;
        Problem = problem;
        Subject = subject;
        Issuer = issuer;
        _answer = answer;
    }

    /// <summary>The address that was to be opened.</summary>
    public string Address { get; }

    /// <summary>What's wrong with it, in words for the person.</summary>
    public string Problem { get; }

    /// <summary>Who the certificate says the site is, where the engine says.</summary>
    public string? Subject { get; }

    /// <summary>Who issued it, where the engine says.</summary>
    public string? Issuer { get; }

    /// <inheritdoc cref="WebPermissionRequest.IsAnswered"/>
    public bool IsAnswered => _answer == null;

    /// <summary>Opens the site anyway, for this view while it lasts.</summary>
    public void GoOn() => Answer(true);

    /// <summary>Doesn't open it: the page says why.</summary>
    public void Refuse() => Answer(false);

    internal void Answer(bool goOn)
    {
        Action<bool>? answer = _answer;
        _answer = null;
        answer?.Invoke(goOn);
    }
}

/// <summary>A site asking to sign in, waiting for <see cref="SignIn"/> or <see cref="Cancel"/>.</summary>
public sealed class WebSignInRequest
{
    private Action<string?, string?>? _answer;

    internal WebSignInRequest(string address, string realm, Action<string?, string?> answer)
    {
        Address = address;
        Realm = realm;
        _answer = answer;
    }

    /// <summary>The address that asks for a name and password.</summary>
    public string Address { get; }

    /// <summary>What the site calls what's signed in to (its realm), as it says it.</summary>
    public string Realm { get; }

    // An engine that gives the site's whole challenge (Basic realm="Staff"): its realm, as the others give it.
    internal static string RealmOf(string challenge)
    {
        const string Realm = "realm=\"";
        int start = challenge.IndexOf(Realm, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return challenge;
        }

        start += Realm.Length;
        int end = challenge.IndexOf('"', start);
        return end < 0 ? challenge[start..] : challenge[start..end];
    }

    /// <inheritdoc cref="WebPermissionRequest.IsAnswered"/>
    public bool IsAnswered => _answer == null;

    /// <summary>
    /// Signs in with <paramref name="name"/> and <paramref name="password"/>, used once and not kept.
    /// </summary>
    public void SignIn(string name, string password)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);
        Answer(name, password);
    }

    /// <summary>Doesn't sign in: the site's own answer to that shows.</summary>
    public void Cancel() => Answer(null, null);

    internal void Answer(string? name, string? password)
    {
        Action<string?, string?>? answer = _answer;
        _answer = null;
        answer?.Invoke(name, password);
    }
}

/// <summary>What was right-clicked.</summary>
[Flags]
public enum WebMenuTarget : byte
{
    /// <summary>The page itself, nothing in particular.</summary>
    Page = 0,
    /// <summary>A link.</summary>
    Link = 1,
    /// <summary>A picture.</summary>
    Image = 2,
    /// <summary>A video or audio element.</summary>
    Media = 4,
    /// <summary>Selected text.</summary>
    Selection = 8,
    /// <summary>A field or other text that can be typed in.</summary>
    Editable = 16,
}

/// <summary>One of the engine's commands for a context menu (Copy, Save image as, Inspect).</summary>
public sealed class WebMenuCommand
{
    internal WebMenuCommand(int id, string name, string label, bool enabled, bool isChecked, bool separator)
    {
        Id = id;
        Name = name;
        Label = label;
        IsEnabled = enabled;
        IsChecked = isChecked;
        IsSeparator = separator;
    }

    /// <summary>The engine's number for it, for this menu.</summary>
    public int Id { get; }

    /// <summary>
    /// What it does, the same in every language (copy, paste, saveImageAs), where the engine names it.
    /// </summary>
    public string Name { get; }

    /// <summary>What the engine shows for it, in the person's language.</summary>
    public string Label { get; }

    /// <summary>It can be run now; one that can't is shown greyed.</summary>
    public bool IsEnabled { get; }

    /// <summary>It's an option that's on, shown with a tick.</summary>
    public bool IsChecked { get; }

    /// <summary>A line between groups, not a command.</summary>
    public bool IsSeparator { get; }
}

/// <summary>
/// A right click in the page with <see cref="WebAsks.ContextMenu"/>: what's under it and the engine's commands for
/// it, for the app's own menu, which runs one (<see cref="Run"/>) or none (<see cref="Close"/>).
/// </summary>
public sealed class WebContextMenu
{
    private Action<int>? _answer;

    internal WebContextMenu(
        float x, float y, WebMenuTarget target, string? link, string? source, string? selection,
        IReadOnlyList<WebMenuCommand> commands, Action<int> answer)
    {
        X = x;
        Y = y;
        Target = target;
        LinkAddress = link;
        SourceAddress = source;
        SelectedText = selection;
        Commands = commands;
        _answer = answer;
    }

    /// <summary>
    /// Where it was clicked, in logical px in the window: where the app's menu opens
    /// (<c>ContextMenu().At(menu.X, menu.Y)</c>).
    /// </summary>
    public float X { get; }

    /// <summary>As <see cref="X"/>, down from the window's top.</summary>
    public float Y { get; }

    /// <summary>What was right-clicked: a link, a picture, selected text, or several at once.</summary>
    public WebMenuTarget Target { get; }

    /// <summary>The link's address, for a link.</summary>
    public string? LinkAddress { get; }

    /// <summary>The image's or media's address, for one.</summary>
    public string? SourceAddress { get; }

    /// <summary>The text selected, for a selection.</summary>
    public string? SelectedText { get; }

    /// <summary>The engine's commands for what was clicked, in its order, separators between groups.</summary>
    public IReadOnlyList<WebMenuCommand> Commands { get; }

    /// <inheritdoc cref="WebPermissionRequest.IsAnswered"/>
    public bool IsAnswered => _answer == null;

    /// <summary>Runs one of the engine's <see cref="Commands"/>, and the menu is done.</summary>
    public void Run(WebMenuCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        Answer(command.Id);
    }

    /// <summary>The menu closed with none of the engine's commands run (the app's own, or none).</summary>
    public void Close() => Answer(-1);

    internal void Answer(int command)
    {
        Action<int>? answer = _answer;
        _answer = null;
        answer?.Invoke(command);
    }
}

/// <summary>A request for the app's own pages (<see cref="WebViewSettings.AppPages"/>).</summary>
public readonly record struct WebResourceRequest(string Address, string Path, string Method);

/// <summary>What the app answers a request for one of its own pages with: the bytes, what they are, a status.</summary>
public sealed class WebResource
{
    private WebResource(byte[]? bytes, Stream? stream, string contentType, int status)
    {
        Bytes = bytes;
        Stream = stream;
        ContentType = contentType;
        Status = status;
    }

    /// <summary>The whole content, or null where it comes from <see cref="Stream"/>.</summary>
    public byte[]? Bytes { get; }

    /// <summary>Read to its end and disposed by the engine, on the app thread.</summary>
    public Stream? Stream { get; }

    /// <summary>What it is (text/html; charset=utf-8).</summary>
    public string ContentType { get; }

    /// <summary>The HTTP status: 200, or 404 and the like.</summary>
    public int Status { get; }

    /// <summary>Content already in memory, such as a picture, with its type (<c>image/png</c>).</summary>
    public static WebResource FromBytes(byte[] bytes, string contentType, int status = 200)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return new WebResource(bytes, null, contentType, status);
    }

    /// <summary>Text, sent as UTF-8: a page unless <paramref name="contentType"/> says otherwise.</summary>
    public static WebResource FromText(string text, string contentType = "text/html; charset=utf-8", int status = 200)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new WebResource(System.Text.Encoding.UTF8.GetBytes(text), null, contentType, status);
    }

    /// <summary>A stream (a file, a resource): the engine reads it to its end and disposes it.</summary>
    public static WebResource FromStream(Stream stream, string contentType, int status = 200)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new WebResource(null, stream, contentType, status);
    }

    /// <summary>Nothing there: 404.</summary>
    public static WebResource NotFound() => new([], null, "text/plain", 404);

    /// <summary>The whole body, the stream read to its end and disposed.</summary>
    public byte[] ReadAll()
    {
        if (Bytes != null)
        {
            return Bytes;
        }

        using Stream stream = Stream!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}

/// <summary>A cookie of the view's sites.</summary>
public sealed record WebCookie(string Name, string Value, string Domain, string Path = "/")
{
    /// <summary>When it ends; null for when the app closes (a session cookie).</summary>
    public DateTimeOffset? Expires { get; init; }

    /// <summary>Scripts can't read it.</summary>
    public bool HttpOnly { get; init; }

    /// <summary>Sent over https only.</summary>
    public bool Secure { get; init; }
}

/// <summary>What <see cref="IWebView.ClearData"/> clears.</summary>
[Flags]
public enum WebData : byte
{
    /// <summary>What sites keep to know the person again: clearing it signs them out.</summary>
    Cookies = 1,
    /// <summary>The disk and memory caches.</summary>
    Cache = 2,
    /// <summary>What sites keep: local and session storage, IndexedDB, service workers.</summary>
    Storage = 4,
    /// <summary>The history of pages visited and downloads.</summary>
    History = 8,
    /// <summary>Passwords and form entries the engine filled in.</summary>
    Autofill = 16,
    /// <summary>Everything the engine keeps.</summary>
    All = Cookies | Cache | Storage | History | Autofill,
}

/// <summary>How a page came to be opened.</summary>
public enum WebNavigationKind : byte
{
    /// <summary>A new page: a link, an address, a script.</summary>
    New,
    /// <summary>Back or forward through the history.</summary>
    BackOrForward,
    /// <summary>The same page loaded again.</summary>
    Reload,
}

/// <summary>A page in the view's history.</summary>
public readonly record struct WebHistoryEntry(string Address, string Title);

/// <summary>What the engine on this system can do beyond showing pages; what it can't does nothing.</summary>
[Flags]
public enum WebViewFeatures : ushort
{
    /// <summary>Nothing beyond showing pages.</summary>
    None = 0,
    /// <summary>Finding text in the page.</summary>
    Find = 1,
    /// <summary>Making the page larger or smaller.</summary>
    Zoom = 2,
    /// <summary>Printing the page.</summary>
    Print = 4,
    /// <summary>Saving the page as a PDF.</summary>
    SaveAsPdf = 8,
    /// <summary>Silencing the page.</summary>
    Mute = 16,
    /// <summary>Reading and setting cookies.</summary>
    Cookies = 32,
    /// <summary>Clearing what the engine keeps (<see cref="WebData"/>).</summary>
    ClearData = 64,
    /// <summary>Giving the site's icon.</summary>
    Favicon = 128,
    /// <summary>Leaving a right click to the app's own menu (<see cref="WebAsks.ContextMenu"/>).</summary>
    ContextMenu = 256,
    /// <summary>Showing pages the app serves itself (<see cref="WebResource"/>).</summary>
    AppPages = 512,
}
