using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting.Tray;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Platform.AtSpi;
using CushtyUI.Rendering;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Hosting;

/// <summary>
/// What a <see cref="HeadlessHost"/> starts with: its window, fonts, theme settings and whether it draws.
/// </summary>
public sealed record HeadlessOptions
{
    /// <summary>The main window's title (what <c>windows</c> lists).</summary>
    public string Title { get; init; } = "CushtyUI";

    /// <summary>Viewport size in logical pixels.</summary>
    public int Width { get; init; } = 960;
    /// <inheritdoc cref="Width"/>
    public int Height { get; init; } = 640;
    /// <summary>Physical px per logical px: 2 is a high-density screen.</summary>
    public float Scale { get; init; } = 1;

    /// <summary>Fonts for text (the caller keeps ownership). Null: no text is shaped or drawn.</summary>
    public FontLibrary? Fonts { get; init; }

    /// <summary>
    /// Render frames on the GPU into an offscreen texture (needed for <see cref="HeadlessHost.Capture"/>).
    /// False runs the compositor only: layout, motion, hit testing and semantics, with no GPU at all. The environment
    /// variable <c>CUSHTY_HEADLESS_GPU=0</c> does that to every host, for a build machine with no GPU, where drawing
    /// in software is most of a test's time.
    /// </summary>
    public bool Render { get; init; } = true;

    /// <summary>Which GPU rendering backend to use (<c>CUSHTY_RENDERER=vulkan</c>, say, when Auto).</summary>
    public RendererBackend Renderer { get; init; } = RendererBackend.Auto;

    /// <summary>
    /// The tray its windows' icons are in, for a test to give a desktop's own or one that has none. Without it there
    /// is a tray, whose icons are only in the element tree.
    /// </summary>
    internal SystemTray? Tray { get; init; }

    /// <summary>Clock time at start (seconds).</summary>
    public double StartTime { get; init; }

    /// <summary>
    /// Puts the app on the AT-SPI accessibility bus (Linux), so pyatspi or a screen reader can read and drive it
    /// while the caller pumps. Off by default: tests don't touch the session's buses unless they ask to.
    /// </summary>
    public bool Accessibility { get; init; }

    /// <summary>
    /// The OS's light or dark preference the windows start with (<see cref="HeadlessHost.SetSystemTheme"/> changes
    /// it).
    /// </summary>
    public SystemTheme SystemTheme { get; init; }

    /// <summary>
    /// The OS's text size the windows start with, as a multiple (<see cref="HeadlessHost.SetSystemPreferences"/>
    /// changes it); 1 by default, whatever this machine's is, so a script draws the same everywhere.
    /// </summary>
    public float TextScale { get; init; } = 1;

    /// <summary>
    /// The language the app is shown in (<c>ar</c>, <c>pseudo-rtl</c>) while this host is open; disposing it puts the
    /// one before back. The language is the process's, so tests that set one don't run beside others.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>Whether the OS asks for reduced motion as the windows start.</summary>
    public bool SystemReducedMotion { get; init; }

    /// <summary>
    /// The smallest the app lets its window be (its <see cref="WindowOptions.MinWidth"/>): <c>sweep</c> checks there.
    /// </summary>
    public int MinWidth { get; init; }
    /// <inheritdoc cref="MinWidth"/>
    public int MinHeight { get; init; }

    /// <summary>
    /// Who draws the main window's frame (<c>WindowOptions.Frame</c>); a custom one's controls are
    /// <see cref="HeadlessHost.WindowControls"/>.
    /// </summary>
    public WindowFrame Frame { get; init; }

    /// <summary>
    /// Opens the main window maximised (or another state), as <see cref="WindowOptions.State"/>: <see cref="Width"/>
    /// and <see cref="Height"/> are the size it restores to. The viewport stays that size.
    /// </summary>
    public WindowState State { get; init; }

    /// <summary>
    /// The main window's options in full (its size to content, buttons, max size and the rest), in place of
    /// <see cref="Title"/>, <see cref="Width"/>, <see cref="Height"/> and the other window settings here.
    /// </summary>
    public WindowOptions? Window { get; init; }

    /// <summary>Where the main window's top-left is, as <c>WindowOptions.X</c>; null for unknown.</summary>
    public int? X { get; init; }
    /// <inheritdoc cref="X"/>
    public int? Y { get; init; }

    /// <summary>
    /// The desktop's frame to draw a custom frame as (<see cref="FrameStyle.Adwaita"/>,
    /// <see cref="FrameStyle.Breeze"/>); null for this desktop's own.
    /// </summary>
    public FrameStyle? FrameStyle { get; init; }

    /// <summary>
    /// The app's icon, as <see cref="DesktopOptions.Icon"/>: what a custom frame's title bar shows. An SVG is drawn
    /// <see cref="IconSize"/> px square.
    /// </summary>
    public byte[]? Icon
    {
        get => IconRead;
        init
        {
            IconRead = value;
            WindowIcon.UseDecoder();
        }
    }

    // Icon without its setter's call to UseDecoder: for an app's DesktopOptions.Icon, which has made it. A script's
    // host is in every app, and Icon set there would keep the decoders in all of them.
    internal byte[]? IconRead { get; init; }

    /// <summary>The px an SVG <see cref="Icon"/> is drawn at, square.</summary>
    public int IconSize { get; init; } = 128;

    /// <summary>As <see cref="DesktopOptions.QuitWhenLastWindowCloses"/>.</summary>
    public bool QuitWhenLastWindowCloses { get; init; }

    /// <summary>
    /// Runs the rest of awaiting commands in an order this seed picks rather than the order their tasks finished:
    /// those queued together are run shuffled, once each piece of the app's work has its own waiting, so a stale load
    /// that lands after a newer one shows up. Null reads <c>CUSHTY_HEADLESS_SHUFFLE</c> (a seed, or <c>random</c> for
    /// one picked now); either way the seed is written to the error output, so a failing run can be run again.
    /// </summary>
    public int? ShuffleSeed { get; init; }
}

/// <summary>
/// A headless window's own controls, which behave as a window on Windows does: every request is carried out and
/// recorded (its state, bounds, kept on top), and tells the app, as the desktop does; moves, resizes from an edge and
/// window menus handed to the system are counted and recorded.
/// </summary>
public sealed class HeadlessWindowControls : IWindowControls
{
    internal Action? StateChanged;

    /// <summary>Normal, minimised, maximised or full screen: what the app asked for last.</summary>
    public WindowState State
    {
        get;
        set
        {
            field = value;
            StateChanged?.Invoke();
        }
    }

    /// <summary>Whether the window is maximized.</summary>
    public bool IsMaximized => State == WindowState.Maximized;

    /// <summary>On screen: false while the app has the window hidden, or its owner.</summary>
    public bool IsVisible { get; internal set; } = true;

    // Hidden because its owner is: shown again with it.
    internal bool HiddenWithOwner;

    /// <summary>Times the app minimised the window.</summary>
    public int Minimized { get; private set; }

    /// <summary>
    /// The bounds the window was opened with, its size following <see cref="HeadlessHost.Resize"/> and its position
    /// what the app set, while it is normal.
    /// </summary>
    public WindowBounds RestoredBounds { get; internal set; }

    /// <summary>Where it is now: <see cref="RestoredBounds"/> while normal; its viewport's size otherwise.</summary>
    public WindowBounds Bounds => State == WindowState.Normal ? RestoredBounds : RestoredBounds with
    {
        Width = (int)MathF.Round(Size().Width),
        Height = (int)MathF.Round(Size().Height),
    };

    // The viewport's size in logical px, from the host.
    internal Func<(float Width, float Height)> Size = () => (0, 0);

    /// <summary>Kept above other apps' windows: what the app asked for last.</summary>
    public bool TopMost { get; private set; }

    /// <summary>Times the app asked for the user's attention.</summary>
    public int AttentionRequests { get; private set; }

    /// <summary>What the app answered each close request, in order (false: it kept the window open).</summary>
    public List<bool> CloseAnswers { get; } = [];

    /// <summary>Whether the window has its minimise and maximise buttons, as its WindowOptions set them.</summary>
    public (bool Minimize, bool Maximize) Buttons { get; private set; } = (true, true);

    /// <summary>
    /// The user is resizing the window by its frame: set by <see cref="HeadlessHost.SetResizing"/>, as a drag of its
    /// edge starts and ends.
    /// </summary>
    public bool IsResizing { get; internal set; }

    /// <summary>
    /// The system would blur the desktop behind the window: false till a test sets it, as on a system that can't. A
    /// window opened with <see cref="WindowOptions.DesktopBlur"/> follows it as a real one does, and its pictures are
    /// see-through where nothing is filled.
    /// </summary>
    public bool CanBlurDesktop
    {
        get;
        set
        {
            field = value;
            StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// The window is a layer of the desktop: false till a test sets it, as on a system that has none, for a window
    /// opened with <see cref="WindowOptions.Layer"/> too.
    /// </summary>
    public bool IsLayer { get; set; }

    /// <summary>Whether the app has the desktop blurred behind the window now.</summary>
    public bool DesktopBlurred { get; private set; }

    /// <summary>Sets <see cref="DesktopBlurred"/>.</summary>
    public void SetDesktopBlur(bool blurred) => DesktopBlurred = blurred;

    /// <summary>Counts a call for the user's attention, in <see cref="AttentionRequests"/>.</summary>
    public void RequestAttention() => AttentionRequests++;

    /// <summary>What <see cref="AppWindow.GetActivationToken"/> gives: null till a test sets it, as off Wayland.
    /// </summary>
    public string? ActivationToken { get; set; }

    /// <summary>Gives <see cref="ActivationToken"/>.</summary>
    public string? GetActivationToken() => ActivationToken;

    /// <summary>Adds the app's answer to a close request to <see cref="CloseAnswers"/>.</summary>
    public void AnswerClose(bool closing) => CloseAnswers.Add(closing);

    /// <summary>Sets <see cref="Buttons"/>.</summary>
    public void SetButtons(bool minimize, bool maximize) => Buttons = (minimize, maximize);

    /// <summary>Times the app handed the pointer to the system to move the window.</summary>
    public int Moves { get; private set; }

    /// <summary>Each edge the app handed the pointer to the system to resize the window from, in order.</summary>
    public List<FrameEdge> Resizes { get; } = [];

    /// <summary>Where the app opened the window menu, in logical px, each time.</summary>
    public List<System.Numerics.Vector2> Menus { get; } = [];

    /// <summary>The screen the window is on: a made-up one of the window's scale, at the origin.</summary>
    public ScreenInfo Screen
    {
        get
        {
            ScreenAsked++;
            return field;
        }

        internal set;
    } = new("headless", 1, 60, null, null);

    /// <summary>
    /// How often the app asked which screen it's on: a desktop makes its name each time, so the app asks only when the
    /// window may be on another.
    /// </summary>
    internal int ScreenAsked { get; private set; }

    /// <summary>Minimizes the window, and counts it in <see cref="Minimized"/>.</summary>
    public void Minimize()
    {
        Minimized++;
        State = WindowState.Minimized;
    }

    /// <summary>Maximizes the window, or restores it when it is maximized.</summary>
    public void ToggleMaximize() => State = IsMaximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Puts the window in another state.</summary>
    public void SetState(WindowState state)
    {
        if (state == WindowState.Minimized)
        {
            Minimize();
            return;
        }

        State = state;
    }

    /// <summary>Moves or resizes the window; a null X or Y keeps the position.</summary>
    public void SetBounds(WindowBounds bounds)
    {
        WindowBounds restored = RestoredBounds;
        RestoredBounds = new WindowBounds(bounds.X ?? restored.X, bounds.Y ?? restored.Y, bounds.Width, bounds.Height);
        BoundsSet?.Invoke(RestoredBounds);
    }

    // A size the app set, which the viewport takes while the window is normal.
    internal Action<WindowBounds>? BoundsSet;

    /// <summary>Sets <see cref="TopMost"/>.</summary>
    public void SetTopMost(bool topMost)
    {
        TopMost = topMost;
        StateChanged?.Invoke();
    }

    /// <summary>Counts a drag of the title bar, in <see cref="Moves"/>.</summary>
    public bool BeginMove()
    {
        Moves++;
        return true;
    }

    /// <summary>
    /// Records the edge the window is resized from. False where <see cref="Capabilities"/> has no resize.
    /// </summary>
    public bool BeginResize(FrameEdge edge)
    {
        if ((Capabilities & WindowCapabilities.Resize) == 0)
        {
            return false;
        }

        Resizes.Add(edge);
        return true;
    }

    /// <summary>Records where the window menu was asked for.</summary>
    public bool ShowWindowMenu(float x, float y)
    {
        if ((Capabilities & WindowCapabilities.WindowMenu) == 0)
        {
            return false;
        }

        Menus.Add(new System.Numerics.Vector2(x, y));
        return true;
    }

    /// <summary>Each title the app gave the window after it opened, in order.</summary>
    public List<string> Titles { get; } = [];

    /// <summary>Records the window's new title.</summary>
    public void SetTitle(string title) => Titles.Add(title);

    /// <summary>Each drag out of the window the app began, in order, with how to end it.</summary>
    public List<HeadlessDragOut> DragsOut { get; } = [];

    /// <summary>
    /// What the system lets the window do, all of it unless a test says otherwise to play a compositor that won't
    /// (a tiling one with no minimise). Setting it tells the app, as a compositor's change does.
    /// </summary>
    public WindowCapabilities Capabilities
    {
        get;
        set
        {
            field = value;
            StateChanged?.Invoke();
        }
    } = WindowCapabilities.All;

    /// <summary>Used with a TV's remote (<see cref="IWindowControls.Remote"/>), false unless a test says so.</summary>
    public bool Remote { get; set; }

    /// <summary>Whether drags out can begin, true unless a test says otherwise to try a system with none.</summary>
    public bool CanDragOut { get; set; } = true;

    /// <summary>Records what the app dragged out to another app, in <see cref="DragsOut"/>.</summary>
    public bool BeginDragOut(DragOutData data, Action<DragOutResult> ended)
    {
        if (!CanDragOut)
        {
            return false;
        }

        DragsOut.Add(new HeadlessDragOut(data, ended));
        return true;
    }
}

/// <summary>
/// A drag out a headless app began: what it carries, and <see cref="End"/> to finish it as a target would, as the
/// system does on another thread.
/// </summary>
public sealed class HeadlessDragOut(DragOutData data, Action<DragOutResult> ended)
{
    /// <summary>What the drag carries: its text and files.</summary>
    public DragOutData Data { get; } = data;

    /// <summary>How it ended, once it has.</summary>
    public DragOutResult? Result { get; private set; }

    /// <summary>Ends the drag as a target that did <paramref name="result"/> would, once.</summary>
    public void End(DragOutResult result)
    {
        if (Result != null)
        {
            return;
        }

        Result = result;
        ended(result);
    }
}

/// <summary>
/// Text input for a headless host: records what the app asked for and keeps an in-memory clipboard, one for all the
/// app's windows as a computer has one.
/// </summary>
public sealed class HeadlessTextInput : ITextInputHost
{
    private readonly HeldText _held;

    /// <summary>Text input with an empty clipboard of its own.</summary>
    public HeadlessTextInput() => _held = new HeldText();

    /// <summary>A further window's, with the clipboard and the primary selection of <paramref name="first"/>.</summary>
    internal HeadlessTextInput(HeadlessTextInput first) => _held = first._held;

    /// <summary>The app takes typed text now: a field has the focus.</summary>
    public bool Active { get; private set; }
    /// <summary>The field being typed in, logical px in the window: where an input method puts its list.</summary>
    public RectF Area { get; private set; }
    /// <summary>Where the caret is, from <see cref="Area"/>'s left, logical px.</summary>
    public float CaretX { get; private set; }
    /// <summary>The clipboard's plain text: what the app copied, or what a test puts there to paste.</summary>
    public string Clipboard
    {
        get => _held.Text;
        set => _held.Text = value;
    }

    /// <summary>The pointer shape the app last asked for.</summary>
    public PointerCursor Cursor { get; private set; }

    /// <inheritdoc/>
    public void SetCursor(PointerCursor cursor) => Cursor = cursor;

    /// <inheritdoc/>
    public void StartTextInput() => Active = true;
    /// <inheritdoc/>
    public void StopTextInput() => Active = false;

    /// <inheritdoc/>
    public void SetTextInputArea(RectF area, float caretX)
    {
        Area = area;
        CaretX = caretX;
    }

    /// <summary>The clipboard's HTML, beside <see cref="Clipboard"/> ("" when only plain text was put there).</summary>
    public string ClipboardHtml
    {
        get => _held.Html;
        set => _held.Html = value;
    }

    /// <summary>Files on the clipboard, put there by a test as a file manager's copy would; gone with a copy.</summary>
    public IReadOnlyList<string> ClipboardFiles
    {
        get => _held.Files;
        set => _held.Files = value;
    }

    /// <summary>
    /// A picture on the clipboard, an image file's bytes: a PNG the app copied, or put there by a test. Gone with the
    /// next copy.
    /// </summary>
    public byte[]? ClipboardImage
    {
        get => _held.Image;
        set => _held.Image = value;
    }

    /// <summary>
    /// Has the clipboard take nothing the app copies, as Windows does while another app holds it, to test what the app
    /// does then.
    /// </summary>
    public bool ClipboardRefuses
    {
        get => _held.Refuses;
        set => _held.Refuses = value;
    }

    /// <inheritdoc/>
    public bool SetClipboardText(ReadOnlySpan<char> text) => SetClipboard(text, []);

    /// <inheritdoc/>
    public bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        if (ClipboardRefuses)
        {
            return false;
        }

        Clipboard = text.ToString();
        ClipboardHtml = html.ToString();
        ClipboardFiles = [];
        ClipboardImage = null;
        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetClipboardFiles() => ClipboardFiles;

    /// <inheritdoc/>
    public byte[]? GetClipboardImage() => ClipboardImage;

    /// <inheritdoc/>
    public bool SetClipboardImage(RgbaImage picture)
    {
        if (!SetClipboard([], []))
        {
            return false;
        }

        ClipboardImage = Png.Encode(picture);
        return true;
    }

    /// <inheritdoc/>
    public int GetClipboardText(ref char[] buffer) => Read(Clipboard, ref buffer);

    /// <summary>
    /// The primary selection: what the app last offered, or what a test put there as another app would. Kept as
    /// characters, so offering it allocates nothing.
    /// </summary>
    public string PrimarySelection
    {
        get => new(_held.Primary, 0, _held.PrimaryLength);
        set => SetPrimarySelection(value);
    }

    /// <inheritdoc/>
    public void SetPrimarySelection(ReadOnlySpan<char> text)
    {
        if (_held.Primary.Length < text.Length)
        {
            _held.Primary = new char[Math.Max(_held.Primary.Length * 2, text.Length)];
        }

        text.CopyTo(_held.Primary);
        _held.PrimaryLength = text.Length;
    }

    /// <inheritdoc/>
    public int GetPrimarySelection(ref char[] buffer)
    {
        if (buffer.Length < _held.PrimaryLength)
        {
            buffer = new char[_held.PrimaryLength];
        }

        _held.Primary.AsSpan(0, _held.PrimaryLength).CopyTo(buffer);
        return _held.PrimaryLength;
    }

    /// <inheritdoc/>
    public int GetClipboardHtml(ref char[] buffer) => Read(ClipboardHtml, ref buffer);

    private static int Read(string text, ref char[] buffer)
    {
        if (buffer.Length < text.Length)
        {
            buffer = new char[text.Length];
        }

        text.CopyTo(buffer);
        return text.Length;
    }

    // What the computer holds for every window: the clipboard and the primary selection.
    private sealed class HeldText
    {
        public string Text = "";
        public string Html = "";
        public IReadOnlyList<string> Files = [];
        public byte[]? Image;
        public bool Refuses;
        public char[] Primary = new char[256];
        public int PrimaryLength;
    }
}

/// <summary>
/// File dialogs for a headless host: nothing is shown; requests wait in <see cref="Pending"/> until the test or
/// script answers them (oldest first), as a user would.
/// </summary>
public sealed class HeadlessFileDialogs : IFileDialogHost
{
    private readonly List<(FileDialog Dialog, int Id, Action<FileDialogResult> Done)> _pending = [];

    /// <summary>Dialogs shown and not answered yet, oldest first.</summary>
    public IReadOnlyList<FileDialog> Pending => _pending.ConvertAll(pending => pending.Dialog);

    /// <summary>How many dialogs wait for an answer.</summary>
    public int Count => _pending.Count;

    void IFileDialogHost.Show(FileDialog dialog, int id, Action<FileDialogResult> done) =>
        _pending.Add((dialog, id, done));

    /// <summary>
    /// Answers the oldest dialog with these paths (the first filter counts as selected); none cancels it.
    /// </summary>
    public FileDialog Answer(params string[] paths) => Finish(paths, null);

    /// <summary>The user dismissed the oldest dialog.</summary>
    public FileDialog Cancel() => Finish([], null);

    /// <summary>The oldest dialog could not be shown (no portal, say).</summary>
    public FileDialog Fail(string error) => Finish([], error);

    private FileDialog Finish(string[] paths, string? error)
    {
        if (_pending.Count == 0)
        {
            throw new InvalidOperationException("No file dialog is open.");
        }

        (FileDialog? dialog, int id, Action<FileDialogResult>? done) = _pending[0];
        _pending.RemoveAt(0);
        if (dialog.Kind != FileDialogKind.Folder && !dialog.AllowMany && paths.Length > 1)
        {
            string what = dialog.Kind == FileDialogKind.Save ? "file name" : "file";
            throw new ArgumentException($"The dialog takes one {what}, not {paths.Length}.");
        }

        int filter = paths.Length > 0 && dialog.Filters.Length > 0 ? 0 : -1;
        done(new FileDialogResult(id, paths, filter, error));
        return dialog;
    }
}

/// <summary>
/// Runs a <see cref="AppBase"/> with no window, display or second thread: events go in through the
/// same dispatch the desktop host uses, and each <see cref="Pump"/> applies the app's commands to the
/// compositor and produces a frame at the manual clock's time. Time only moves when the caller moves
/// it, so runs are deterministic. With <see cref="HeadlessOptions.Render"/> frames go through the real
/// GPU pipeline into an offscreen texture that <see cref="Capture"/> reads back.
/// <para>For tests, benchmarks and agents that drive and inspect an app.</para>
/// </summary>
public sealed partial class HeadlessHost : IDisposable, IWindowSystem
{
    private readonly AppBase _app;
    private readonly HeadlessHost _root;
    private readonly HeadlessOptions _options;
    // Root only: every open window (the main one first), what the batch asked to open and close, answered dialogs.
    private readonly List<HeadlessHost> _windows = [];
    private readonly List<AppWindow> _toOpen = [], _toClose = [], _toApply = [];
    private readonly Queue<(UiContext Ui, FileDialogResult Result)> _dialogResults = new();
    private readonly WindowSemantics _semantics = new();
    private bool _wake;
    private readonly CommandQueue _queue = new();
    private readonly FontShaper? _shaper;
    private readonly FontRasterizer? _rasterizer;
    private readonly GlyphCache? _glyphs;
    private readonly global::CushtyUI.Scene.Scene _scene = new();
    private readonly IRenderer? _renderer;

    /// <summary>Tests: the renderer, when <see cref="HeadlessOptions.Render"/> made one.</summary>
    internal IRenderer? Renderer => _renderer;
    private bool _presentationPending;
    private int _lastScrollVersion;

    /// <summary>The seed the rest of awaiting commands is shuffled by, or null when it runs in order.</summary>
    public int? ShuffleSeed { get; private set; }

    private static int? SeedFromEnvironment()
    {
        string? setting = Environment.GetEnvironmentVariable("CUSHTY_HEADLESS_SHUFFLE");
        if (string.IsNullOrEmpty(setting))
        {
            return null;
        }

        if (setting == "random")
        {
            return Random.Shared.Next();
        }

        return int.Parse(setting, CultureInfo.InvariantCulture);
    }

    // The app's icon decoded as the desktop host decodes it; a bad image is said and left out.
    private static CushtyUI.Imaging.ImageSource? AppIconOf(HeadlessOptions options)
    {
        if (options.Icon == null)
        {
            return null;
        }

        CushtyUI.Imaging.ImageSource.InstallDefaultDecoder();
        (WindowIcon? icon, string? error) = WindowIcon.Reader!(options.Icon, options.IconSize);
        if (icon == null)
        {
            Console.Error.WriteLine("[cushtyui] warning: the app's icon can't be read: " + error);
            return null;
        }

        return CushtyUI.Imaging.ImageSource.FromPixels(icon.Width, icon.Height, icon.Rgba);
    }

    /// <summary>Opens the app with no window on screen. Dispose of it to close the app.</summary>
    public HeadlessHost(AppBase app, HeadlessOptions? options = null)
        : this(app, options ?? new HeadlessOptions(), null, null)
    {
    }

    private HeadlessHost(AppBase app, HeadlessOptions options, HeadlessHost? root, AppWindow? handle)
    {
        if (options.Window is { } window)
        {
            const int MainWidth = 960, MainHeight = 640;
            (int width, int height) = window.SizeOr(MainWidth, MainHeight);
            window = window with { Width = width, Height = height };
            options = options with
            {
                Window = window,
                Title = window.Title,
                Width = width,
                Height = height,
                MinWidth = window.MinWidth,
                MinHeight = window.MinHeight,
                Frame = window.Frame,
                State = window.State,
                X = window.X,
                Y = window.Y,
            };
        }

        StartLanguage = root?.StartLanguage ?? options.Language ?? AppLanguage.Current;
        if (root is null && options.Language is { } language)
        {
            _languageBefore = AppLanguage.Asked;
            AppLanguage.Set(language);
        }

        _app = app;
        _root = root ?? this;
        _options = options;
        if (root is null && options.Tray is { } tray)
        {
            tray.HasTrayChanged = () => _windows.ForEach(window => window.RenderAgain());
        }

        Clock = root?.Clock ?? new ManualAnimationClock(options.StartTime);
        Snapshot = new PresentationSnapshot();
        FileDialogs = root?.FileDialogs ?? new HeadlessFileDialogs();
        TextInput = root is null ? new HeadlessTextInput() : new HeadlessTextInput(root.TextInput);
        WindowOptions mainOptions = options.Window ?? new WindowOptions
        {
            Title = options.Title,
            Width = options.Width,
            Height = options.Height,
            MinWidth = options.MinWidth,
            MinHeight = options.MinHeight,
            Frame = options.Frame,
            State = options.State,
            X = options.X,
            Y = options.Y,
        };
        handle ??= new AppWindow(app, mainOptions, null, this) { IsOpen = true };
        WindowOptions opened = handle.Options;
        WindowControls.State = opened.State;
        WindowControls.RestoredBounds = new WindowBounds(opened.X, opened.Y, opened.Width, opened.Height);
        WindowControls.Screen = WindowControls.Screen with { Scale = options.Scale };
        handle.Controls = WindowControls;
        WindowControls.SetButtons(opened.MinimizeButton, opened.MaximizeButton);
        Ui = new UiContext(_queue, Snapshot, Clock)
        {
            TextInput = TextInput,
            IsHeadless = true,
            TakesPictures = true,
            Windows = _root,
            Window = handle,
            FileDialogs = FileDialogs,
            UrlOpener = url =>
            {
                _root._openedUrls.Add(url);
                return true;
            },
            WindowControls = WindowControls,
            Frame = handle.Options.Frame,
            FrameStyle = (root?._options ?? options).FrameStyle ?? FrameStyle.Current,
            AppIcon = root?.Ui.AppIcon ?? AppIconOf(options),
            DeliverFileDialog = static (ui, result) =>
                ((HeadlessHost)ui.Windows!)._dialogResults.Enqueue((ui, result)),
        };
        if (root != null)
        {
            Ui.SharedQuit = root.Ui.SharedQuit;
        }

        WindowControls.StateChanged = () =>
            Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged });
        WindowControls.Size = () => (Ui.Width, Ui.Height);
        WindowControls.BoundsSet = bounds =>
        {
            if (WindowControls.State == WindowState.Normal)
            {
                ResizeViewport(bounds.Width, bounds.Height);
            }
        };
        handle.Ui = Ui;
        _root._windows.Add(this);
        _root._semantics.Add(handle);
        bool ownerHidden = _root._windows.Exists(other => IsOwnedBy(other) && !other.WindowControls.IsVisible);
        if (!handle.Options.Visible || ownerHidden)
        {
            WindowControls.HiddenWithOwner = handle.Options.Visible;
            TellVisible(false);
        }

        if (root != null)
        {
            root.Active = this;
        }
        else
        {
            handle.IsActive = true;
        }

        if (options.Fonts is { } fonts)
        {
            _shaper = fonts.CreateShaper();
            _rasterizer = fonts.CreateRasterizer();
            _glyphs = new GlyphCache(_rasterizer);
            Ui.Shaper = _shaper;
        }

        _glyphs ??= new GlyphCache(NoGlyphs.Instance); // vector paths need it without fonts too
        Compositor = new Compositor(_glyphs) { FrameStyle = Ui.FrameStyle };
        _queue.SurfaceUpdates = Compositor.SurfaceUpdates;
        _queue.Full = Drain;
        CushtyUI.Imaging.ImageSource.InstallDefaultDecoder();
        int pixelWidth = (int)MathF.Round(options.Width * options.Scale);
        int pixelHeight = (int)MathF.Round(options.Height * options.Scale);
        if (options.Render && Environment.GetEnvironmentVariable("CUSHTY_HEADLESS_GPU") != "0")
        {
            _renderer = RendererFactory.CreateOffscreen(options.Renderer, pixelWidth, pixelHeight);
            Compositor.LargestBlockImage = _renderer.LargestBlockImage;
            if (_renderer.SupportsSurfaces)
            {
                Compositor.MaxSurfaceSide = _renderer.MaxTextureSide;
            }
        }

        WindowEvents.Resize(Ui, pixelWidth, pixelHeight, options.Scale);
        Ui.SetBackground(new ColorF(0.07f, 0.07f, 0.09f));
        Ui.SystemTheme = root != null ? root.Ui.SystemTheme : options.SystemTheme;
        Ui.TextScale = root != null ? root.Ui.TextScale : options.TextScale;
        Ui.SystemReducedMotion = root != null ? root.Ui.SystemReducedMotion : options.SystemReducedMotion;
        _app.OnStart(Ui);
        if (WindowFit.Fit(handle, Ui, WindowControls.Screen, (width, height) => ResizeViewport(width, height))
            is (int fitWidth, int fitHeight))
        {
            ResizeViewport(fitWidth, fitHeight);
            WindowControls.RestoredBounds = WindowControls.RestoredBounds with { Width = fitWidth, Height = fitHeight };
        }

        if (root == null)
        {
            ShuffleSeed = options.ShuffleSeed ?? SeedFromEnvironment();
        }
        else
        {
            ShuffleSeed = root.ShuffleSeed;
        }

        if (ShuffleSeed is int seed)
        {
            _app.ShuffleContinuations(seed);
            if (root == null)
            {
                Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"shuffle seed {seed}"));
            }
        }

        Ui.Commit();
        Frame();
        if (root == null)
        {
            ApplyPending(); // windows opened from OnStart
        }

        if (root == null && options.Accessibility && app.SemanticTree is { } tree)
        {
            AccessibilityBridge = AtSpiBridge.Start(
                _semantics, _semantics, "CushtyUI headless", static () => { }, frames: _semantics);
        }
    }

    /// <summary>
    /// The AT-SPI bridge when <see cref="HeadlessOptions.Accessibility"/> asked for one (it connects in the
    /// background).
    /// </summary>
    internal AtSpiBridge? AccessibilityBridge { get; }

    /// <summary>What the app's hooks are given: its clock, size, theme and clipboard.</summary>
    public UiContext Ui { get; }

    /// <summary>This host's window (the main one, or one the app opened).</summary>
    public AppWindow Window => Ui.Window!;
    /// <summary>The window's title now.</summary>
    public string Title => Window.Title;

    /// <summary>Every open window's host, the main one first.</summary>
    public IReadOnlyList<HeadlessHost> Windows => _root._windows;

    /// <summary>The links the app opened with <c>UiContext.OpenUrl</c>, oldest first, from every window.</summary>
    public IReadOnlyList<string> OpenedUrls => _root._openedUrls;

    /// <summary>This window's controls: what its title bar and caption buttons asked the system for.</summary>
    public HeadlessWindowControls WindowControls { get; } = new();
    private readonly List<string> _openedUrls = [];

    /// <summary>
    /// The window a user would be looking at: the last one opened (or raised, or picked with
    /// <see cref="Activate"/>); when it closes, the one that opened it. Scripts send their commands here.
    /// </summary>
    public HeadlessHost Active
    {
        get => _root._active ?? _root;
        private set
        {
            _root._active = value;
            foreach (HeadlessHost window in _root._windows)
            {
                window.Window.IsActive = window == value;
            }
        }
    }
    private HeadlessHost? _active;

    /// <summary>Makes the window with this title <see cref="Active"/>.</summary>
    public HeadlessHost Activate(string title)
    {
        foreach (HeadlessHost window in _root._windows)
        {
            if (window.Title == title)
            {
                return Active = window;
            }
        }

        string open = string.Join(", ", _root._windows.ConvertAll(window => "\"" + window.Title + "\""));
        throw new InvalidOperationException($"No window \"{title}\". Open: {open}");
    }

    /// <summary>File dialogs the app showed, waiting for an answer (shared by all windows).</summary>
    public HeadlessFileDialogs FileDialogs { get; }
    /// <summary>The time the app lives by. It stands still until a call here or the test moves it on.</summary>
    public ManualAnimationClock Clock { get; }
    /// <summary>The time on <see cref="Clock"/>, in seconds.</summary>
    public double Now => Clock.Now;
    internal Compositor Compositor { get; }
    internal PresentationSnapshot Snapshot { get; }
    /// <summary>The clipboard, the pointer's shape and what a field asked of the keyboard.</summary>
    public HeadlessTextInput TextInput { get; }
    internal GlyphCache? GlyphCache => _glyphs;

    /// <summary>
    /// Glass backdrops the last rendered frame drew over, and how many of them it captured and blurred (not reused).
    /// </summary>
    public int LastBackdropSegments => _renderer?.LastBackdropSegments ?? 0;
    /// <summary>Of <see cref="LastBackdropSegments"/>, those captured and blurred anew rather than reused.</summary>
    public int LastBackdropBlurs => _renderer?.LastBackdropBlurs ?? 0;
    /// <summary>
    /// Layers the last frame drew: groups faded as one (see <see cref="CushtyUI.Scene.Scene.EndLayer"/>).
    /// </summary>
    public int LastLayers => _renderer?.LastLayers ?? 0;
    /// <summary>Render passes the last frame took: 1 without glass or layers.</summary>
    public int LastRenderPasses => _renderer?.LastPasses ?? 0;

    /// <summary>Frames submitted that the GPU hasn't finished; the renderer waits while there are two.</summary>
    public int FramesUnfinishedOnGpu => _renderer?.FramesUnfinished ?? 0;

    /// <summary>Adapter and backend of the offscreen renderer, or "none" without one.</summary>
    public string RendererDescription => _renderer is { } renderer
        ? $"{renderer.AdapterName} via {renderer.ProviderName}/{renderer.BackendName}"
        : "none";

    /// <summary>Frames produced so far (only frames where something changed on screen).</summary>
    public int FramesRendered { get; private set; }

    /// <summary>Managed bytes allocated by the last frame (tick, scene, render, snapshot).</summary>
    public long LastFrameAllocatedBytes { get; private set; }

    /// <summary>True once the app called <see cref="UiContext.Quit"/>.</summary>
    public bool QuitRequested => Ui.QuitRequested;

    // Whether a script's alloc has said its caveats yet: once a run is enough.
    internal bool AllocCaveatSaid;

    /// <summary>
    /// The theme the page is drawn in, as a run's first line says it: <c>dark (follows the system)</c>, or
    /// <c>dark (the app's own)</c> for an app whose <c>Theme</c> isn't <c>Theme.System</c>. An unknown preference
    /// draws as dark, so it says dark.
    /// </summary>
    public string ThemeDescription
    {
        get
        {
            if (_app.FollowsSystemTheme)
            {
                return (Ui.SystemTheme == SystemTheme.Light ? "light" : "dark") + " (follows the system)";
            }

            if (_app.OwnThemeIsDark is { } dark)
            {
                return (dark ? "dark" : "light") + " (the app's own)";
            }

            return "the app's own";
        }
    }

    /// <summary>
    /// What the app's requests missed since the last call (see <see cref="AppBase.RequestMisses"/>), cleared.
    /// </summary>
    public IReadOnlyList<string> TakeNotes()
    {
        if (_app.RequestMisses.Count == 0)
        {
            return [];
        }

        string[] notes = [.. _app.RequestMisses];
        _app.RequestMisses.Clear();
        return notes;
    }

    /// <summary>
    /// Whether the active app's colours follow <see cref="SetSystemTheme"/> (see
    /// <see cref="AppBase.FollowsSystemTheme"/>).
    /// </summary>
    public bool FollowsSystemTheme => _app.FollowsSystemTheme;

    /// <summary>
    /// Fakes the OS switching between light and dark: every window gets the event the desktop host would send.
    /// Handled by the next <see cref="Pump"/>.
    /// </summary>
    public void SetSystemTheme(SystemTheme theme)
    {
        HeadlessHost root = _root;
        for (int i = 0; i < root._windows.Count; i++)
        {
            var changed = new PlatformEvent { Kind = PlatformEventKind.SystemThemeChanged, SystemTheme = theme };
            root._windows[i].Ui.PostEvent(changed);
        }
    }

    /// <summary>
    /// The OS's reduced motion and text size change, as when the user changes them in the system's settings: every
    /// window is given them and its app hears <see cref="PlatformEventKind.SystemPreferencesChanged"/>.
    /// </summary>
    public void SetSystemPreferences(bool reducedMotion, float textScale)
    {
        HeadlessHost root = _root;
        for (int i = 0; i < root._windows.Count; i++)
        {
            UiContext ui = root._windows[i].Ui;
            ui.SystemReducedMotion = reducedMotion;
            ui.TextScale = textScale;
            ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.SystemPreferencesChanged });
        }
    }

    /// <summary>
    /// The window gains or loses the keyboard as when the user clicks another app: <c>ui.WindowActive</c> changes and
    /// the app renders again, and a frame of the window's own changes its shadow, as on the desktop.
    /// </summary>
    public void SetWindowActive(bool active)
    {
        Window.IsActive = active;
        PlatformEventKind change = active ? PlatformEventKind.Activated : PlatformEventKind.Deactivated;
        Ui.PostEvent(new PlatformEvent { Kind = change }); // the frame's shadow, and fonts installed meanwhile
        Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged });
    }

    /// <summary>Queues an event; it is handled by the next <see cref="Pump"/>. A zero timestamp means "now".</summary>
    public void Post(PlatformEvent platformEvent)
    {
        if (platformEvent.Kind
            is PlatformEventKind.PointerMove
            or PlatformEventKind.PointerDown
            or PlatformEventKind.PointerUp)
        {
            Pointer = new Vector2(platformEvent.X, platformEvent.Y);
            PointerSeen = true;
            ButtonHeld = platformEvent.Kind == PlatformEventKind.PointerDown
                || (ButtonHeld && platformEvent.Kind == PlatformEventKind.PointerMove);
        }

        platformEvent.Modifiers |= _root._modifiersDown;
        Ui.PostEvent(platformEvent);
    }

    /// <summary>Where the last pointer event put the pointer (logical px).</summary>
    public Vector2 Pointer { get; private set; }

    /// <summary>
    /// Handles queued events, runs a due app timer, publishes the app's commands and produces a frame at the
    /// current clock time (if anything changed). Render-thread notifications (scrolling moved content, a
    /// paced drag may go on) are queued as events for the next pump, as the desktop host delivers them.
    /// </summary>
    public void Pump()
    {
        HeadlessHost root = _root;
        for (int round = 0; round < 8; round++)
        {
            root._wake = false;
            (int language, int fonts) = (AppLanguage.Version, AppFonts.Version);
            while (root._dialogResults.TryDequeue(out (UiContext Ui, FileDialogResult Result) delivery))
            {
                if (delivery.Ui.Window is not { IsOpen: false })
                {
                    delivery.Ui.Window!.App.OnFileDialog(delivery.Ui, delivery.Result);
                }
            }

            root._options.Tray?.Pump();
            for (int i = 0; i < root._windows.Count; i++)
            {
                root._windows[i].PumpOne();
            }

            root._unfinished.Run();
            root._options.Tray?.AfterCommit();

            // A language or fonts changed by a later window's command: the earlier ones render in them too.
            bool same = language == AppLanguage.Version && fonts == AppFonts.Version;
            if (!root.ApplyPending() && !root._wake && same)
            {
                break;
            }
        }

        if (root.QuitRequested)
        {
            root.Close();
        }
    }

    /// <summary>
    /// Ends the app without asking it, as the system does one it can't wait for: the other windows close, then the main
    /// one, each told by its <c>OnClosed</c>, once, where an app saves. Then it waits for the app's <c>async void</c>
    /// commands still running, for 5 seconds at most. <see cref="RequestClose"/> asks first, as the close button does.
    /// Disposing a host calls neither.
    /// </summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _recording?.Dispose();
        for (int i = _windows.Count - 1; i >= 0; i = Math.Min(i, _windows.Count) - 1)
        {
            if (_windows[i] != this)
            {
                CloseTree(_windows[i].Window);
            }
        }

        if (Window.IsOpen) // else it closed before the last window did
        {
            Window.IsOpen = false;
            _app.HearClosed(Ui);
            _unfinished.Add(_app);
        }

        _unfinished.Finish(UnfinishedLimit);
    }

    /// <summary>How long closing waits for saves: longer in a test of one, whose machine may be a busy one.</summary>
    internal TimeSpan UnfinishedLimit { get; set; } = UnfinishedWork.Limit;

    private readonly UnfinishedWork _unfinished = new(); // what closed windows' apps still run

    /// <summary>The app describes the window again at the next <see cref="Pump"/>, whatever changed.</summary>
    internal void RenderAgain() => _app.RenderAgain();

    /// <summary>The window's size as the app started it, and the smallest it allows (0 where it sets none).</summary>
    public (int Width, int Height, int MinWidth, int MinHeight) StartSize =>
        (_options.Width, _options.Height, _options.MinWidth, _options.MinHeight);

    /// <summary>
    /// Managed bytes the app's thread allocated while pumping (events, <c>Update</c>, <c>Render</c>, layout, the
    /// frame), across every window, and how many pumps did and how many there were: what the script's <c>alloc</c>
    /// reports. The host's own work between pumps (finding an element by name, say) isn't counted.
    /// </summary>
    public long AllocatedBytes => _root._allocated;
    /// <summary>
    /// Of what the app's thread allocated, what the app's own <c>Render</c> allocated, every window's together.
    /// </summary>
    public long AppRenderAllocatedBytes => _root._windows.Sum(
        window => window._app is IInspected inspected ? inspected.AppRenderAllocatedBytes : 0);
    /// <summary>How many times events were handled and a frame made.</summary>
    public int Pumps => _root._pumps;

    /// <summary>The hot reload patches every window's app has had (see <see cref="HotReload"/>).</summary>
    internal int Patches
    {
        get
        {
            int patches = 0;
            foreach (HeadlessHost window in _root._windows)
            {
                if (window._app is IReloadable app)
                {
                    patches += app.Patches;
                }
            }

            return patches;
        }
    }

    /// <summary>The patches the main window's app has had, from the one at <paramref name="start"/> on.</summary>
    internal IReadOnlyList<CodePatch> PatchesFrom(int start) =>
        _root._app is IReloadable app ? app.PatchesFrom(start) : [];

    /// <summary>Of <see cref="Pumps"/>, those in which the app's thread allocated.</summary>
    public int AllocatingPumps => _root._allocatingPumps;
    private long _allocated;
    private int _pumps, _allocatingPumps;
    private bool _closed;
    private readonly string? _languageBefore;

    /// <summary>The language the app opened in, which a script's <c>lang reset</c> goes back to.</summary>
    internal string StartLanguage { get; }

    private void PumpOne()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        PumpOneInner();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        _root._allocated += bytes;
        _root._pumps++;
        if (bytes > 0)
        {
            _root._allocatingPumps++;
        }
    }

    private void PumpOneInner()
    {
        Ui.CrossThreadWake = false; // what another thread queued is taken by OnEventsHandled below
        while (!Ui.QuitRequested && Ui.TryTakePostedEvent(out PlatformEvent platformEvent))
        {
            if (platformEvent.Kind == PlatformEventKind.PresentationChanged)
            {
                _presentationPending = false;
            }

            WindowEvents.Deliver(_app, Ui, in platformEvent);
        }

        AccessibilityBridge?.Pump();
        if (!Ui.QuitRequested)
        {
            WindowEvents.TellChanges(_app, Ui);
            _app.OnEventsHandled(Ui);
        }

        if (Now >= _app.NextTimer(Ui))
        {
            _app.OnTimer(Ui);
        }

        Ui.RestIfDue(_app);
        WindowEvents.FollowBlur(_app, Ui);
        Ui.Commit();
        AccessibilityBridge?.AfterCommit();
        Frame();
    }

    /// <summary>
    /// Resizes the window to <paramref name="width"/> x <paramref name="height"/> logical px, as a drag on its edge
    /// does: the app lays out again at the new size on the next pump.
    /// </summary>
    public void Resize(float width, float height)
    {
        // Before the app hears of it: a page that shows Window.Bounds renders in the resize.
        if (WindowControls.State == WindowState.Normal)
        {
            WindowControls.RestoredBounds = WindowControls.RestoredBounds with
            {
                Width = (int)MathF.Round(width),
                Height = (int)MathF.Round(height),
            };
        }

        ResizeViewport(width, height);
        Pump();
    }

    private void ResizeViewport(float width, float height, float scale = 0)
    {
        scale = scale > 0 ? scale : Ui.Scale;
        int pixelWidth = (int)MathF.Round(width * scale);
        int pixelHeight = (int)MathF.Round(height * scale);
        WindowEvents.Resize(Ui, pixelWidth, pixelHeight, scale);
        _app.OnResize(Ui);
    }

    /// <summary>
    /// The window's scale (physical px per logical px) becomes <paramref name="scale"/>, as when it moves to a screen
    /// with another: its logical size stays, its pixels follow, the views render again at the new scale and the app's
    /// <c>OnWindowChanged</c> hears <see cref="WindowChanges.Scale"/>.
    /// </summary>
    public void SetScale(float scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        WindowControls.Screen = WindowControls.Screen with { Scale = scale };
        ResizeViewport(Ui.Width, Ui.Height, scale);
        Pump();
    }

    /// <summary>Moves the clock forward in frame-sized steps, pumping at each.</summary>
    public void Advance(double seconds, double frameInterval = 1.0 / 60)
    {
        Pump();
        double end = Now + seconds;
        while (Now < end - 1e-9)
        {
            StepTo(Math.Min(end, Now + frameInterval));
        }
    }

    /// <summary>
    /// Lets real time pass, the app's clock with it, until <paramref name="condition"/> holds: for what comes from
    /// another thread or a server, or to see a page while its work still runs, which <see cref="Settle"/> would wait
    /// out: <c>host.WaitFor(() => host.FindAll("Cancel").Count > 0)</c>. Throws after <paramref name="maxSeconds"/>.
    /// </summary>
    public void WaitFor(
        Func<bool> condition,
        double maxSeconds = 10,
        [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        ArgumentNullException.ThrowIfNull(condition);
        if (!RunFor(maxSeconds, condition))
        {
            throw new TimeoutException($"Still not so after {maxSeconds:0.###} s: {what}");
        }
    }

    /// <summary>
    /// Lets real time pass, the app's clock with it, so its timers run and its motion goes on as they would; stops as
    /// soon as <paramref name="until"/> holds, and says whether it did.
    /// </summary>
    internal bool RunFor(double seconds, Func<bool>? until = null)
    {
        const int BetweenPumps = 5;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        double from = Now;
        while (true)
        {
            double passed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds;
            StepTo(Math.Max(Now, from + passed));
            if (until?.Invoke() == true)
            {
                return true;
            }

            if (passed >= seconds)
            {
                return false;
            }

            Thread.Sleep(BetweenPumps);
        }
    }

    /// <summary>
    /// Pumps frame by frame until nothing animates, nothing needs drawing and no event is queued (timers such
    /// as a caret blink or a pending tooltip don't count), and, in real time without moving the clock, until image
    /// decodes and the app's own work have finished: its <c>async void</c> commands and the tasks it gave to
    /// <c>UiApp.Track</c>. Work that waits on the window's clock (<c>Task.Delay(span, Context.Clock)</c>) has the clock
    /// moved for it. With <paramref name="work"/> false the app's work isn't waited for, to see a page while it
    /// loads. Returns the clock time it took; throws if motion is still running, or images or work still pending,
    /// after <paramref name="maxSeconds"/> (a spring that never settles is a bug worth seeing). With
    /// <paramref name="untilAutoScroll"/> it stops too when a drag held at an edge starts scrolling what it is in,
    /// which goes on until the button is let go. While the app is recorded motion, and work that waits on the clock,
    /// gets half a second at most, so something that goes on for long or for ever doesn't hold the film up.
    /// </summary>
    public double Settle(
        double maxSeconds = 10,
        double frameInterval = 1.0 / 60,
        bool work = true,
        bool untilAutoScroll = false)
    {
        double start = Now;
        long waited = System.Diagnostics.Stopwatch.GetTimestamp(); // not a Stopwatch: settling allocates nothing
        WaitedForWork = 0;
        Pump();
        // What other threads do is asked about before what they left to handle: work that ends between the two has its
        // result queued by then, where the other way round settle returned without it.
        while ((work && AppWork() > 0) || ImagesToShow() || AnyMoving())
        {
            if (untilAutoScroll && _app.AutoScrolling)
            {
                break;
            }

            // Decodes and the app's work run on other threads in real time: wait for them without moving the clock,
            // unless the clock is what the work waits for.
            if (!AnyMoving())
            {
                if (work && Clock.IsAwaited && AppWork() > 0)
                {
                    bool filmed = _root._recording != null;
                    if (Now - start < (filmed ? FilmedSettleSeconds : maxSeconds))
                    {
                        StepTo(Now + frameInterval);
                        continue;
                    }

                    if (filmed)
                    {
                        break;
                    }
                }

                double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(waited).TotalSeconds;
                if (seconds > maxSeconds)
                {
                    // The app's work first: the images still loading are counted over every window there is.
                    int running = work ? AppWork() : 0;
                    throw new TimeoutException(running > 0
                        ? $"{running} piece(s) of the app's work (async commands, tracked tasks) still running "
                            + $"after {maxSeconds} s"
                        : $"{CushtyUI.Imaging.ImageSource.Pending} image(s) still loading after {maxSeconds} s");
                }

                if (work && AppWork() > 0)
                {
                    WaitedForWork = seconds;
                }

                Thread.Sleep(1);
                Pump();
                continue;
            }

            if (_root._recording != null && Now - start >= FilmedSettleSeconds)
            {
                break;
            }

            if (Now - start > maxSeconds)
            {
                throw new TimeoutException($"Still animating after {maxSeconds} s: {DescribeMoving()}");
            }

            StepTo(Now + frameInterval);
        }

        return Now - start;
    }

    /// <summary>The real time the last <see cref="Settle"/> waited for the app's own work, in seconds.</summary>
    public double WaitedForWork { get; private set; }

    // Whether an image is loading, or has loaded since a window was last pumped. The count of loads goes down after the
    // count of those finished goes up, so it is read first.
    private bool ImagesToShow()
    {
        if (CushtyUI.Imaging.ImageSource.Pending > 0)
        {
            return true;
        }

        foreach (HeadlessHost window in _root._windows)
        {
            if (!window.Ui.QuitRequested && window._app.HasUnseenImages)
            {
                return true;
            }
        }

        return false;
    }

    private int AppWork()
    {
        int running = _root._unfinished.Count;
        foreach (HeadlessHost window in _root._windows)
        {
            running += window._app.RunningWork;
        }

        return running;
    }

    private bool AnyMoving()
    {
        foreach (HeadlessHost window in _root._windows)
        {
            // The presentation event a render that asked for the next frame waits for is its timer, and timers don't
            // count: a page that renders every frame would never settle.
            int waitedFor = window._presentationPending && window._app.AwaitsNextFrame ? 1 : 0;
            if (window.Compositor.IsAnimating
                || window.Compositor.NeedsRedraw
                || window.Ui.PostedEventCount > waitedFor
                || window.Ui.CrossThreadWake)
            {
                return true;
            }
        }

        return _root._dialogResults.Count > 0;
    }

    private string DescribeMoving()
    {
        var text = new System.Text.StringBuilder();
        foreach (HeadlessHost window in _root._windows)
        {
            if (window.Compositor.IsAnimating)
            {
                text.Append(_root._windows.Count > 1 ? $"[{window.Title}] " : "")
                    .Append(window.Compositor.DescribeActive(Now, window.NameOfVisual))
                    .Append(' ');
            }
        }

        return text.ToString().TrimEnd();
    }

    // What a visual shows and the app's line that described it: Button "Send" (Pages/Chat.cs:612 in Composer).
    private string NameOfVisual(int visual)
    {
        int id = visual - 1;
        if (!Elements.TryInspect(id, out ElementInfo info))
        {
            return $"visual {visual}";
        }

        string described = ElementInspection.Describe(in info);
        return ElementInspection.SourceOf(Elements, id, out _) is { } source ? $"{described} ({source})" : described;
    }

    // Windows ------------------------------------------------------------------------------------

    void IWindowSystem.Open(AppWindow window) => _toOpen.Add(window);

    void IWindowSystem.Close(AppWindow window)
    {
        if (!_toClose.Contains(window))
        {
            _toClose.Add(window);
        }
    }

    void IWindowSystem.Wake() => _wake = true;

    void IWindowSystem.Apply(AppWindow window)
    {
        if (!_root._toApply.Contains(window))
        {
            _root._toApply.Add(window);
        }
    }

    void IWindowSystem.SetVisible(AppWindow window, bool visible)
    {
        if (HostOf(window) is not { } host)
        {
            return;
        }

        if (visible)
        {
            _root.ShowWindow(host);
        }
        else
        {
            host.WindowControls.HiddenWithOwner = false;
            _root.HideWindow(host);
        }
    }

    bool IWindowSystem.HasTray => _options.Tray?.HasTray ?? true;

    void IWindowSystem.ShowTray(AppWindow window, int visualId, TrayLook look) =>
        _options.Tray?.Show(window, visualId, look);

    void IWindowSystem.HideTray(AppWindow window, int visualId) => _options.Tray?.Hide(window, visualId);

    private void HideWindow(HeadlessHost host)
    {
        if (!host.WindowControls.IsVisible)
        {
            return;
        }

        foreach (HeadlessHost owned in _windows)
        {
            if (owned.IsOwnedBy(host) && owned.WindowControls.IsVisible)
            {
                HideWindow(owned);
                owned.WindowControls.HiddenWithOwner = true;
            }
        }

        host.TellVisible(false);
    }

    private void ShowWindow(HeadlessHost host)
    {
        if (_windows.Exists(other => host.IsOwnedBy(other) && !other.WindowControls.IsVisible))
        {
            host.WindowControls.HiddenWithOwner = true;
            return;
        }

        host.WindowControls.HiddenWithOwner = false;
        if (!host.WindowControls.IsVisible)
        {
            host.TellVisible(true);
        }

        Active = host;
        foreach (HeadlessHost owned in _windows)
        {
            if (owned.WindowControls.HiddenWithOwner && owned.IsOwnedBy(host))
            {
                ShowWindow(owned);
            }
        }
    }

    private bool IsOwnedBy(HeadlessHost owner) => Window.IsOwned && Window.Parent == owner.Window;

    private void TellVisible(bool visible)
    {
        WindowControls.IsVisible = visible;
        Ui.PostEvent(new PlatformEvent { Kind = visible ? PlatformEventKind.Shown : PlatformEventKind.Hidden });
        Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged });
    }

    void IWindowSystem.Raise(AppWindow window)
    {
        if (HostOf(window) is { } host)
        {
            Active = host;
        }
    }

    private HeadlessHost? HostOf(AppWindow window)
    {
        foreach (HeadlessHost host in _windows)
        {
            if (host.Window == window)
            {
                return host;
            }
        }

        return null;
    }

    /// <summary>
    /// Root only: opens and closes what the last batch asked for; true if any window opened or closed.
    /// </summary>
    private bool ApplyPending()
    {
        // A request carried out is a change the app hears of in the next round, as a desktop's window tells of it.
        bool changed = _toClose.Count > 0 || _toOpen.Count > 0 || _toApply.Count > 0;
        for (int i = 0; i < _toApply.Count; i++)
        {
            _toApply[i].ApplyRequests();
        }

        _toApply.Clear();
        for (int i = 0; i < _toClose.Count; i++)
        {
            CloseTree(_toClose[i]);
        }

        _toClose.Clear();
        for (int i = 0; i < _toOpen.Count; i++)
        {
            AppWindow handle = _toOpen[i];
            if (!handle.IsOpen)
            {
                continue;
            }

            HeadlessHost? owner = handle.Parent == null ? null : HostOf(handle.Parent);
            if (owner == null)
            {
                handle.IsOpen = false;
                continue;
            }

            WindowOptions options = handle.Options;
            const int OtherWidth = 480, OtherHeight = 360;
            (int width, int height) = options.SizeOr(OtherWidth, OtherHeight);
            _ = new HeadlessHost(handle.App, _options with
            {
                Title = options.Title,
                Width = width,
                Height = height,
                Window = null,
                Accessibility = false,
            }, this, handle);
            if (options.Modal)
            {
                owner.Window.ModalChildren++;
                owner.Window.ModalChild = handle;
                owner.Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerLeave });
            }
        }

        _toOpen.Clear();
        return changed;
    }

    // Whether a window not owned by the main one is open, which QuitWhenLastWindowCloses leaves open.
    private bool OthersStayOpen()
    {
        foreach (HeadlessHost host in _windows)
        {
            AppWindow? top = host.Window;
            while (top is { IsOwned: true })
            {
                top = top.Parent;
            }

            if (top != null && !top.IsMain)
            {
                return true;
            }
        }

        return false;
    }

    private void CloseTree(AppWindow handle)
    {
        if (handle.IsMain && !(_options.QuitWhenLastWindowCloses && OthersStayOpen()))
        {
            Ui.Quit();
            return;
        }

        for (int i = _windows.Count - 1; i >= 0; i--)
        {
            if (i < _windows.Count && _windows[i].Window.Parent == handle && _windows[i].Window.IsOwned)
            {
                CloseTree(_windows[i].Window);
            }
        }

        foreach (AppWindow pending in _toOpen)
        {
            if (pending.Parent == handle && pending.IsOwned)
            {
                pending.IsOpen = false;
            }
        }

        if (HostOf(handle) is not { } host)
        {
            return;
        }

        _windows.Remove(host);
        _semantics.Remove(handle);
        handle.IsOpen = false;
        handle.IsActive = false;
        _options.Tray?.Closed(handle);
        host._app.HearClosed(host.Ui);
        _unfinished.Add(host._app);
        if (host != this)
        {
            host.Dispose(); // the main one's keeps the rest going to the end
        }

        HeadlessHost? owner = handle.Parent == null ? null : HostOf(handle.Parent);
        if (handle.Options.Modal && handle.Parent is { } parent)
        {
            parent.ModalChildren--;
            if (parent.ModalChild == handle)
            {
                parent.ModalChild = null;
            }
        }

        if (_active == host)
        {
            Active = owner ?? (_windows.Count > 0 ? _windows[0] : this);
        }

        if (_windows.Count == 0)
        {
            Ui.Quit(); // the main window closed before: this was the last
        }
    }

    /// <summary>Answers the oldest open file dialog with these paths (as the user picking them) and pumps.</summary>
    public void AnswerFileDialog(params string[] paths)
    {
        FileDialogs.Answer(paths);
        Pump();
    }

    /// <summary>Cancels the oldest open file dialog and pumps.</summary>
    public void CancelFileDialog()
    {
        FileDialogs.Cancel();
        Pump();
    }

    /// <summary>
    /// Asks to close this window as its close button would, or as the session ending does with
    /// <paramref name="reason"/> (the app may refuse), and pumps.
    /// </summary>
    public void RequestClose(CloseReason reason = CloseReason.User)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.CloseRequested, CloseReason = reason });
        Pump();
    }

    /// <summary>Asks the app to open an address, as macOS does for a link of its scheme or a file, and pumps.</summary>
    public void RequestOpen(string address)
    {
        PostDropItem(PlatformEventKind.OpenRequested, address);
        Pump();
    }

    /// <summary>The user starts or stops resizing the window by its frame, and pumps.</summary>
    public void SetResizing(bool resizing)
    {
        WindowControls.IsResizing = resizing;
        Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged });
        Pump();
    }

    /// <summary>
    /// Where the renderer records each frame's GPU time in µs (render passes and blurs), when the device has
    /// timestamp queries; null to stop. Times arrive a frame or two late.
    /// </summary>
    internal SampleWindow? GpuTimes
    {
        get => _renderer?.GpuTimes;
        set
        {
            if (_renderer != null)
            {
                _renderer.GpuTimes = value;
            }
        }
    }

    /// <summary>
    /// Renders the current state (at the current clock time) and reads it back. Needs
    /// <see cref="HeadlessOptions.Render"/>, and no <c>CUSHTY_HEADLESS_GPU=0</c>.
    /// </summary>
    public RgbaImage Capture()
    {
        IRenderer renderer = DrawingRenderer;
        Compositor.Invalidate();
        Frame(); // first: a change of the window's size may be waiting for it
        var image = new RgbaImage(renderer.PixelWidth, renderer.PixelHeight);
        renderer.ReadPixels(image.Pixels);
        return image;
    }

    /// <summary>Whether it draws, so <see cref="Capture"/> has a picture to give.</summary>
    internal bool Draws => _renderer != null;

    private IRenderer DrawingRenderer => _renderer
        ?? throw new InvalidOperationException(
            "Nothing is drawn here to capture: HeadlessOptions.Render is false, or CUSHTY_HEADLESS_GPU=0 is set.");

    /// <summary>
    /// Tests: the renderer is resized to this (pixels) after the next frame is acquired, before it is drawn.
    /// </summary>
    internal (int Width, int Height)? ResizeAfterAcquire;

    internal CommandQueue Queue => _queue;

    // Takes what the app sent. In the middle of a render too, when a page sends more than the queue has room for.
    private void Drain()
    {
        long limit = _queue.DrainLimit();
        while (_queue.TryDequeue(limit, out CompositorCommand command))
        {
            Compositor.Apply(in command, _queue.GlyphsOf(in command));
            if (command.Kind == CommandKind.SetViewport && _renderer != null)
            {
                _renderer.Resize((int)command.Value.X, (int)command.Value.Y);
                _renderer.Origin = command.Value.W;
            }
        }
    }

    private void Frame()
    {
        Drain();
        double now = Now;
        Compositor.CheckTimers(now);
        if (!Compositor.IsAnimating && !Compositor.IsLooping && !Compositor.NeedsRedraw)
        {
            bool frameWake = !Compositor.IsHidden && Snapshot.TakeFrameWake();
            if (Snapshot.TakeWakeRequest() | frameWake)
            {
                Snapshot.MarkCaughtUp();
                NotifyPresentation();
            }

            return;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Compositor.Tick(now);
        Compositor.BuildScene(_scene, now);
        if (_renderer != null)
        {
            FrameStatus status = _renderer.BeginFrame();
            if (status == FrameStatus.DeviceLost)
            {
                throw new InvalidOperationException("GPU device lost: " + _renderer.DeviceLossReason);
            }

            if (status == FrameStatus.Presented)
            {
                // The render loop drains late commands after acquiring: a resize can land between the two.
                if (ResizeAfterAcquire is { } size)
                {
                    ResizeAfterAcquire = null;
                    _renderer.Resize(size.Width, size.Height);
                }

                _renderer.EndFrame(_scene, Compositor.ClearColor, Compositor.Scale, _glyphs, Compositor.Images);
            }

            if (_renderer.DeviceError is { } deviceError)
            {
                throw new InvalidOperationException("GPU error: " + deviceError);
            }
        }

        if (Compositor.PicturesDue(now))
        {
            ElementPictures.Take(_queue.Pictures, Compositor, _scene, _glyphs, _options.Renderer, now);
        }

        Compositor.WriteSnapshot(Snapshot, now);
        LastFrameAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        FramesRendered++;
        bool wake = Snapshot.TakeWakeRequest() | (!Compositor.IsHidden && Snapshot.TakeFrameWake());
        if (Compositor.ScrollVersion != _lastScrollVersion || wake)
        {
            _lastScrollVersion = Compositor.ScrollVersion;
            NotifyPresentation();
        }
    }

    private void NotifyPresentation()
    {
        if (_presentationPending)
        {
            return;
        }

        _presentationPending = true;
        Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PresentationChanged });
    }

    // Input --------------------------------------------------------------------------------------

    /// <summary>Moves the mouse to a point in the window, logical px, and handles it.</summary>
    public void PointerMove(float x, float y, KeyModifiers modifiers = KeyModifiers.None)
    {
        PostMove(x, y, modifiers);
        Pump();
    }

    /// <summary>Moves to (x, y), presses and releases the left button, and pumps.</summary>
    public void Click(float x, float y, KeyModifiers modifiers = KeyModifiers.None, byte clicks = 1) =>
        Press(PointerButton.Left, x, y, modifiers, clicks);

    /// <summary>A finger touches at (x, y), and pumps.</summary>
    public void TouchDown(float x, float y) => Touch(PlatformEventKind.TouchDown, x, y);

    /// <summary>The finger moves to (x, y), and pumps.</summary>
    public void TouchMove(float x, float y) => Touch(PlatformEventKind.TouchMove, x, y);

    /// <summary>The finger lifts at (x, y), and pumps.</summary>
    public void TouchUp(float x, float y) => Touch(PlatformEventKind.TouchUp, x, y);

    /// <summary>A tap at (x, y): a finger touches and lifts there, and pumps.</summary>
    public void Tap(float x, float y)
    {
        TouchDown(x, y);
        TouchUp(x, y);
    }

    /// <summary>
    /// A finger touches at (fromX, fromY) and moves to (toX, toY) in <paramref name="steps"/> moves over
    /// <paramref name="seconds"/>, the clock moving with it, then lifts there unless <paramref name="release"/> is
    /// false. It lifts moving, so a fast pan flings.
    /// </summary>
    public void Pan(
        float fromX, float fromY, float toX, float toY, double seconds = 0.2, int steps = 12, bool release = true)
    {
        TouchDown(fromX, fromY);
        for (int step = 1; step <= steps; step++)
        {
            Advance(seconds / steps);
            float along = (float)step / steps;
            TouchMove(fromX + ((toX - fromX) * along), fromY + ((toY - fromY) * along));
        }

        if (release)
        {
            TouchUp(toX, toY);
        }
    }

    private void Touch(PlatformEventKind kind, float x, float y)
    {
        Post(new PlatformEvent { Kind = kind, X = x, Y = y });
        Pump();
    }

    /// <summary>Moves to (x, y) and presses and releases the right button (a context menu), and pumps.</summary>
    public void ContextClick(float x, float y) =>
        Press(PointerButton.Right, x, y, KeyModifiers.None, clicks: 1);

    /// <summary>
    /// Moves to (x, y) and presses and releases the middle button (Linux's paste of the primary selection), and pumps.
    /// </summary>
    public void MiddleClick(float x, float y) =>
        Press(PointerButton.Middle, x, y, KeyModifiers.None, clicks: 1);

    /// <summary>Right-clicks the middle of the element with this name, and settles.</summary>
    public void ContextClick(string name, Role role = Role.None)
    {
        SemanticNode node = InWindow(Find(name, role));
        ContextClick(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));
        Settle();
    }

    /// <summary>Middle-clicks the middle of the element with this name, and settles.</summary>
    public void MiddleClick(string name, Role role = Role.None)
    {
        SemanticNode node = InWindow(Find(name, role));
        MiddleClick(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));
        Settle();
    }

    /// <summary>
    /// Presses the left button at (x, y) (after moving there), and pumps; <paramref name="clicks"/> 3 is the press of a
    /// triple click, held to drag.
    /// </summary>
    public void PointerDown(float x, float y, byte clicks = 1, KeyModifiers modifiers = KeyModifiers.None)
    {
        FilmedHand?.MoveTo(x, y, modifiers: modifiers);
        PostMove(x, y, modifiers);
        PostButton(PlatformEventKind.PointerDown, PointerButton.Left, x, y, modifiers, clicks);
        Pump();
    }

    /// <summary>Releases the left button at (x, y), and pumps.</summary>
    public void PointerUp(float x, float y, KeyModifiers modifiers = KeyModifiers.None)
    {
        PostButton(PlatformEventKind.PointerUp, PointerButton.Left, x, y, modifiers, clicks: 1);
        Pump();
    }

    /// <summary>
    /// Drags with the left button from (x0, y0) to (x1, y1): a press, <paramref name="steps"/> moves a frame apart
    /// (pumping after each, as a person's drag arrives), and the release unless <paramref name="release"/> is false,
    /// with <paramref name="modifiers"/> held all along.
    /// </summary>
    public void DragTo(
        float x0,
        float y0,
        float x1,
        float y1,
        int steps = 8,
        bool release = true,
        KeyModifiers modifiers = KeyModifiers.None)
    {
        PointerDown(x0, y0, modifiers: modifiers);
        if (FilmedHand is { } hand)
        {
            hand.HoldButton();
            hand.MoveTo(x1, y1, modifiers: modifiers);
            hand.HoldButton();
        }
        else
        {
            for (int i = 1; i <= steps; i++)
            {
                float progress = (float)i / steps;
                Clock.Set(Now + (1.0 / 60));
                float x = x0 + ((x1 - x0) * progress);
                float y = y0 + ((y1 - y0) * progress);
                PointerMove(x, y, modifiers);
            }
        }

        if (release)
        {
            PointerUp(x1, y1, modifiers);
        }
    }

    /// <summary>
    /// Drags the element named <paramref name="from"/> onto the middle of <paramref name="to"/>, and settles. With
    /// <paramref name="release"/> false the button stays down over <paramref name="to"/> (let go with
    /// <see cref="PointerUp(float, float, KeyModifiers)"/> at <see cref="Pointer"/>); with
    /// <paramref name="settle"/> false what the drag started is still moving.
    /// </summary>
    public void Drag(string from, string to, bool release = true, bool settle = true)
    {
        Drag(Find(from), Find(to), release);
        if (settle)
        {
            Settle();
        }
    }

    internal void Drag(
        SemanticNode source,
        SemanticNode target,
        bool release,
        KeyModifiers modifiers = KeyModifiers.None)
    {
        DragTo(
            source.Bounds.X + (source.Bounds.Width / 2),
            source.Bounds.Y + (source.Bounds.Height / 2),
            target.Bounds.X + (target.Bounds.Width / 2),
            target.Bounds.Y + (target.Bounds.Height / 2),
            release: release,
            modifiers: modifiers);
    }

    /// <summary>
    /// Files dragged in from another app and dropped at (x, y), then pumps.
    /// </summary>
    public void DropFiles(float x, float y, params string[] paths)
    {
        DragExternalTo(x, y);
        DropHeldFiles(paths);
    }

    /// <summary>Text dragged in from another app and dropped at (x, y), then pumps.</summary>
    public void DropText(float x, float y, string text)
    {
        DragExternalTo(x, y);
        DropHeldText(text);
    }

    /// <summary>The start of a drag from another app, moved over (x, y) (no drop yet): pumps after each step.</summary>
    public void BeginExternalDrop(float x, float y) => DragExternalTo(x, y);

    /// <summary>True while a drag from another app is held over the window (<see cref="DragExternalTo"/>).</summary>
    public bool ExternalDragHeld { get; private set; }

    /// <summary>
    /// A drag from another app held over (x, y): begun there if none is held, moved there if one is; pumps after
    /// each step. It stays until <see cref="DropHeldFiles"/>, <see cref="DropHeldText"/> or
    /// <see cref="LeaveExternalDrag"/>, so what the page shows during it can be looked at and named.
    /// </summary>
    public void DragExternalTo(float x, float y)
    {
        if (!ExternalDragHeld)
        {
            Post(new PlatformEvent { Kind = PlatformEventKind.DropBegin });
            Pump();
            ExternalDragHeld = true;
        }

        Post(new PlatformEvent { Kind = PlatformEventKind.DropPosition, X = x, Y = y });
        Pump();
        _externalAt = new Vector2(x, y);
    }

    /// <summary>The held drag from another app (<see cref="DragExternalTo"/>) dropped as files where it is.</summary>
    public void DropHeldFiles(params string[] paths)
    {
        foreach (string path in paths)
        {
            PostDropItem(PlatformEventKind.DropFile, path);
        }

        EndExternalDrag();
    }

    /// <summary>The held drag from another app dropped as text where it is.</summary>
    public void DropHeldText(string text)
    {
        PostDropItem(PlatformEventKind.DropText, text);
        EndExternalDrag();
    }

    /// <summary>The held drag from another app taken out of the window again, dropping nothing.</summary>
    public void LeaveExternalDrag() => EndExternalDrag();

    private Vector2 _externalAt;

    private void EndExternalDrag()
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.DropComplete, X = _externalAt.X, Y = _externalAt.Y });
        Pump();
        ExternalDragHeld = false;
    }

    private void PostDropItem(PlatformEventKind kind, string item)
    {
        ReadOnlySpan<char> rest = item;
        do
        {
            var platformEvent = new PlatformEvent { Kind = kind };
            rest = rest[platformEvent.SetText(rest)..];
            platformEvent.Continued = rest.Length > 0;
            Post(platformEvent);
        } while (rest.Length > 0);
    }

    /// <summary>
    /// A wheel or trackpad scroll at (x, y) by (dx, dy) logical px; positive dy scrolls down (content moves up).
    /// </summary>
    public void Wheel(float x, float y, float dx, float dy, KeyModifiers modifiers = KeyModifiers.None)
    {
        FilmedHand?.MoveTo(x, y, modifiers: modifiers);
        Post(new PlatformEvent
        {
            Kind = PlatformEventKind.Wheel,
            X = x,
            Y = y,
            DeltaX = dx,
            DeltaY = dy,
            Modifiers = modifiers,
        });
        Pump();
    }

    /// <summary>
    /// Presses and lets go of a key (<see cref="Keys"/>) with these modifiers held, and handles it. A modifier's own
    /// key, <c>Key(Keys.LeftAlt)</c>, is pressed alone.
    /// </summary>
    public void Key(int key, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (Keys.IsModifier(key))
        {
            KeyDown(key, modifiers);
            KeyUp(key, modifiers);
            return;
        }

        Post(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers });
        Post(new PlatformEvent { Kind = PlatformEventKind.KeyUp, Key = key, Modifiers = modifiers });
        Pump();
    }

    /// <summary>
    /// Presses a key and holds it, until <see cref="KeyUp"/>; called again while it's held, it repeats, as a keyboard's
    /// does. A modifier's own key (<see cref="Keys.LeftShift"/>) is held for the clicks, wheels and keys until then.
    /// </summary>
    public void KeyDown(int key, KeyModifiers modifiers = KeyModifiers.None)
    {
        _root._modifiersDown |= Keys.ModifierOf(key);
        bool repeat = !_keysDown.Add(key);
        Post(new PlatformEvent
        {
            Kind = PlatformEventKind.KeyDown,
            Key = key,
            Modifiers = modifiers,
            Repeat = repeat,
        });
        Pump();
    }

    /// <summary>Lets go of a key <see cref="KeyDown"/> holds.</summary>
    public void KeyUp(int key, KeyModifiers modifiers = KeyModifiers.None)
    {
        _keysDown.Remove(key);
        _root._modifiersDown &= ~Keys.ModifierOf(key);
        Post(new PlatformEvent { Kind = PlatformEventKind.KeyUp, Key = key, Modifiers = modifiers });
        Pump();
    }

    private readonly HashSet<int> _keysDown = [];
    private KeyModifiers _modifiersDown; // by their own keys, for every window: the root's is the one read

    /// <summary>
    /// Types text as committed text input (as a keyboard without an IME delivers it): a letter at a time while the
    /// window is recorded (see <see cref="Record"/>), all at once otherwise.
    /// </summary>
    public void Type(ReadOnlySpan<char> text)
    {
        if (FilmedHand is { } hand)
        {
            hand.Type(text);
        }
        else
        {
            TypeAtOnce(text);
        }
    }

    internal void TypeAtOnce(ReadOnlySpan<char> text)
    {
        while (text.Length > 0)
        {
            var platformEvent = new PlatformEvent { Kind = PlatformEventKind.TextInput };
            int count = platformEvent.SetText(text);
            if (count <= 0)
            {
                break;
            }

            Post(platformEvent);
            text = text[count..];
        }

        Pump();
    }

    // Semantics and scripted input by name -------------------------------------------------------

    private ISemanticTree Tree => _app.SemanticTree
        ?? throw new InvalidOperationException("The app has no semantic tree (not a UiApp).");

    /// <summary>The app's semantic tree as it is now presented (see <see cref="Semantics"/>).</summary>
    public IReadOnlyList<SemanticNode> Semantics() => Tree.GetSemantics();

    /// <summary>
    /// What a screen reader is given for every window of the app, as the desktop's accessibility bridge sends it: each
    /// window's root named by its title.
    /// </summary>
    public IReadOnlyList<SemanticNode> WindowSemantics() => _root._semantics.GetSemantics();

    /// <summary>
    /// The actions a desktop screen reader takes on the windows' elements, by the ids of <see cref="WindowSemantics"/>:
    /// each goes to the window the element is in, as the platform's accessibility bridge sends them.
    /// </summary>
    public ISemanticActions WindowActions => _root._semantics;

    /// <summary>
    /// Scrolls each scroller the element is in so it and <paramref name="margin"/> px round it show, and settles; its
    /// bounds after. While the window is recorded (see <see cref="Record"/>) the page glides there.
    /// </summary>
    public RectF ScrollIntoView(SemanticNode node, float margin = 8)
    {
        if (_app is IInspected inspected)
        {
            inspected.Reveal(node.VisualId, margin, ScrollSeconds);
        }

        SettleScroll();
        SemanticNode? after = Tree.GetSemantics().FirstOrDefault(semantic => semantic.VisualId == node.VisualId);
        return after?.Bounds ?? node.Bounds;
    }

    /// <summary>
    /// The widths the app's layout changes at, as its Render asked <see cref="Ui{TMsg}.Below"/>, smallest first.
    /// </summary>
    public ReadOnlySpan<float> Breakpoints => _app is IInspected inspected ? inspected.Breakpoints : [];

    /// <summary>
    /// The last render's container queries (<c>Below</c>): how many there were, and their
    /// answers mixed together, which changes where a container's layout does.
    /// </summary>
    public (int Count, long Answers) ContainerAnswers =>
        _app is IInspected inspected ? inspected.ContainerAnswers : (0, 0);

    /// <summary>The window's elements as the inspector reads them, with the app's file and line for each.</summary>
    internal IElementInspector Elements => _app is IInspected inspected
        ? inspected.Elements
        : throw new InvalidOperationException("The app has no element tree (not a UiApp).");

    /// <summary>
    /// What a person would trip on in the window as it is now, each with the app's line (see
    /// <see cref="ElementChecks"/>).
    /// </summary>
    public List<ElementProblem> Check() =>
        ElementChecks.Run(Elements, Tree.GetSemantics(), Snapshot.HitTest, Ui.TextScale);

    /// <summary>
    /// The element tree as indented text with each element's bounds, flags and the app's file, line and method,
    /// from <paramref name="id"/> (the root by default) down <paramref name="depth"/> levels.
    /// </summary>
    public string ElementDump(int id = 0, int depth = int.MaxValue, bool parts = false) =>
        ElementInspection.Dump(Elements, id, depth, parts);

    /// <summary>The semantic tree as indented text, one element per line.</summary>
    public string Dump(int longest = int.MaxValue) => CushtyUI.Semantics.Dump(Tree.GetSemantics(), longest);

    /// <summary>
    /// The semantic tree with each run of three or more hidden siblings folded to one line (the script's
    /// <c>dump</c>).
    /// </summary>
    public string DumpFolded(int longest = int.MaxValue) =>
        CushtyUI.Semantics.DumpFolded(Tree.GetSemantics(), longest);

    /// <summary>The one element with this name (and role); throws with the dump if none or several match.</summary>
    public SemanticNode Find(string name, Role role = Role.None) =>
        CushtyUI.Semantics.Find(Tree.GetSemantics(), name, role, Pick);

    /// <summary>
    /// Every element with this name (and role), hidden ones too: empty says it's gone, as a script's
    /// <c>expect "Order 3" gone</c> does.
    /// </summary>
    public List<SemanticNode> FindAll(string name, Role role = Role.None) =>
        CushtyUI.Semantics.FindAll(Tree.GetSemantics(), name, role);

    // Which of several matches a script's command means (its #2), for the command's length; 0 for the only one.
    internal int Pick;

    /// <summary>The element with keyboard focus, or null.</summary>
    public SemanticNode? Focused
    {
        get
        {
            int id = Tree.FocusedVisualId;
            foreach (SemanticNode node in Tree.GetSemantics())
            {
                if (node.VisualId == id)
                {
                    return node;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Clicks the middle of the visible part of the element with this name (and role), scrolling it into view
    /// first if it is scrolled out of sight, as a person would. A tray icon, or an item of its menu, is clicked in the
    /// tray, the window shown or not.
    /// </summary>
    public SemanticNode Click(string name, Role role = Role.None, KeyModifiers modifiers = KeyModifiers.None)
    {
        SemanticNode node = Find(name, role);
        if (node.InTray)
        {
            Window.App.SemanticActions?.Activate(node.VisualId); // false for one disabled, which does nothing there
            Pump();
            return node;
        }

        node = Reach(name, role);
        Click(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2), modifiers);
        return node;
    }

    // The element as the pointer can go to it: scrolled into view if it was out of sight.
    internal SemanticNode Reach(string name, Role role)
    {
        SemanticNode node = InWindow(Find(name, role));
        if (!node.Is(SemanticState.Visible))
        {
            ScrollIntoView(node);
            node = Find(name, role);
        }

        return node.Is(SemanticState.Visible)
            ? node
            : throw new InvalidOperationException(
                $"Can't point at {node.ToString().Trim()}: it isn't visible, and scrolling didn't bring it into view.");
    }

    // An element the pointer can go to in the window: what's in the tray isn't there.
    private static SemanticNode InWindow(SemanticNode node) => !node.InTray
        ? node
        : throw new InvalidOperationException(
            $"{node.ToString().Trim()} is in the tray, not in the window: click \"{node.Name}\" does what it does.");

    /// <summary>
    /// Double-clicks the middle of the element with this name (and role), scrolled into view as
    /// <c>Click</c> does.
    /// </summary>
    public SemanticNode DoubleClick(string name, Role role = Role.None, KeyModifiers modifiers = KeyModifiers.None)
    {
        SemanticNode node = Click(name, role, modifiers);
        if (node.InTray)
        {
            return Click(name, role);
        }

        node = Find(name, role);
        Click(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2), modifiers, 2);
        return node;
    }

    /// <summary>
    /// Presses Tab (as a user would) until the element with this name (and role) has focus: a combo box or date that is
    /// typed in has it in its text field, which is returned. An editor that indents with Tab is passed as it is.
    /// </summary>
    public SemanticNode Focus(string name, Role role = Role.None)
    {
        SemanticNode target = Find(name, role);
        if (target.Role == Role.ComboBox && !target.Is(SemanticState.Focusable))
        {
            target = CushtyUI.Semantics.FindAll(Semantics(), name, Role.TextField).FirstOrDefault() ?? target;
        }

        if (!target.Is(SemanticState.Focusable))
        {
            throw new InvalidOperationException($"{target.Role} \"{name}\" can't take focus.");
        }

        for (int i = 0; i <= Semantics().Count; i++)
        {
            if (Tree.FocusedVisualId == target.VisualId)
            {
                return target;
            }

            // An editor would indent its text with the Tab and keep the focus.
            if (_app is IInspected inspected && inspected.FocusPastEditor())
            {
                Pump();
                continue;
            }

            Key(Keys.Tab);
        }

        throw new InvalidOperationException(
            $"Tab never reached {target.ToString().Trim()}: it's focusable but outside the Tab order "
                + "(inert, hidden or in a closed popup?).");
    }

    /// <summary>
    /// Focuses the field with this name (text, password, number or a combo box's), selects all its text and types
    /// <paramref name="text"/> over it. A number field takes it as a person's typing: Enter, or leaving the field,
    /// makes it the value.
    /// </summary>
    public void TypeInto(string name, string text)
    {
        Focus(name, FieldRole(name));
        Key('a', KeyModifiers.Ctrl);
        if (text.Length == 0)
        {
            Key(Keys.Backspace);
            return;
        }

        Type(text);
    }

    // What kind of field has the name: a text field where several kinds do, or none.
    private Role FieldRole(string name)
    {
        IReadOnlyList<SemanticNode> nodes = Semantics();
        foreach (Role role in (ReadOnlySpan<Role>)[Role.PasswordText, Role.TextField, Role.SpinButton, Role.ComboBox])
        {
            foreach (SemanticNode node in nodes)
            {
                if (node.Role == role && node.Name == name)
                {
                    return role;
                }
            }
        }

        return Role.TextField;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_root == this)
        {
            _recording?.Dispose();
            for (int i = _windows.Count - 1; i >= 0; i--)
            {
                if (_windows[i] != this)
                {
                    _windows[i].Dispose();
                }
            }
        }

        AccessibilityBridge?.Dispose();
        _renderer?.Dispose();
        _rasterizer?.Dispose();
        _shaper?.Dispose();
        _queue.Dispose();
        if (_options.Language != null && _root == this)
        {
            AppLanguage.Restore(_languageBefore);
        }
    }
}
