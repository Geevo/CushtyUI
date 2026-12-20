using System.Numerics;
using System.Runtime.CompilerServices;
using GpuCs.Platform;

namespace GpuCs.UI;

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
    protected Theme Colors => (_ui ?? ((IUiHost<TMsg>)RunningApp).CurrentUi).Theme;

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
    protected float TextScale => CurrentUi.TextScale;

    /// <summary>Whether dragging files out to other applications is supported on this platform.</summary>
    protected bool CanDragOut => _ui != null ? _ui.CanDragOut : Running.CanDragOut;

    /// <summary>Where the last context menu was requested, in logical pixels.</summary>
    protected Vector2 ContextPoint => CurrentUi.ContextPoint;

    /// <summary>The drag in progress, if any: what it carries, how big its source was, where it would land.</summary>
    protected DragState Drag => CurrentUi.Drag;

    /// <summary>Renders this view into <paramref name="ui"/>.</summary>
    public void Render(Ui<TMsg> ui)
    {
        Ui<TMsg>? previous = _ui;
        _ui = ui;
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

    private static UiApp<TMsg> RunningApp => CommandScope.App as UiApp<TMsg>
        ?? throw new InvalidOperationException("A view reaches its app in a command, an Update or a render.");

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

    /// <inheritdoc cref="UiContext.BeginWindowMove"/>
    protected bool BeginWindowMove() => Running.BeginWindowMove();

    /// <inheritdoc cref="UiContext.BeginWindowResize"/>
    protected bool BeginWindowResize(FrameEdge edge) => Running.BeginWindowResize(edge);

    /// <summary>Opens the system's window menu at the pointer. False where the platform has none.</summary>
    protected bool ShowWindowMenu() => RunningApp.ShowWindowMenuAtPointer();

    /// <inheritdoc cref="UiContext.ShowWindowMenu"/>
    protected bool ShowWindowMenu(float x, float y) => Running.ShowWindowMenu(x, y);

    /// <summary>Whether this runs under <c>--headless</c> or in a test, with no desktop to open a file manager on.
    /// </summary>
    protected bool IsHeadless => Running.IsHeadless;

    /// <summary>Puts <paramref name="text"/> on the clipboard.</summary>
    protected void SetClipboard(ReadOnlySpan<char> text) => Running.SetClipboardText(text);

    /// <summary>Puts <paramref name="text"/> on the clipboard with <paramref name="html"/> beside it, for an app
    /// that pastes formatting.</summary>
    protected void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        Running.TextInput?.SetClipboard(text, html);

    /// <summary>The text on the clipboard, empty when there is none.</summary>
    protected string ClipboardText() => Running.ClipboardText();

    /// <inheritdoc cref="UiContext.OpenWindow"/>
    protected AppWindow OpenWindow(AppBase app, WindowOptions? options = null) => Running.OpenWindow(app, options);

    /// <inheritdoc cref="UiContext.CloseWindow"/>
    protected void CloseWindow() => Running.CloseWindow();

    /// <inheritdoc cref="UiContext.OpenUrl"/>
    protected bool OpenUrl(string url) => Running.OpenUrl(url);

    /// <inheritdoc cref="UiContext.Quit"/>
    protected void Quit() => Running.Quit();

    /// <inheritdoc cref="UiApp{TMsg}.Focus(string)"/>
    protected void Focus(string id) => RunningApp.Focus(id);

    /// <inheritdoc cref="UiApp{TMsg}.Focus(int)"/>
    protected void Focus(int id) => RunningApp.Focus(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollIntoView(string)"/>
    protected void ScrollIntoView(string id) => RunningApp.ScrollIntoView(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollIntoView(ElementLocator)"/>
    protected void ScrollIntoView(ElementLocator element) => RunningApp.ScrollIntoView(element);

    /// <inheritdoc cref="UiApp{TMsg}.Highlight(ElementLocator, BoxShadow, double)"/>
    protected void Highlight(ElementLocator element, BoxShadow glow, double seconds) =>
        RunningApp.Highlight(element, glow, seconds);

    /// <inheritdoc cref="UiApp{TMsg}.Index(UiView{TMsg}, SearchIndex, int)"/>
    protected void Index(UiView<TMsg> view, SearchIndex into, int group) => RunningApp.Index(view, into, group);

    /// <inheritdoc cref="UiApp{TMsg}.SelectAllText(string)"/>
    protected void SelectAllText(string id) => RunningApp.SelectAllText(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollToRow(string, int)"/>
    protected void ScrollToRow(string listId, int row) => RunningApp.ScrollToRow(listId, row);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollToRow(string, int)"/>
    protected void ScrollToRow(string listId, int row, bool centred) => RunningApp.ScrollToRow(listId, row, centred);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollOffsetOf(string)"/>
    protected Vector2 ScrollOffsetOf(string id) => RunningApp.ScrollOffsetOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollRangeOf(string)"/>
    protected Vector2 ScrollRangeOf(string id) => RunningApp.ScrollRangeOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.ScrollTo(string, float, float)"/>
    protected void ScrollTo(string id, float y, float x = float.NaN) => RunningApp.ScrollTo(id, y, x);

    /// <inheritdoc cref="UiApp{TMsg}.BoundsOf(string)"/>
    protected RectF BoundsOf(string id) => RunningApp.BoundsOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.BoundsOf(int)"/>
    protected RectF BoundsOf(int id) => RunningApp.BoundsOf(id);

    /// <inheritdoc cref="UiApp{TMsg}.PointerIsIn(string)"/>
    protected bool PointerIsIn(string id) => RunningApp.PointerIsIn(id);

    /// <inheritdoc cref="UiApp{TMsg}.PointerIsIn(int)"/>
    protected bool PointerIsIn(int id) => RunningApp.PointerIsIn(id);

    /// <inheritdoc cref="UiApp{TMsg}.FocusIsIn(string)"/>
    protected bool FocusIsIn(string id) => RunningApp.FocusIsIn(id);

    /// <inheritdoc cref="UiApp{TMsg}.FocusIsIn(int)"/>
    protected bool FocusIsIn(int id) => RunningApp.FocusIsIn(id);

    /// <inheritdoc cref="UiApp{TMsg}.Modifiers"/>
    protected KeyModifiers Modifiers => RunningApp.Modifiers;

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
