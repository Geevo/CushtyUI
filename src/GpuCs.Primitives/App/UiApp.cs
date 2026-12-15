using System.Diagnostics;
using System.Numerics;
using GpuCs.Imaging;
using GpuCs.Platform;

namespace GpuCs.UI;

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
    public ElementTree<TMsg> Tree => _tree ?? throw new InvalidOperationException("The app has not started.");

    /// <summary>The builder each render describes the page into (tests).</summary>
    internal Ui<TMsg> Builder => _ui;

    public override ISemanticTree? SemanticTree => _tree;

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

    /// <summary>The system text scale factor.</summary>
    protected float TextScale => _ui.TextScale;

    /// <summary>Whether the window uses a custom (chromeless) frame.</summary>
    protected bool CustomFrame => _ui.CustomFrame;

    /// <summary>Whether dragging files out to other applications is supported on this platform.</summary>
    protected bool CanDragOut => CommandScope.InCommand && _context != null ? _context.CanDragOut : _ui.CanDragOut;

    /// <summary>Where the last context menu was requested, in logical pixels.</summary>
    protected Vector2 ContextPoint => _ui.ContextPoint;

    /// <summary>Renders a child view into the current builder.</summary>
    protected void Show(UiView<TMsg> view) => view.Render(_ui);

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

    /// <inheritdoc cref="Ui{TMsg}.OnFileDrag(TMsg, TMsg)"/>
    protected void OnFileDrag(TMsg enter, TMsg leave) => _ui.OnFileDrag(enter, leave);

    /// <inheritdoc cref="Ui{TMsg}.Format(ref UiTextHandler{TMsg})"/>
    protected ReadOnlySpan<char> Format(
        [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("")] scoped ref UiTextHandler<TMsg> text) =>
        _ui.Format(ref text);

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

    protected virtual void OnKeyDown(UiContext ui, in PlatformEvent platformEvent)
    {
    }

    /// <summary>Requests a re-render after the current event batch.</summary>
    public void Invalidate() => _invalid = true;

    /// <summary>
    /// The window's theme: <see cref="GpuCs.UI.Theme.System"/> to follow the OS (the default),
    /// <see cref="GpuCs.UI.Theme.Dark"/>, <see cref="GpuCs.UI.Theme.Light"/>, or one of the app's own. Setting it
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
    /// Reduced motion: animated changes snap to their end instead of springing. Like <see cref="Theme"/>, set it
    /// here, before start or from <see cref="Update"/>; it is the window's <see cref="UiContext.ReducedMotion"/>.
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
    /// <c>Animate</c>. <see cref="ReducedMotion"/> snaps everything either way.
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
    /// The spelling checker for fields marked <c>Spellcheck</c>, such as a <see cref="GpuCs.Text.SpellChecker"/>
    /// loading with <c>LoadAsync</c>: fields are checked once it has loaded, and again when a word is learned or
    /// ignored. Null checks nothing.
    /// </summary>
    public GpuCs.Text.ISpellChecker? Spelling
    {
        get => _spelling;
        set
        {
            if (ReferenceEquals(_spelling, value))
            {
                return;
            }

            if (_spelling is GpuCs.Text.SpellChecker old)
            {
                old.Changed -= SpellingChanged;
            }

            _spelling = value;
            if (value is GpuCs.Text.SpellChecker checker)
            {
                checker.Changed += SpellingChanged;
            }

            if (_tree != null)
            {
                _tree.Spelling = value;
            }
        }
    }

    private GpuCs.Text.ISpellChecker? _spelling;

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
    // dragged hears its release as cancelled, a box or a held thumb lets go, and the release the platform sends as it
    // takes the pointer (SDL does on Wayland, as the pointer leaves the window) is not a click.
    private void HandOffPress(UiContext ui)
    {
        ui.DragOutBegun = false;
        ElementTree<TMsg> tree = Tree;
        _dragOutRelease = true;
        _leftDown = false;
        _titlePress = false;
        if (tree.DragActive && !tree.DragExternal)
        {
            EndDrag(ui);
        }

        tree.DragEnd();
        tree.FieldPointerUp();
        if (tree.TableBoxRelease(out bool boxed, out TMsg boxedMessage) && boxed)
        {
            Dispatch(ui, boxedMessage);
        }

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

    public sealed override void OnFileDialog(UiContext ui, FileDialogResult result)
    {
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

    internal override void ShuffleContinuations(int seed) => _sync?.Shuffle(seed);

    /// <summary>
    /// Counts <paramref name="task"/> as the app's work until it ends, as an <c>async void</c> command is counted
    /// while it runs: a headless <c>settle</c>, and so a script's next command, waits for it. For work a command
    /// starts and doesn't await, such as a refresh begun with <c>_ = RefreshAsync()</c>.
    /// </summary>
    public void Track(Task task)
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
    /// given to <see cref="Track"/>: <c>bool replace = await WaitingOnUser(_conflict.Task);</c>.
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
        SynchronizationContext? outer = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_sync);
        CommandScope.Saved scope = CommandScope.Enter(ui, this, inCommand: true);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            Update(ui, message);
        }
        finally
        {
            CommandScope.Leave(scope);
            SynchronizationContext.SetSynchronizationContext(outer);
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

    // Times one Render, keeping it if it's the slowest.
    private void TimedRender()
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        CommandScope.Saved scope = CommandScope.Enter(_context, this, inCommand: false);
        try
        {
            Render();
        }
        finally
        {
            CommandScope.Leave(scope);
        }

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

        SynchronizationContext? outer = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_sync);
        CommandScope.Saved scope = CommandScope.Enter(_context, this, inCommand: true);
        try
        {
            return _sync.RunQueued();
        }
        finally
        {
            CommandScope.Leave(scope);
            SynchronizationContext.SetSynchronizationContext(outer);
        }
    }

    // Hot reload patched the code: queue nothing but a wake, and running the queue renders again.
    void IReloadable.Reload()
    {
        Interlocked.Increment(ref _patches);
        _sync?.Post(static _ => { }, null);
    }

    int IReloadable.Patches => Volatile.Read(ref _patches);

    private int _patches;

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
                ui.Minimize();
                return;
            case WindowPart.Maximize:
                ui.ToggleMaximize();
                return;
            case WindowPart.Menu:
                // Below the icon, as the desktop opens it from its own.
                RectF icon = Tree.TryGetWindowPartRect(WindowPart.Menu, out RectF rect) ? rect : default;
                ui.ShowWindowMenu(icon.X, icon.Y + icon.Height);
                return;
            case WindowPart.Close:
                if (OnCloseRequested(ui))
                {
                    ui.CloseWindow();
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
        if (ui.Frame != WindowFrame.Custom || !tree.IsScrim(hit))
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
        if (ui.Frame != WindowFrame.Custom || tree.WindowPartAt(hit) != WindowPart.TitleBar)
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
            ui.ToggleMaximize();
            return true;
        }

        _titlePress = true;
        (_titleX, _titleY) = (platformEvent.X, platformEvent.Y);
        return true;
    }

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
        SynchronizationContext? outer = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_sync);
        CommandScope.Saved scope = CommandScope.Enter(ui, this, inCommand: true);
        try
        {
            Started(ui);
        }
        finally
        {
            CommandScope.Leave(scope);
            SynchronizationContext.SetSynchronizationContext(outer);
        }

        Rebuild(ui, animate: false);
    }

    public sealed override void OnResize(UiContext ui)
    {
        Tree.PixelScale = ui.Scale;
        Rebuild(ui, animate: false); // live resize snaps; springs would lag the window edge
    }

    public sealed override void OnEvent(UiContext ui, in PlatformEvent platformEvent)
    {
        ElementTree<TMsg> tree = Tree;
        const KeyModifiers AnyModifier = KeyModifiers.Ctrl | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta;
        if (DevTools.IsOn
            && platformEvent.Kind == PlatformEventKind.KeyDown
            && !platformEvent.Repeat
            && InspectorShortcut
            && platformEvent.Key == Keys.I
            && (platformEvent.Modifiers & AnyModifier) == (KeyModifiers.Ctrl | KeyModifiers.Shift))
        {
            if (_inspector != null)
            {
                CloseInspector();
            }
            else
            {
                OpenInspector();
            }

            return;
        }

        if (platformEvent.Kind is >= PlatformEventKind.TouchDown and <= PlatformEventKind.TouchCancel)
        {
            // A tap comes as a click and a pan as a scroll; a touch on a fling holds the list where it is.
            if (platformEvent.Kind == PlatformEventKind.TouchDown && _touch.Flinging)
            {
                tree.HoldScroll(ui.HitTest(platformEvent.X, platformEvent.Y), ui.Now);
            }

            if (platformEvent.Kind == PlatformEventKind.TouchDown)
            {
                _touchedHit = PointerHit(tree, ui, platformEvent.X, platformEvent.Y);
                _touchedIdentity = tree.Identity(_touchedHit);
            }

            int made = _touch.Touch(in platformEvent, ui.Now, _touchMade);
            bool stale = false;
            for (int i = 0; i < made; i++)
            {
                // A tap is pressed as it lifts: on what the finger went down on, and not at all if something else
                // came there since (a dialog opened while the finger was down, a row moved under it), its visual id
                // too when the one it went down on went and another took its id.
                PlatformEventKind kind = _touchMade[i].Kind;
                if (kind == PlatformEventKind.PointerDown)
                {
                    int hit = PointerHit(tree, ui, _touchMade[i].X, _touchMade[i].Y);
                    stale = hit != _touchedHit || tree.Identity(hit) != _touchedIdentity;
                }

                if (stale && kind is PlatformEventKind.PointerDown or PlatformEventKind.PointerUp)
                {
                    continue;
                }

                OnEvent(ui, in _touchMade[i]);
            }

            return;
        }

        if (ui.DragOutBegun)
        {
            HandOffPress(ui);
        }

        if (platformEvent.Kind == PlatformEventKind.PointerDown
            && platformEvent.Button == PointerButton.Left
            && !_countingClicks)
        {
            byte clicks = CountClicks(tree, ui, in platformEvent);
            if (clicks != platformEvent.Clicks)
            {
                PlatformEvent counted = platformEvent with { Clicks = clicks };
                _countingClicks = true;
                try
                {
                    OnEvent(ui, in counted);
                }
                finally
                {
                    _countingClicks = false;
                }

                return;
            }
        }

        if (DevTools.IsEnabled && _inspector != null && InspectorPick(ui, in platformEvent))
        {
            return;
        }

        if (platformEvent.Kind
            is PlatformEventKind.PointerDown
            or PlatformEventKind.PointerUp
            or PlatformEventKind.KeyDown
            or PlatformEventKind.Wheel)
        {
            _eventModifiers = platformEvent.Modifiers;
        }

        // The focus ring shows once a key has moved the focus and not after a press, as Windows' focus cues: what the
        // app or a dialog focuses after a navigation key rings, after a click or a shortcut doesn't. Tab is counted
        // where it moves the focus (Navigated), arrows not while they move a text field's caret.
        bool caretKey = platformEvent.Key is not (Keys.F6 or Keys.F10 or Keys.Application or Keys.Menu)
            && !Keys.IsModifier(platformEvent.Key);
        if (platformEvent.Kind == PlatformEventKind.KeyDown
            && Keys.IsNavigation(platformEvent.Key)
            && !(caretKey && tree.TextFocused))
        {
            tree.Navigated();
        }
        else if (platformEvent.Kind == PlatformEventKind.PointerDown) // a touch comes here as a press
        {
            tree.PointerLed = true;
        }

        if (platformEvent.Kind
            is PlatformEventKind.PointerMove
            or PlatformEventKind.PointerDown
            or PlatformEventKind.PointerUp
            or PlatformEventKind.Wheel)
        {
            _pointerX = platformEvent.X;
            _pointerY = platformEvent.Y;
            _pointerInside = true;
        }

        if (tree.MiddleScrolling && MiddleScrollEvent(ui, tree, in platformEvent))
        {
            return;
        }

        switch (platformEvent.Kind)
        {
            case PlatformEventKind.SystemThemeChanged:
                if (_theme.FollowsSystem)
                {
                    _invalid = true;
                }

                break;
            case PlatformEventKind.WindowStateChanged: // maximized, restored, activated: a title bar shows it
            case PlatformEventKind.SystemPreferencesChanged: // text sizes are the render's, times the OS's
            case PlatformEventKind.FontsChanged: // characters drawn as boxes may have a font now
                _invalid = true;
                break;
            case PlatformEventKind.PresentationChanged:
                // The frame a render that asked for the next one made is under way: the next is made now.
                if (_nextFrameTick >= 0 && ui.PaceTick != _nextFrameTick)
                {
                    _nextFrameTick = -1;
                    _invalid = true;
                }

                if (DevTools.IsEnabled && _inspector != null)
                {
                    tree.RefreshHighlight(); // the outlined element scrolled or moved
                }
                // A virtualised list scrolled past a page boundary: describe its new window of rows.
                tree.SyncScrollOffsets(ui.Snapshot);
                if (tree.VirtualWindowsStale)
                {
                    _invalid = true;
                    RenderStats.WindowShifts++;
                }

                // A table scrolled near its end asked for more rows.
                TakeTreeMessages(ui);
                // Content scrolled under a drag (autoscroll): its target is tracked again at the next flush.
                if (tree.DragActive)
                {
                    _dragPending = true;
                    break;
                }
                // Content scrolled or rendered under a still pointer: hover follows what is now under it.
                if (!_pointerInside)
                {
                    break;
                }

                int hovered = tree.HoveredVisualId;
                tree.PointerMove(ui.HitTest(_pointerX, _pointerY), ui.Now, still: true);
                RenderStats.HoverRefreshes++;
                if (tree.HoveredVisualId != hovered)
                {
                    RenderStats.HoverChangesFromScroll++;
                }

                // And the cursor, for content scrolled under it and an element a render put there (Rebuild).
                SyncCursor(ui, _pointerX, _pointerY);
                break;
            case PlatformEventKind.PointerMove:
                if (tree.DragExternal)
                {
                    EndDrag(ui); // pointer events again: the external drag left without a drop
                }

                if (_titlePress)
                {
                    if (MathF.Abs(platformEvent.X - _titleX) < TitleDragDistance
                        && MathF.Abs(platformEvent.Y - _titleY) < TitleDragDistance)
                    {
                        break;
                    }
                    // The system moves the window from here, and keeps the release: the press ends now.
                    _titlePress = false;
                    _leftDown = false;
                    ui.BeginWindowMove();
                    break;
                }

                // A press on a Draggable that moved far enough, or a drag going on.
                if (_leftDown && tree.DragMove(platformEvent.X, platformEvent.Y))
                {
                    HideTooltip(ui);
                    _dragPending = true;
                    if (_pacedInputStamp == 0)
                    {
                        _pacedInputStamp = platformEvent.Timestamp;
                    }

                    break;
                }

                // A held thumb owns the pointer; flushed in OnEventsHandled.
                if (tree.ScrollbarDragTo(platformEvent.X, platformEvent.Y))
                {
                    // Latency is measured from the oldest move not yet sent.
                    if (_pacedInputStamp == 0 && tree.ScrollbarDragPending)
                    {
                        _pacedInputStamp = platformEvent.Timestamp;
                    }

                    break;
                }

                if (tree.EditorPointerMove(platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now))
                {
                    // So does a selection drag, which scrolls what it is in when it goes past its edge.
                    if (tree.SelectionDragging && double.IsPositiveInfinity(_autoScrollAt))
                    {
                        _autoScrollAt = ui.Now;
                        _lastAutoScroll = ui.Now - (1.0 / 60);
                    }

                    break;
                }

                // A table's selection box, which scrolls its rows at their top or bottom edge.
                if (tree.TableBoxMove(platformEvent.X, platformEvent.Y, out bool boxed, out TMsg boxedMessage))
                {
                    if (boxed)
                    {
                        Dispatch(ui, boxedMessage);
                    }

                    if (tree.TableBoxAtEdge && double.IsPositiveInfinity(_autoScrollAt))
                    {
                        _autoScrollAt = ui.Now;
                        _lastAutoScroll = ui.Now - (1.0 / 60);
                    }

                    break;
                }

                // And an element with OnDrag, paced like the thumb.
                if (tree.ElementPointerMove(platformEvent.X, platformEvent.Y, out bool dragged, out TMsg dragMessage))
                {
                    if (dragged)
                    {
                        _slidePending = true;
                        _slideMessage = dragMessage;
                        if (_pacedInputStamp == 0)
                        {
                            _pacedInputStamp = platformEvent.Timestamp;
                        }
                    }

                    break;
                }

                // And a held slider, paced like the thumb.
                if (tree.SliderPointerMove(platformEvent.X, platformEvent.Y, out bool slid, out TMsg slideMessage))
                {
                    if (slid)
                    {
                        _slidePending = true;
                        _slideMessage = slideMessage;
                        if (_pacedInputStamp == 0)
                        {
                            _pacedInputStamp = platformEvent.Timestamp;
                        }
                    }

                    break;
                }

                int over = PointerHit(tree, ui, platformEvent.X, platformEvent.Y);
                tree.ScrollbarHover(over, platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now);
                tree.PointerMove(over, ui.Now);
                if (tree.WantsHover(over))
                {
                    _hoverPending = true;
                }

                break;
            case PlatformEventKind.PointerDown:
                {
                    HideTooltip(ui);
                    if (tree.DragActive)
                    {
                        EndDrag(ui); // a second button during a drag (or a stale external one) cancels it
                    }

                    if (platformEvent.Button == PointerButton.Left)
                    {
                        _leftDown = true;
                        _dragOutRelease = false; // a new press: no release is the system's now
                    }

                    int hit = PointerHit(tree, ui, platformEvent.X, platformEvent.Y);
                    // A press outside an open popup closes it; outside a context menu or in a submenu's parent it
                    // goes on to what it hit.
                    if (tree.CloseSelectOutside(hit))
                    {
                        break;
                    }

                    bool rightClickGoesOn = platformEvent.Button == PointerButton.Right && RightClickGoesOnPastMenus;
                    if (tree.TryDismissOutside(hit, out TMsg dismiss, out bool goesOn, rightClickGoesOn))
                    {
                        Dispatch(ui, dismiss);
                        if (!goesOn)
                        {
                            break;
                        }
                    }

                    if (tree.ModalBlocks(hit))
                    {
                        break; // on a dialog's scrim
                    }

                    if (TitleBarPress(tree, ui, in platformEvent, hit))
                    {
                        break;
                    }

                    if (platformEvent.Button == PointerButton.Right)
                    {
                        // The caret to the word pressed.
                        tree.EditorContextPress(hit, platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now);
                        if (tree.TryContextMenu(hit, out TMsg menu))
                        {
                            _ui.ContextPoint = new System.Numerics.Vector2(platformEvent.X, platformEvent.Y);
                            Dispatch(ui, menu);
                        }

                        break;
                    }

                    if (platformEvent.Button == PointerButton.Middle)
                    {
                        if (tree.TryMiddleClick(hit, out TMsg middle))
                        {
                            Dispatch(ui, middle);
                            break;
                        }

                        // Over a field: the caret there and the primary selection pasted (Linux).
                        EditResult pasted = tree.PastePrimary(
                            hit, platformEvent.X, platformEvent.Y, ui.TextInput, ui.Snapshot, ui.Now);
                        if (pasted == EditResult.TextChanged)
                        {
                            _invalid = true;
                            if (tree.TryFocusedChange(out TMsg pastedChange))
                            {
                                Dispatch(ui, pastedChange);
                            }
                        }
                        // Over what scrolls (Windows): it scrolls towards the pointer until a click.
                        else if (MiddleClickScrolls
                            && tree.MiddleScrollStart(hit, platformEvent.X, platformEvent.Y, ui.Snapshot))
                        {
                            _invalid = true; // the mark where it was pressed
                            _autoScrollAt = ui.Now;
                            _lastAutoScroll = ui.Now - (1.0 / 60);
                            SyncCursor(ui, platformEvent.X, platformEvent.Y);
                        }

                        break;
                    }

                    if (platformEvent.Button is PointerButton.Back or PointerButton.Forward)
                    {
                        // A side button is the key of the same name, so one shortcut takes both.
                        var key = new PlatformEvent
                        {
                            Kind = PlatformEventKind.KeyDown,
                            Key = platformEvent.Button == PointerButton.Back ? Keys.BrowserBack : Keys.BrowserForward,
                            Modifiers = platformEvent.Modifiers,
                        };
                        Shortcut(tree, ui, in key);
                        break;
                    }

                    if (platformEvent.Button != PointerButton.Left)
                    {
                        break;
                    }

                    if (tree.ScrollbarPointerDown(hit, platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now))
                    {
                        break;
                    }

                    tree.PointerMove(hit, ui.Now);
                    // A stepper, a reveal button.
                    if (tree.FieldPointerDown(hit, ui.Now, out bool stepped, out TMsg stepMessage))
                    {
                        if (stepped)
                        {
                            Dispatch(ui, stepMessage);
                        }

                        break;
                    }

                    if (tree.EditorPointerDown(
                        hit,
                        platformEvent.X,
                        platformEvent.Y,
                        platformEvent.Clicks,
                        platformEvent.Modifiers,
                        ui.Snapshot,
                        ui.Now))
                    {
                        break;
                    }

                    if (platformEvent.Clicks >= 2 && tree.ElementDoubleClick(hit, out TMsg doubleClick))
                    {
                        Dispatch(ui, doubleClick);
                    }

                    // A press on a table's row (not a control in it) or under its rows, which may draw a box.
                    if (tree.TableBoxPress(
                        hit,
                        platformEvent.X,
                        platformEvent.Y,
                        platformEvent.Modifiers,
                        platformEvent.Clicks,
                        ui.Now,
                        out bool boxDeliver,
                        out TMsg boxMessage))
                    {
                        if (boxDeliver)
                        {
                            Dispatch(ui, boxMessage);
                        }

                        break;
                    }

                    if (tree.ElementPointerDown(
                        hit,
                        platformEvent.X,
                        platformEvent.Y,
                        platformEvent.Clicks,
                        platformEvent.Modifiers,
                        ui.Now,
                        out bool pressDeliver,
                        out TMsg pressMessage))
                    {
                        if (pressDeliver)
                        {
                            Dispatch(ui, pressMessage);
                        }

                        if (tree.HeldHasClick)
                        {
                            tree.PointerDown(hit, ui.Now); // it can be clicked too
                        }

                        break;
                    }

                    if (platformEvent.Clicks >= 2
                        && tree.ColumnEdgeDoubleClick(hit, out bool reset, out TMsg resetMessage))
                    {
                        if (reset)
                        {
                            Dispatch(ui, resetMessage);
                        }

                        break;
                    }

                    if (tree.SliderPointerDown(
                        hit,
                        platformEvent.X,
                        platformEvent.Y,
                        ui.Now,
                        out bool changed,
                        out TMsg changedMessage))
                    {
                        if (changed)
                        {
                            Dispatch(ui, changedMessage);
                        }

                        break;
                    }

                    if (tree.ListPointerDown(
                        hit,
                        platformEvent.Modifiers,
                        platformEvent.Clicks,
                        ui.Now,
                        out TMsg listMessage))
                    {
                        tree.DragPress(hit, platformEvent.X, platformEvent.Y);
                        Dispatch(ui, listMessage);
                        break;
                    }

                    tree.PointerDown(hit, ui.Now);
                    tree.DragPress(hit, platformEvent.X, platformEvent.Y);
                    break;
                }
            case PlatformEventKind.PointerUp when platformEvent.Button == PointerButton.Left && _dragOutRelease:
                _dragOutRelease = false;
                break;
            case PlatformEventKind.PointerUp when platformEvent.Button == PointerButton.Left:
                _leftDown = false;
                if (_titlePress)
                {
                    _titlePress = false;
                    break;
                }

                if (tree.DragActive && !tree.DragExternal)
                {
                    tree.DragMove(platformEvent.X, platformEvent.Y);
                    Drop(ui);
                    tree.PointerMove(ui.HitTest(platformEvent.X, platformEvent.Y), ui.Now);
                    break;
                }

                tree.DragEnd(); // forgets a press on a Draggable that never moved
                tree.FieldPointerUp(); // a held stepper stops
                if (tree.TableBoxRelease(out bool boxReleased, out TMsg releaseMessage))
                {
                    if (boxReleased)
                    {
                        Dispatch(ui, releaseMessage);
                    }

                    tree.PointerMove(ui.HitTest(platformEvent.X, platformEvent.Y), ui.Now);
                    break;
                }

                if (tree.ScrollbarPointerUp(ui.Now))
                {
                    // Let go off the bar, the thumb goes back to rest; over it, it stays wide.
                    int under = ui.HitTest(platformEvent.X, platformEvent.Y);
                    tree.ScrollbarHover(under, platformEvent.X, platformEvent.Y, ui.Snapshot, ui.Now);
                    break;
                }

                if (tree.EditorPointerUp())
                {
                    break;
                }

                if (tree.DraggingElement)
                {
                    if (_slidePending) // the last move is delivered now, before the release
                    {
                        _slidePending = false;
                        Dispatch(ui, _slideMessage);
                    }

                    bool click = tree.PointerUp(
                        ui.HitTest(platformEvent.X, platformEvent.Y),
                        ui.Now,
                        out TMsg clickMessage);
                    if (tree.ElementPointerUp(
                        platformEvent.X,
                        platformEvent.Y,
                        cancelled: false,
                        out bool upDeliver,
                        out TMsg upMessage)
                        && upDeliver)
                    {
                        Dispatch(ui, upMessage);
                    }

                    if (click)
                    {
                        Dispatch(ui, clickMessage);
                    }

                    tree.PointerMove(ui.HitTest(platformEvent.X, platformEvent.Y), ui.Now);
                    break;
                }

                if (tree.SliderPointerUp())
                {
                    if (_slidePending) // the last position is delivered now, not a frame later
                    {
                        _slidePending = false;
                        Dispatch(ui, _slideMessage);
                    }

                    break;
                }

                if (tree.PointerUp(PointerHit(tree, ui, platformEvent.X, platformEvent.Y), ui.Now, out TMsg message))
                {
                    Dispatch(ui, message);
                }

                break;
            case PlatformEventKind.PointerLeave:
                _pointerInside = false;
                if (tree.DragActive)
                {
                    break; // the drag keeps its target until the button is released
                }

                tree.PointerLeave(ui.Now);
                tree.ScrollbarHoverLeave(ui.Now);
                if (tree.WantsHover(-1))
                {
                    _hoverPending = true;
                }

                break;
            case PlatformEventKind.Wheel:
                {
                    HideTooltip(ui);
                    if (!tree.CloseSelectOutside(ui.HitTest(platformEvent.X, platformEvent.Y))
                        && tree.TryDismissOutside(
                            ui.HitTest(platformEvent.X, platformEvent.Y), out TMsg dismiss, out _, wheel: true))
                    {
                        Dispatch(ui, dismiss); // a select's list or a picker closes itself; a menu is told to
                    }

                    if (tree.ModalBlocks(ui.HitTest(platformEvent.X, platformEvent.Y)))
                    {
                        break;
                    }

                    if (tree.ElementWheel(
                        ui.HitTest(platformEvent.X, platformEvent.Y),
                        platformEvent.X,
                        platformEvent.Y,
                        platformEvent.DeltaX,
                        platformEvent.DeltaY,
                        platformEvent.Modifiers,
                        ui.Now,
                        out bool wheeled,
                        out TMsg wheelMessage))
                    {
                        if (wheeled)
                        {
                            Dispatch(ui, wheelMessage);
                        }

                        break;
                    }

                    float dx = platformEvent.DeltaX;
                    float dy = platformEvent.DeltaY;
                    if ((platformEvent.Modifiers & KeyModifiers.Shift) != 0 && dx == 0)
                    {
                        (dx, dy) = (dy, 0);
                    }

                    tree.Wheel(ui.HitTest(platformEvent.X, platformEvent.Y), dx, dy, ui.Now);
                    break;
                }
            case PlatformEventKind.TextInput or PlatformEventKind.TextEditing:
                if (tree.EditorText(in platformEvent, ui.Now) == EditResult.TextChanged)
                {
                    _invalid = true;
                    if (tree.TryFocusedChange(out TMsg changed))
                    {
                        Dispatch(ui, changed);
                    }
                }
                // No field took it: an element with OnText (a terminal) does.
                else if (platformEvent.Kind == PlatformEventKind.TextInput
                    && tree.TryFocusedText(PlatformEvent.GetText(in platformEvent), out TMsg typed))
                {
                    Dispatch(ui, typed);
                }
                // Or a table, choosing the row named by what's typed.
                else if (platformEvent.Kind == PlatformEventKind.TextInput
                    && tree.TableTyped(PlatformEvent.GetText(in platformEvent), ui.Now, out bool chose, out TMsg row))
                {
                    _invalid = true;
                    if (chose)
                    {
                        Dispatch(ui, row);
                    }
                }

                break;
            case PlatformEventKind.KeyDown
                when platformEvent.Key == Keys.Escape && tree.DragActive && !tree.DragExternal:
                EndDrag(ui);
                tree.PointerMove(ui.HitTest(_pointerX, _pointerY), ui.Now);
                break;
            case PlatformEventKind.Deactivated when tree.DragActive && !tree.DragExternal:
                EndDrag(ui);
                break;
            case PlatformEventKind.KeyDown when platformEvent.Key == Keys.Escape && tree.DraggingElement:
            case PlatformEventKind.Deactivated when tree.DraggingElement:
                CancelElementDrag(ui);
                break;
            case PlatformEventKind.DropBegin:
                FileDragEnter(ui, tree);
                tree.ExternalDragBegin();
                _dropLength = 0;
                break;
            case PlatformEventKind.DropPosition:
                FileDragEnter(ui, tree);
                tree.ExternalDragBegin();
                tree.ExternalDragMove(platformEvent.X, platformEvent.Y);
                _dragPending = true;
                break;
            case PlatformEventKind.DropFile or PlatformEventKind.DropText:
                {
                    FileDragEnter(ui, tree);
                    tree.ExternalDragBegin();
                    ReadOnlySpan<char> piece = PlatformEvent.GetText(in platformEvent);
                    if (_dropChars.Length < _dropLength + piece.Length)
                    {
                        Array.Resize(ref _dropChars, Math.Max(256, (_dropLength + piece.Length) * 2));
                    }

                    piece.CopyTo(_dropChars.AsSpan(_dropLength));
                    _dropLength += piece.Length;
                    if (platformEvent.Continued)
                    {
                        break;
                    }

                    if (_dropLength == 0)
                    {
                        // SDL can hand over an empty item (seen from a GTK source offering a uri-list and text
                        // together)
                        break;
                    }

                    string item = new(_dropChars, 0, _dropLength);
                    _dropLength = 0;
                    if (platformEvent.Kind == PlatformEventKind.DropFile)
                    {
                        tree.ExternalDropFile(item);
                    }
                    else
                    {
                        tree.ExternalDropText(item);
                    }

                    break;
                }
            case PlatformEventKind.DropComplete:
                if (tree.DragExternal)
                {
                    Drop(ui);
                }

                if (_fileDragIn)
                {
                    _fileDragIn = false;
                    if (_ui.HasFileDrag)
                    {
                        Dispatch(ui, _ui.FileDragLeave);
                    }
                }

                break;
            // Fields' own keys (a number's steps, a calendar's days), then a focused text field's (caret, selection,
            // editing, clipboard, undo).
            case PlatformEventKind.KeyDown
                when platformEvent.Key == Keys.Space
                    && platformEvent.Modifiers == KeyModifiers.Alt
                    && !platformEvent.Repeat
                    && ui.Frame == WindowFrame.Custom:
                ui.ShowWindowMenu(0, ui.FrameStyle.TitleBarHeight); // the system's frame opens it at its title bar
                break;
            case PlatformEventKind.KeyDown
                when tree.FieldKey(
                    platformEvent.Key,
                    platformEvent.Modifiers,
                    ui.Now,
                    out bool fieldSend,
                    out TMsg fieldMessage):
                if (fieldSend)
                {
                    Dispatch(ui, fieldMessage);
                }

                break;
            case PlatformEventKind.KeyDown when Edit(tree, ui, in platformEvent):
                break;
            case PlatformEventKind.KeyDown when platformEvent.Key == Keys.Escape && tree.CloseSelect():
                break;
            case PlatformEventKind.KeyDown
                when platformEvent.Key == Keys.Escape && tree.TryDismissTop(out TMsg dismiss):
                Dispatch(ui, dismiss);
                break;
            case PlatformEventKind.KeyDown
                when !platformEvent.Repeat
                    && IsContextMenuKey(in platformEvent)
                    && tree.TryContextMenuFocused(out TMsg menu, out System.Numerics.Vector2 at):
                _ui.ContextPoint = at;
                Dispatch(ui, menu);
                break;
            case PlatformEventKind.KeyDown when ElementId(tree, ui, in platformEvent):
                break;
            case PlatformEventKind.KeyDown when !platformEvent.Repeat && Shortcut(tree, ui, in platformEvent):
                break;
            case PlatformEventKind.KeyDown
                when platformEvent.Key == Keys.F10
                    && platformEvent.Modifiers == KeyModifiers.None
                    && !platformEvent.Repeat
                    && tree.FocusMenuBar(ui.Now):
                break;
            case PlatformEventKind.KeyDown
                when platformEvent.Key == Keys.F6
                    && platformEvent.Modifiers == KeyModifiers.None
                    && !platformEvent.Repeat
                    && tree.ToastKey(ui.Now):
                break;
            case PlatformEventKind.KeyDown
                when tree.SelectKey(
                    platformEvent.Key,
                    platformEvent.Modifiers,
                    ui.Now,
                    out bool picked,
                    out TMsg pickMessage):
                if (picked)
                {
                    Dispatch(ui, pickMessage);
                }

                break;
            case PlatformEventKind.KeyDown
                when tree.ListKey(
                    platformEvent.Key,
                    platformEvent.Modifiers,
                    ui.Now,
                    out bool listed,
                    out TMsg listKeyMessage):
                if (listed)
                {
                    Dispatch(ui, listKeyMessage);
                }

                break;
            case PlatformEventKind.KeyDown
                when tree.SliderKey(platformEvent.Key, platformEvent.Modifiers, out bool stepped, out TMsg stepMessage):
                if (stepped)
                {
                    Dispatch(ui, stepMessage);
                }

                break;
            case PlatformEventKind.KeyDown
                when tree.MenuBarKey(
                    platformEvent.Key,
                    platformEvent.Modifiers,
                    ui.Now,
                    out bool sendMenu,
                    out TMsg menuMessage):
                if (sendMenu)
                {
                    Dispatch(ui, menuMessage);
                }

                break;
            case PlatformEventKind.KeyDown
                when tree.MenuKey(platformEvent.Key, (platformEvent.Modifiers & KeyModifiers.Shift) != 0, ui.Now):
                break;
            case PlatformEventKind.KeyDown
                when tree.RovingKey(
                    platformEvent.Key,
                    platformEvent.Modifiers,
                    ui.Now,
                    out bool moved,
                    out TMsg rovingMessage):
                if (moved)
                {
                    Dispatch(ui, rovingMessage);
                }

                break;
            case PlatformEventKind.KeyDown when platformEvent.Key == Keys.Tab:
                tree.FocusNext((platformEvent.Modifiers & KeyModifiers.Shift) != 0, ui.Now);
                break;
            case PlatformEventKind.KeyDown
                when (platformEvent.Key == Keys.Enter || platformEvent.Key == Keys.Space)
                    && !platformEvent.Repeat
                    && tree.TryActivateFocused(out TMsg activated, platformEvent.Key):
                Dispatch(ui, activated);
                break;
            case PlatformEventKind.KeyDown
                when platformEvent.Key is Keys.Enter or Keys.KeypadEnter
                    && !platformEvent.Repeat
                    && tree.TryDefault(out TMsg pressed):
                Dispatch(ui, pressed);
                break;
            case PlatformEventKind.KeyDown
                when tree.ScrollKey(platformEvent.Key, _pointerInside ? ui.HitTest(_pointerX, _pointerY) : -1, ui.Now):
                // Home or End in a long document may go out of the rows laid out: they are described anew.
                _invalid |= tree.VirtualWindowsStale;
                break;
            case PlatformEventKind.KeyDown:
                CommandScope.Saved scope = CommandScope.Enter(ui, this, inCommand: true);
                try
                {
                    OnKeyDown(ui, in platformEvent);
                }
                finally
                {
                    CommandScope.Leave(scope);
                }

                break;
        }

        if (platformEvent.Kind == PlatformEventKind.KeyDown)
        {
            HideTooltip(ui);
        }

        if (platformEvent.Kind
            is PlatformEventKind.PointerMove
            or PlatformEventKind.PointerDown
            or PlatformEventKind.PointerUp)
        {
            SyncCursor(ui, platformEvent.X, platformEvent.Y);
        }

        TrackTooltip(ui);
        TrackMenuHover(ui);
        TakeTreeMessages(ui);
        if (_invalid)
        {
            Rebuild(ui, animate: true);
        }

        SyncTextInput(ui);
        if (platformEvent.Kind
            is PlatformEventKind.PointerDown
            or PlatformEventKind.PointerUp
            or PlatformEventKind.KeyDown)
        {
            OfferPrimarySelection(tree, ui);
        }
    }

    private char[] _primary = [];

    // A selection finished by this event is offered as the primary selection, the text a middle click pastes.
    private void OfferPrimarySelection(ElementTree<TMsg> tree, UiContext ui)
    {
        if (ui.TextInput == null)
        {
            return;
        }

        int length = tree.TakePrimarySelection(ref _primary);
        if (length > 0)
        {
            ui.TextInput.SetPrimarySelection(_primary.AsSpan(0, length));
        }
    }

    // The pointer moved onto (or off) an element with a tooltip: hide the shown one and time the next.
    // Right after one hides, the next shows without the full delay, so scanning a toolbar stays quick.
    private void TrackTooltip(UiContext ui)
    {
        int owner = Tree.TooltipOwnerVisualId;
        if (owner == _tooltipOwner)
        {
            return;
        }

        _tooltipOwner = owner;
        bool warm = RenderStats.TooltipShownFor > 0 || ui.Now - _tooltipHiddenAt < 0.5;
        HideTooltip(ui);
        if (owner > 0)
        {
            // One shown a moment ago: the next comes almost at once.
            double delay = warm ? 0.05 : TooltipDelay;
            _tooltipDue = ui.Now + delay;
        }
        else
        {
            _tooltipDue = double.PositiveInfinity;
        }
    }

    /// <summary>
    /// How long the pointer rests on a submenu item before it opens (or on another item before an open one closes).
    /// </summary>
    public const double MenuHoverDelay = 0.2;

    private int _menuHoverOver = -1;
    private double _menuHoverDue = double.PositiveInfinity;

    // The pointer moved onto another element: over a title of a bar with an open menu, open that one now; in a menu,
    // time the submenu to open or close.
    private void TrackMenuHover(UiContext ui)
    {
        ElementTree<TMsg> tree = Tree;
        int over = tree.HoveredVisualId;
        if (over == _menuHoverOver)
        {
            return;
        }

        _menuHoverOver = over;
        _menuHoverDue = double.PositiveInfinity;
        if (!tree.MenuHover(out TMsg message, out bool delayed))
        {
            return;
        }

        if (delayed)
        {
            _menuHoverDue = ui.Now + MenuHoverDelay;
        }
        else
        {
            Dispatch(ui, message);
        }
    }

    // Presses, keys and wheel hide the tooltip until the pointer moves to another element.
    private void HideTooltip(UiContext ui)
    {
        _tooltipDue = double.PositiveInfinity;
        if (RenderStats.TooltipShownFor < 0)
        {
            return;
        }

        RenderStats.TooltipShownFor = -1;
        _tooltipText = null;
        _tooltipImage = null;
        _tooltipHiddenAt = ui.Now;
        _invalid = true;
    }

    // The drag ends over its current target (tracked at the release point): the target's message goes to Update
    // with Drag describing the drop, then the drag is cleared and the window described without it.
    private void Drop(UiContext ui)
    {
        ElementTree<TMsg> tree = Tree;
        Vector2 at = _ui.Drag.Point;
        tree.DragTrack(ui.HitTest(at.X, at.Y, tree.NoHitVisualIds));
        if (tree.TryDrop(out TMsg message))
        {
            Dispatch(ui, message);
        }

        EndDrag(ui);
    }

    // A drag from another app arriving: the page's OnFileDrag enter message, once a drag.
    private void FileDragEnter(UiContext ui, ElementTree<TMsg> tree)
    {
        if (_fileDragIn || (tree.DragActive && !tree.DragExternal))
        {
            return;
        }

        _fileDragIn = true;
        if (_ui.HasFileDrag)
        {
            Dispatch(ui, _ui.FileDragEnter);
        }
    }

    private void EndDrag(UiContext ui)
    {
        if (Tree.DragEnd())
        {
            _invalid = true;
        }

        _dragPending = false;
        _autoScrollAt = double.PositiveInfinity;
        _dropLength = 0;
    }

    // The system counts a double click by time and a few px, so two quick presses on neighbouring rows were one: a
    // press is the next of a run only on what the last one pressed (ElementTree.PressTarget), and starts a new run
    // anywhere else. A last press longer ago than any system's double-click time wasn't counted by it either.
    private const double ClickRunSeconds = 2;
    private (int Node, long Key) _pressTarget = (-1, 0);
    private byte _pressClicks;
    private double _pressAt = double.NegativeInfinity;
    private bool _countingClicks;

    private byte CountClicks(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        (int Node, long Key) target = tree.PressTarget(ui.HitTest(platformEvent.X, platformEvent.Y));
        bool recent = ui.Now - _pressAt < ClickRunSeconds;
        byte clicks = platformEvent.Clicks;
        if (clicks >= 2 && recent)
        {
            clicks = target == _pressTarget ? (byte)Math.Min(clicks, _pressClicks + 1) : (byte)1;
        }

        _pressTarget = target;
        _pressClicks = Math.Max(clicks, (byte)1);
        _pressAt = ui.Now;
        return clicks;
    }

    private static bool IsContextMenuKey(in PlatformEvent platformEvent) =>
        platformEvent.Key is Keys.Application or Keys.Menu ? platformEvent.Modifiers == KeyModifiers.None
        : platformEvent.Key == Keys.F10 && platformEvent.Modifiers == KeyModifiers.Shift;

    // Element shortcuts first (only the open menu's while one is open), then the window's own. A focused text
    // field keeps plain and shifted keys: only chords with Ctrl, Alt or Super, a function key, or Back and Forward
    // get past it.
    private bool Shortcut(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        if (tree.TextFocused
            && (platformEvent.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0
            && !Keys.IsFunctionKey(platformEvent.Key)
            && !Keys.IsBrowserKey(platformEvent.Key))
        {
            return false;
        }

        if (tree.TryShortcut(platformEvent.Key, platformEvent.Modifiers, out TMsg message, out bool menuOpen))
        {
            Dispatch(ui, message);
            return true;
        }

        if (menuOpen || !_ui.TryShortcut(platformEvent.Key, platformEvent.Modifiers, out message))
        {
            return false;
        }

        Dispatch(ui, message);
        return true;
    }

    private bool Edit(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        EditResult result = tree.EditorKey(in platformEvent, ui.TextInput, ui.Now);
        if (tree.TryTakeSelectionMessage(out TMsg selection))
        {
            Dispatch(ui, selection); // a Selectable() element's OnSelectAll or OnCopy
        }

        if (result == EditResult.TextChanged)
        {
            _invalid = true;
            if (tree.TryFocusedChange(out TMsg changed))
            {
                Dispatch(ui, changed);
            }
        }

        return result != EditResult.None;
    }

    private bool _textInputActive;
    private RectF _textInputArea;
    private float _textInputCaretX;

    private PointerCursor _cursor;

    // An element's OnDrag given up (Escape, the window losing focus): its last move, then the cancelled release.
    private void CancelElementDrag(UiContext ui)
    {
        if (_slidePending)
        {
            _slidePending = false;
            Dispatch(ui, _slideMessage);
        }

        if (Tree.ElementDragCancel(out bool deliver, out TMsg message) && deliver)
        {
            Dispatch(ui, message);
        }

        if (_pointerInside)
        {
            Tree.PointerMove(ui.HitTest(_pointerX, _pointerY), ui.Now);
        }
    }

    // Element key handlers, innermost first: each OnKey (passed on when Handled is false), then OnStep.
    private bool ElementId(ElementTree<TMsg> tree, UiContext ui, in PlatformEvent platformEvent)
    {
        int cursor = -1;
        while (tree.NextKeyHandler(
            platformEvent.Key,
            platformEvent.Modifiers,
            platformEvent.Repeat,
            ref cursor,
            out bool deliver,
            out TMsg message,
            out KeyState? key))
        {
            if (deliver)
            {
                Dispatch(ui, message);
            }

            if (key == null || key.Handled)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The pointer over anything that acts on a click and asks for no cursor of its own (<c>cursor:</c>): the arrow,
    /// as a desktop app's buttons, or <see cref="PointerCursor.Pointer"/>, the hand a web page's buttons, links and
    /// menu items show, for an app that looks like one. A disabled control keeps the arrow.
    /// </summary>
    protected PointerCursor ClickCursor { get; set; }

    // An event while the middle button scrolls: the pointer moving steers it; a press, a key, the wheel or the window
    // losing focus ends it, as does the middle button let go after a drag. True if the event is done with: a press or
    // Escape only ends it, and a move only steers it.
    private bool MiddleScrollEvent(UiContext ui, ElementTree<TMsg> tree, in PlatformEvent platformEvent)
    {
        switch (platformEvent.Kind)
        {
            case PlatformEventKind.PointerMove:
                tree.MiddleScrollMove(platformEvent.X, platformEvent.Y);
                return true;
            case PlatformEventKind.PointerUp when platformEvent.Button == PointerButton.Middle:
                if (tree.MiddleScrollRelease())
                {
                    EndMiddleScroll(ui);
                }

                return true;
            case PlatformEventKind.PointerDown:
                EndMiddleScroll(ui);
                return true;
            case PlatformEventKind.KeyDown:
                EndMiddleScroll(ui);
                return platformEvent.Key == Keys.Escape;
            case PlatformEventKind.Wheel or PlatformEventKind.Deactivated or PlatformEventKind.PointerLeave:
                EndMiddleScroll(ui);
                return false;
            default:
                return false;
        }
    }

    private void EndMiddleScroll(UiContext ui)
    {
        Tree.MiddleScrollEnd();
        _invalid = true; // the mark goes
        SyncCursor(ui, _pointerX, _pointerY);
    }

    // Resize arrows over a divider or column edge, an I-beam over a text field, the arrow on a scrollbar.
    private void SyncCursor(UiContext ui, float x, float y)
    {
        int hit = ui.HitTest(x, y);
        bool arrow = Tree.DragActive || (ui.Snapshot is { } snapshot && Tree.OverScrollbar(hit, x, y, snapshot));
        PointerCursor cursor = arrow ? PointerCursor.Default : Tree.CursorAt(hit, ClickCursor);
        if (Tree.MiddleScrolling)
        {
            cursor = Tree.MiddleScrollAxes switch
            {
                ScrollMode.Vertical => PointerCursor.ResizeVertical,
                ScrollMode.Horizontal => PointerCursor.ResizeHorizontal,
                _ => PointerCursor.Move,
            };
        }

        if (cursor == _cursor || ui.TextInput is not { } host)
        {
            return;
        }

        _cursor = cursor;
        host.SetCursor(cursor);
    }

    /// <summary>
    /// Text input (and the IME) runs while a field has focus, with the candidate window kept at its caret.
    /// </summary>
    private void SyncTextInput(UiContext ui)
    {
        ITextInputHost? host = ui.TextInput;
        if (host == null)
        {
            return;
        }

        bool want = Tree.WantsTextInput;
        if (want != _textInputActive)
        {
            _textInputActive = want;
            if (want)
            {
                host.StartTextInput();
            }
            else
            {
                host.StopTextInput();
            }

            _textInputArea = default;
        }

        if (want && Tree.TryGetTextInputArea(ui.Snapshot, out RectF area, out float caretX)
            && (area != _textInputArea || caretX != _textInputCaretX))
        {
            _textInputArea = area;
            _textInputCaretX = caretX;
            host.SetTextInputArea(area, caretX);
        }
    }

    public sealed override void OnEventsHandled(UiContext ui)
    {
        ElementTree<TMsg> tree = Tree;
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

    public sealed override double NextTimer(UiContext ui)
    {
        double due = Math.Min(Math.Min(_timerDue, _renderDue), Math.Min(InnerTimerDue, _tooltipDue));
        due = Math.Min(due, _touch.NextStep);
        due = Math.Min(due, _autoScrollAt);
        due = Math.Min(due, _menuHoverDue);
        due = Math.Min(due, Math.Min(Tree.FieldTimerDue, Tree.TypeAheadTimerDue));
        return Math.Min(due, Math.Min(Tree.ToastTimerDue, Tree.SpellTimerDue));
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
        ui.Send(GpuCs.Compositing.CompositorCommand.Trim());
    }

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

        if (ui.Now >= _menuHoverDue)
        {
            _menuHoverDue = double.PositiveInfinity;
            if (Tree.HoveredVisualId == _menuHoverOver && Tree.MenuHover(out TMsg message, out bool delayed) && delayed)
            {
                bool opensNext = Tree.MenuHoverOpensNext;
                Dispatch(ui, message);
                // Resting on a submenu item while another submenu is open: that one closes, then this one opens,
                // without a second rest (the pointer hasn't moved, so none would come).
                if (opensNext)
                {
                    Rebuild(ui, animate: true);
                    if (Tree.HoveredVisualId == _menuHoverOver
                        && Tree.MenuHover(out message, out delayed)
                        && delayed
                        && !Tree.MenuHoverOpensNext)
                    {
                        Dispatch(ui, message);
                    }
                }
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
            bool more = Tree.MiddleScrolling ? Tree.MiddleScrollStep(elapsed, ui.Now)
                : Tree.DragActive ? Tree.DragAutoScroll(elapsed, ui.Now)
                : Tree.TableBoxing ? Tree.TableBoxAutoScroll(elapsed, ui.Now, out deliver, out wheelMessage)
                : Tree.SelectionAutoScroll(elapsed, ui.Now, out deliver, out wheelMessage);
            _autoScrolled = more;
            _autoScrollAt = more ? ui.Now + (1.0 / 60) : double.PositiveInfinity;
            if (deliver)
            {
                Dispatch(ui, wheelMessage);
            }
        }

        if (ui.Now >= Tree.FieldTimerDue && Tree.FieldTimer(ui.Now, out bool stepped, out TMsg stepMessage) && stepped)
        {
            Dispatch(ui, stepMessage); // a held stepper repeats
        }

        if (ui.Now >= Tree.ToastTimerDue)
        {
            Tree.ToastTimer(ui.Now); // a toast timed out or finished leaving
        }

        if (ui.Now >= Tree.TypeAheadTimerDue)
        {
            Tree.TypeAheadTimer(ui.Now); // the type-ahead bubble goes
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

    bool IInspected.Reveal(int visualId, float margin)
    {
        if (_context is not { } ui || !Tree.RevealVisual(visualId, ui.Now, margin))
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
    private readonly List<(byte Kind, string Id, int Row)> _requests = [];

    /// <summary>Focuses the element with the id <paramref name="id"/> (the first one) once this update's render is laid
    /// out, so it can be an element the render adds: "/" focusing the search box, a dialog's first field.</summary>
    public void Focus(string id)
    {
        _requests.Add((0, id, 0));
        Invalidate();
    }

    /// <summary>Focuses the element with this int id (the first one) once this update's render is laid out: a card
    /// an id just moved to another column, which makes it a new element there.</summary>
    public void Focus(int id)
    {
        _requests.Add((4, "", id));
        Invalidate();
    }

    /// <summary>Selects all the text in the text field, rich-text editor or <c>Selectable()</c> element with
    /// the id <paramref name="id"/>, after this update's render: a context menu's Select all.</summary>
    public void SelectAllText(string id)
    {
        _requests.Add((3, id, 0));
        Invalidate();
    }

    /// <summary>
    /// Scrolls the element with the id <paramref name="id"/> into view in its scroller, after this update's render.
    /// </summary>
    public void ScrollIntoView(string id)
    {
        _requests.Add((1, id, 0));
        Invalidate();
    }

    /// <summary>Scrolls row <paramref name="row"/> of the <c>Virtualize</c> list with the id <paramref name="listId"/>
    /// into view, after this update's render; the row needn't be realised (a key moving the selection past the
    /// rows on screen). It comes to the nearer edge, or with <paramref name="centred"/> to the middle, so what's round
    /// it shows (a row picked from elsewhere); a row already in view stays where it is.</summary>
    public void ScrollToRow(string listId, int row) => ScrollToRow(listId, row, centred: false);

    /// <inheritdoc cref="ScrollToRow(string, int)"/>
    public void ScrollToRow(string listId, int row, bool centred)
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
    public System.Numerics.Vector2 ScrollOffsetOf(string id) =>
        Tree.TryGetScrollOffset(id, out System.Numerics.Vector2 offset) ? offset : default;

    /// <summary>
    /// How far the scroller with the id <paramref name="id"/> can go from its start, in logical px, as last laid out:
    /// its content less what it shows. It's at its end where <see cref="ScrollOffsetOf"/> reaches this. Zero if no
    /// scroller has the id.
    /// </summary>
    public System.Numerics.Vector2 ScrollRangeOf(string id) =>
        Tree.TryGetScrollRange(id, out System.Numerics.Vector2 range) ? range : default;

    /// <summary>
    /// Puts the scroller with the id <paramref name="id"/> at <paramref name="y"/> (and <paramref name="x"/>) from its
    /// start, as <see cref="ScrollOffsetOf"/> read it, after this update's render, at once and as far as it goes. A
    /// table opened on other rows in this update is scrolled once it has them. It comes after a
    /// <see cref="Focus(string)"/> in the same update, so a field focused and scrolled back to where it was left stays
    /// there, its caret not scrolled to.
    /// </summary>
    public void ScrollTo(string id, float y, float x = float.NaN)
    {
        _scrolls.Add((id, x, y));
        Invalidate();
    }

    private readonly List<(string Id, float X, float Y)> _scrolls = [];

    // A focus whose element isn't there yet because a ScrollToRow beside it has only started scrolling its row in:
    // tried again after each render until the scroll realises the row, for up to a second. End in a long list,
    // then focus the last row.
    private readonly List<(byte Kind, string Id, int Row)> _retries = [];
    private double _retryUntil;

    private void RunRequests(UiContext ui)
    {
        for (int i = _retries.Count - 1; i >= 0; i--)
        {
            (byte kind, string? id, int row) = _retries[i];
            bool found = kind == 0 ? Tree.FocusById(id, ui.Now) : Tree.FocusById(row, ui.Now);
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
        foreach ((byte kind, string _, int _) in _requests)
        {
            revealed |= kind is 2 or 5;
        }

        foreach ((byte kind, string? id, int row) in _requests)
        {
            bool done = kind switch
            {
                0 => Tree.FocusById(id, ui.Now),
                1 => Tree.RevealById(id, ui.Now),
                3 => Tree.SelectAllById(id),
                4 => Tree.FocusById(row, ui.Now),
                5 => Tree.RevealRow(id, row, ui.Now, centred: true),
                _ => Tree.RevealRow(id, row, ui.Now),
            };
            if (!done && revealed && kind is 0 or 4)
            {
                _retries.Add((kind, id, row));
                _retryUntil = ui.Now + 1;
            }
            else if (!done)
            {
                NoteMissed(kind, id, row);
            }
        }

        _requests.Clear();
        // After the focus: focusing a field shows its caret, scrolling to it, and a ScrollTo in the same command (back
        // to where a document was left) is what was asked.
        foreach ((string id, float x, float y) in _scrolls)
        {
            if (!Tree.ScrollById(id, x, y, ui.Now))
            {
                RequestMissed($"ScrollTo(\"{id}\"): no Scroll() box, Virtualize list or table has that id");
            }
        }

        _scrolls.Clear();

        if (_retries.Count > 0)
        {
            Invalidate();
        }
    }

    private void NoteMissed(byte kind, string id, int row)
    {
        const string VirtualHint = "; a row of a Virtualize list that isn't realised has no element yet: "
            + "ScrollToRow(listId, row) brings it in";
        switch (kind)
        {
            case 0:
                RequestMissed($"Focus(\"{id}\"): no focusable element has that id{VirtualHint}");
                break;
            case 4:
                RequestMissed($"Focus({row}): no focusable element has that id{VirtualHint}");
                break;
            case 1:
                RequestMissed($"ScrollIntoView(\"{id}\"): no element has that id{VirtualHint}");
                break;
            case 3:
                RequestMissed(
                    $"SelectAllText(\"{id}\"): no text field, rich-text editor or Selectable() text has that id");
                break;
            default:
                RequestMissed(
                    $"ScrollToRow(\"{id}\", {row}): no Virtualize list has that id, or it has no row {row}");
                break;
        }
    }

    /// <summary>
    /// An element's rectangle in the window as last presented, found by its id (the first with that id). For
    /// placing a popup or a drop line from <see cref="Update"/>. Empty if no element has the id.
    /// </summary>
    public RectF BoundsOf(string id) => Tree.TryGetBounds(id, out RectF bounds) ? bounds : default;

    /// <inheritdoc cref="BoundsOf(string)"/>
    public RectF BoundsOf(int id) => Tree.TryGetBounds(id, out RectF bounds) ? bounds : default;

    /// <summary>
    /// Whether the pointer is over the element with the id <paramref name="id"/> or anything inside it: a panel that
    /// would close on a timer stays open while someone reaches into it. Read it in a command; it says nothing new
    /// in <see cref="Render"/>, which a pointer moving doesn't run.
    /// </summary>
    public bool PointerIsIn(string id) => Tree.PointerIsIn(id);

    /// <inheritdoc cref="PointerIsIn(string)"/>
    public bool PointerIsIn(int id) => Tree.PointerIsIn(id);

    /// <summary>
    /// Whether the focus is on the element with the id <paramref name="id"/> or anything inside it, as CSS's
    /// <c>:focus-within</c>.
    /// </summary>
    public bool FocusIsIn(string id) => Tree.FocusIsIn(id);

    /// <inheritdoc cref="FocusIsIn(string)"/>
    public bool FocusIsIn(int id) => Tree.FocusIsIn(id);

    bool ISemanticActions.SetText(int visualId, string text)
    {
        if (ActsOn(visualId) is { } && Tree.RichOf(visualId) is { } rich)
        {
            return ((ISemanticActions)this).ReplaceText(visualId, 0, rich.Length, text);
        }

        if (ActsOn(visualId) is not { } ui || Tree.EditorOf(visualId) is not { } editor)
        {
            return false;
        }

        editor.SelectAll();
        editor.Insert(text);
        Tree.EditorTextSet(visualId);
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

        if (Tree.RichOf(visualId) is { } rich)
        {
            int version = rich.Version;
            rich.Select(Math.Clamp(start, 0, rich.Length), Math.Clamp(end, 0, rich.Length));
            if (text.Length > 0)
            {
                rich.Insert(text);
            }
            else if (rich.HasSelection)
            {
                rich.DeleteBackward();
            }

            Tree.RichEdited(visualId, rich.Version != version);
            _invalid = true;
            AfterAction(ui);
            return true;
        }

        if (Tree.EditorOf(visualId) is not { } editor)
        {
            return false;
        }

        editor.Select(Math.Clamp(start, 0, editor.Length), Math.Clamp(end, 0, editor.Length));
        if (text.Length > 0)
        {
            editor.Insert(text);
        }
        else if (editor.HasSelection)
        {
            editor.DeleteBackward();
        }

        Tree.EditorTextSet(visualId);
        _invalid = true;
        AfterAction(ui);
        return true;
    }

    bool ISemanticActions.Select(int visualId, int anchor, int caret)
    {
        if (ActsOn(visualId) is { } richUi && Tree.RichOf(visualId) is { } rich)
        {
            int version = rich.Version;
            rich.Select(Math.Clamp(anchor, 0, rich.Length), Math.Clamp(caret, 0, rich.Length));
            Tree.RichEdited(visualId, rich.Version != version);
            AfterAction(richUi);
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

    /// <summary>This window's context once started (for windows of the app that work with it).</summary>
    // The window's context once the app has started, null before.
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

    /// <summary>Puts <paramref name="text"/> on the clipboard.</summary>
    protected void SetClipboard(ReadOnlySpan<char> text) => Context.SetClipboardText(text);

    /// <summary>Puts <paramref name="text"/> on the clipboard with <paramref name="html"/> beside it, for an app
    /// that pastes formatting.</summary>
    protected void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        Context.TextInput?.SetClipboard(text, html);

    /// <summary>The text on the clipboard, empty when there is none.</summary>
    protected string ClipboardText() => Context.ClipboardText();

    /// <inheritdoc cref="UiContext.OpenWindow"/>
    protected AppWindow OpenWindow(AppBase app, WindowOptions? options = null) => Context.OpenWindow(app, options);

    /// <inheritdoc cref="UiContext.CloseWindow"/>
    protected void CloseWindow() => Context.CloseWindow();

    /// <inheritdoc cref="UiContext.OpenUrl"/>
    protected bool OpenUrl(string url) => Context.OpenUrl(url);

    /// <inheritdoc cref="UiContext.Quit"/>
    protected void Quit() => Context.Quit();

    /// <inheritdoc cref="ShowFileDialog(UiContext, FileDialog, TMsg)"/>
    public void ShowFileDialog(FileDialog dialog, TMsg onAnswer) => ShowFileDialog(Context, dialog, onAnswer);

    /// <inheritdoc cref="DragOut(UiContext, DragOutData, TMsg)"/>
    public bool DragOut(DragOutData data, TMsg ended) => DragOut(Context, data, ended);
    private readonly TouchGestures _touch = new();
    private int _touchedHit = -1; // what was under the finger as it went down
    private uint _touchedIdentity; //   and which element that was, its id being used again once it's gone
    private readonly PlatformEvent[] _touchMade = new PlatformEvent[4];
    private bool _pickSwallowUp; // the click that ended a pick: its release goes nowhere either

    /// <summary>
    /// Ctrl+Shift+I opens an <see cref="Desktop.Inspector"/> on this window, and closes it. On by default where
    /// <see cref="DevTools.IsOn"/>: in <c>dotnet run</c>, and in a published build only with <c>GPUCS_DEVTOOLS=1</c>.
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
    public Inspector? Inspector => _inspector;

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
    public Inspector OpenInspector()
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
        Theme theme = _theme.Resolve(ui.SystemTheme);
        if (!ReferenceEquals(theme, _ui.Theme) || _ui.ReducedTransparency != ui.ReducedTransparency)
        {
            _ui.Theme = theme;
            _ui.ReducedTransparency = ui.ReducedTransparency; // the tree fades the colours (MotionMode.Off: one frame)
        }

        _ui.TextScale = ui.TextScale;

        _ui.CustomFrame = ui.Frame == WindowFrame.Custom;
        _ui.WindowMaximized = ui.IsMaximized;
        _ui.WindowActive = ui.IsActive;
        _ui.CanDragOut = ui.CanDragOut;
        _ui.WindowCapabilities = ui.WindowCapabilities;
        _ui.FrameStyle = ui.FrameStyle;
        _ui.AppIcon = ui.AppIcon;
        // A pass can leave a virtualised list needing other rows (first layout, a resize), or a container asked
        // Below laid out across the width it answered for: describe again. Twice is enough: the second pass is laid
        // out at the sizes the first one settled.
        // One more drops a tooltip whose element this render removed.
        int windowPasses = 0;
        long elementsBefore = Tree.ElementsMadeOrRemoved;
        for (int pass = 0; pass < 3; pass++)
        {
            _ui.Reset(ui.Width, ui.Height);
            _ui.Now = ui.Now;
            long renderBefore = GC.GetAllocatedBytesForCurrentThread();
            TimedRender();
            RenderStats.AppRenderAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - renderBefore;
            if (RenderStats.TooltipShownFor > 0)
            {
                _ui.TooltipBubble(_tooltipText, _tooltipImage, Tree.TooltipImageSize, RenderStats.TooltipShownFor,
                    _tooltipAt, Tree.TooltipShortcut);
            }

            if (Tree.MiddleScrolling)
            {
                _ui.MiddleScrollMark(Tree.MiddleScrollOrigin, Tree.MiddleScrollAxes);
            }

            Tree.Update(_ui, ui.Now, animate);
            if (RenderStats.TooltipShownFor > 0 && Tree.TooltipOwnerVisualId != RenderStats.TooltipShownFor)
            {
                RenderStats.TooltipShownFor = -1;
                _tooltipText = null;
                _tooltipImage = null;
                continue;
            }

            // The owner's tooltip says or shows something else now, or nothing: the bubble was described with the old.
            if (RenderStats.TooltipShownFor > 0
                && (Tree.TooltipText != _tooltipText || Tree.TooltipImage != _tooltipImage))
            {
                _tooltipText = Tree.TooltipText;
                _tooltipImage = Tree.TooltipImage;
                if (_tooltipText == null && _tooltipImage == null)
                {
                    RenderStats.TooltipShownFor = -1;
                }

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

        if (_ui.CustomFrame && OperatingSystem.IsWindows())
        {
            // Windows 11's snap layouts show over the window's maximise button, which only the app knows the place of.
            RectF button = Tree.TryGetWindowPartRect(WindowPart.Maximize, out RectF rect) ? rect : default;
            if (button != _maximizeButton || ui.Scale != _maximizeScale)
            {
                _maximizeButton = button;
                _maximizeScale = ui.Scale;
                ui.WindowControls?.SetMaximizeButton(button);
            }
        }

        ui.ShowTitle(_ui.WindowTitleText);
        RunRequests(ui);
        for (int pass = 0; pass < 2 && Tree.VirtualWindowsStale; pass++)
        {
            // A row revealed out of the part of a long document laid out: the rows round it are described now.
            _ui.Reset(ui.Width, ui.Height);
            _ui.Now = ui.Now;
            TimedRender();
            Tree.Update(_ui, ui.Now, animate);
        }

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

        // The render moved focus off a field (its popup closed): what that read back goes in now.
        if (Tree.TryTakeMessage(out TMsg owed))
        {
            Dispatch(ui, owed);
            TakeTreeMessages(ui);
            RebuildAgain(ui, animate);
            return;
        }
        // The tree's own state changed with the update (a toast came in and is described again at rest).
        if (Tree.TakeRenderRequest())
        {
            RebuildAgain(ui, animate);
            return;
        }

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
}
