using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// The application thread's handle to the presentation side. Everything here is cheap and
/// allocation-free: commands are copied into a bounded ring and published on <see cref="Commit"/>.
/// </summary>
public sealed class UiContext : ICompositorSink
{
    private readonly CommandQueue _queue;
    private readonly PresentationSnapshot _snapshot;
    private long _inputTimestamp;

    internal UiContext(CommandQueue queue, PresentationSnapshot snapshot, AnimationClock clock)
    {
        _queue = queue;
        _snapshot = snapshot;
        Clock = clock;
        _activeAt = clock.Now;
    }

    /// <summary>
    /// How long a window goes without an event (input, a posted event, a resize) before it gives back what grew
    /// for a busier moment (<see cref="AppBase.OnRest"/>).
    /// </summary>
    public const double RestSeconds = 10;

    private double _activeAt;
    private bool _rested;
    private bool _onlyChanged; // since the last rest the page rendered again, with no event for it

    /// <summary>When the window is next at rest, or infinity once it has rested with nothing since.</summary>
    internal double RestDue => _rested ? double.PositiveInfinity : _activeAt + RestSeconds;

    /// <summary>Something happened: the rest is counted from now.</summary>
    internal void MarkActive()
    {
        _activeAt = Now;
        _rested = false;
        _onlyChanged = false;
    }

    /// <summary>
    /// The page rendered again. After a rest, that alone asks for the next one, counted from the last such render:
    /// code that changes the page with no event (an awaiting command, a timer) grows it as input does. A rest that
    /// input asked for isn't put off, so a clock that ticks each second still has it.
    /// </summary>
    internal void MarkRendered()
    {
        if (!_rested && !_onlyChanged)
        {
            return;
        }

        _activeAt = Now;
        _rested = false;
        _onlyChanged = true;
    }

    /// <summary>Calls <see cref="AppBase.OnRest"/> once the window has rested <see cref="RestSeconds"/>.</summary>
    internal void RestIfDue(AppBase app)
    {
        if (Now < RestDue)
        {
            return;
        }

        app.OnRest(this);
        _rested = true; // after: a render of the rest's own asks for no other
        _onlyChanged = false;
    }

    /// <summary>
    /// The clock the window's animations and timers run by; <see cref="Now"/> is its time. A test's can be set by hand.
    /// Give it to what waits, <c>await Task.Delay(TimeSpan.FromSeconds(5), Context.Clock)</c>, and the wait follows a
    /// test's clock and a recording's too, where a plain <c>Task.Delay</c> runs on real time.
    /// </summary>
    public AnimationClock Clock { get; }

    /// <summary>Platform text input (IME, clipboard) for text fields; null when the host has none.</summary>
    public ITextInputHost? TextInput { get; internal set; }

    /// <summary>
    /// App-thread text shaper, in the fonts the window's text is drawn in: its theme's from the start of the render
    /// that changes to them, so ask for it each time rather than keep it. Null when no font could be found.
    /// </summary>
    public ITextShaper? Shaper { get; internal set; }

    /// <summary>The time on the window's clock, in seconds.</summary>
    public double Now => Clock.Now;

    /// <summary>Window size in logical pixels.</summary>
    public float Width
    {
        get
        {
            SizeReads++;
            return _size.Width;
        }
        internal set => _size.Width = value;
    }

    /// <inheritdoc cref="Width"/>
    public float Height
    {
        get
        {
            SizeReads++;
            return _size.Height;
        }
        internal set => _size.Height = value;
    }

    // The size as the framework reads it to lay the window out.
    internal (float Width, float Height) Size => _size;
    private (float Width, float Height) _size;

    /// <summary>
    /// How many times the window's size or bounds were read: a page that read them as it rendered renders again at
    /// each size, where another is only laid out again.
    /// </summary>
    internal int SizeReads { get; set; }

    /// <summary>How many pixels of the screen one unit of layout takes: 1.5 at 150%.</summary>
    public float Scale { get; internal set; } = 1;

    /// <summary>
    /// The OS's light or dark preference, kept current by the host (<c>UiApp.Theme = Theme.System</c> follows it).
    /// </summary>
    public CushtyUI.SystemTheme SystemTheme { get; set; }

    /// <summary>
    /// The accent colour the user picked for the whole system, where there is one (Windows, macOS and a Linux desktop
    /// whose settings portal gives one), null elsewhere; kept current by the host as <see cref="SystemTheme"/> is, a
    /// change heard as it is. <c>Theme = Theme.System.WithAccent(colour)</c> takes it.
    /// </summary>
    public ColorF? SystemAccent { get; set; }

    /// <summary>
    /// True where the system shows a window's <c>MenuBar</c> in a menu bar of its own (a Mac's): there the bar takes
    /// no room in the window and isn't drawn, and its menus are read from the tree. Set by the host as it starts.
    /// </summary>
    public static bool SystemMenuBar { get; set; }

    /// <summary>
    /// Reduced-motion preference: when true, animated property changes snap instead. What says something is loading (a
    /// spinner, a skeleton, a progress bar with no value) keeps going, as a still one looks stuck. True while the OS
    /// asks for it (<see cref="SystemReducedMotion"/>) or the window is drawn on the CPU
    /// (<see cref="SoftwareRendering"/>), whatever the app set.
    /// </summary>
    public bool ReducedMotion
    {
        get => _reducedMotion || SystemReducedMotion || SoftwareRendering;
        set => _reducedMotion = value;
    }

    private bool _reducedMotion;

    /// <summary>
    /// The OS asks for less motion: GNOME's and KDE's animations off or the portal's <c>reduced-motion</c> on Linux,
    /// "Animation effects" off on Windows. Kept current by the host.
    /// </summary>
    public bool SystemReducedMotion { get; set; }

    /// <summary>
    /// The window is drawn on a CPU adapter (WARP, lavapipe), where it started with no GPU or went after repeated
    /// device losses: each frame there costs a CPU core, so motion is off (<see cref="ReducedMotion"/>) and glass is
    /// solid (<see cref="ReducedTransparency"/>). Kept current by the host.
    /// </summary>
    public bool SoftwareRendering { get; set; }

    /// <summary>
    /// The text size the OS asks for, as a multiple of the page's (GNOME's and KDE's text scaling factor, Windows'
    /// "Text size"), kept current by the host: 1.25 makes 14 px text 17.5 px. An app may set its own; the OS's
    /// next change replaces it.
    /// </summary>
    public float TextScale { get; set; } = 1;

    /// <summary>
    /// Reduced-transparency preference: when true, glass draws the theme's solid surface. True while the window is
    /// drawn on the CPU (<see cref="SoftwareRendering"/>), where blurring what is behind glass costs a core, whatever
    /// the app set.
    /// </summary>
    public bool ReducedTransparency
    {
        get => _reducedTransparency || SoftwareRendering;
        set => _reducedTransparency = value;
    }

    private bool _reducedTransparency;

    internal bool QuitRequested => _quit.Value;
    private QuitFlag _quit = new();

    /// <summary>Quits the app: every window closes.</summary>
    public void Quit() => _quit.Value = true;

    /// <summary>Shared by the windows of one app, so a quit in any of them ends the loop.</summary>
    internal sealed class QuitFlag
    {
        public bool Value;
    }
    internal QuitFlag SharedQuit { get => _quit; set => _quit = value; }

    // Windows ------------------------------------------------------------------------------------

    internal IWindowSystem? Windows { get; set; }

    // This context's window (null for a host with no window system). Internal: only an app and its views reach their
    // window, as their bare Window.
    internal AppWindow? Window { get; set; }

    /// <summary>
    /// Opens another window for <paramref name="app"/>, owned by this one (kept above it, closed with it). It
    /// opens after the current batch of events: its <see cref="AppWindow.Ui"/> exists from then on, when
    /// <paramref name="app"/>'s OnStart runs. Every window's callbacks run on this same thread.
    /// </summary>
    public AppWindow OpenWindow(AppBase app, WindowOptions? options = null)
    {
        IWindowSystem system = Windows ?? throw new InvalidOperationException("This host can't open windows.");
        var window = new AppWindow(app, options ?? new WindowOptions(), Window, system) { IsOpen = true };
        system.Open(window);
        return window;
    }

    /// <summary>Closes this window after the current batch of events. For the main window that quits.</summary>
    public void CloseWindow()
    {
        if (Window != null)
        {
            Window.Close();
        }
        else
        {
            Quit();
        }
    }

    /// <summary>
    /// Asks the host for another pass over every window after this batch: for state changed in another window's
    /// app (its <c>OnEventsHandled</c> may already have run in this batch).
    /// </summary>
    public void WakeWindows() => Window?.WakeAll();

    /// <summary>
    /// Wakes the app thread from any thread, without allocating: the host runs a batch, and every window's
    /// <c>OnEventsHandled</c>, soon after. What the batch should do must already be queued where the app looks.
    /// </summary>
    public void WakeFromAnyThread()
    {
        CrossThreadWake = true;
        ThreadWake?.Invoke();
    }

    /// <summary>The host's thread-safe wake; null where it looks for itself (headless).</summary>
    internal Action? ThreadWake;

    /// <summary>Set by <see cref="WakeFromAnyThread"/>; the headless host pumps again while it is set.</summary>
    internal volatile bool CrossThreadWake;

    // The window's frame ----------------------------------------------------------------------------

    /// <summary>
    /// What the window's own controls do (minimize, maximize, move, the window menu); null where the host has none.
    /// </summary>
    internal IWindowControls? WindowControls { get; set; }

    // The title the page gave the window in its last render, or the window's own when it gave none: the window is
    // renamed when it changes, for the system and for screen readers.
    internal void ShowTitle(string? title)
    {
        if (Window == null)
        {
            return;
        }

        string wanted = title ?? Window.Options.Title;
        if (wanted == Window.Title)
        {
            return;
        }

        Window.Title = wanted;
        WindowControls?.SetTitle(wanted);
    }

    /// <summary>Who draws this window's frame: the system, the app, or nobody.</summary>
    internal WindowFrame Frame { get; set; }

    /// <summary>
    /// How the desktop draws a window's frame and caption buttons, which a custom frame follows
    /// (<see cref="FrameStyle.Current"/>).
    /// </summary>
    public FrameStyle FrameStyle { get; internal set; } = FrameStyle.Current;

    /// <summary>
    /// The app's icon (<c>DesktopOptions.Icon</c>) as an image, which a custom frame's title bar shows where the
    /// desktop's does; null when the app gave none or it couldn't be read.
    /// </summary>
    public Imaging.ImageSource? AppIcon { get; internal set; }

    /// <summary>The window is maximized (what a title bar shows).</summary>
    internal bool IsMaximized => Window?.State == WindowState.Maximized;

    /// <summary>The window is the active one (true where the host can't tell).</summary>
    internal bool IsActive => Window?.IsActive ?? true;

    /// <summary>
    /// Hands the pointer, held down on the app's title bar, to the system to move the window. The system keeps it
    /// until the button is released, and the release doesn't reach the app. False where the platform can't.
    /// </summary>
    internal bool BeginWindowMove() => WindowControls?.BeginMove() ?? false;

    /// <summary>
    /// Hands the pointer, held down on an edge the app draws, to the system to resize the window from
    /// <paramref name="edge"/>. False where the platform can't (<see cref="WindowCapabilities.Resize"/>).
    /// </summary>
    internal bool BeginWindowResize(FrameEdge edge) => WindowControls?.BeginResize(edge) ?? false;

    /// <summary>Opens the system's window menu (move, size, minimize, close) at (x, y) in logical px.</summary>
    internal bool ShowWindowMenu(float x, float y) => WindowControls?.ShowWindowMenu(x, y) ?? false;

    /// <summary>
    /// Hands the pointer, held down after a left press in the window, to the system to drag <paramref name="data"/>
    /// out to another app: files to a file manager or a mail, text to an editor. Call it from <c>Update</c> while an
    /// <c>OnDrag</c> is held, typically once the pointer leaves the window (<c>drag.WindowPoint</c> outside
    /// <see cref="Width"/> and <see cref="Height"/>) or as soon as the drag starts. The press ends here: the element's
    /// drag gets its release as cancelled, and the system keeps the real one. <paramref name="ended"/> hears what the
    /// target did, on any thread; <c>UiApp.DragOut</c> brings it to <c>Update</c> instead. False where the platform
    /// can't (headless, it is recorded in <c>HeadlessWindowControls.DragsOut</c>).
    /// </summary>
    public bool BeginDragOut(CushtyUI.Platform.DragOutData data, Action<CushtyUI.Platform.DragOutResult>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (WindowControls is not { } controls || !controls.BeginDragOut(data, ended ?? (_ => { })))
        {
            return false;
        }

        DragOutBegun = true;
        return true;
    }

    /// <summary>
    /// <see cref="BeginDragOut"/> can work in this window: ask before preparing files for a drag out, or before
    /// offering one, as it says so only when it's called. False on Windows and macOS for now, true headless.
    /// </summary>
    public bool CanDragOut => WindowControls?.CanDragOut ?? false;

    /// <summary>What the system lets this window do; all of it where the host has no window.</summary>
    internal WindowCapabilities WindowCapabilities =>
        Window?.Capabilities ?? WindowControls?.Capabilities ?? WindowCapabilities.All;

    /// <summary>A drag out began in this pass: the app ends its press before the next event.</summary>
    internal bool DragOutBegun { get; set; }

    /// <summary>A modal child is open: this window takes no input.</summary>
    public bool Blocked => Window is { ModalChildren: > 0 };

    // File dialogs --------------------------------------------------------------------------------

    internal CushtyUI.Platform.IFileDialogHost? FileDialogs { get; set; }
    internal Action<UiContext, CushtyUI.Platform.FileDialogResult>? DeliverFileDialog { get; set; }
    private static int s_dialogIds;

    /// <summary>
    /// Shows a native file dialog over this window and returns at once with the request's id. The answer comes
    /// to this window's app as <see cref="AppBase.OnFileDialog"/>, on the app thread.
    /// </summary>
    public int ShowFileDialog(CushtyUI.Platform.FileDialog dialog)
    {
        CushtyUI.Platform.IFileDialogHost host = FileDialogs
            ?? throw new InvalidOperationException("This host has no file dialogs.");
        int id = Interlocked.Increment(ref s_dialogIds);
        host.Show(dialog, id, result => DeliverFileDialog?.Invoke(this, result));
        return id;
    }

    // Web views -------------------------------------------------------------------------------------

    /// <summary>
    /// Web views to use in place of the window's (a test's stand-in engine); null for the window's own, made by the
    /// first web view.
    /// </summary>
    internal CushtyUI.Platform.IWebViewHost? WebViews { get; set; }

    // Links ----------------------------------------------------------------------------------------

    internal Func<string, bool>? UrlOpener { get; set; }

    /// <summary>
    /// Opens <paramref name="url"/>, an http, https or mailto address, in the desktop's browser or mail app. False
    /// for any other address (<see cref="CushtyUI.Platform.Links.CanOpen"/>: a file, a share or another scheme would
    /// run the program it names), when the host can't, or when the desktop refused it. Headless, it is only recorded
    /// (<c>HeadlessHost.OpenedUrls</c>).
    /// </summary>
    public bool OpenUrl(string url) => CushtyUI.Platform.Links.CanOpen(url) && UrlOpener is { } open && open(url);

    // Clipboard and host -------------------------------------------------------------------------

    private char[] _clipboard = [];

    /// <summary>
    /// Puts <paramref name="text"/> on the clipboard, as a Copy command does. False when the system didn't take it, as
    /// on Windows while another app holds the clipboard: worth saying, or trying again. A browser doesn't say, so there
    /// it is always true. Headless, it goes to the host's own clipboard (<c>HeadlessHost.TextInput.Clipboard</c>).
    /// </summary>
    public bool SetClipboardText(ReadOnlySpan<char> text) => TextInput?.SetClipboardText(text) ?? false;

    /// <summary>
    /// Puts a picture on the clipboard at its full size, for an image editor, a chat or a document to paste,
    /// see-through parts and all. False when <paramref name="picture"/> hasn't loaded or the system didn't take it.
    /// </summary>
    public bool SetClipboardImage(ImageSource picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        if (picture.ToRgba() is not { } pixels)
        {
            return false;
        }

        return TextInput?.SetClipboardImage(pixels) ?? false;
    }

    /// <summary>The host answers <see cref="TakePicture"/>: a browser tab's doesn't.</summary>
    internal bool TakesPictures { get; init; }

    /// <summary>Asks for a picture of a visual as the next frame shows it; null when none of it is shown.</summary>
    internal void TakePicture(int visualId, TaskCompletionSource<ElementPicture?> answer)
    {
        _queue.Pictures.Add(answer);
        Send(new CompositorCommand { Kind = CommandKind.TakePicture, VisualId = visualId, Time = Now });
    }

    /// <summary>The clipboard's plain text, as a Paste command reads it; "" when it holds none.</summary>
    public string ClipboardText()
    {
        if (TextInput is not { } host)
        {
            return "";
        }

        int length = host.GetClipboardText(ref _clipboard);
        length = TextEditor.NormalizeNewlines(_clipboard.AsSpan(0, length));
        return new string(_clipboard, 0, length);
    }

    /// <summary>
    /// The paths of the files on the clipboard, copied in a file manager; empty when it holds none. (The web has none.)
    /// </summary>
    public IReadOnlyList<string> ClipboardFiles() => TextInput?.GetClipboardFiles() ?? [];

    /// <summary>
    /// The picture on the clipboard, a screenshot or one copied in another app, as a PNG file's bytes: for
    /// <c>ImageSource.FromEncoded</c>, or to write to a file. Null when it holds none. (The web has none.)
    /// </summary>
    public byte[]? ClipboardImage()
    {
        byte[]? image = TextInput?.GetClipboardImage();
        if (image == null || Png.IsPng(image))
        {
            return image;
        }

        if (!ImageSource.Decoder.TryDecode(image, out int width, out int height, out byte[] rgba, out _))
        {
            return null; // a kind of picture nothing here reads
        }

        return Png.Encode(new RgbaImage(width, height, rgba));
    }

    /// <summary>
    /// True when the app runs without a window on the desktop: under <c>--headless</c>, a <c>HeadlessHost</c> or a
    /// test. An app checks it before doing what reaches outside its window, such as opening a folder in the file
    /// manager, which a script shouldn't.
    /// </summary>
    public bool IsHeadless { get; internal set; }

    /// <summary>Marks subsequent commands as caused by an input event (for latency measurement).</summary>
    internal void BeginInput(long stopwatchTimestamp) => _inputTimestamp = stopwatchTimestamp;
    internal void EndInput() => _inputTimestamp = 0;

    internal void Send(in CompositorCommand command)
    {
        ref CompositorCommand sent = ref _queue.Next();
        sent = command;
        if (ReducedMotion)
        {
            sent.SpringDuration = 0;
        }

        sent.InputTimestamp = _inputTimestamp;
        _queue.Publish();
    }

    SurfaceUpdates? ICompositorSink.SurfaceUpdates => _queue.SurfaceUpdates;

    void ICompositorSink.Send(in CompositorCommand command) => Send(in command);

    void ICompositorSink.SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs) =>
        _queue.EnqueueGlyphs(visual, glyphs, _inputTimestamp);

    private PlatformEvent[] _posted = new PlatformEvent[16];
    private int _postedHead, _postedCount;

    /// <summary>
    /// Queues a synthetic input event, handled by the host exactly like an OS event (hit testing,
    /// dispatch, latency stamping). Intended for benchmarks and automation. A zero timestamp means "now".
    /// </summary>
    public void PostEvent(PlatformEvent platformEvent)
    {
        if (platformEvent.Timestamp == 0)
        {
            platformEvent.Timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        if (_postedCount == _posted.Length)
        {
            var bigger = new PlatformEvent[_posted.Length * 2];
            for (int i = 0; i < _postedCount; i++)
            {
                bigger[i] = _posted[(_postedHead + i) % _posted.Length];
            }

            _posted = bigger;
            _postedHead = 0;
        }

        _posted[(_postedHead + _postedCount) % _posted.Length] = platformEvent;
        _postedCount++;
    }

    internal bool HasPostedEvents => _postedCount > 0;

    internal int PostedEventCount => _postedCount;

    internal bool TryTakePostedEvent(out PlatformEvent platformEvent)
    {
        if (_postedCount == 0)
        {
            platformEvent = default;
            return false;
        }

        platformEvent = _posted[_postedHead];
        _postedHead = (_postedHead + 1) % _posted.Length;
        _postedCount--;
        return true;
    }

    internal void CreateVisual(int id) => Send(CompositorCommand.Create(id, Now));
    internal void RemoveVisual(int id) => Send(CompositorCommand.Remove(id, Now));

    internal void Set(int id, VisualProperty property, Vector4 value) =>
        Send(CompositorCommand.Set(id, property, value, Now));

    internal void Animate(int id, VisualProperty property, Vector4 value, in SpringSpec spring) =>
        Send(CompositorCommand.Animate(id, property, value, spring, Now));

    internal void SetBounds(int id, RectF bounds)
        => Set(id, VisualProperty.Bounds, new Vector4(bounds.X, bounds.Y, bounds.Width, bounds.Height));

    internal void SetBackground(ColorF color) => Send(CompositorCommand.Background(color, Now));

    /// <summary>Publishes all commands sent since the last commit and wakes the render thread.</summary>
    public void Commit() => _queue.Commit();

    internal bool HasUncommitted => _queue.HasUncommitted;

    /// <summary>Top-most visual under a logical-pixel point, as last presented on screen; -1 if none.</summary>
    public int HitTest(float x, float y) => _snapshot.HitTest(x, y);

    /// <summary>
    /// Like <see cref="HitTest(float, float)"/>, skipping the visuals in <paramref name="skip"/> (drag previews).
    /// </summary>
    public int HitTest(float x, float y, ReadOnlySpan<int> skip) => _snapshot.HitTest(x, y, skip);

    internal PresentationSnapshot Snapshot => _snapshot;

    /// <summary>Frames the render thread has presented so far.</summary>
    public long PresentedFrame => _snapshot.Frame;

    /// <summary>
    /// Advances on every present and when the render thread is idle with nothing to present. Pace
    /// once-per-frame work on this: waiting for <see cref="PresentedFrame"/> after work that changed
    /// nothing on screen waits forever.
    /// </summary>
    public long PaceTick => _snapshot.PaceTick;

    /// <summary>
    /// Delivers a PresentationChanged event after the render thread's next present (or at once if it is
    /// idle). For work paced to one per frame: do it now if a frame was presented since the last time,
    /// otherwise call this and do it on the wake-up.
    /// </summary>
    public void WakeAfterNextPresent()
    {
        _snapshot.RequestWake();
        _queue.Wake();
    }

    /// <summary>
    /// Delivers a PresentationChanged event once what was sent so far is taken into a frame (or at once if the render
    /// thread is idle): a page rendering every frame renders again then, one render a frame.
    /// </summary>
    internal void WakeWhenInFrame()
    {
        _snapshot.RequestFrameWake(_queue.Sent);
        _queue.Wake();
    }
}
