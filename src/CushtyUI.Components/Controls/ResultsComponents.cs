using System.Runtime.CompilerServices;
using CushtyUI.Imaging;

namespace CushtyUI;

public static partial class UiComponents
{
    /// <summary>
    /// A search field and what it found, its keys staying in the field: put the field and a <c>ResultList</c> in it.
    /// Down and Up light a <c>Result</c>, Enter takes it as a click would; see <see cref="ResultsState"/>.
    /// </summary>
    private static Element<TMsg> ResultsCore<TMsg>(
        Ui<TMsg> ui,
        ResultsState state,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        state.Begin();
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Control(state, default);
    }

    /// <summary>The list in <c>Results</c> that its <c>Result</c>s go in: a screen reader's list of options.</summary>
    private static Element<TMsg> ResultListCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Gap(1)
            .Role(Role.ListBox);
    }

    /// <summary>
    /// One thing found, in a <c>ResultList</c>: lit while the keys are on it, <paramref name="open"/> sent when it's
    /// clicked or Enter is pressed in the field. It takes no focus; the field keeps it.
    /// </summary>
    private static Element<TMsg> ResultCore<TMsg>(
        Ui<TMsg> ui,
        ResultsState state,
        ReadOnlySpan<char> text,
        TMsg open,
        VectorPath? icon = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        Theme theme = ui.Theme;
        int index = state.Next();
        bool lit = index == state.Active;
        Element<TMsg> row = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(8)
            .AlignItems(Align.Center)
            .PadX(10).PadY(6)
            .Radius(theme.Radius)
            .Fill(lit ? theme.Selection : ColorF.Transparent)
            .HoverFill(lit ? theme.Selection : theme.Hover)
            .OnClick(open)
            .ClickPart(index)
            .TabIndex(-1)
            .Role(Role.Option, lit)
            .PreserveSelectionFill(lit)
            .Label(text);
        using (ui.Open(row))
        {
            if (icon != null)
            {
                ui.Icon(icon).Size(16, 16).TextColor(lit ? theme.Text : theme.MutedText).Role(Role.Decoration);
            }

            ui.Text(text).Grow().Ellipsis();
        }

        return row;
    }
}
