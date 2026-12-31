using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// A type that owns or borrows a <see cref="Ui{TMsg}"/> during a render pass, so interpolated string handlers such as
/// <see cref="UiTextHandler{TMsg}"/> can write directly into its character arena with zero allocations.
/// </summary>
public interface IUiHost<TMsg> where TMsg : struct
{
    /// <summary>The active builder for the current render pass.</summary>
    Ui<TMsg> CurrentUi { get; }
}

/// <summary>
/// Base class for a reusable UI view (a widget, section, dialog, or page). Exposes the element builders directly as
/// protected methods so render code writes <c>Row()</c>, <c>Column()</c>, <c>Text(...)</c> and <c>Colors</c> without
/// threading <c>Ui&lt;TMsg&gt;</c> through every method.
/// </summary>
public abstract partial class UiView<TMsg> : IUiHost<TMsg> where TMsg : struct
{
    private Ui<TMsg>? _ui;

    /// <inheritdoc />
    Ui<TMsg> IUiHost<TMsg>.CurrentUi => CurrentUi;

    /// <summary>The active builder for the current render pass.</summary>
    protected Ui<TMsg> CurrentUi =>
        _ui ?? throw new InvalidOperationException("UI builders can only be called during Render().");

    /// <summary>
    /// The resolved theme colours: this render pass's, or in a command the window's as it last rendered.
    /// </summary>
    protected Theme Colors => Rendered.Theme;

    // This render pass's builder, or in a command the window's as it last rendered: what a value a command reads
    // too (the colours, the drag, where the context menu was asked for) comes from.
    private Ui<TMsg> Rendered => _ui ?? ((IUiHost<TMsg>)RunningApp).CurrentUi;

    /// <summary>The window's root element.</summary>
    protected Element<TMsg> Root => CurrentUi.Root;

    /// <summary>The monotonic clock time of this render pass, in seconds.</summary>
    protected double Now => _ui != null ? _ui.Now : Running.Now;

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

    /// <summary>
    /// Puts what follows in the <c>using</c> round it in an element that doesn't open as it's made: a popup anchored
    /// to a button, <c>using (Within(Button("Sort", ToggleSortCommand))) { ... }</c>.
    /// </summary>
    [Opens]
    protected Container<TMsg> Within(Element<TMsg> element) => CurrentUi.Open(element);

    /// <summary>The system text scale factor.</summary>
    protected float TextScale => Rendered.TextScale;

    /// <summary>Whether dragging files out to other applications is supported on this platform.</summary>
    protected bool CanDragOut => _ui != null ? _ui.CanDragOut : Running.CanDragOut;

    /// <summary>
    /// Whether this desktop has a tray for a <c>TrayIcon</c> to show in: true on Windows and macOS, on Linux where the
    /// desktop shows such icons (KDE and most others do, GNOME only with an extension), false on a phone and in a
    /// browser. Ask before hiding a window whose way back is the icon; the window renders again when it changes.
    /// </summary>
    protected bool HasTray => Rendered.HasTray;

    /// <summary>Where the last context menu was requested, in logical pixels.</summary>
    protected Vector2 ContextPoint => Rendered.ContextPoint;

    /// <summary>The drag in progress, if any: what it carries, how big its source was, where it would land.</summary>
    protected DragState Drag => Rendered.Drag;

    /// <summary>Renders this view into <paramref name="ui"/>.</summary>
    public void Render(Ui<TMsg> ui)
    {
        Ui<TMsg>? previous = _ui;
        _ui = ui;
        _shownBy = CommandScope.App as UiApp<TMsg> ?? _shownBy;
        try
        {
            Render();
        }
        finally
        {
            _ui = previous;
        }
    }

    /// <summary>Describes this view's UI from its current state.</summary>
    protected abstract void Render();

    // The window and app a command, an Update or a render runs for: what a view's calls below reach, outside its
    // render as in it.
    private static UiContext Running => CommandScope.Context
        ?? throw new InvalidOperationException("A view reaches its window in a command, an Update or a render.");

    /// <summary>The app a command, an <c>Update</c> or a render of this view runs for.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static UiApp<TMsg> RunningApp => CommandScope.App as UiApp<TMsg>
        ?? throw new InvalidOperationException("A view reaches its app in a command, an Update or a render.");

    // The app that last rendered this view: where a Post from another thread goes, which has no command running.
    private UiApp<TMsg>? _shownBy;

    /// <summary>
    /// The window's context, in a command or a render, for what has no bare call of its own (its size, the
    /// compositor's visuals).
    /// </summary>
    protected UiContext Context => Running;

    /// <summary>
    /// The window this view is in, in a command or a render: its state, bounds and screen, and what it can be asked
    /// to do (<c>Window.State = WindowState.FullScreen</c>). Only views and apps reach it.
    /// </summary>
    protected AppWindow Window =>
        Running.Window ?? throw new InvalidOperationException("This host has no window.");

    /// <summary>
    /// Hands the pointer, held down on the app's title bar, to the system to move the window. The system keeps it
    /// until the button is released, and the release doesn't reach the app. False where the platform can't.
    /// </summary>
    protected bool BeginWindowMove() => Running.BeginWindowMove();

    /// <summary>
    /// Hands the pointer, held down on an edge the app draws, to the system to resize the window from
    /// <paramref name="edge"/>. False where the platform can't (<see cref="WindowCapabilities.Resize"/>).
    /// </summary>
    protected bool BeginWindowResize(FrameEdge edge) => Running.BeginWindowResize(edge);

    /// <summary>Opens the system's window menu at the pointer. False where the platform has none.</summary>
    protected bool ShowWindowMenu() => RunningApp.ShowWindowMenuAtPointer();

    /// <summary>Opens the system's window menu (move, size, minimize, close) at (x, y) in logical px.</summary>
    protected bool ShowWindowMenu(float x, float y) => Running.ShowWindowMenu(x, y);

    /// <summary>Whether this runs under <c>--headless</c> or in a test, with no desktop to open a file manager on.
    /// </summary>
    protected bool IsHeadless => Running.IsHeadless;

    /// <inheritdoc cref="UiContext.SetClipboardText"/>
    protected bool SetClipboard(ReadOnlySpan<char> text) => Running.SetClipboardText(text);

    /// <summary>Puts <paramref name="text"/> on the clipboard with <paramref name="html"/> beside it, for an app
    /// that pastes formatting. False when the system didn't take the text.</summary>
    protected bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        Running.TextInput?.SetClipboard(text, html) ?? false;

    /// <inheritdoc cref="UiContext.SetClipboardImage"/>
    protected bool SetClipboard(ImageSource picture) => Running.SetClipboardImage(picture);

    /// <inheritdoc cref="UiApp{TMsg}.PictureOf(ElementId)"/>
    protected Task<ImageSource?> PictureOf(ElementId id) => RunningApp.PictureOf(id);

    /// <summary>The text on the clipboard, empty when there is none.</summary>
    protected string ClipboardText() => Running.ClipboardText();

    /// <inheritdoc cref="UiContext.ClipboardFiles"/>
    protected IReadOnlyList<string> ClipboardFiles() => Running.ClipboardFiles();

    /// <inheritdoc cref="UiContext.ClipboardImage"/>
    protected byte[]? ClipboardImage() => Running.ClipboardImage();

    /// <inheritdoc cref="UiContext.OpenWindow"/>
    protected AppWindow OpenWindow(AppBase app, WindowOptions? options = null) => Running.OpenWindow(app, options);

    /// <inheritdoc cref="UiContext.CloseWindow"/>
    protected void CloseWindow() => Running.CloseWindow();

    /// <inheritdoc cref="UiContext.OpenUrl"/>
    protected bool OpenUrl(string url) => Running.OpenUrl(url);

    /// <inheritdoc cref="UiContext.Quit"/>
    protected void Quit() => Running.Quit();

    /// <inheritdoc cref="UiApp{TMsg}.Focus(ElementId)"/>
    protected void Focus(ElementId id) => RunningApp.Focus(id);

    /// <inheritdoc cref="UiApp{TMsg}.Focus(ElementId, int)"/>
    protected void Focus(ElementId listId, int row) => RunningApp.Focus(listId, row);

    /// <inheritdoc cref="UiApp{TMsg}.ClearFocus"/>
    protected void ClearFocus() => RunningApp.ClearFocus();

    /// <inheritdoc cref="UiApp{TMsg}.ScrollIntoView(ElementId)"/>
    protected void ScrollIntoView(ElementId id) => RunningApp.ScrollIntoView(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollIntoView(ElementLocator)"/>
    protected void ScrollIntoView(ElementLocator element) => RunningApp.ScrollIntoView(element);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollToBlock"/>
    protected bool ScrollToBlock(ElementId document, int block) => RunningApp.ScrollToBlock(document, block);

    /// <inheritdoc cref="UiApp{TMsg}.Highlight(ElementLocator, BoxShadow, double)"/>
    protected void Highlight(ElementLocator element, BoxShadow glow, double seconds) =>
        RunningApp.Highlight(element, glow, seconds);

    /// <inheritdoc cref="UiApp{TMsg}.Index(UiView{TMsg}, SearchIndex, int)"/>
    protected void Index(UiView<TMsg> view, SearchIndex into, int group) => RunningApp.Index(view, into, group);

    /// <inheritdoc cref="UiApp{TMsg}.SelectAllText(ElementId)"/>
    protected void SelectAllText(ElementId id) => RunningApp.SelectAllText(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollToRow(ElementId, int)"/>
    protected void ScrollToRow(ElementId listId, int row) => RunningApp.ScrollToRow(listId, row);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollToRow(ElementId, int)"/>
    protected void ScrollToRow(ElementId listId, int row, bool centred) => RunningApp.ScrollToRow(listId, row, centred);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollOffsetOf(ElementId)"/>
    protected Vector2 ScrollOffsetOf(ElementId id) => RunningApp.ScrollOffsetOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollRangeOf(ElementId)"/>
    protected Vector2 ScrollRangeOf(ElementId id) => RunningApp.ScrollRangeOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollTo(ElementId, float, float)"/>
    protected void ScrollTo(ElementId id, float y, float x = float.NaN) => RunningApp.ScrollTo(id, y, x);

    /// <inheritdoc cref="UiApp{TMsg}.BoundsOf(ElementId)"/>
    protected RectF BoundsOf(ElementId id) => RunningApp.BoundsOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.LaidOutBoundsOf(ElementId)"/>
    protected RectF LaidOutBoundsOf(ElementId id) => RunningApp.LaidOutBoundsOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.LineTopOf(ElementId, int)"/>
    protected float? LineTopOf(ElementId field, int offset) => RunningApp.LineTopOf(field, offset);

    /// <inheritdoc cref="UiApp{TMsg}.HasTextSelection"/>
    protected bool HasTextSelection => RunningApp.HasTextSelection;

    /// <inheritdoc cref="UiApp{TMsg}.SelectedText(ref char[])"/>
    protected int SelectedText(ref char[] buffer) => RunningApp.SelectedText(ref buffer);

    /// <inheritdoc cref="UiApp{TMsg}.PointerIsIn(ElementId)"/>
    protected bool PointerIsIn(ElementId id) => RunningApp.PointerIsIn(id);

    /// <inheritdoc cref="UiApp{TMsg}.FocusIsIn(ElementId)"/>
    protected bool FocusIsIn(ElementId id) => RunningApp.FocusIsIn(id);

    /// <summary>
    /// Queues a command for the app that shows this view, run after the current batch of events: safe from any
    /// thread once the view has been shown, as a task on the thread pool handing back what it read
    /// (<c>Post(ArrivedCommand(item))</c>). See <see cref="UiApp{TMsg}.Post(TMsg)"/>.
    /// </summary>
    protected void Post(TMsg message) => (CommandScope.App as UiApp<TMsg> ?? _shownBy
        ?? throw new InvalidOperationException("A view posts once it has been shown.")).Post(message);

    /// <summary>
    /// Renders the window showing this view again, after the current batch of events; safe from any thread, as
    /// work finishing on the thread pool asks. Nothing before the view is first shown: that render draws it anyway.
    /// </summary>
    protected void Invalidate() => (CommandScope.App as UiApp<TMsg> ?? _shownBy)?.Invalidate();

    /// <inheritdoc cref="UiApp{TMsg}.Run{T}(Func{Task{T}}, Func{T, TMsg}, Func{Exception, TMsg})"/>
    protected void Run<T>(Func<Task<T>> work, Func<T, TMsg> done, Func<Exception, TMsg> failed) =>
        RunningApp.Run(work, done, failed);

    /// <inheritdoc cref="UiApp{TMsg}.Run(Func{Task}, TMsg, Func{Exception, TMsg})"/>
    protected void Run(Func<Task> work, TMsg done, Func<Exception, TMsg> failed) => RunningApp.Run(work, done, failed);

    /// <inheritdoc cref="UiApp{TMsg}.TrackWork(Task)"/>
    protected void TrackWork(Task task) => RunningApp.TrackWork(task);

    /// <inheritdoc cref="UiApp{TMsg}.WaitingOnUser{T}(Task{T})"/>
    protected Task<T> WaitingOnUser<T>(Task<T> answer) => RunningApp.WaitingOnUser(answer);

    /// <inheritdoc cref="UiApp{TMsg}.WaitingOnUser(Task)"/>
    protected Task WaitingOnUser(Task answer) => RunningApp.WaitingOnUser(answer);

    /// <summary>Whether the window has reduced motion on (<see cref="UiApp{TMsg}.ReducedMotion"/>): a page's own
    /// animation, run on a timer, snaps to its end.</summary>
    protected bool ReducedMotion => RunningApp.ReducedMotion;

    /// <summary>Whether the window has reduced transparency on:
    /// <see cref="UiApp{TMsg}.ReducedTransparency"/>.</summary>
    protected bool ReducedTransparency => RunningApp.ReducedTransparency;

    /// <inheritdoc cref="UiApp{TMsg}.Modifiers"/>
    protected KeyModifiers Modifiers => RunningApp.Modifiers;

    /// <inheritdoc cref="UiApp{TMsg}.KeyHeld"/>
    protected bool KeyHeld(int key) => RunningApp.KeyHeld(key);

    /// <inheritdoc cref="UiApp{TMsg}.ShowFileDialog(UiContext, FileDialog, TMsg)"/>
    protected void ShowFileDialog(FileDialog dialog, TMsg onAnswer) => RunningApp.ShowFileDialog(dialog, onAnswer);

    /// <inheritdoc cref="UiApp{TMsg}.ShowFileDialog(UiContext, FileDialog)"/>
    protected Task<FileDialogResult> ShowFileDialog(FileDialog dialog) => RunningApp.ShowFileDialog(dialog);

    /// <inheritdoc cref="UiApp{TMsg}.DragOut(UiContext, DragOutData, TMsg)"/>
    protected bool DragOut(DragOutData data, TMsg ended) => RunningApp.DragOut(data, ended);

    /// <inheritdoc cref="UiApp{TMsg}.FileDialogAnswer"/>
    protected FileDialogResult FileDialogAnswer => RunningApp.FileDialogAnswer;

    /// <inheritdoc cref="UiApp{TMsg}.DragOutAnswer"/>
    protected DragOutResult DragOutAnswer => RunningApp.DragOutAnswer;

    /// <summary>Renders a child view into the current builder.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void Place(UiView<TMsg> view) => view.Render(CurrentUi);

    /// <inheritdoc cref="Ui{TMsg}.Below(float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool Below(float width) => CurrentUi.Below(width);

    /// <inheritdoc cref="Ui{TMsg}.ByWidth{T}(float, T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T ByWidth<T>(float at, T narrow, T wide) => CurrentUi.ByWidth(at, narrow, wide);

    /// <inheritdoc cref="Ui{TMsg}.ByWidth{T}(float, T, float, T, T)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T ByWidth<T>(float at, T narrow, float at2, T medium, T wide) =>
        CurrentUi.ByWidth(at, narrow, at2, medium, wide);

    /// <inheritdoc cref="Ui{TMsg}.WindowTitle(string)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void WindowTitle(string title) => CurrentUi.WindowTitle(title);

    /// <inheritdoc cref="Ui{TMsg}.At(double, TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void At(double time, TMsg command) => CurrentUi.At(time, command);

    /// <inheritdoc cref="Ui{TMsg}.RenderAt(double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void RenderAt(double time) => CurrentUi.RenderAt(time);

    /// <inheritdoc cref="Ui{TMsg}.RenderNextFrame()"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void RenderNextFrame() => CurrentUi.RenderNextFrame();

    /// <inheritdoc cref="Ui{TMsg}.Shortcut(int, KeyModifiers, TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void Shortcut(int key, KeyModifiers modifiers, TMsg message) =>
        CurrentUi.Shortcut(key, modifiers, message);

    /// <inheritdoc cref="Ui{TMsg}.Shortcut(int, TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void Shortcut(int key, TMsg message) => CurrentUi.Shortcut(key, message);

    /// <inheritdoc cref="Ui{TMsg}.OnFileDrag(TMsg, TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void OnFileDrag(TMsg enter, TMsg leave) => CurrentUi.OnFileDrag(enter, leave);

    /// <inheritdoc cref="Ui{TMsg}.Format(ref UiTextHandler{TMsg})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected ReadOnlySpan<char> Format([InterpolatedStringHandlerArgument("")] scoped ref UiTextHandler<TMsg> text) =>
        CurrentUi.Format(ref text);

    /// <inheritdoc cref="Ui{TMsg}.Format(Phrase)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected ReadOnlySpan<char> Format(Phrase phrase) => CurrentUi.Format(phrase);

    /// <inheritdoc cref="Ui{TMsg}.Format(IFormatProvider?, ref UiTextHandler{TMsg})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected ReadOnlySpan<char> Format(
        IFormatProvider? provider,
        [InterpolatedStringHandlerArgument("", "provider")] scoped ref UiTextHandler<TMsg> text) =>
        CurrentUi.Format(provider, ref text);

    /// <inheritdoc cref="Ui{TMsg}.IsDragOver(TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool IsDragOver(TMsg dropMessage) => CurrentUi.IsDragOver(dropMessage);

    /// <inheritdoc cref="Ui{TMsg}.DropSlot(TMsg, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected int DropSlot(TMsg dropMessage, int home) => CurrentUi.DropSlot(dropMessage, home);
}
