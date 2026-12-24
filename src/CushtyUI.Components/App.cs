using System.Runtime.CompilerServices;

namespace CushtyUI;

/// <summary>
/// A <see cref="UiApp{TMsg}"/> with bare-call shorthands forwarded to <see cref="UiApp{TMsg}.CurrentUi"/> for
/// <c>CushtyUI.Components</c> widgets.
/// </summary>
public abstract partial class App<TMsg> : UiApp<TMsg> where TMsg : struct
{
    /// <inheritdoc cref="UiComponents.WindowButtons{TMsg}"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void WindowButtons(
        TitleBarSide side = TitleBarSide.End, bool minimize = true, bool maximize = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") =>
        CurrentUi.WindowButtons(side, minimize, maximize, callerFile, callerLine, callerMember);

    /// <summary>
    /// Shows an element a search found (<see cref="SearchHit.Element"/>), its view placed by the same command: scrolls
    /// it to the middle of what scrolls it and lights it with a glow of the accent that fades after a moment.
    /// </summary>
    protected void Reveal(ElementLocator element)
    {
        ScrollIntoView(element);
        Highlight(element, UiComponents.FoundGlow(Colors), UiComponents.FoundSeconds);
    }
}

/// <summary>
/// A <see cref="UiApp"/> using <see cref="Command"/> with bare-call shorthands for <c>CushtyUI.Components</c> widgets.
/// </summary>
public abstract partial class App : UiApp
{
    /// <inheritdoc cref="UiComponents.WindowButtons{TMsg}"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void WindowButtons(
        TitleBarSide side = TitleBarSide.End, bool minimize = true, bool maximize = true,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") =>
        CurrentUi.WindowButtons(side, minimize, maximize, callerFile, callerLine, callerMember);

    /// <summary>
    /// Shows an element a search found (<see cref="SearchHit.Element"/>), its view placed by the same command: scrolls
    /// it to the middle of what scrolls it and lights it with a glow of the accent that fades after a moment.
    /// </summary>
    protected void Reveal(ElementLocator element)
    {
        ScrollIntoView(element);
        Highlight(element, UiComponents.FoundGlow(Colors), UiComponents.FoundSeconds);
    }
}
