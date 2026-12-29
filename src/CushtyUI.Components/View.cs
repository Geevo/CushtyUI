using System.Runtime.CompilerServices;

namespace CushtyUI;

/// <summary>
/// A <see cref="UiView{TMsg}"/> with bare-call shorthands forwarded to <see cref="UiView{TMsg}.CurrentUi"/> for
/// <c>CushtyUI.Components</c> widgets.
/// </summary>
public abstract partial class View<TMsg> : UiView<TMsg> where TMsg : struct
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
/// A <see cref="UiView"/> using <see cref="Command"/> with bare-call shorthands for <c>CushtyUI.Components</c> widgets.
/// </summary>
public abstract partial class View : UiView
{
    /// <inheritdoc cref="App.Ask"/>
    protected Task<bool> Ask(string title, string text, string confirmLabel, ButtonKind kind = ButtonKind.Primary) =>
        RunningApp is App app
            ? app.Ask(title, text, confirmLabel, kind)
            : throw new InvalidOperationException("Ask needs the window's app to be an App.");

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
/// A page of an app: a view the app places where it shows one page at a time, its <c>Render</c> usually one
/// <c>Content("Title")</c> round what it shows, which names the window after it. A <see cref="View"/> in all but
/// its name, which says what it is.
/// </summary>
public abstract class Page : View
{
}
