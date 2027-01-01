using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// An element-tree application: <see cref="Render"/> describes the UI from app state, clicks deliver
/// typed <typeparamref name="TMsg"/> messages to <see cref="Update"/>, and every handled message
/// re-renders. The retained <see cref="ElementTree{TMsg}"/> turns each render into minimal
/// compositor commands; motion then runs on the render thread without calling back into the app.
/// </summary>
/// <typeparam name="TMsg">
/// A message value type (an enum or a small struct). It may hold references the app already keeps, such as an id
/// string, without allocating; build no new strings for messages in <see cref="Render"/>.
/// </typeparam>
public abstract partial class UiApp<TMsg> : AppBase, IUiHost<TMsg>, ISemanticActions, IInspected, IReloadable
    where TMsg : struct
{
    private UiContext? _context;
    private readonly Ui<TMsg> _ui = new();
    private bool _fileDragIn; // a drag from another app is in the window: its OnFileDrag leave is owed
    private ElementTree<TMsg>? _tree;
    private bool _invalid = true;
    private int _language = AppLanguage.Version; // AppLanguage.Version when last checked
    private int _fontsVersion = AppFonts.Version; // and AppFonts.Version
    // Windows: where the snap layouts show (IWindowControls.SetMaximizeButton), at _maximizeScale
    private RectF _maximizeButton;
    private float _maximizeScale;
    private int _imageCompletions;     // ImageSource.Completions when last rendered
    // UiContext.PaceTick when paced pointer work (thumb or slider drag) was last flushed
    private long _pacedFrame = -1;
    private long _pacedInputStamp;     // input timestamp of the oldest paced move not yet sent
    private bool _slidePending;        // a held slider or OnDrag element moved; its message is not delivered yet
    private TMsg _slideMessage;
    // the pointer moved over (or off) an element with OnPointerMove: tell it at the paced flush
    private bool _hoverPending;
    private bool _leftDown;            // the left button is held (a press on a Draggable may become a drag)
    private bool _titlePress;          // the left button went down on the title bar: moving it moves the window
    private float _titleX, _titleY;
    // a drag moved, or content scrolled under it: track its target at the next paced flush
    private bool _dragPending;
    private double _autoScrollAt = double.PositiveInfinity, _lastAutoScroll;

    private bool _autoScrolled; // the last step of the timer scrolled something

    internal override bool AutoScrolling => _autoScrolled && !double.IsPositiveInfinity(_autoScrollAt);
    private char[] _dropChars = [];    // a dropped path or text arriving in pieces
    private int _dropLength;

    // Tooltips: the element under the pointer that has one, when its bubble is due, and the one shown.
    private int _tooltipOwner = -1;
    private string? _tooltipText;
    private ImageSource? _tooltipImage;
    private System.Numerics.Vector2 _tooltipAt; // where the pointer rested as it showed: the bubble goes by it
    private double _tooltipDue = double.PositiveInfinity, _tooltipHiddenAt = double.NegativeInfinity;

    /// <summary>
    /// The drag in progress, if any: read it in <see cref="Render"/> and while <see cref="Update"/> handles a drop.
    /// </summary>
    public DragState Drag => _ui.Drag;

    /// <summary>The retained tree (available from <see cref="Started"/> on).</summary>
    internal ElementTree<TMsg> Tree => _tree ?? throw new InvalidOperationException("The app has not started.");

    /// <summary>The builder each render describes the page into (tests).</summary>
    internal Ui<TMsg> Builder => _ui;

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public override ISemanticTree? SemanticTree => _tree;

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public override ISemanticActions? SemanticActions => this;

    /// <summary>Counters for benches and tests: render passes, their time and allocations, hover refreshes.</summary>
    public UiAppStats RenderStats { get; } = new();

    /// <summary>How long the pointer must rest on an element before its tooltip shows (seconds).</summary>
    public double TooltipDelay { get; set; } = 0.5;

    private float _pointerX, _pointerY;
    private bool _pointerInside;

    /// <inheritdoc />
    Ui<TMsg> IUiHost<TMsg>.CurrentUi => _ui;

    /// <summary>The active builder for the current render pass.</summary>
    protected Ui<TMsg> CurrentUi => _ui;

    /// <summary>
    /// Puts what follows in the <c>using</c> round it in an element that doesn't open as it's made: a popup anchored
    /// to a button, <c>using (Within(Button("Sort", ToggleSortCommand))) { ... }</c>.
    /// </summary>
    [Opens]
    protected Container<TMsg> Within(Element<TMsg> element) => _ui.Open(element);

    /// <summary>The resolved theme colours for this render pass.</summary>
    protected Theme Colors => _ui.Theme;

    /// <summary>The window's root element.</summary>
    protected Element<TMsg> Root => _ui.Root;

    /// <summary>
    /// The window's clock, in seconds: in a render the time the render began, in a command (or <see cref="Update"/>)
    /// the time now, for an animation that starts there.
    /// </summary>
    protected double Now => CommandScope.InCommand && _context != null ? _context.Now : _ui.Now;

    /// <summary>
    /// The language the app shows, a tag such as <c>fr</c> or <c>pt-BR</c>: read it in a render, set it in a command,
    /// and every window renders again with each <c>Strings</c> key in the best match the app ships. At start it is the
    /// system's (or <c>DesktopOptions.Language</c>); under <c>--headless</c> the source language, until <c>lang</c>.
    /// </summary>
    protected string Language
    {
        get => AppLanguage.Current;
        set => AppLanguage.Set(value);
    }

    /// <summary>The system text scale factor.</summary>
    protected float TextScale => _ui.TextScale;

    /// <summary>Whether dragging files out to other applications is supported on this platform.</summary>
    protected bool CanDragOut => CommandScope.InCommand && _context != null ? _context.CanDragOut : _ui.CanDragOut;

    /// <summary>
    /// Whether this desktop has a tray for a <c>TrayIcon</c> to show in: true on Windows and macOS, on Linux where the
    /// desktop shows such icons (KDE and most others do, GNOME only with an extension), false on a phone and in a
    /// browser. Ask before hiding a window whose way back is the icon; the window renders again when it changes.
    /// </summary>
    protected bool HasTray => _ui.HasTray;

    /// <summary>Where the last context menu was requested, in logical pixels.</summary>
    protected Vector2 ContextPoint => _ui.ContextPoint;

    /// <summary>Renders a child view into the current builder.</summary>
    protected void Place(UiView<TMsg> view) => view.Render(_ui);

    /// <inheritdoc cref="Ui{TMsg}.Below(float)"/>
    protected bool Below(float width) => _ui.Below(width);

    /// <inheritdoc cref="Ui{TMsg}.ByWidth{T}(float, T, T)"/>
    protected T ByWidth<T>(float at, T narrow, T wide) => _ui.ByWidth(at, narrow, wide);

    /// <inheritdoc cref="Ui{TMsg}.ByWidth{T}(float, T, float, T, T)"/>
    protected T ByWidth<T>(float at, T narrow, float at2, T medium, T wide) =>
        _ui.ByWidth(at, narrow, at2, medium, wide);

    /// <inheritdoc cref="Ui{TMsg}.WindowTitle(string)"/>
    protected void WindowTitle(string title) => _ui.WindowTitle(title);

    /// <inheritdoc cref="Ui{TMsg}.At(double, TMsg)"/>
    protected void At(double time, TMsg command) => _ui.At(time, command);

    /// <inheritdoc cref="Ui{TMsg}.RenderAt(double)"/>
    protected void RenderAt(double time) => _ui.RenderAt(time);

    /// <inheritdoc cref="Ui{TMsg}.RenderNextFrame()"/>
    protected void RenderNextFrame() => _ui.RenderNextFrame();

    /// <inheritdoc cref="Ui{TMsg}.Shortcut(int, KeyModifiers, TMsg)"/>
    protected void Shortcut(int key, KeyModifiers modifiers, TMsg message) => _ui.Shortcut(key, modifiers, message);

    /// <inheritdoc cref="Ui{TMsg}.Shortcut(int, TMsg)"/>
    protected void Shortcut(int key, TMsg message) => _ui.Shortcut(key, message);

    /// <inheritdoc cref="Ui{TMsg}.OnFileDrag(TMsg, TMsg)"/>
    protected void OnFileDrag(TMsg enter, TMsg leave) => _ui.OnFileDrag(enter, leave);

    /// <inheritdoc cref="Ui{TMsg}.Format(ref UiTextHandler{TMsg})"/>
    protected ReadOnlySpan<char> Format(
        [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("")] scoped ref UiTextHandler<TMsg> text) =>
        _ui.Format(ref text);

    /// <inheritdoc cref="Ui{TMsg}.Format(Phrase)"/>
    protected ReadOnlySpan<char> Format(Phrase phrase) => _ui.Format(phrase);

    /// <inheritdoc cref="Ui{TMsg}.Format(IFormatProvider?, ref UiTextHandler{TMsg})"/>
    protected ReadOnlySpan<char> Format(
        IFormatProvider? provider,
        [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("", "provider")]
        scoped ref UiTextHandler<TMsg> text) =>
        _ui.Format(provider, ref text);

    /// <inheritdoc cref="Ui{TMsg}.IsDragOver(TMsg)"/>
    protected bool IsDragOver(TMsg dropMessage) => _ui.IsDragOver(dropMessage);

    /// <inheritdoc cref="Ui{TMsg}.DropSlot(TMsg, int)"/>
    protected int DropSlot(TMsg dropMessage, int home) => _ui.DropSlot(dropMessage, home);

    /// <summary>Describes the whole UI from current state. Called after state changes, never per frame.</summary>
    protected abstract void Render();

    /// <summary>
    /// Describes what goes over the page, called after each <see cref="Render"/>: the question a command waits on
    /// (<c>await Ask(...)</c>) in an <c>App</c>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected virtual void RenderOver()
    {
    }

    /// <summary>Applies a message to app state. A re-render follows automatically.</summary>
    protected abstract void Update(UiContext ui, TMsg message);

    /// <summary>
    /// Called once before the first render, as a command is: an <c>await</c> in it (an <c>async void</c> override that
    /// loads the first data) carries on on the app thread and is counted as the app's work until it ends. Start work
    /// here rather than in the constructor, where an <c>await</c> carries on on the thread pool. A stream that never
    /// ends (a server's events) is read on a task of its own that <see cref="Post"/>s what comes, not awaited here,
    /// so a headless <c>settle</c> doesn't wait on it forever.
    /// </summary>
    protected virtual void Started(UiContext ui)
    {
    }

    /// <summary>
    /// A key no element, control or shortcut took. For keys that belong to the page, <c>Shortcut</c> and <c>.OnKey</c>
    /// are simpler, and <c>check</c> and <c>actions</c> know of them.
    /// </summary>
    protected virtual void OnKeyDown(UiContext ui, in PlatformEvent platformEvent)
    {
    }

    /// <summary>
    /// Requests a re-render after the current event batch. Safe from any thread, as <see cref="Post"/> is: work
    /// finishing on the thread pool (a parse, a load into a field the page reads) wakes the window for it.
    /// </summary>
    public void Invalidate()
    {
        if (Environment.CurrentManagedThreadId == _appThread || _context is not { } ui)
        {
            _invalid = true;
            return;
        }

        Volatile.Write(ref _invalidFromAnyThread, true);
        ui.WakeFromAnyThread();
    }

    internal override void RenderAgain() => Invalidate();

    // Invalidate from another thread, taken up with the posted messages.
    private bool _invalidFromAnyThread;

    // Whether text was selected as of the last events handled.
    private bool _hadTextSelection;

    /// <summary>
    /// The window's theme: <see cref="CushtyUI.Theme.System"/> to follow the OS (the default),
    /// <see cref="CushtyUI.Theme.Dark"/>, <see cref="CushtyUI.Theme.Light"/>, or one of the app's own. Setting it
    /// re-renders, and every colour fades to the new theme together (in one frame with <see cref="MotionMode.Off"/>
    /// or reduced motion). <c>Colors</c> in <see cref="Render"/> is the resolved one, light or dark; this, set to
    /// System, is not.
    /// </summary>
    public Theme Theme
    {
        get => _theme;
        set
        {
            if (ReferenceEquals(value, _theme))
            {
                return;
            }

            _theme = value ?? throw new ArgumentNullException(nameof(value));
            _invalid = true;
        }
    }

    private Theme _theme = Theme.System;

    /// <inheritdoc/>
    public override bool FollowsSystemTheme => _theme.FollowsSystem;

    internal override bool? OwnThemeIsDark => _theme.FollowsSystem ? null : _theme.IsDark;

    /// <summary>
    /// Reduced motion: animated changes snap to their end instead of springing; a spinner and the like keep going, as
    /// a still one looks stuck. Like <see cref="Theme"/>, set it here, before start or from <see cref="Update"/>; it is
    /// the window's <see cref="UiContext.ReducedMotion"/>.
    /// </summary>
    public bool ReducedMotion
    {
        get => _context?.ReducedMotion ?? _reducedMotion;
        set
        {
            _reducedMotion = value;
            if (_context != null)
            {
                _context.ReducedMotion = value;
            }
        }
    }

    /// <summary>
    /// How much moves on its own: <see cref="MotionMode.Full"/> (the default) springs every change to an element's
    /// bounds and paint and fades a theme change; <see cref="MotionMode.Off"/> moves only elements with
    /// <c>Animate</c>, popups, hover and the focus ring changing at once too. <see cref="ReducedMotion"/> snaps
    /// either way.
    /// </summary>
    public MotionMode Motion
    {
        get => _motion;
        set
        {
            _motion = value;
            if (_tree != null)
            {
                _tree.Motion = value;
            }
        }
    }

    private MotionMode _motion;

    /// <summary>
    /// The spelling checker for fields marked <c>Spellcheck</c>, such as CushtyUI.Components' <c>SpellChecker</c>
    /// loading with <c>LoadAsync</c>: fields are checked once it has loaded, and again when a word is learned or
    /// ignored. Null checks nothing.
    /// </summary>
    public CushtyUI.Text.ISpellChecker? Spelling
    {
        get => _spelling;
        set
        {
            if (ReferenceEquals(_spelling, value))
            {
                return;
            }

            if (_spelling != null)
            {
                _spelling.Changed -= SpellingChanged;
            }

            _spelling = value;
            if (value != null)
            {
                value.Changed += SpellingChanged;
            }

            if (_tree != null)
            {
                _tree.Spelling = value;
            }
        }
    }

    private CushtyUI.Text.ISpellChecker? _spelling;

    // Dictionaries finished loading (on the thread pool): wake, so the spelling timer checks the fields.
    private void SpellingChanged()
    {
        if (_context is not { } ui)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId == _appThread)
        {
            ui.WakeWindows();
        }
        else
        {
            ui.WakeFromAnyThread();
        }
    }

    /// <summary>
    /// Reduced transparency: glass draws the theme's solid surface instead. Set it here, before start or from
    /// <see cref="Update"/>; it is the window's <see cref="UiContext.ReducedTransparency"/>.
    /// </summary>
    public bool ReducedTransparency
    {
        get => _context?.ReducedTransparency ?? _reducedTransparency;
        set
        {
            _reducedTransparency = value;
            if (_context != null)
            {
                _context.ReducedTransparency = value;
            }

            _invalid = true;
        }
    }

    private bool _reducedMotion, _reducedTransparency;

    // Messages posted from outside the batch (another window's app, or another thread) and file dialogs waiting for
    // an answer. The queue only allocates when it outgrows its segment, so a warm one posts for free.
    private readonly System.Collections.Concurrent.ConcurrentQueue<TMsg> _posted = new();
    private readonly List<(int Id, TMsg Message)> _dialogs = [];
    private readonly List<(int Id, TaskCompletionSource<FileDialogResult> Answer)> _awaitedDialogs = [];
    private FileDialogResult? _dialogResult;
    private int _appThread = -1;

    /// <summary>
    /// Queues a message for this app, delivered (to <see cref="Update"/>, then a re-render) after the current batch
    /// of events. Safe from any thread: a task finishing on the thread pool posts its answer here, and the window
    /// wakes for it without allocating. From the app thread it suits other windows' apps too (an editor window
    /// telling the main window a document was saved, say).
    /// </summary>
    public void Post(TMsg message)
    {
        _posted.Enqueue(message);
        if (_context is not { } ui)
        {
            return; // delivered after the first render
        }

        if (Environment.CurrentManagedThreadId == _appThread)
        {
            ui.WakeWindows();
        }
        else
        {
            ui.WakeFromAnyThread();
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the thread pool and posts what it gives: <paramref name="done"/> turns the
    /// answer into a message, or <paramref name="failed"/> turns the exception into one. Both run on the worker, so
    /// they must only build the message; <see cref="Update"/> applies it on the app thread. Each call allocates (a
    /// task, its state), as any asynchronous call does; frames do not.
    /// </summary>
    public void Run<T>(Func<Task<T>> work, Func<T, TMsg> done, Func<Exception, TMsg> failed)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(failed);
        _ = Task.Run(async () =>
        {
            TMsg message;
            try
            {
                message = done(await work().ConfigureAwait(false));
            }
#pragma warning disable CA1031 // any failure becomes the app's message, never an exception on another thread
            catch (Exception error) { message = failed(error); }
#pragma warning restore CA1031
            Post(message);
        });
    }

    /// <summary>
    /// As <see cref="Run{T}"/>, for work with no answer: <paramref name="done"/> is posted when it finishes.
    /// </summary>
    public void Run(Func<Task> work, TMsg done, Func<Exception, TMsg> failed)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(failed);
        _ = Task.Run(async () =>
        {
            TMsg message = done;
#pragma warning disable CA1031
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception error) { message = failed(error); }
#pragma warning restore CA1031
            Post(message);
        });
    }

    /// <summary>
    /// Shows a native file dialog over this window. When the user answers (or cancels), <paramref name="onAnswer"/>
    /// is delivered to <see cref="Update"/> with the answer in <see cref="FileDialogAnswer"/>.
    /// </summary>
    public void ShowFileDialog(UiContext ui, FileDialog dialog, TMsg onAnswer)
        => _dialogs.Add((ui.ShowFileDialog(dialog), onAnswer));

    /// <summary>
    /// Shows a native file dialog over this window, for an <c>async</c> command to await: the answer comes back to
    /// the line after, on the app's thread, <c>FileDialogResult answer = await ShowFileDialog(dialog);</c>, with no
    /// paths if the user cancelled. A headless <c>settle</c> doesn't wait on the user (see
    /// <see cref="WaitingOnUser{T}(Task{T})"/>). A window closed with it open never answers it.
    /// </summary>
    public Task<FileDialogResult> ShowFileDialog(UiContext ui, FileDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(ui);
        var answer = new TaskCompletionSource<FileDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _awaitedDialogs.Add((ui.ShowFileDialog(dialog), answer));
        return WaitingOnUser(answer.Task);
    }

    /// <summary>
    /// The file dialog answer being delivered: read it while <see cref="Update"/> handles the dialog's message.
    /// </summary>
    public FileDialogResult FileDialogAnswer
        => _dialogResult ?? throw new InvalidOperationException("No file dialog answer is being delivered.");

    private readonly System.Collections.Concurrent.ConcurrentQueue<(TMsg Message, DragOutResult Result)> _dragsOut
        = new();
    private DragOutResult? _dragOutResult;
    private bool _dragOutRelease; // the system kept the press for a drag out: a release that comes after is its own

    /// <summary>
    /// Drags <paramref name="data"/> out of the window to another app (<see cref="UiContext.BeginDragOut"/>). When
    /// it ends, <paramref name="ended"/> is delivered to <see cref="Update"/> with what the target did in
    /// <see cref="DragOutAnswer"/>. False where the platform can't, and then nothing is delivered.
    /// </summary>
    public bool DragOut(UiContext ui, DragOutData data, TMsg ended)
    {
        ArgumentNullException.ThrowIfNull(ui);
        return ui.BeginDragOut(data, result =>
        {
            _dragsOut.Enqueue((ended, result));
            if (Environment.CurrentManagedThreadId == _appThread)
            {
                ui.WakeWindows();
            }
            else
            {
                ui.WakeFromAnyThread();
            }
        });
    }

    /// <summary>
    /// How the drag out being delivered ended: read it while <see cref="Update"/> handles its message.
    /// </summary>
    public DragOutResult DragOutAnswer
        => _dragOutResult ?? throw new InvalidOperationException("No drag out's end is being delivered.");

    // A drag out began: the system has the pointer, so the press ends here as if it were given up. The element being
    // dragged hears its release as cancelled, a box or a held thumb lets go, and a release the platform sends as it
    // takes the pointer is not a click.
    private void HandOffPress(UiContext ui)
    {
        ui.DragOutBegun = false;
        ElementTree<TMsg> tree = Tree;
        _dragOutRelease = true;
        _leftDown = false;
        _titlePress = false;
        if (tree.DragActive && !tree.DragExternal)
        {
            EndDrag();
        }

        tree.DragEnd();
        tree.FieldPointerUp();
        tree.RowBoxRelease();
        tree.ScrollbarPointerUp(ui.Now);
        tree.EditorPointerUp();
        if (tree.DraggingElement)
        {
            CancelElementDrag(ui);
        }

        tree.PointerUp(-1, ui.Now, out _);
        _invalid = true;
    }

    private void DeliverDragsOut(UiContext ui)
    {
        while (_dragsOut.TryDequeue(out (TMsg Message, DragOutResult Result) ended))
        {
            _dragOutResult = ended.Result;
            try
            {
                Dispatch(ui, ended.Message);
            }
            finally { _dragOutResult = null; }

            _invalid = true;
        }
    }

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed override void OnFileDialog(UiContext ui, FileDialogResult result)
    {
        for (int i = 0; i < _awaitedDialogs.Count; i++)
        {
            if (_awaitedDialogs[i].Id == result.Id)
            {
                TaskCompletionSource<FileDialogResult> answer = _awaitedDialogs[i].Answer;
                _awaitedDialogs.RemoveAt(i);
                answer.SetResult(result);
                return;
            }
        }

        for (int i = 0; i < _dialogs.Count; i++)
        {
            if (_dialogs[i].Id != result.Id)
            {
                continue;
            }

            TMsg message = _dialogs[i].Message;
            _dialogs.RemoveAt(i);
            _dialogResult = result;
            try
            {
                Dispatch(ui, message);
            }
            finally { _dialogResult = null; }

            return;
        }
    }

    private AppSynchronizationContext? _sync;

    internal override int RunningWork => _sync == null ? 0 : _sync.Running + _sync.Held;

    internal sealed override bool HasUnseenImages => ImageSource.Completions != _imageCompletions;

    internal override void ShuffleContinuations(int seed) => _sync?.Shuffle(seed);

    /// <summary>
    /// Counts <paramref name="task"/> as the app's work until it ends, as an <c>async void</c> command is counted
    /// while it runs: a headless <c>settle</c>, and so a script's next command, waits for it. For work a command
    /// starts and doesn't await, such as a refresh begun with <c>_ = RefreshAsync()</c>.
    /// </summary>
    public void TrackWork(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (_sync is not { } sync || task.IsCompleted)
        {
            return;
        }

        sync.OperationStarted();
        task.ContinueWith(
            static (_, state) => ((AppSynchronizationContext)state!).OperationCompleted(),
            sync,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Awaits <paramref name="answer"/>, something only the user gives (a dialog's choice), without counting the wait
    /// as the app's work: a headless <c>settle</c> returns while the question is open rather than timing out, and
    /// waits again once it is answered. Call it from work that is counted, an <c>async void</c> command or a task
    /// given to <see cref="TrackWork"/>: <c>bool replace = await WaitingOnUser(_conflict.Task);</c>.
    /// </summary>
    public async Task<T> WaitingOnUser<T>(Task<T> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (_sync is not { } sync || answer.IsCompleted)
        {
            return await answer;
        }

        sync.OperationCompleted();
        try
        {
            return await answer;
        }
        finally
        {
            // Counted again before the work carries on, so settle can't slip between the answer and what follows.
            sync.OperationStarted();
        }
    }

    /// <inheritdoc cref="WaitingOnUser{T}(Task{T})"/>
    public async Task WaitingOnUser(Task answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (_sync is not { } sync || answer.IsCompleted)
        {
            await answer;
            return;
        }

        sync.OperationCompleted();
        try
        {
            await answer;
        }
        finally
        {
            sync.OperationStarted();
        }
    }

    // A message to Update, with this app's context current while it runs, so an await in a command carries on on
    // this thread. The thread's own is put back after: a headless host runs on its caller's thread (a test's).
    private void Deliver(UiContext ui, TMsg message)
    {
        CommandScope.Saved scope = CommandScope.Enter(ui, this, _sync, inCommand: true);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            Update(ui, message);
        }
        finally
        {
            CommandScope.Leave(scope);
            long took = System.Diagnostics.Stopwatch.GetTimestamp() - started;
            TMsg named = ForReport(message);
            if (took > _slowestUpdate)
            {
                _slowestUpdate = took;
                _slowestMessage = named;
            }

            _lastMessage = named;
            _delivered = true;
        }
    }

    // The slowest Update and Render since the times were last started over (the live script's measure), the message
    // each came from, and the last message delivered, which the next render follows.
    private long _slowestUpdate, _slowestRender;
    private TMsg _slowestMessage, _lastMessage, _slowestRenderAfter;
    private bool _delivered, _renderAfterMessage;
    private bool _describing; // the page is being rendered

    // Times one Render, keeping it if it's the slowest.
    private void TimedRender()
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        CommandScope.Saved scope = CommandScope.Enter(_context, this, _sync, inCommand: false);
        _describing = true;
        try
        {
            Render();
            RenderOver();
        }
        finally
        {
            _describing = false;
            CommandScope.Leave(scope);
        }

        _found?.KeepTime(_ui);

        long took = System.Diagnostics.Stopwatch.GetTimestamp() - started;
        RenderStats.AppRenderSeconds += took / (double)System.Diagnostics.Stopwatch.Frequency;
        if (took > _slowestRender)
        {
            _slowestRender = took;
            _slowestRenderAfter = _lastMessage;
            _renderAfterMessage = _delivered;
        }
    }

    // A message as a report keeps it: a command by what names it, as the command itself held its target alive, a page
    // or a row, after the element it was on had gone; anything else as it is.
    private static TMsg ForReport(TMsg message)
    {
        if (typeof(TMsg) == typeof(Command))
        {
            Command named = System.Runtime.CompilerServices.Unsafe.As<TMsg, Command>(ref message).ForReport();
            return System.Runtime.CompilerServices.Unsafe.As<Command, TMsg>(ref named);
        }

        return message;
    }

    // A message as a report names it: a command by its method, anything else as it prints.
    private static string MessageName(TMsg message)
    {
        if (typeof(TMsg) == typeof(Command))
        {
            Command command = System.Runtime.CompilerServices.Unsafe.As<TMsg, Command>(ref message);
            return command.Name ?? "a command made without [Command]";
        }

        return message.ToString() ?? typeof(TMsg).Name;
    }

    WorkTimes IInspected.SlowestWork
    {
        get
        {
            double seconds = 1.0 / System.Diagnostics.Stopwatch.Frequency;
            string? command = _slowestUpdate > 0 ? MessageName(_slowestMessage) : null;
            string? after = _renderAfterMessage ? MessageName(_slowestRenderAfter) : null;
            return new WorkTimes(_slowestUpdate * seconds, command, _slowestRender * seconds, after);
        }
    }

    void IInspected.StartWorkTimesOver()
    {
        _slowestUpdate = _slowestRender = 0;
        _delivered = _renderAfterMessage = false;
    }

    // The timers the last render asked for (At), less those that have run for the time they still ask; the soonest of
    // them; and when the render asked to be made again (RenderAt, RenderNextFrame).
    private readonly List<(double Due, TMsg Command)> _timers = [];
    private readonly List<(double Due, TMsg Command)> _timersRun = [];
    private double _timerDue = double.PositiveInfinity;
    private double _renderDue = double.PositiveInfinity;
    // The pace tick a render that asked for the next frame was made at, or -1: the next is made once it has moved on.
    private long _nextFrameTick = -1;

    // A timer set from outside the app's renders: the inspector's, which the window it looks at sets as it changes.
    internal virtual double InnerTimerDue => double.PositiveInfinity;

    internal virtual void InnerTimer(UiContext ui)
    {
    }

    // Takes the timers the render just made asked for. One that has run and is asked for again at the same time
    // waits, so a command that leaves its time as it was runs once; one no longer asked for is forgotten.
    private void TakeTimers()
    {
        List<(double Due, TMsg Command)> asked = _ui.Timers;
        for (int i = _timersRun.Count - 1; i >= 0; i--)
        {
            if (!asked.Contains(_timersRun[i]))
            {
                _timersRun.RemoveAt(i);
            }
        }

        _timers.Clear();
        _timerDue = double.PositiveInfinity;
        foreach ((double Due, TMsg Command) timer in asked)
        {
            if (!_timersRun.Contains(timer))
            {
                _timers.Add(timer);
                _timerDue = Math.Min(_timerDue, timer.Due);
            }
        }

        _renderDue = _ui.RenderDue;
    }

    // Runs each timer that's due, as a click runs its command, in the order the render asked for them.
    private void RunTimers(UiContext ui)
    {
        int first = _timersRun.Count;
        int kept = 0;
        _timerDue = double.PositiveInfinity;
        for (int i = 0; i < _timers.Count; i++)
        {
            (double Due, TMsg Command) timer = _timers[i];
            if (timer.Due <= ui.Now)
            {
                _timersRun.Add(timer);
            }
            else
            {
                _timers[kept++] = timer;
                _timerDue = Math.Min(_timerDue, timer.Due);
            }
        }

        _timers.RemoveRange(kept, _timers.Count - kept);
        for (int i = first; i < _timersRun.Count; i++)
        {
            Dispatch(ui, _timersRun[i].Command);
        }
    }

    // The rest of each awaiting command whose task finished, with this app's context current, as in Deliver.
    private bool RunAwaited()
    {
        if (_sync == null)
        {
            return false;
        }

        CommandScope.Saved scope = CommandScope.Enter(_context, this, _sync, inCommand: true);
        try
        {
            return _sync.RunQueued();
        }
        finally
        {
            CommandScope.Leave(scope);
        }
    }

    // Hot reload patched the code: queue nothing but a wake, and running the queue renders again.
    void IReloadable.Reload(Type[] types)
    {
        CodePatch[] before = Volatile.Read(ref _patches);
        Volatile.Write(ref _patches, [.. before, new CodePatch(DateTime.UtcNow, types)]);
        _sync?.Post(static _ => { }, null);
    }

    int IReloadable.Patches => Volatile.Read(ref _patches).Length;

    IReadOnlyList<CodePatch> IReloadable.PatchesFrom(int start) => Volatile.Read(ref _patches)[start..];

    private CodePatch[] _patches = []; // HotReload makes them one at a time

    // An awaited task finished: wake the window, from whichever thread finished it.
    private void WakeForAwait()
    {
        if (_context is not { } ui)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId == _appThread)
        {
            ui.WakeWindows();
        }
        else
        {
            ui.WakeFromAnyThread();
        }
    }

    /// <summary>Delivers a message as if an element had been clicked.</summary>
    protected void Dispatch(UiContext ui, TMsg message)
    {
        _invalid = true;
        switch (Tree.TakeWindowAction()) // a caption button's click does what the system's would, not Update
        {
            case WindowPart.Minimize:
                ui.Window?.Minimize();
                return;
            case WindowPart.Maximize:
                ui.Window?.ToggleMaximize();
                return;
            case WindowPart.Menu:
                // Below the icon, as the desktop opens it from its own.
                RectF icon = Tree.TryGetWindowPartRect(WindowPart.Menu, out RectF rect) ? rect : default;
                ui.ShowWindowMenu(icon.X, icon.Y + icon.Height);
                return;
            case WindowPart.Close:
                if (OnCloseRequested(ui, CloseReason.User))
                {
                    ui.CloseWindow();
                }
                else
                {
                    Invalidate();
                }

                return;
        }

        Deliver(ui, message);
    }

    // What the pointer is over. On a dialog's scrim, what's under it if the app marked that as the window's own (a
    // caption button, a place that moves the window), so the window still moves, minimizes and closes with a dialog
    // open, as one with the system's frame does.
    private static int PointerHit(ElementTree<TMsg> tree, UiContext ui, float x, float y)
    {
        int hit = ui.HitTest(x, y);
        if (ui.Frame == WindowFrame.System || !tree.IsScrim(hit))
        {
            return hit;
        }

        const int MostScrims = 8;
        Span<int> scrims = stackalloc int[MostScrims];
        int count = tree.ScrimVisuals(scrims);
        int under = ui.HitTest(x, y, scrims[..count]);
        return tree.IsWindowControlAt(under) ? under : hit;
    }

    /// <summary>
    /// The distance the pointer moves, held on the title bar, before the window moves with it (logical px).
    /// </summary>
    private const float TitleDragDistance = 4;

    // A press on the title bar (an element with WindowDrag(), on nothing that takes the press itself): true if it was
    // the window's, which a double click maximizes, a right click opens the menu of, and a drag moves.
    private bool TitleBarPress(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent, int hit)
    {
        WindowPart part = ui.Frame == WindowFrame.System ? WindowPart.None : tree.WindowPartAt(hit);
        if (part >= WindowPart.ResizeTopLeft)
        {
            // A grip the app drew: the system resizes from its edge while the button is held.
            var edge = (FrameEdge)((int)FrameEdge.TopLeft + (int)part - (int)WindowPart.ResizeTopLeft);
            return platformEvent.Button == PointerButton.Left && ui.BeginWindowResize(edge);
        }

        if (part != WindowPart.TitleBar)
        {
            return false;
        }

        if (platformEvent.Button == PointerButton.Right)
        {
            // The app's own menu wins, but not under a dialog, where only the window's parts take a press.
            if (!tree.UnderModal(hit) && tree.TryContextMenu(hit, out _))
            {
                return false;
            }

            ui.ShowWindowMenu(platformEvent.X, platformEvent.Y);
            return true;
        }

        if (platformEvent.Button != PointerButton.Left)
        {
            return false;
        }

        tree.PointerMove(hit, ui.Now);
        if (platformEvent.Clicks >= 2 && platformEvent.Clicks % 2 == 0)
        {
            _titlePress = false;
            if (ui.Window is { } window && window.Can(WindowCapabilities.Maximize))
            {
                window.ToggleMaximize();
            }

            return true;
        }

        _titlePress = true;
        (_titleX, _titleY) = (platformEvent.X, platformEvent.Y);
        return true;
    }

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed override void OnStart(UiContext ui)
    {
        _context = ui;
        _appThread = Environment.CurrentManagedThreadId;
        _sync = new AppSynchronizationContext(_appThread, WakeForAwait);
        if (HotReload.On)
        {
            HotReload.Add(this);
        }

        if (_reducedMotion)
        {
            ui.ReducedMotion = true;
        }

        if (_reducedTransparency)
        {
            ui.ReducedTransparency = true;
        }

        _tree = new ElementTree<TMsg>(ui)
        {
            PixelScale = ui.Scale,
            Shaper = ui.Shaper,
            Snapshot = ui.Snapshot,
            Motion = _motion,
            Spelling = _spelling,
        };
        _tree.Attach(_ui);
        CommandScope.Saved scope = CommandScope.Enter(ui, this, _sync, inCommand: true);
        try
        {
            Started(ui);
        }
        finally
        {
            CommandScope.Leave(scope);
        }

        Rebuild(ui, animate: false);
    }

    internal sealed override void HearWindowChanged(UiContext ui, WindowChanges changes)
    {
        // A resize renders as it comes and a move shows nothing; anything else (state, focus, scale) a view may read.
        const WindowChanges Rendered = WindowChanges.Size | WindowChanges.Position;
        _invalid |= (changes & ~Rendered) != 0;
        CommandScope.Saved scope = CommandScope.Enter(ui, this, _sync, inCommand: true);
        try
        {
            OnWindowChanged(ui, changes);
        }
        finally
        {
            CommandScope.Leave(scope);
        }
    }

    internal sealed override void HearClosed(UiContext ui)
    {
        CommandScope.Saved scope = CommandScope.Enter(ui, this, _sync, inCommand: true);
        try
        {
            OnClosed(ui);
        }
        finally
        {
            CommandScope.Leave(scope);
        }
    }

    internal sealed override void ContinueWork() => RunAwaited();

    internal sealed override System.Numerics.Vector2? ContentSize(UiContext ui) => _tree?.ContentSize;

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed override void OnResize(UiContext ui)
    {
        bool sameScale = Tree.PixelScale == ui.Scale;
        Tree.PixelScale = ui.Scale;
        if (!sameScale || !DescribedAlike(ui) || !LayOutAgain(ui))
        {
            if (_readLayout)
            {
                // The render fits its content to what LaidOutBoundsOf says, so that is the new size's first.
                Tree.Resize(ui.Size.Width, ui.Size.Height, ui.Now);
            }

            Rebuild(ui, animate: false); // live resize snaps; springs would lag the window edge
        }
    }

    // Whether the page would be described at the window's new size as it was at the last: nothing has changed since,
    // it read no size as it rendered, and it's on the same side of the widths it asked about. A tooltip, a drag, the
    // inspector and a page rendering each frame go by more than that.
    private bool DescribedAlike(UiContext ui) =>
        !_invalid
        && !_readSizes
        && _ui.DescribedAlikeAt(ui.Size.Width)
        && _nextFrameTick < 0
        && _inspector == null
        && RenderStats.TooltipShownFor <= 0
        && _requests.Count == 0
        && _pictures.Count == 0
        && _retries.Count == 0
        && _language == AppLanguage.Version
        && _fontsVersion == AppFonts.Version
        && !Tree.MiddleScroll.Active
        && !Tree.DragActive
        && HasWindowState(ui);

    // Lays the page out at the window's new size without describing it: a drag of the window's edge does it for each
    // size, and describing a page of many rows took longer than laying it out. False where the layout asks for the
    // page again: a list with other rows in view, or a container across a width it asked about.
    private bool LayOutAgain(UiContext ui)
    {
        long start = Stopwatch.GetTimestamp();
        Tree.Resize(ui.Size.Width, ui.Size.Height, ui.Now);
        if (Tree.VirtualWindowsStale || Tree.WidthQueriesStale)
        {
            return false;
        }

        RenderStats.LayoutsAlone++;
        if (_ui.CustomFrame && OperatingSystem.IsWindows())
        {
            ShowMaximizeButton(ui);
        }

        if (RebuildOwed(ui, animate: false))
        {
            return true;
        }

        Tree.NativeViews?.Place(ui);
        if (_pointerInside)
        {
            SyncCursor(ui, _pointerX, _pointerY);
        }

        RenderStats.LastUpdateMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return true;
    }

    private bool _readSizes = true; // the last render read the window's size or an element's
    private bool _readLayout; // the last render read where an element was laid out

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed override void OnEventsHandled(UiContext ui)
    {
        ElementTree<TMsg> tree = Tree;
        // The app's language changed, from this window's command or another's: its words are in the new one.
        if (_language != AppLanguage.Version)
        {
            _language = AppLanguage.Version;
            _invalid = true;
        }

        if (_fontsVersion != AppFonts.Version)
        {
            _fontsVersion = AppFonts.Version;
            _invalid = true;
        }

        if (Interlocked.Exchange(ref _invalidFromAnyThread, false))
        {
            _invalid = true;
        }

        // Text came to be selected, or none is now: a page greying its Copy by HasTextSelection renders again.
        if (tree.HasTextSelection != _hadTextSelection)
        {
            _hadTextSelection = tree.HasTextSelection;
            _invalid = true;
        }

        // Update may post more: they are delivered in this pass too.
        while (_posted.TryDequeue(out TMsg posted))
        {
            // A posted message is activity, as input is: what it grows is given back after a rest from it.
            ui.MarkActive();
            Deliver(ui, posted);
            _invalid = true;
        }

        DeliverDragsOut(ui);
        if (ui.DragOutBegun)
        {
            HandOffPress(ui); // a message posted from another thread began a drag out
        }

        // The rest of an awaiting command, its awaited task done: it changes the page, so render again.
        if (RunAwaited())
        {
            _invalid = true;
        }
        // An image finished loading on a worker (the host was woken for it): describe again, so it lays out
        // at its natural size and is drawn. The count is the process's, so only if one this window shows changed:
        // an image in another window used to render this one again.
        int completions = ImageSource.Completions;
        if (completions != _imageCompletions)
        {
            _imageCompletions = completions;
            if (tree.ImagesChanged)
            {
                _invalid = true;
            }
        }

        if (!tree.ScrollbarDragPending && !_slidePending && !_dragPending && !_hoverPending)
        {
            // A release sends or drops the last move itself, and the next drag isn't measured from that one.
            _pacedInputStamp = 0;
            if (_invalid)
            {
                AfterAction(ui);
            }

            return;
        }
        // A thumb or slider drag moved. Send the latest position (with the rows for it, if a thumb drag
        // crossed a page) at most once per presented frame. A mouse can deliver 1000 moves/s, and a
        // window re-render is thousands of commands: re-rendering per move, or even per event batch,
        // produced commands faster than the render thread could apply them, and it stopped presenting.
        // If nothing was presented since the last flush, ask to be woken after the next present (or at once,
        // if the render thread is idle because the last flush changed nothing on screen).
        if (ui.PaceTick == _pacedFrame)
        {
            ui.WakeAfterNextPresent();
            return;
        }

        _pacedFrame = ui.PaceTick;
        ui.BeginInput(_pacedInputStamp);
        if (_slidePending)
        {
            _slidePending = false;
            Deliver(ui, _slideMessage);
            _invalid = true;
            if (ui.DragOutBegun)
            {
                HandOffPress(ui); // the drag's move began a drag out
            }
        }

        if (_hoverPending)
        {
            _hoverPending = false;
            tree.ElementHover(_pointerInside ? ui.HitTest(_pointerX, _pointerY) : -1, _pointerX, _pointerY);
            TakeTreeMessages(ui);
        }

        if (_dragPending)
        {
            // Where the drag is now: its target, and the window described again for the preview and highlight.
            _dragPending = false;
            Vector2 at = _ui.Drag.Point;
            if (tree.DragTrack(ui.HitTest(at.X, at.Y, tree.NoHitVisualIds)))
            {
                _invalid = true;
            }

            if (!tree.DragExternal && double.IsPositiveInfinity(_autoScrollAt))
            {
                _autoScrollAt = ui.Now;
                _lastAutoScroll = ui.Now - (1.0 / 60);
            }
        }

        if (_invalid || tree.VirtualWindowsStale)
        {
            if (!_invalid)
            {
                RenderStats.WindowShifts++;
            }

            Rebuild(ui, animate: true); // flushes a thumb drag too
            SyncTextInput(ui);
        }
        else
        {
            tree.FlushScrollbarDrag(ui.Now);
        }

        ui.EndInput();
        _pacedInputStamp = 0;
    }

    internal sealed override bool AwaitsNextFrame => _nextFrameTick >= 0;

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed override double NextTimer(UiContext ui)
    {
        double due = Math.Min(Math.Min(_timerDue, _renderDue), Math.Min(InnerTimerDue, _tooltipDue));
        due = Math.Min(due, _touch.NextStep);
        due = Math.Min(due, _autoScrollAt);
        return Math.Min(due, Math.Min(Tree.ControlTimerDue, Tree.SpellTimerDue));
    }

    /// <summary>
    /// Fonts installed meanwhile are looked for (characters drawn as boxes may have one now), then the element tree,
    /// the builder's buffers and the compositor's visuals shrink to what the page shows now, where each holds four
    /// times that.
    /// </summary>
    public sealed override void OnRest(UiContext ui)
    {
        if (ui.Shaper?.RefreshFonts() == true && _tree != null)
        {
            Rebuild(ui, animate: false); // a font installed meanwhile, for characters drawn as boxes
        }

        _tree?.Trim(_ui);
        ui.Send(CushtyUI.Compositing.CompositorCommand.Trim());
    }

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed override void OnTimer(UiContext ui)
    {
        if (ui.Now >= _touch.NextStep)
        {
            int made = _touch.Step(ui.Now, _touchMade);
            for (int i = 0; i < made; i++)
            {
                OnEvent(ui, in _touchMade[i]);
            }
        }

        if (ui.Now >= _tooltipDue)
        {
            _tooltipDue = double.PositiveInfinity;
            if (Tree.TooltipOwnerVisualId == _tooltipOwner && (Tree.TooltipText != null || Tree.TooltipImage != null))
            {
                RenderStats.TooltipShownFor = _tooltipOwner;
                _tooltipText = Tree.TooltipText;
                _tooltipImage = Tree.TooltipImage;
                _tooltipAt = new System.Numerics.Vector2(_pointerX, _pointerY);
                _invalid = true;
            }
        }

        if (ui.Now >= _autoScrollAt)
        {
            // Dragging an item or a selection at a scroll container's edge: scroll a step per frame until the pointer
            // moves away or it can't go further. What scrolls under the pointer is tracked from the
            // PresentationChanged that follows; a box that scrolls itself is sent its wheel message.
            float elapsed = (float)Math.Clamp(ui.Now - _lastAutoScroll, 0, 1.0 / 30);
            _lastAutoScroll = ui.Now;
            bool deliver = false;
            TMsg wheelMessage = default;
            bool more = Tree.MiddleScroll.Active ? Tree.MiddleScrollStep(elapsed, ui.Now)
                : Tree.DragActive ? Tree.DragAutoScroll(elapsed, ui.Now)
                : Tree.RowBoxing ? Tree.RowBoxAutoScroll(elapsed, ui.Now)
                : Tree.SelectionAutoScroll(elapsed, ui.Now, out deliver, out wheelMessage);
            _autoScrolled = more;
            _autoScrollAt = more ? ui.Now + (1.0 / 60) : double.PositiveInfinity;
            if (deliver)
            {
                Dispatch(ui, wheelMessage);
            }
        }

        if (ui.Now >= Tree.ControlTimerDue)
        {
            Tree.ControlTimer(ui.Now); // a control of the app's own: a toast timed out, a held stepper repeats
        }

        if (ui.Now >= Tree.SpellTimerDue)
        {
            Tree.SpellTimer(ui.Now); // the next words of a check, or the word the caret left
        }

        if (ui.Now >= _renderDue)
        {
            _renderDue = double.PositiveInfinity;
            _invalid = true;
        }

        if (ui.Now >= _timerDue)
        {
            RunTimers(ui);
        }

        if (ui.Now >= InnerTimerDue)
        {
            InnerTimer(ui);
        }

        TakeTreeMessages(ui);
        if (_invalid)
        {
            Rebuild(ui, animate: true);
        }

        SyncTextInput(ui);
    }

    // What the tree owes: messages from fields read back as focus left them, and renders for its own state (a
    // select's list or a calendar opened or closed).
    private void TakeTreeMessages(UiContext ui)
    {
        ElementTree<TMsg> tree = Tree;
        while (tree.TryTakeMessage(out TMsg message))
        {
            Dispatch(ui, message);
        }

        if (tree.TakeRenderRequest())
        {
            _invalid = true;
        }
    }

    // Assistive technology actions: each applies at once, as the input it stands for would, and re-renders.

    // The window's context, if an action may act on this element now: not while the window is blocked, nor on an
    // element behind a dialog, which a press couldn't reach either (the window's own controls in its bar can be).
    private UiContext? ActsOn(int visualId) =>
        _context is { Blocked: false } ui && !Tree.ModalBlocks(visualId) ? ui : null;

    bool ISemanticActions.Focus(int visualId)
    {
        if (ActsOn(visualId) is not { } ui)
        {
            return false;
        }

        Tree.Focus(visualId, ui.Now);
        AfterAction(ui);
        return Tree.FocusedVisualId == visualId;
    }

    bool ISemanticActions.Activate(int visualId)
    {
        if (ActsOn(visualId) is not { } ui || !Tree.TryActivate(visualId, out bool deliver, out TMsg message))
        {
            return false;
        }

        HideTooltip(ui);
        if (deliver)
        {
            PlaceMenuOfClick(Tree, pointer: null);
            Dispatch(ui, message);
        }

        AfterAction(ui);
        return true;
    }

    bool ISemanticActions.SetValue(int visualId, double value)
    {
        if (ActsOn(visualId) is not { } ui)
        {
            return false;
        }

        if (!Tree.TryStep(visualId, 0, value, out bool changed, out TMsg message)
            && !Tree.TrySetValue(visualId, value, out changed, out message))
        {
            return false;
        }

        if (changed)
        {
            Dispatch(ui, message);
        }

        AfterAction(ui);
        return true;
    }

    bool ISemanticActions.Step(int visualId, int steps)
    {
        if (ActsOn(visualId) is not { } ui
            || !Tree.TryStep(visualId, steps, double.NaN, out bool changed, out TMsg message))
        {
            return false;
        }

        if (changed)
        {
            Dispatch(ui, message);
        }

        AfterAction(ui);
        return true;
    }

    bool ISemanticActions.Expand(int visualId, bool expand)
    {
        if (ActsOn(visualId) is not { } ui
            || !Tree.TryExpand(visualId, expand, out bool deliver, out TMsg message))
        {
            return false;
        }

        HideTooltip(ui);
        if (deliver)
        {
            Dispatch(ui, message);
        }

        AfterAction(ui);
        return true;
    }

    bool ISemanticActions.SelectItem(int visualId, bool selected)
    {
        if (ActsOn(visualId) is not { } ui
            || !Tree.TrySelectItem(visualId, selected, out bool deliver, out TMsg message))
        {
            return false;
        }

        if (deliver)
        {
            Dispatch(ui, message);
        }

        AfterAction(ui);
        return true;
    }

    // Behind a dialog, nothing moves: the page under it scrolls no more for a screen reader than for a wheel.
    bool ISemanticActions.ScrollIntoView(int visualId) =>
        ActsOn(visualId) is not null && ((IInspected)this).Reveal(visualId, 8);

    bool IInspected.FocusPastEditor()
    {
        if (_context is not { } ui || !Tree.FocusKeepsTab)
        {
            return false;
        }

        Tree.FocusNext(backward: false, ui.Now);
        AfterAction(ui);
        return true;
    }

    bool IInspected.Reveal(int visualId, float margin, double seconds)
    {
        if (_context is not { } ui || !Tree.RevealVisual(visualId, ui.Now, margin, seconds))
        {
            return false;
        }

        AfterAction(ui);
        return true;
    }

    private KeyModifiers _eventModifiers;

    /// <summary>The modifier keys held at the press, release, key or wheel that sent the message <see cref="Update"/>
    /// is handling: Ctrl or Shift on a row's <c>OnClick</c> to add to a selection or extend it.</summary>
    public KeyModifiers Modifiers => _eventModifiers;

    // Focus and reveal requests from Update, run once the render that may add their element is laid out.
    private readonly List<(byte Kind, ElementId Id, int Row)> _requests = [];

    /// <summary>Focuses the element with the id <paramref name="id"/> (the first one) once this update's render is laid
    /// out, so it can be an element the render adds: "/" focusing the search box, a dialog's first field. One that
    /// doesn't take the focus (a <c>Field</c>, a card) hands it to the first thing inside it that does.</summary>
    public void Focus(ElementId id)
    {
        _requests.Add((0, id, 0));
        Invalidate();
    }

    /// <summary>
    /// Chooses row <paramref name="row"/> of the table or tree with the id <paramref name="listId"/>: it alone is
    /// selected, as by a click, and once this update's render is laid out it is scrolled into view and has the
    /// keyboard focus. The row can be one the render adds. The list sends no message for it.
    /// </summary>
    public void Focus(ElementId listId, int row)
    {
        Tree.ChooseRow(listId, row); // now, so the command and its render see it; again if the list isn't there yet
        _requests.Add((FocusRowRequest, listId, row));
        Invalidate();
    }

    /// <summary>
    /// Takes the keyboard focus off whatever has it, once this update's render is laid out, as a press on an empty
    /// part of the window does: a field's caret goes and typing goes nowhere until something is focused again. Tab
    /// starts from the top. With a <see cref="Focus(ElementId)"/> in the same update, the later of the two counts.
    /// </summary>
    public void ClearFocus()
    {
        _requests.Add((ClearFocusRequest, default, 0));
        Invalidate();
    }

    private const byte FocusRowRequest = 6;
    private const byte ClearFocusRequest = 7;

    /// <summary>Selects all the text in the text field, rich-text editor or <c>Selectable()</c> element with
    /// the id <paramref name="id"/>, after this update's render: a context menu's Select all.</summary>
    public void SelectAllText(ElementId id)
    {
        _requests.Add((3, id, 0));
        Invalidate();
    }

    /// <summary>
    /// Scrolls the element with the id <paramref name="id"/> into view in its scroller, after this update's render.
    /// </summary>
    public void ScrollIntoView(ElementId id)
    {
        _requests.Add((1, id, 0));
        Invalidate();
    }

    /// <summary>
    /// Scrolls the element <paramref name="element"/> names (a <see cref="SearchHit"/>'s) to the middle of each
    /// scroller it is in, after this update's render: one picked from a search, its view placed by the same command.
    /// </summary>
    public void ScrollIntoView(ElementLocator element)
    {
        (_found ??= new()).Reveal(element);
        Invalidate();
    }

    /// <summary>
    /// Scrolls the document <paramref name="document"/> names so its block <paramref name="block"/> is at the top, as
    /// far as the scroll goes: for an outline that jumps to a heading. False if the window shows no such block.
    /// </summary>
    public bool ScrollToBlock(ElementId document, int block) => Tree.ScrollToBlock(document, block, Now);

    /// <summary>
    /// Draws <paramref name="glow"/> round the element <paramref name="element"/> names in place of its own shadow,
    /// from this update's render for <paramref name="seconds"/>, then fades it out: what a search found, shown where
    /// it is. One element at a time; another highlight, or <c>default</c>, takes it off sooner.
    /// </summary>
    public void Highlight(ElementLocator element, BoxShadow glow, double seconds)
    {
        (_found ??= new()).Highlight(element, glow, seconds);
        Invalidate();
    }

    /// <summary>
    /// Describes <paramref name="view"/> as it would show in this window now, off screen, with no layout or drawing,
    /// and puts what it says in <paramref name="into"/> as <paramref name="group"/>, in place of what that held: what
    /// a search of views that aren't shown finds. A view's render shouldn't change its state; one that does, as it
    /// would on screen, changes it here. Call it from a command or a render.
    /// </summary>
    public void Index(UiView<TMsg> view, SearchIndex into, int group)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(into);
        Ui<TMsg> scratch = _indexUi ??= new Ui<TMsg> { Offscreen = true };
        scratch.Theme = _ui.Theme;
        scratch.TextScale = _ui.TextScale;
        scratch.ReducedTransparency = _ui.ReducedTransparency;
        scratch.Reset(_ui.Size.Width, _ui.Size.Height);
        scratch.Now = _ui.Now;
        view.Render(scratch);
        scratch.Finish();
        into.Remove(group);
        scratch.Gather(into, group);
    }

    private Ui<TMsg>? _indexUi;
    private FoundElements<TMsg>? _found;

    /// <summary>Scrolls row <paramref name="row"/> of the <c>Virtualize</c> list with the id <paramref name="listId"/>
    /// into view, after this update's render; the row needn't be realised (a key moving the selection past the
    /// rows on screen). It comes to the nearer edge, or with <c>centred</c> to the middle, so what's round
    /// it shows (a row picked from elsewhere); a row already in view stays where it is. A multiline text field's
    /// rows are the lines of its text, as its gutter numbers them from 1: an editor's Go to line is row number -
    /// 1.</summary>
    public void ScrollToRow(ElementId listId, int row) => ScrollToRow(listId, row, centred: false);

    /// <inheritdoc cref="ScrollToRow(ElementId, int)"/>
    public void ScrollToRow(ElementId listId, int row, bool centred)
    {
        _requests.Add((centred ? (byte)5 : (byte)2, listId, row));
        Invalidate();
    }

    /// <summary>
    /// How far the scroller with the id <paramref name="id"/> is scrolled from its start, in logical px, as last
    /// presented: a <c>Scroll()</c> box, a <c>Virtualize</c> list, or a table by its own id. Keep it with a place in
    /// a history and give it to <see cref="ScrollTo"/> to go back to the rows as they were. Zero if no scroller has
    /// the id.
    /// </summary>
    public System.Numerics.Vector2 ScrollOffsetOf(ElementId id) =>
        Tree.TryGetScrollOffset(id, out System.Numerics.Vector2 offset) ? offset : default;

    /// <summary>
    /// How far the scroller with the id <paramref name="id"/> can go from its start, in logical px, as last laid out:
    /// its content less what it shows. It's at its end where <see cref="ScrollOffsetOf"/> reaches this. Zero if no
    /// scroller has the id.
    /// </summary>
    public System.Numerics.Vector2 ScrollRangeOf(ElementId id) =>
        Tree.TryGetScrollRange(id, out System.Numerics.Vector2 range) ? range : default;

    /// <summary>
    /// Puts the scroller with the id <paramref name="id"/> at <paramref name="y"/> (and <paramref name="x"/>) from its
    /// start, as <see cref="ScrollOffsetOf"/> read it, after this update's render, at once and as far as it goes. A
    /// table opened on other rows in this update is scrolled once it has them. It comes after a
    /// <see cref="Focus(ElementId)"/> in the same update, so a field focused and scrolled back to where it was left
    /// stays there, its caret not scrolled to.
    /// </summary>
    public void ScrollTo(ElementId id, float y, float x = float.NaN)
    {
        _scrolls.Add((id, x, y));
        // Asked for in a render, it's done at that render's end. Another, asked for here, came at once and scrolled on
        // again: a page scrolling as it rendered each frame never waited for the screen.
        if (!_describing)
        {
            Invalidate();
        }
    }

    private readonly List<(ElementId Id, float X, float Y)> _scrolls = [];

    // A focus whose element isn't there yet because a ScrollToRow beside it has only started scrolling its row in:
    // tried again after each render until the scroll realises the row, for up to a second. End in a long list,
    // then focus the last row.
    private readonly List<(byte Kind, ElementId Id, int Row)> _retries = [];
    private double _retryUntil;

    private void RunRequests(UiContext ui)
    {
        for (int i = _retries.Count - 1; i >= 0; i--)
        {
            (byte kind, ElementId id, int row) = _retries[i];
            bool found = Tree.FocusById(id, ui.Now);
            if (!found && ui.Now > _retryUntil)
            {
                NoteMissed(kind, id, row);
            }

            if (found || ui.Now > _retryUntil)
            {
                _retries.RemoveAt(i);
            }
        }

        if (_requests.Count > 0)
        {
            _retries.Clear();
        }

        bool revealed = false;
        foreach ((byte kind, ElementId _, int _) in _requests)
        {
            revealed |= kind is 2 or 5;
        }

        foreach ((byte kind, ElementId id, int row) in _requests)
        {
            bool done = kind switch
            {
                0 => Tree.FocusById(id, ui.Now),
                1 => Tree.RevealById(id, ui.Now),
                3 => Tree.SelectAllById(id),
                5 => Tree.RevealRow(id, row, ui.Now, centred: true),
                FocusRowRequest => Tree.FocusRow(id, row, ui.Now),
                ClearFocusRequest => Tree.ClearFocus(),
                _ => Tree.RevealRow(id, row, ui.Now),
            };
            if (!done && revealed && kind is 0)
            {
                _retries.Add((kind, id, row));
                _retryUntil = ui.Now + 1;
            }
            else if (!done)
            {
                NoteMissed(kind, id, row);
            }
            else if (kind is 0 or 1)
            {
                NoteShared(kind, id);
            }
        }

        _requests.Clear();
        TakePictures(ui);
        _found?.Run(Tree, _ui, ui.Now, RequestMissed);
        // After the focus: focusing a field shows its caret, scrolling to it, and a ScrollTo in the same command (back
        // to where a document was left) is what was asked.
        foreach ((ElementId id, float x, float y) in _scrolls)
        {
            if (!Tree.ScrollById(id, x, y, ui.Now))
            {
                RequestMissed($"ScrollTo({id}): no Scroll() box, Virtualize list or table has that id");
            }
        }

        _scrolls.Clear();

        if (_retries.Count > 0)
        {
            Invalidate();
        }
    }

    // An id is unique only among an element's siblings: a Focus(1) or ScrollIntoView("name") that more than one
    // element answers to took the first, which may not be the one meant (a card 1 and a picker's segment 1).
    private void NoteShared(byte kind, ElementId id)
    {
        string lines = Tree.SharedIdLines(id);
        if (lines.Length == 0)
        {
            return;
        }

        string call = kind == 0 ? $"Focus({id})" : $"ScrollIntoView({id})";
        RequestMissed($"{call}: more than one element has that id ({lines}), and it took the first that can; "
            + "give the one meant an id no other has (a string, \"card-1\")");
    }

    private void NoteMissed(byte kind, ElementId id, int row)
    {
        const string VirtualHint = "; a row of a Virtualize list that isn't realised has no element yet: "
            + "ScrollToRow(listId, row) brings it in";
        switch (kind)
        {
            case 0:
                RequestMissed($"Focus({id}): no focusable element has that id{VirtualHint}");
                break;
            case 1:
                RequestMissed($"ScrollIntoView({id}): no element has that id{VirtualHint}");
                break;
            case 3:
                RequestMissed(
                    $"SelectAllText({id}): no text field, rich-text editor or Selectable() text has that id");
                break;
            case FocusRowRequest:
                RequestMissed($"Focus({id}, {row}): no table or tree has that id, or it has no row {row}");
                break;
            default:
                RequestMissed($"ScrollToRow({id}, {row}): no Virtualize list has that id, or it has no row {row}");
                break;
        }
    }

    // Pictures a command asked for, taken once the render it leads to is laid out.
    private readonly List<(ElementId Id, TaskCompletionSource<ElementPicture?> Answer)> _pictures = [];

    /// <summary>
    /// A picture of the element with the id <paramref name="id"/> (the first one) and what's in it, as the window
    /// shows it once this command's render is drawn and has stopped moving (or after a second): a chart to put on the
    /// clipboard or in a file. An <c>async</c> command awaits it,
    /// <c>if (await PictureOf("chart") is { } picture) { SetClipboard(picture); }</c>, or
    /// <c>picture.SavePng(path)</c>. It's at the window's own scale and has what is on screen: the page behind an
    /// element with no fill, whatever is over it, and only the part that isn't scrolled away. A web view's page isn't
    /// in it. Null when none of it is on screen or no element has the id; a minimised window answers once it's back.
    /// Not in a browser tab, where it throws <see cref="NotSupportedException"/>.
    /// </summary>
    public async Task<ImageSource?> PictureOf(ElementId id)
    {
        if (!Context.TakesPictures)
        {
            throw new NotSupportedException("This host can't take a picture of an element.");
        }

        var answer = new TaskCompletionSource<ElementPicture?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pictures.Add((id, answer));
        Invalidate();
        if (await answer.Task is not { } taken)
        {
            return null;
        }

        return ImageSource.FromPixels(taken.Pixels.Width, taken.Pixels.Height, taken.Pixels.Pixels, taken.Scale);
    }

    private void TakePictures(UiContext ui)
    {
        foreach ((ElementId id, TaskCompletionSource<ElementPicture?> answer) in _pictures)
        {
            int visual = Tree.VisualOf(id);
            if (visual < 0)
            {
                RequestMissed($"PictureOf({id}): no element has that id");
                answer.SetResult(null);
                continue;
            }

            ui.TakePicture(visual, answer);
        }

        _pictures.Clear();
    }

    /// <summary>
    /// An element's rectangle in the window as last presented, found by its id (the first with that id). For
    /// placing a popup or a drop line from <see cref="Update"/>. Empty if no element has the id.
    /// </summary>
    public RectF BoundsOf(ElementId id) => Tree.TryGetBounds(id, out RectF bounds) ? bounds : default;

    /// <summary>
    /// An element's rectangle from the layout that just ran, found by its id: what an <c>OnResize</c> command fits
    /// its content to, where <see cref="BoundsOf"/> still gives the frame on screen from before the resize. Empty if
    /// no element has the id.
    /// </summary>
    public RectF LaidOutBoundsOf(ElementId id) => Tree.TryGetLaidOutBounds(id, out RectF bounds) ? bounds : default;

    /// <summary>
    /// How far down its text the line holding character <paramref name="offset"/> starts, in logical px, in the text
    /// field with the id <paramref name="field"/>: on a wrapped text, the line it wrapped onto. Give it to
    /// <see cref="ScrollTo"/> to put that line at the top of the field, as an outline that jumps to a heading does.
    /// Null if no text field has the id, or its text changed since it was laid out.
    /// </summary>
    public float? LineTopOf(ElementId field, int offset) => Tree.LineTopOf(field, offset);

    /// <summary>Whether text is selected on the page (labels, paragraphs, <c>Selectable()</c> text): a Copy
    /// command's to grey when there's none.</summary>
    public bool HasTextSelection => Tree.HasTextSelection;

    /// <summary>
    /// The selected text, labels and paragraphs on lines of their own, into <paramref name="buffer"/>, grown if it's
    /// too small; returns its length. <c>SetClipboard(buffer.AsSpan(0, length))</c> copies it.
    /// </summary>
    public int SelectedText(ref char[] buffer) => Tree.GetSelectedText(ref buffer);

    /// <summary>
    /// Whether the pointer is over the element with the id <paramref name="id"/> or anything inside it: a panel that
    /// would close on a timer stays open while someone reaches into it. Read it in a command; it says nothing new
    /// in <see cref="Render"/>, which a pointer moving doesn't run.
    /// </summary>
    public bool PointerIsIn(ElementId id) => Tree.PointerIsIn(id);

    /// <summary>
    /// Whether the focus is on the element with the id <paramref name="id"/> or anything inside it, as CSS's
    /// <c>:focus-within</c>.
    /// </summary>
    public bool FocusIsIn(ElementId id) => Tree.FocusIsIn(id);

    bool ISemanticActions.SetText(int visualId, string text)
    {
        if (ActsOn(visualId) is { } && Tree.DocumentOf(visualId) is { } document)
        {
            return ((ISemanticActions)this).ReplaceText(visualId, 0, document.Length, text);
        }

        if (ActsOn(visualId) is not { } ui || Tree.EditorOf(visualId) is not { } editor)
        {
            return false;
        }

        int version = editor.TextVersion;
        editor.SelectAll();
        editor.Insert(text);
        if (editor.TextVersion != version)
        {
            Tree.EditorTextSet(visualId);
        }

        _invalid = true;
        AfterAction(ui);
        return true;
    }

    bool ISemanticActions.ReplaceText(int visualId, int start, int end, string text)
    {
        if (ActsOn(visualId) is not { } ui)
        {
            return false;
        }

        if (Tree.DocumentOf(visualId) is { } document)
        {
            int version = document.Version;
            document.Select(Math.Clamp(start, 0, document.Length), Math.Clamp(end, 0, document.Length));
            if (text.Length > 0)
            {
                document.Insert(text);
            }
            else if (document.HasSelection)
            {
                document.DeleteBackward();
            }

            Tree.DocumentEdited(visualId, document.Version != version);
            _invalid = true;
            AfterAction(ui);
            return true;
        }

        if (Tree.EditorOf(visualId) is not { } editor)
        {
            return false;
        }

        int textVersion = editor.TextVersion;
        editor.Select(Math.Clamp(start, 0, editor.Length), Math.Clamp(end, 0, editor.Length));
        if (text.Length > 0)
        {
            editor.Insert(text);
        }
        else if (editor.HasSelection)
        {
            editor.DeleteBackward();
        }

        if (editor.TextVersion != textVersion)
        {
            Tree.EditorTextSet(visualId);
        }

        _invalid = true;
        AfterAction(ui);
        return true;
    }

    bool ISemanticActions.Select(int visualId, int anchor, int caret)
    {
        if (ActsOn(visualId) is { } documentUi && Tree.DocumentOf(visualId) is { } document)
        {
            int version = document.Version;
            document.Select(Math.Clamp(anchor, 0, document.Length), Math.Clamp(caret, 0, document.Length));
            Tree.DocumentEdited(visualId, document.Version != version);
            AfterAction(documentUi);
            return true;
        }

        if (ActsOn(visualId) is not { } ui || Tree.EditorOf(visualId) is not { } editor)
        {
            return false;
        }

        editor.Select(anchor, caret);
        if (Tree.FocusedEditor == editor)
        {
            Tree.SyncFocusedEditor(ui.Now);
        }

        AfterAction(ui);
        return true;
    }

    private void AfterAction(UiContext ui)
    {
        TakeTreeMessages(ui);
        if (_invalid)
        {
            Rebuild(ui, animate: true);
        }

        SyncTextInput(ui);
    }

    // The inspector ----------------------------------------------------------------------------------

    private Inspector? _inspector;

    /// <summary>
    /// The window's context once it has started, null before: for the app's windows that work with it.
    /// </summary>
    internal UiContext? StartedContext => _context;

    /// <summary>
    /// The window's context, for what has no bare call of its own here (its size, its clock, the compositor's
    /// visuals); throws before the window has started.
    /// </summary>
    public UiContext Context =>
        _context ?? throw new InvalidOperationException("The window's context is there once the app has started.");

    /// <summary>Whether this runs under <c>--headless</c> or in a test, with no desktop to open a file manager on.
    /// </summary>
    protected bool IsHeadless => Context.IsHeadless;

    /// <inheritdoc cref="UiContext.SetClipboardText"/>
    protected bool SetClipboard(ReadOnlySpan<char> text) => Context.SetClipboardText(text);

    /// <summary>Puts <paramref name="text"/> on the clipboard with <paramref name="html"/> beside it, for an app
    /// that pastes formatting. False when the system didn't take the text.</summary>
    protected bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        Context.TextInput?.SetClipboard(text, html) ?? false;

    /// <inheritdoc cref="UiContext.SetClipboardImage"/>
    protected bool SetClipboard(ImageSource picture) => Context.SetClipboardImage(picture);

    /// <summary>The text on the clipboard, empty when there is none.</summary>
    protected string ClipboardText() => Context.ClipboardText();

    /// <inheritdoc cref="UiContext.ClipboardFiles"/>
    protected IReadOnlyList<string> ClipboardFiles() => Context.ClipboardFiles();

    /// <inheritdoc cref="UiContext.ClipboardImage"/>
    protected byte[]? ClipboardImage() => Context.ClipboardImage();

    /// <inheritdoc cref="UiContext.OpenWindow"/>
    protected AppWindow OpenWindow(AppBase app, WindowOptions? options = null) => Context.OpenWindow(app, options);

    /// <inheritdoc cref="UiContext.CloseWindow"/>
    protected void CloseWindow() => Context.CloseWindow();

    /// <summary>
    /// Hands the pointer, held down on the app's title bar, to the system to move the window. The system keeps it
    /// until the button is released, and the release doesn't reach the app. False where the platform can't.
    /// </summary>
    protected bool BeginWindowMove() => Context.BeginWindowMove();

    /// <summary>
    /// Hands the pointer, held down on an edge the app draws, to the system to resize the window from
    /// <paramref name="edge"/>. False where the platform can't (<see cref="WindowCapabilities.Resize"/>).
    /// </summary>
    protected bool BeginWindowResize(FrameEdge edge) => Context.BeginWindowResize(edge);

    /// <summary>Opens the system's window menu at the pointer. False where the platform has none.</summary>
    protected bool ShowWindowMenu() => ShowWindowMenuAtPointer();

    internal bool ShowWindowMenuAtPointer() => Context.ShowWindowMenu(_pointerX, _pointerY);

    /// <summary>Opens the system's window menu (move, size, minimize, close) at (x, y) in logical px.</summary>
    protected bool ShowWindowMenu(float x, float y) => Context.ShowWindowMenu(x, y);

    /// <inheritdoc cref="UiContext.OpenUrl"/>
    protected bool OpenUrl(string url) => Context.OpenUrl(url);

    /// <inheritdoc cref="UiContext.Quit"/>
    protected void Quit() => Context.Quit();

    /// <inheritdoc cref="ShowFileDialog(UiContext, FileDialog, TMsg)"/>
    public void ShowFileDialog(FileDialog dialog, TMsg onAnswer) => ShowFileDialog(Context, dialog, onAnswer);

    /// <inheritdoc cref="ShowFileDialog(UiContext, FileDialog)"/>
    public Task<FileDialogResult> ShowFileDialog(FileDialog dialog) => ShowFileDialog(Context, dialog);

    /// <inheritdoc cref="DragOut(UiContext, DragOutData, TMsg)"/>
    public bool DragOut(DragOutData data, TMsg ended) => DragOut(Context, data, ended);

    private bool _pickSwallowUp; // the click that ended a pick: its release goes nowhere either

    /// <summary>
    /// Ctrl+Shift+I opens an <c>Inspector</c> on this window, and closes it. On by default, in a build that has the
    /// developer tools (<see cref="DevTools.IsEnabled"/>): an app published as usual doesn't.
    /// </summary>
    public bool InspectorShortcut { get; set; } = true;

    /// <summary>
    /// Whether a right click outside an open menu bar's or menu button's menu, having closed it, goes on to what's
    /// under it, opening that element's context menu in the same click. On by default on Windows, where menus do
    /// so; elsewhere the click only closes the menu. A press outside a context menu always goes on, and one outside
    /// a select's list or another popup only closes it.
    /// </summary>
    public bool RightClickGoesOnPastMenus { get; set; } = OperatingSystem.IsWindows();

    /// <summary>
    /// Whether a middle press over something that scrolls scrolls it with the pointer, as Windows apps do: a mark
    /// shows where it was pressed, and the farther the pointer goes from it the faster it scrolls that way, until a
    /// click, a key or the wheel, or, held while moved, until it's let go. On by default on Windows; a middle click an
    /// element takes (<c>OnMiddleClick</c>) or a paste into a field comes first.
    /// </summary>
    public bool MiddleClickScrolls { get; set; } = OperatingSystem.IsWindows();

    /// <summary>The inspector open on this window, or null.</summary>
    internal Inspector? Inspector => _inspector;

    IElementInspector IInspected.Elements => Tree;

    SemanticNode? IInspected.SemanticsOf(int id)
    {
        foreach (SemanticNode node in Tree.GetSemantics())
        {
            if (node.VisualId == id + 1)
            {
                return node;
            }
        }

        return null;
    }
    ReadOnlySpan<float> IInspected.Breakpoints => _ui.Breakpoints;
    (int Count, long Answers) IInspected.ContainerAnswers => (_ui.ContainerQueries, _ui.ContainerAnswers);
    long IInspected.AppRenderAllocatedBytes => RenderStats.AppRenderAllocatedBytes;

    /// <summary>Opens the inspector on this window in a window of its own (or raises the one open).</summary>
    internal Inspector OpenInspector()
    {
        if (!DevTools.IsEnabled)
        {
            throw new InvalidOperationException(DevTools.NotInThisBuild);
        }

        UiContext ui = _context ?? throw new InvalidOperationException("The app has not started.");
        if (_inspector != null)
        {
            ui.WakeWindows();
            return _inspector;
        }

        _inspector = new Inspector(this) { Theme = _theme };
        var options = new WindowOptions
        {
            Title = "Inspector",
            Width = 900,
            Height = 640,
            MinWidth = 480,
            MinHeight = 240,
        };
        ui.OpenWindow(_inspector, options);
        return _inspector;
    }

    /// <summary>Closes the inspector, if one is open.</summary>
    public void CloseInspector()
    {
        if (_inspector == null)
        {
            return;
        }

        Inspector inspector = _inspector;
        InspectorClosed(inspector);
        inspector.CloseIfStarted();
    }

    void IInspected.InspectorClosed(Inspector inspector) => InspectorClosed(inspector);

    private void InspectorClosed(Inspector inspector)
    {
        if (!ReferenceEquals(inspector, _inspector))
        {
            return;
        }

        _inspector = null;
        _pickSwallowUp = false;
        _tree?.Highlight(-1);
    }

    // While the inspector picks, the pointer over this window outlines what's under it and a click keeps it; none of it
    // reaches the app. Escape stops.
    private bool InspectorPick(UiContext ui, in PlatformEvent platformEvent)
    {
        Inspector inspector = _inspector!;
        if (_pickSwallowUp && platformEvent.Kind == PlatformEventKind.PointerUp)
        {
            _pickSwallowUp = false;
            return true;
        }

        if (!inspector.Picking)
        {
            return false;
        }

        switch (platformEvent.Kind)
        {
            case PlatformEventKind.PointerMove:
                {
                    int id = Tree.ElementOfVisual(ui.HitTest(platformEvent.X, platformEvent.Y));
                    if (id >= 0)
                    {
                        Tree.Highlight(id);
                        inspector.PickHover(id);
                        ui.WakeWindows();
                    }

                    return true;
                }
            case PlatformEventKind.PointerDown:
                inspector.PickDone(Tree.ElementOfVisual(ui.HitTest(platformEvent.X, platformEvent.Y)));
                _pickSwallowUp = true;
                ui.WakeWindows();
                return true;
            case PlatformEventKind.PointerUp:
                return true;
            case PlatformEventKind.KeyDown when platformEvent.Key == Keys.Escape:
                inspector.StopPicking();
                ui.WakeWindows();
                return true;
        }

        return false;
    }

    private const int MaxRebuildsAsked = 4;
    private int _rebuildsAsked;

    // Described again at once for what the last description led to (a message it sent, a request of the tree's), a
    // few times over at most: a chain that kept coming (a table asking for a row more each time) would run the stack
    // out, so past that the rest waits for a frame.
    private void RebuildAgain(UiContext ui, bool animate)
    {
        if (_rebuildsAsked >= MaxRebuildsAsked)
        {
            _invalid = true;
            return;
        }

        _rebuildsAsked++;
        try
        {
            Rebuild(ui, animate);
        }
        finally
        {
            _rebuildsAsked--;
        }
    }

    private void Rebuild(UiContext ui, bool animate)
    {
        long start = Stopwatch.GetTimestamp();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        RenderStats.RenderCount++;
        _invalid = false;
        ui.MarkRendered();
        TakeWindowState(ui);
        long elementsBefore = Tree.ElementsMadeOrRemoved;
        (int windowReads, int elementReads, int layoutReads) = (ui.SizeReads, Tree.SizeReads, Tree.LayoutReads);
        DescribeAndUpdate(ui, animate);
        _readSizes = ui.SizeReads != windowReads || Tree.SizeReads != elementReads;
        _readLayout = Tree.LayoutReads != layoutReads;
        if (_ui.CustomFrame && OperatingSystem.IsWindows())
        {
            ShowMaximizeButton(ui);
        }

        ui.ShowTitle(_ui.WindowTitleText);
        RunRequests(ui);
        for (int pass = 0; pass < 2 && Tree.VirtualWindowsStale; pass++)
        {
            // A row revealed out of the part of a long document laid out: the rows round it are described now.
            _ui.Reset(ui.Size.Width, ui.Size.Height);
            _ui.Now = ui.Now;
            TimedRender();
            Tree.Update(_ui, ui.Now, animate);
        }

        AfterUpdate(ui);
        if (RebuildOwed(ui, animate))
        {
            return;
        }

        Tree.NativeViews?.Place(ui); // the web views where their elements are now
        Tree.Trays?.Tell(Tree, ui);

        // The render may have changed the cursor under the pointer (a knob pressed shows Grabbing): the pointer
        // event's own sync ran before it, so another move would be needed to show it. An element it put under the
        // pointer in another's place is hit tested only once it's shown: the presentation event after the next
        // present takes hover and the cursor again. Only when it made or removed elements, as a render that changes
        // nothing does no more each time it's woken, and not in a drag, which tracks its target on each present
        // itself and renders as it does: woken after each, either would never stop.
        if (_pointerInside)
        {
            SyncCursor(ui, _pointerX, _pointerY);
            if (!Tree.DragActive && Tree.ElementsMadeOrRemoved != elementsBefore)
            {
                ui.WakeAfterNextPresent();
            }
        }

        RenderStats.LastUpdateMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        RenderStats.LastUpdateAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        RenderStats.RenderAllocatedBytes += RenderStats.LastUpdateAllocatedBytes;
    }

    // What the page is described against: the theme, the text size and the window's frame and state.
    private void TakeWindowState(UiContext ui)
    {
        Theme theme = _theme.Resolve(ui.SystemTheme);
        if (!ReferenceEquals(theme, _ui.Theme) || _ui.ReducedTransparency != ui.ReducedTransparency)
        {
            _ui.Theme = theme;
            _ui.ReducedTransparency = ui.ReducedTransparency; // the tree fades the colours (MotionMode.Off: one frame)
        }

        TakeFonts(ui, theme.Fonts);
        _ui.TextScale = ui.TextScale;
        _ui.Shaper = ui.Shaper;

        _ui.CustomFrame = ui.Frame != WindowFrame.System;
        _ui.WindowMaximized = ui.IsMaximized;
        _ui.WindowActive = ui.IsActive;
        _ui.CanDragOut = ui.CanDragOut;
        _ui.WindowCapabilities = ui.WindowCapabilities;
        _ui.FrameStyle = ui.FrameStyle;
        _ui.AppIcon = ui.AppIcon;
    }

    private UiFontFiles? _themeFonts, _appFonts;
    private bool _fontsTaken;

    // The theme's fonts, or without them the app's, before the page is described: what measures text with the
    // context's shaper as it renders then measures it as it's drawn. The window's text is laid out again in them.
    private void TakeFonts(UiContext ui, UiFontFiles? fonts)
    {
        UiFontFiles? appFonts = AppFonts.Chosen;
        if (ui.Shaper is { } before && !(Equals(fonts, _themeFonts) && Equals(appFonts, _appFonts)))
        {
            ui.Shaper = Tree.Shaper = before.WithFonts(fonts, appFonts);
            // A window's first fonts find no text laid out, and other windows' text needn't be again for them.
            if (_fontsTaken && ui.Shaper != before)
            {
                TextLayout.FontsChanged();
            }
        }

        (_themeFonts, _appFonts) = (fonts, appFonts);
        _fontsTaken = true;
    }

    // Whether what TakeWindowState takes is as it was.
    private bool HasWindowState(UiContext ui) =>
        ReferenceEquals(_theme.Resolve(ui.SystemTheme), _ui.Theme)
        && _ui.ReducedTransparency == ui.ReducedTransparency
        && _ui.TextScale == ui.TextScale
        && _ui.CustomFrame == (ui.Frame != WindowFrame.System)
        && _ui.WindowMaximized == ui.IsMaximized
        && _ui.WindowActive == ui.IsActive
        && _ui.CanDragOut == ui.CanDragOut
        && _ui.WindowCapabilities == ui.WindowCapabilities
        && ReferenceEquals(_ui.FrameStyle, ui.FrameStyle)
        && ReferenceEquals(_ui.AppIcon, ui.AppIcon);

    // The page described and the tree updated from it. A pass can leave a virtualised list needing other rows (first
    // layout, a resize), or a container asked Below laid out across the width it answered for: describe again. Twice
    // is enough: the second pass is laid out at the sizes the first one settled. One more drops a tooltip whose
    // element this render removed.
    private void DescribeAndUpdate(UiContext ui, bool animate)
    {
        int windowPasses = 0;
        for (int pass = 0; pass < 3; pass++)
        {
            _ui.Reset(ui.Size.Width, ui.Size.Height);
            _ui.Now = ui.Now;
            long renderBefore = GC.GetAllocatedBytesForCurrentThread();
            TimedRender();
            RenderStats.AppRenderAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - renderBefore;
            if (RenderStats.TooltipShownFor > 0)
            {
                _ui.TooltipBubble(_tooltipText, _tooltipImage, Tree.TooltipImageSize, RenderStats.TooltipShownFor,
                    _tooltipAt, Tree.TooltipShortcut);
            }

            if (Tree.MiddleScroll.Active)
            {
                _ui.MiddleScrollMark(Tree.MiddleScroll.Origin, Tree.MiddleScroll.Axes);
            }

            // A dialog opening as the app starts focuses as one opened by a key: with a remote, its code first.
            Tree.ArrowsMoveFocus = ui.WindowControls?.Remote ?? false;
            Tree.Update(_ui, ui.Now, animate);
            if (TooltipChanged())
            {
                continue;
            }

            // A container asked Below was laid out across a width it answered for: its own layout is described now.
            bool widthsStale = Tree.WidthQueriesStale;
            if (!Tree.VirtualWindowsStale && !widthsStale)
            {
                break;
            }

            if (widthsStale)
            {
                RenderStats.WidthRequeries++;
            }
            else
            {
                RenderStats.WindowShifts++;
            }

            if (++windowPasses == 2)
            {
                break;
            }
        }
    }

    // Whether the tooltip shown was described as it no longer is: its element gone, or what it says or shows changed.
    private bool TooltipChanged()
    {
        if (RenderStats.TooltipShownFor <= 0)
        {
            return false;
        }

        if (Tree.TooltipOwnerVisualId != RenderStats.TooltipShownFor)
        {
            RenderStats.TooltipShownFor = -1;
            _tooltipText = null;
            _tooltipImage = null;
            return true;
        }

        if (Tree.TooltipText == _tooltipText && Tree.TooltipImage == _tooltipImage)
        {
            return false;
        }

        _tooltipText = Tree.TooltipText;
        _tooltipImage = Tree.TooltipImage;
        if (_tooltipText == null && _tooltipImage == null)
        {
            RenderStats.TooltipShownFor = -1;
        }

        return true;
    }

    // Windows 11's snap layouts show over the window's maximise button, which only the app knows the place of.
    private void ShowMaximizeButton(UiContext ui)
    {
        RectF button = Tree.TryGetWindowPartRect(WindowPart.Maximize, out RectF rect) ? rect : default;
        if (button != _maximizeButton || ui.Scale != _maximizeScale)
        {
            _maximizeButton = button;
            _maximizeScale = ui.Scale;
            ui.WindowControls?.SetMaximizeButton(button);
        }
    }

    // What follows an update: the timers it asked for, the next frame, the inspector, a scrollbar drag's offset and a
    // held drag given up.
    private void AfterUpdate(UiContext ui)
    {
        TakeTimers();
        // A render that asked for the next frame is made again once this one's frame is under way, not as soon as it
        // is done: made at once, they came as fast as the app's thread could make them, frames no one saw, a whole
        // core used.
        _nextFrameTick = _ui.NextFrameWanted ? ui.PaceTick : -1;
        if (_ui.NextFrameWanted)
        {
            ui.WakeWhenInFrame();
        }

        if (DevTools.IsEnabled && _inspector != null)
        {
            Tree.RefreshHighlight();
            _inspector.TargetChanged(ui.Now);
            ui.WakeWindows();
        }

        // Rows were just described for the drag's recorded offset: the offset must go in the same batch,
        // or a frame could show these rows at the old offset.
        if (Tree.ScrollbarDragPending)
        {
            _pacedFrame = ui.PaceTick;
            Tree.FlushScrollbarDrag(ui.Now);
            _pacedInputStamp = 0; // sent within this rebuild's own input, if any
        }

        // The held OnDrag element went: its cancelled release is owed, and a move not yet delivered would come after.
        if (Tree.TakeHeldGivenUp())
        {
            _slidePending = false;
        }
    }

    // Whether the page was described again, as the update left a message or a render owed.
    private bool RebuildOwed(UiContext ui, bool animate)
    {
        // The render moved focus off a field (its popup closed): what that read back goes in now.
        if (Tree.TryTakeMessage(out TMsg owed))
        {
            Dispatch(ui, owed);
            TakeTreeMessages(ui);
            RebuildAgain(ui, animate);
            return true;
        }

        // The tree's own state changed with the update (a control asked to be described again), or the page, described
        // again for the rows a scroll came to, asked for a scroll once this render's were done.
        if (Tree.TakeRenderRequest() || _scrolls.Count > 0)
        {
            RebuildAgain(ui, animate);
            return true;
        }

        return false;
    }
}
