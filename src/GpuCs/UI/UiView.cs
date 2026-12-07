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

    /// <summary>The resolved theme colours for this render pass.</summary>
    protected Theme Colors => CurrentUi.Theme;

    /// <summary>The window's root element.</summary>
    protected Element<TMsg> Root => CurrentUi.Root;

    /// <summary>The monotonic clock time of this render pass, in seconds.</summary>
    protected double Now => CurrentUi.Now;

    /// <summary>The system text scale factor.</summary>
    protected float TextScale => CurrentUi.TextScale;

    /// <summary>Whether the window uses a custom (chromeless) frame.</summary>
    protected bool CustomFrame => CurrentUi.CustomFrame;

    /// <summary>Whether dragging files out to other applications is supported on this platform.</summary>
    protected bool CanDragOut => CurrentUi.CanDragOut;

    /// <summary>Where the last context menu was requested, in logical pixels.</summary>
    protected Vector2 ContextPoint => CurrentUi.ContextPoint;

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

    /// <summary>Renders a child view into the current builder.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void Show(UiView<TMsg> view) => view.Render(CurrentUi);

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

    /// <inheritdoc cref="Ui{TMsg}.Shortcut(int, KeyModifiers, TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void Shortcut(int key, KeyModifiers modifiers, TMsg message) =>
        CurrentUi.Shortcut(key, modifiers, message);

    /// <inheritdoc cref="Ui{TMsg}.OnFileDrag(TMsg, TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void OnFileDrag(TMsg enter, TMsg leave) => CurrentUi.OnFileDrag(enter, leave);

    /// <inheritdoc cref="Ui{TMsg}.Format(ref UiTextHandler{TMsg})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected ReadOnlySpan<char> Format([InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text) =>
        CurrentUi.Format(ref text);

    /// <inheritdoc cref="Ui{TMsg}.Format(IFormatProvider?, ref UiTextHandler{TMsg})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected ReadOnlySpan<char> Format(
        IFormatProvider? provider,
        [InterpolatedStringHandlerArgument("", "provider")] ref UiTextHandler<TMsg> text) =>
        CurrentUi.Format(provider, ref text);

    /// <inheritdoc cref="Ui{TMsg}.IsDragOver(TMsg)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool IsDragOver(TMsg dropMessage) => CurrentUi.IsDragOver(dropMessage);

    /// <inheritdoc cref="Ui{TMsg}.DropSlot(TMsg, int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected int DropSlot(TMsg dropMessage, int home) => CurrentUi.DropSlot(dropMessage, home);

    /// <inheritdoc cref="Ui{TMsg}.WindowButtons(TitleBarSide, bool, bool, string, int, string)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void WindowButtons(
        TitleBarSide side = TitleBarSide.End, bool minimize = true, bool maximize = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") =>
        CurrentUi.WindowButtons(side, minimize, maximize, callerFile, callerLine, callerMember);
}
