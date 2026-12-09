using System.Runtime.CompilerServices;
using GpuCs.Motion;

namespace GpuCs.UI;

public static partial class UiComponents
{
    /// <summary>
    /// A card: a surface with the theme's border, corners (<see cref="Theme.CardRadius"/>) and shadow, clipping what's
    /// in it. Its children go in a column, or a row with <c>Card(Axis.Row)</c>.
    /// </summary>
    private static Element<TMsg> CardCore<TMsg>(
        Ui<TMsg> ui,
        Axis direction = Axis.Column,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(direction)
            .Radius(theme.CardRadius)
            .Fill(theme.Surface)
            .Border(1, theme.Border)
            .Clip()
            .Shadow(theme.CardShadow);
    }

    /// <summary>
    /// A bar of actions along an edge of what it's in, sliding in from that edge when it appears and out when it
    /// goes: a row, its items centred, on the raised surface with a border on its inner side.
    /// </summary>
    private static Element<TMsg> ActionBarCore<TMsg>(
        Ui<TMsg> ui,
        TransitionEdge edge = TransitionEdge.Bottom,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Edges border = edge switch
        {
            TransitionEdge.Top => new Edges(0, 0, 0, 1),
            TransitionEdge.Left => new Edges(0, 0, 1, 0),
            TransitionEdge.Right => new Edges(1, 0, 0, 0),
            _ => new Edges(0, 1, 0, 0),
        };
        bool across = edge is TransitionEdge.Top or TransitionEdge.Bottom;
        Element<TMsg> bar = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(10)
            .Padding(new Edges(24, 12, 16, 12))
            .AlignItems(Align.Center)
            .Fill(theme.RaisedSurface)
            .Border(border, theme.Border)
            .Transition(Transition.Slide(edge))
            .Role(Role.Group);
        return across ? bar.FillWidth() : bar.FillHeight();
    }
}
