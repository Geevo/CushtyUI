using System.Runtime.CompilerServices;

namespace CushtyUI;

public static partial class UiComponents
{
    /// <summary>
    /// A small pill of <paramref name="text"/> tinted with <paramref name="kind"/>'s colour, its text readable on the
    /// page or a card.
    /// </summary>
    private static Element<TMsg> BadgeCore<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> text,
        NoticeKind kind = NoticeKind.Info,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        ColorF color = ui.NoticeColor(kind);
        ColorF fill = color with { A = theme.IsDark ? 0.2f : 0.13f };
        Element<TMsg> badge = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .AlignItems(Align.Center);
        using (ui.Open(badge))
        using (ui.Row(id: 1).Gap(6).AlignItems(Align.Center).PadX(8).PadY(2).MinHeight(20).Radius(10).Fill(fill))
        {
            ui.Box(id: 1).Size(6, 6).Radius(3)
                .Fill(color.ReadableOn(theme.Surface, 3).ReadableOn(theme.Background, 3))
                .Role(Role.Decoration);
            Element<TMsg> words = ui.Text(text, id: 2).FontSize(theme.FontSize - 2).Bold()
                .TextColor(theme.Readable(color, fill));
            badge.ForwardTextTo(words);
        }

        return badge;
    }
}
