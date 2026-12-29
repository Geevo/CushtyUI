using System.ComponentModel;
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
    private OpenQuestions? _questions;

    /// <summary>
    /// Asks before doing something, for an <c>async</c> command to await: a dialog with a button saying
    /// <paramref name="confirmLabel"/> and a Cancel button, true if the user pressed the first,
    /// <c>if (await Ask("Remove Milk?", "It can't be undone.", "Remove")) { ... }</c>. Cancel and Escape give false.
    /// <see cref="ButtonKind.Destructive"/> as <paramref name="kind"/> is for what can't be undone: Enter then cancels.
    /// Several asked at once show one after another. A window closed with it open never answers it.
    /// </summary>
    protected internal Task<bool> Ask(
        string title, string text, string confirmLabel, ButtonKind kind = ButtonKind.Primary)
    {
        _questions ??= new OpenQuestions();
        Task<bool> answer = _questions.Ask(title, text, confirmLabel, kind);
        Invalidate();
        return WaitingOnUser(answer);
    }

    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected override void RenderOver() => _questions?.Render(CurrentUi);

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
