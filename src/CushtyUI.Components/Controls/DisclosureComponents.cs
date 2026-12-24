using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

public static partial class UiComponents
{
    private const string NoticeCloseKey = "cushtyui.notice.close";

    private static readonly VectorPath ChevronRightIcon =
        VectorPath.Parse("M10 7l5 5-5 5").WithStroke(2, LineCap.Round, LineJoin.Round).Directional();
    private static readonly VectorPath InfoIcon =
        VectorPath.Parse("M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18zM12 11v5M12 7.6v.4")
            .WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath SuccessIcon =
        VectorPath.Parse("M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18zM8 12.2l2.8 2.8 5.2-5.6")
            .WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath WarningIcon =
        VectorPath.Parse("M12 3.5l9.5 16.5h-19zM12 10v4.5M12 17.4v.2").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath ErrorIcon =
        VectorPath.Parse("M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18zM9 9l6 6M15 9l-6 6")
            .WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath CloseIcon =
        VectorPath.Parse("M7 7l10 10M17 7l-10 10").WithStroke(2, LineCap.Round, LineJoin.Round);

    private const string NoticeTextKey = "cushtyui.notice.text";

    // What a child of an accordion, a banner of the page's own words and a banner's close button are known by.
    private static readonly object AccordionTag = new();
    private static readonly object OwnWordsTag = new();
    private static readonly object NoticeCloseTag = new();

    private const float ToastWidth = 360;    // less when the window is narrower
    private const float ToastShadowRoom = 10;
    private const float ToastMargin = 6;     // and the slots' room for their shadows: the cards end 16 px from an edge
    private const float ToastTopRoom = 8;    // a slot's top is 2 px, not its shadows' 10, so a top stack's moves down 8

    private static VectorPath NoticeIcon(NoticeKind kind) => kind switch
    {
        NoticeKind.Success => SuccessIcon,
        NoticeKind.Warning => WarningIcon,
        NoticeKind.Error => ErrorIcon,
        _ => InfoIcon,
    };

    private static ColorF NoticeFill<TMsg>(Ui<TMsg> ui, NoticeKind kind) where TMsg : struct =>
        ColorF.Over(ui.Theme.Surface, ui.NoticeColor(kind) with { A = ui.Theme.IsDark ? 0.16f : 0.10f });

    /// <summary>
    /// Opens an expander (<c>using (Expander(open, toggle, "Title")) { ... }</c>): a header button with a rotating
    /// chevron and a collapsible body. Describe the body's content inside the <c>using</c> block every pass (open or
    /// closed); disposing closes both the body and the expander.
    /// </summary>
    private static Element<TMsg> ExpanderCore<TMsg>(
        Ui<TMsg> ui,
        bool open,
        TMsg toggle,
        ReadOnlySpan<char> title,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        OpenContainer parent = ui.Parent;
        bool inAccordion = ReferenceEquals(parent.Tag, AccordionTag);
        // In an accordion, a rule between sections.
        if (inAccordion && parent.ChildCount > 0)
        {
            ui.Box().Height(1).FillWidth().Fill(theme.Border).Role(Role.Decoration);
        }

        Element<TMsg> outer = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Animate(theme.Spring);
        ui.Open(outer); // closed with the body, when the app's using on it is disposed

        Element<TMsg> header = ui.Box(id: "cushtyui.expander.header")
            .Direction(Axis.Row)
            .FillWidth()
            .Gap(8)
            .AlignItems(Align.Center)
            .PadX(inAccordion ? 12 : 8).PadY(inAccordion ? 10 : 6)
            .HoverFill(theme.Hover)
            .PressedFill(theme.Pressed)
            .OnClick(toggle)
            .Role(Role.Button)
            .MainPart()
            .Expanded(open);
        if (!inAccordion)
        {
            header.Radius(theme.Radius);
        }

        // Its chevron points along the line, then turns to point down: clockwise, or the other way right to left.
        float openTurn = AppLanguage.IsRightToLeft ? -90 : 90;
        using (ui.Open(header))
        {
            ui.Icon(ChevronRightIcon, id: 1).Size(16, 16).TextColor(theme.MutedText).Rotate(open ? openTurn : 0)
                .Role(Role.Decoration);
            ui.Text(title, id: 2).Grow().Bold().Wrap();
        }

        // The clip springs between no height and the body's; the body keeps its own size inside it.
        Element<TMsg> clip = ui.Box(id: "cushtyui.expander.clip").Direction(Axis.Column).FillWidth().Clip();
        if (!open)
        {
            clip.Height(0).Opacity(0).Inert();
        }

        ui.Open(clip);
        Element<TMsg> body = ui.Box(id: "cushtyui.expander.body")
            .Direction(Axis.Column)
            .FillWidth()
            .Gap(8)
            .Pad(new Edges(inAccordion ? 36 : 32, 4, inAccordion ? 12 : 8, inAccordion ? 12 : 8))
            .ForwardKeyTo(outer)
            .ClosesOuter(outer);
        return body;
    }

    /// <summary>
    /// Opens a bordered accordion (<c>using (Accordion()) { ... }</c>) holding
    /// <see cref="ExpanderCore{TMsg}">Expander</see> sections separated by rules.
    /// </summary>
    private static Element<TMsg> AccordionCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Border(1, theme.Border)
            .Radius(theme.Radius)
            .Clip()
            .Animate(theme.Spring)
            .Fill(theme.Surface)
            .Tag(AccordionTag);
    }

    /// <summary>
    /// A message in the page that stays until the app drops it: <paramref name="kind"/> gives its icon and colour
    /// (info, success, warning, error) and <paramref name="text"/> is what it says.
    /// </summary>
    private static Element<TMsg> BannerCore<TMsg>(
        Ui<TMsg> ui,
        NoticeKind kind,
        ReadOnlySpan<char> text,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildBanner(ui, kind, text, default, hasClose: false, ownWords: false, callerFile, callerLine, callerMember);

    /// <summary>
    /// A message in the page that stays until the app drops it: <paramref name="kind"/> gives its icon and colour
    /// (info, success, warning, error), <paramref name="text"/> is what it says, and its Dismiss button runs
    /// <paramref name="close"/>.
    /// </summary>
    private static Element<TMsg> BannerCore<TMsg>(
        Ui<TMsg> ui,
        NoticeKind kind,
        ReadOnlySpan<char> text,
        TMsg close,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildBanner(ui, kind, text, close, hasClose: true, ownWords: false, callerFile, callerLine, callerMember);

    /// <summary>
    /// A message in the page that stays until the app drops it: <paramref name="kind"/> gives its icon and colour
    /// (info, success, warning, error). Its words, and any buttons, go in its <c>using</c>.
    /// </summary>
    private static Element<TMsg> BannerCore<TMsg>(
        Ui<TMsg> ui,
        NoticeKind kind,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildBanner(ui, kind, default, default, hasClose: false, ownWords: true, callerFile, callerLine, callerMember);

    /// <summary>
    /// A message in the page that stays until the app drops it: <paramref name="kind"/> gives its icon and colour
    /// (info, success, warning, error). Its words, and any buttons, go in its <c>using</c>, and its Dismiss button runs
    /// <paramref name="close"/>.
    /// </summary>
    private static Element<TMsg> BannerCore<TMsg>(
        Ui<TMsg> ui,
        NoticeKind kind,
        TMsg close,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildBanner(ui, kind, default, close, hasClose: true, ownWords: true, callerFile, callerLine, callerMember);

    /// <summary>
    /// Opens a banner for the children in its <c>using</c> block. Supply <paramref name="text"/> to show it
    /// before the actions, or leave it empty and describe the banner's words as the first child. An optional
    /// <paramref name="close"/> message adds a Dismiss button after the actions.
    /// </summary>
    private static Element<TMsg> BannerWithContentCore<TMsg>(
        Ui<TMsg> ui,
        NoticeKind kind,
        ReadOnlySpan<char> text = default,
        TMsg? close = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildBanner(
            ui, kind, text, close.GetValueOrDefault(), close.HasValue, text.IsEmpty, callerFile, callerLine,
            callerMember);

    private static Element<TMsg> BuildBanner<TMsg>(
        Ui<TMsg> ui,
        NoticeKind kind,
        ReadOnlySpan<char> text,
        TMsg close,
        bool hasClose,
        bool ownWords,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct
    {
        ColorF color = ui.NoticeColor(kind);
        Element<TMsg> banner = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .FillWidth()
            .Gap(12)
            .AlignItems(Align.Center)
            .Pad(new Edges(12, 8, hasClose ? 6 : 12, 8))
            .MinHeight(44)
            .Radius(ui.Theme.Radius)
            .Fill(NoticeFill(ui, kind))
            .Border(1, color with { A = 0.45f })
            .Role(kind == NoticeKind.Error ? Role.Alert : Role.Status)
            .OnClose(FinalizeBanner);
        if (ownWords)
        {
            banner.Tag(OwnWordsTag);
        }
        else
        {
            banner.LabelledBy(NoticeTextKey);
        }

        using (ui.Open(banner))
        {
            ui.Icon(NoticeIcon(kind), id: "cushtyui.notice.icon").Size(20, 20).TextColor(color).Role(Role.Decoration);
            if (!ownWords)
            {
                ui.Text(text, id: NoticeTextKey).Grow().Wrap();
            }

            if (hasClose)
            {
                CloseButton(ui, close).Id(NoticeCloseKey).Tag(NoticeCloseTag);
            }
        }

        return banner;
    }

    // The close button goes after the actions the page added, and in a banner of the page's own words, the first thing
    // the page put in it names the banner and takes the room the actions leave.
    private static void FinalizeBanner<TMsg>(Ui<TMsg> ui, Element<TMsg> banner) where TMsg : struct
    {
        Element<TMsg>? close = null;
        Element<TMsg>? last = null;
        for (Element<TMsg>? child = banner.FirstChild; child != null; child = child.Value.NextSibling)
        {
            last = child;
            if (ReferenceEquals(child.Value.TagObject, NoticeCloseTag))
            {
                close = child;
            }
        }

        if (close is { } button && last is { } end)
        {
            button.MoveAfter(end);
        }

        Element<TMsg>? words = banner.FirstChild?.NextSibling; // after the icon
        bool pagesWords = ReferenceEquals(banner.TagObject, OwnWordsTag)
            && words != null
            && !ReferenceEquals(words.Value.TagObject, NoticeCloseTag);
        if (pagesWords)
        {
            words!.Value.GrowUnlessSized().NamesParent();
        }
    }

    private static Element<TMsg> CloseButton<TMsg>(Ui<TMsg> ui, TMsg close) where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> button = ui.Box(role: Role.Button, label: CushtyWords.Dismiss)
            .Size(28, 28)
            .Center()
            .Radius(theme.Radius)
            .HoverFill(theme.Hover)
            .PressedFill(theme.Pressed)
            .OnClick(close);
        using (ui.Open(button))
        {
            ui.Icon(CloseIcon).Size(16, 16).TextColor(theme.MutedText);
        }

        return button;
    }

    /// <summary>
    /// The toasts in <paramref name="state"/>, stacked in the window's bottom right corner, or the one a chained
    /// <c>Pin</c> names: <c>.Pin(Align.End, Align.Start, 0, 96)</c> is the top right, 96 px down.
    /// </summary>
    private static Element<TMsg> ToastsCore<TMsg>(
        Ui<TMsg> ui,
        ToastState state,
        TMsg changed,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        // The newest is last in any corner, so a toast coming in moves no other.
        float width = MathF.Min(ToastWidth, MathF.Max(0, ui.Width - 32)) + (2 * ToastShadowRoom);
        Element<TMsg> stack = ui.Box(
                role: Role.Group,
                label: CushtyWords.Notifications,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Column)
            .Width(width)
            .Animate(ui.Theme.Spring)
            .PadTop(state.Count > 0 ? ToastTopRoom : 0)
            .OverWindow(ToastMargin)
            .Pin(Align.End, Align.End)
            .FocusKey(new KeyChord(Keys.F6), last: true)
            .Control(state, changed);
        using (ui.Open(stack))
        {
            for (int i = state.FirstVisibleIndex; i < state.Count; i++)
            {
                RenderToast(ui, state, i, changed);
            }
        }

        return stack;
    }

    private static void RenderToast<TMsg>(Ui<TMsg> ui, ToastState state, int index, TMsg changed) where TMsg : struct
    {
        Theme theme = ui.Theme;
        Toast toast = state.GetToast(index);
        ColorF color = ui.NoticeColor(toast.Kind);
        Element<TMsg> slot = ui.Box(id: toast.Id)
            .Direction(Axis.Column)
            .FillWidth()
            .Pad(ToastShadowRoom).PadTop(2)
            .Clip();
        if (state.IsLeaving(index))
        {
            slot.Height(0).Opacity(0).Inert();
        }
        else if (!state.HasEntered(index))
        {
            slot.Opacity(0).Translate(0, 24);
        }

        using (ui.Open(slot))
        {
            Element<TMsg> card = ui.Box(id: 1, role: toast.Kind == NoticeKind.Error ? Role.Alert : Role.Notification)
                .Direction(Axis.Row)
                .FillWidth()
                .Gap(10)
                .AlignItems(Align.Center)
                .PadStart(12).PadEnd(6).PadY(10)
                .Radius(8)
                .Fill(theme.RaisedSurface)
                .HoverFill(theme.RaisedSurface)
                .Border(1, theme.Border)
                .Shadow(0, 2, 8, new ColorF(0, 0, 0, theme.IsDark ? 0.4f : 0.14f))
                .LabelledBy(NoticeTextKey);
            using (ui.Open(card))
            {
                ui.Icon(NoticeIcon(toast.Kind), id: "cushtyui.notice.icon")
                    .Size(20, 20)
                    .TextColor(color)
                    .Role(Role.Decoration);
                ui.Text(toast.Text, id: NoticeTextKey).Grow().Wrap();
                if (toast.Action is { } action)
                {
                    ui.Text(action, id: "cushtyui.toast.action", role: Role.Button)
                        .PadX(10).PadY(5)
                        .Radius(theme.Radius)
                        .Bold()
                        .TextColor(theme.AccentText)
                        .HoverFill(theme.Hover)
                        .PressedFill(theme.Pressed)
                        .OnClick(changed)
                        .ClickPart(ToastState.ActionPart(toast.Id));
                }

                CloseButton(ui, changed)
                    .Id(NoticeCloseKey)
                    .ClickPart(ToastState.ClosePart(toast.Id));
            }
        }
    }
}
