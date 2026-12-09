using System.Runtime.CompilerServices;

namespace GpuCs.UI;

/// <summary>
/// A <see cref="UiApp{TMsg}"/> with bare-call shorthands forwarded to <see cref="UiApp{TMsg}.CurrentUi"/> for
/// <c>GpuCs.Components</c> widgets.
/// </summary>
public abstract partial class ComponentApp<TMsg> : UiApp<TMsg> where TMsg : struct
{
    /// <inheritdoc cref="UiComponents.WindowButtons{TMsg}"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void WindowButtons(
        TitleBarSide side = TitleBarSide.End, bool minimize = true, bool maximize = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") =>
        CurrentUi.WindowButtons(side, minimize, maximize, callerFile, callerLine, callerMember);
}

/// <summary>
/// A <see cref="UiApp"/> using <see cref="Command"/> with bare-call shorthands for <c>GpuCs.Components</c> widgets.
/// </summary>
public abstract partial class ComponentApp : UiApp
{
    /// <inheritdoc cref="UiComponents.WindowButtons{TMsg}"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void WindowButtons(
        TitleBarSide side = TitleBarSide.End, bool minimize = true, bool maximize = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") =>
        CurrentUi.WindowButtons(side, minimize, maximize, callerFile, callerLine, callerMember);
}
