using System.Runtime.CompilerServices;
using GpuCs.Imaging;

namespace GpuCs.UI;

// Expanders and accordions: a header button that opens and shuts a body, which springs open and shut.
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// An expander: a header button with a chevron and <paramref name="title"/>, and under it a body that is shown
    /// while
    /// <paramref name="open"/>. Clicking the header, or Space or Enter on it, delivers <paramref name="toggle"/>; the
    /// app flips its flag. The chevron turns and the body's height springs open and shut, clipped; a shut body takes no
    /// input and is left out of the semantic tree, but its elements live on (a text field keeps its caret). The header
    /// reads as a button that is expanded or collapsed. Returns the body: <c>Begin()</c> it and describe the content
    /// inside, every pass, open or not (disposing it closes the expander too).
    /// Elements after the expander slide only if their parent animates (as <see cref="Accordion"/> does).
    /// </summary>
    /// <example><code>
    /// using (ui.Expander(state.Advanced, Msg.ToggleAdvanced, "Advanced").Begin())
    ///     ui.Checkbox(state.Proxy, Msg.ToggleProxy, "Use a proxy");
    /// </code></example>
    private Element<TMsg> ExpanderCore(
        bool open, TMsg toggle, ReadOnlySpan<char> title, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ref ElementDesc<TMsg> parent = ref Items[_stack[_depth - 1]];
        bool inAccordion = parent.Part == ControlPart.Accordion;
        // In an accordion, a rule between sections.
        if (inAccordion && parent.LastChild >= 0)
        {
            BoxCore().Height(1).FillWidth().Fill(Theme.Border).Role(Role.Decoration);
        }

        Element<TMsg> outer = ColumnCore().FillWidth().Animate(Theme.Spring);
        Items[outer.Index].Part = ControlPart.Expander;
        Push(outer.Index); // closed with the body, when the app's Begin() on it is disposed

        Element<TMsg> header = RowCore().Key("gpu-cs.expander.header").FillWidth().Gap(8).AlignItems(Align.Center)
            .Padding(inAccordion ? 12 : 8, inAccordion ? 10 : 6)
            .HoverFill(Theme.Hover).PressedFill(Theme.Pressed).OnClick(toggle).Role(Role.Button);
        if (!inAccordion)
        {
            header.Radius(Theme.Radius);
        }

        ref ElementDesc<TMsg> headerDesc = ref Items[header.Index];
        headerDesc.Part = ControlPart.ExpanderHeader;
        headerDesc.Expanded = open;
        using (header.Begin())
        {
            Icon(ChevronRightIcon).Key(1).Size(16, 16).TextColor(Theme.MutedText).Rotate(open ? 90 : 0)
                .Role(Role.Decoration);
            Text(title).Key(2).Grow().Bold();
        }

        // The clip springs between no height and the body's; the body keeps its own size inside it.
        Element<TMsg> clip = ColumnCore().Key("gpu-cs.expander.clip").FillWidth().Clip();
        if (!open)
        {
            clip.Height(0).Opacity(0);
            Items[clip.Index].Inert = true;
        }

        Push(clip.Index);
        Element<TMsg> body = ColumnCore().Key("gpu-cs.expander.body").FillWidth().Gap(8)
            .Padding(new Edges(inAccordion ? 36 : 32, 4, inAccordion ? 12 : 8, inAccordion ? 12 : 8));
        Items[body.Index].Part = ControlPart.ExpanderBody;
        Items[body.Index].KeyTo = outer.Index + 1;
        return body;
    }

    /// <summary>
    /// A bordered column of <see cref="Expander"/>s with rules between them, whose sections slide as one opens or
    /// shuts. Which sections are open is the app's: to keep at most one open, open the one whose index the app keeps
    /// and have each toggle set it (or clear it when that one is toggled again).
    /// </summary>
    private Element<TMsg> AccordionCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = ColumnCore().FillWidth().Border(1, Theme.Border).Radius(Theme.Radius).Clip()
            .Animate(Theme.Spring).Fill(Theme.Surface);
        Items[element.Index].Part = ControlPart.Accordion;
        return element;
    }
}

/// <summary>
/// What a <see cref="Ui{TMsg}.Banner"/> or toast tells: its colour, its icon and how it is announced.
/// </summary>
public enum NoticeKind : byte
{
    /// <summary>Information, in the accent colour; read politely.</summary>
    Info,
    /// <summary>Something done; read politely.</summary>
    Success,
    /// <summary>Something that asks for care; read politely.</summary>
    Warning,
    /// <summary>Something that went wrong: read at once, as an alert. An error toast doesn't time out.</summary>
    Error,
    /// <summary>Neither good nor bad, in the muted text colour: a badge for Away, Draft or Archived.</summary>
    Neutral,
}

// Banners: a coloured strip with an icon, the text, the app's actions and an optional close button.
public sealed partial class Ui<TMsg>
{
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

    internal const string NoticeTextKey = "gpu-cs.notice.text";

    /// <summary>The colour of a notice of <paramref name="kind"/> in the current theme.</summary>
    public ColorF NoticeColor(NoticeKind kind) => kind switch
    {
        NoticeKind.Success => Theme.Success,
        NoticeKind.Warning => Theme.Warning,
        NoticeKind.Error => Theme.Error,
        NoticeKind.Neutral => Theme.MutedText,
        _ => Theme.Accent,
    };

    private static VectorPath NoticeIcon(NoticeKind kind) => kind switch
    {
        NoticeKind.Success => SuccessIcon,
        NoticeKind.Warning => WarningIcon,
        NoticeKind.Error => ErrorIcon,
        _ => InfoIcon,
    };

    // The surface tinted with a notice's colour.
    private ColorF NoticeFill(NoticeKind kind)
        => Over(Theme.Surface, NoticeColor(kind) with { A = Theme.IsDark ? 0.16f : 0.10f });

    /// <summary>
    /// A banner across its parent: an icon and <paramref name="text"/> in <paramref name="kind"/>'s colour. Read as a
    /// status (an alert for <see cref="NoticeKind.Error"/>), announced when it appears without taking the focus.
    /// <c>Begin()</c> it to add actions (buttons) after the text.
    /// </summary>
    private Element<TMsg> BannerCore(
        NoticeKind kind, ReadOnlySpan<char> text, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Banner(kind, text, default, hasClose: false);
    }

    /// <summary>
    /// A banner with a close button at its end that delivers <paramref name="close"/>; the app stops describing it.
    /// </summary>
    private Element<TMsg> BannerCore(
        NoticeKind kind, ReadOnlySpan<char> text, TMsg close, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Banner(kind, text, close, hasClose: true);
    }

    /// <summary>
    /// A banner whose words are the page's own: <c>Begin()</c> it and describe them first, a
    /// <c>Paragraph</c> with a bold title (<c>Span("Couldn't open notes.zip.", bold: true)</c>) or a link, then any
    /// actions. The first thing in it takes the room the actions leave, and names the banner for a screen reader.
    /// </summary>
    private Element<TMsg> BannerCore(
        NoticeKind kind, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Banner(kind, default, default, hasClose: false, ownWords: true);
    }

    /// <summary>
    /// A banner whose words are the page's own (see <see cref="BannerCore(NoticeKind, string, int, string)"/>), with
    /// a close button at its end that delivers <paramref name="close"/>.
    /// </summary>
    private Element<TMsg> BannerCore(
        NoticeKind kind, TMsg close, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Banner(kind, default, close, hasClose: true, ownWords: true);
    }

    private Element<TMsg> Banner(
        NoticeKind kind, ReadOnlySpan<char> text, TMsg close, bool hasClose, bool ownWords = false)
    {
        ColorF color = NoticeColor(kind);
        Element<TMsg> banner = RowCore().FillWidth().Gap(12).AlignItems(Align.Center)
            .Padding(new Edges(12, 8, hasClose ? 6 : 12, 8)).MinHeight(44).Radius(Theme.Radius).Fill(NoticeFill(kind))
            .Border(1, color with { A = 0.45f }).Role(kind == NoticeKind.Error ? Role.Alert : Role.Status);
        if (!ownWords)
        {
            banner.LabelledBy(NoticeTextKey);
        }

        Items[banner.Index].Part = ControlPart.Banner;
        using (banner.Begin())
        {
            Icon(NoticeIcon(kind)).Key("gpu-cs.notice.icon").Size(20, 20).TextColor(color).Role(Role.Decoration);
            if (!ownWords)
            {
                Text(text).Key(NoticeTextKey).Grow().Wrap();
            }

            if (hasClose)
            {
                CloseButton(close).Key("gpu-cs.notice.close");
            }
        }

        return banner;
    }

    /// <summary>
    /// A small pill of <paramref name="text"/> tinted with <paramref name="kind"/>'s colour, its text readable on the
    /// page or a card: a status in a table cell or beside a name (Active, Pending, Failed, Away). It keeps its own
    /// width wherever it is put, a table cell or a stretching column included. Read as its text.
    /// </summary>
    private Element<TMsg> BadgeCore(
        ReadOnlySpan<char> text, NoticeKind kind = NoticeKind.Info, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ColorF color = NoticeColor(kind), fill = color with { A = Theme.IsDark ? 0.2f : 0.13f };
        // The outer row takes what its parent gives (a table's column, a column's width); the pill inside keeps its
        // own.
        Element<TMsg> badge = RowCore().AlignItems(Align.Center);
        using (badge.Begin())
        using (
            RowCore().Key(1).Gap(6).AlignItems(Align.Center).Padding(8, 2).MinHeight(20).Radius(10).Fill(fill).Begin())
        {
            BoxCore().Key(1).Size(6, 6).Radius(3)
                .Fill(color.ReadableOn(Theme.Surface, 3).ReadableOn(Theme.Background, 3)).Role(Role.Decoration);
            Text(text).Key(2).FontSize(Theme.FontSize - 2).Bold().TextColor(Theme.Readable(color, fill));
        }

        return badge;
    }

    private Element<TMsg> CloseButton(TMsg close)
    {
        Element<TMsg> button = BoxCore().Size(28, 28).Center().Radius(Theme.Radius).HoverFill(Theme.Hover)
            .PressedFill(Theme.Pressed).OnClick(close).Role(Role.Button).Label("Dismiss");
        Items[button.Index].Part = ControlPart.BannerClose;
        using (button.Begin())
        {
            Icon(CloseIcon).Size(16, 16).TextColor(Theme.MutedText);
        }

        return button;
    }

    // Moves a banner's close button after the actions the app added; in a banner of the page's own words, the first
    // thing the page put in it takes the room the actions leave.
    private void CloseLast(int banner)
    {
        ref ElementDesc<TMsg> bannerDesc = ref Items[banner];
        if (bannerDesc.LabelledBy == 0)
        {
            int words = Items[bannerDesc.FirstChild].NextSibling; // after the icon
            while (words >= 0 && Items[words].Part == ControlPart.BannerClose)
            {
                words = Items[words].NextSibling;
            }

            if (words >= 0 && Items[words].Layout.Grow == 0 && Items[words].Layout.Width.Kind == SizeKind.Auto)
            {
                Items[words].Layout.Grow = 1;
                Items[words].Layout.Shrink = true;
            }
        }

        int previous = -1;
        for (int child = bannerDesc.FirstChild; child >= 0; previous = child, child = Items[child].NextSibling)
        {
            if (Items[child].Part != ControlPart.BannerClose)
            {
                continue;
            }

            if (Items[child].NextSibling < 0)
            {
                return; // already last
            }

            if (previous < 0)
            {
                bannerDesc.FirstChild = Items[child].NextSibling;
            }
            else
            {
                Items[previous].NextSibling = Items[child].NextSibling;
            }

            Items[bannerDesc.LastChild].NextSibling = child;
            Items[child].NextSibling = -1;
            bannerDesc.LastChild = child;
            return;
        }
    }
}

// Toasts: notices stacked in the window's corner that time out.
public sealed partial class Ui<TMsg>
{
    /// <summary>Width of a toast (logical px), less when the window is narrower.</summary>
    public const float ToastWidth = 360;

    private const float ToastShadowRoom = 10;

    /// <summary>
    /// The toasts in <paramref name="state"/>, stacked up from the window's bottom right corner, newest at the bottom.
    /// Describe it last in the root, every pass. A new toast springs in and pushes the others up; one that closes or
    /// times out shrinks away. Each has its kind's icon, its text, its action button if it has one, and a close button.
    /// Their time stops while the pointer is over the stack or the focus is in it. F6 moves the focus to the newest
    /// toast and back. Each toast reads as a notification (an alert for errors), announced when it appears without
    /// taking the focus. An action, a close or a timeout sets <see cref="ToastState.Event"/> and
    /// <see cref="ToastState.Target"/> and delivers <paramref name="changed"/>.
    /// </summary>
    private Element<TMsg> ToastsCore(
        ToastState state, TMsg changed, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        // Each slot has room around its card for the shadow (its clip would cut it): the stack is that much wider.
        Element<TMsg> stack = ColumnCore()
            .Width(MathF.Min(ToastWidth, MathF.Max(0, Width - 32)) + (2 * ToastShadowRoom)).Animate(Theme.Spring)
            .Role(Role.Group).Label("Notifications");
        ref ElementDesc<TMsg> desc = ref Items[stack.Index];
        desc.Overlay = true;
        desc.Layout.Absolute = true;
        desc.Part = ControlPart.Toasts;
        desc.Control = state;
        desc.Click = changed;
        using (stack.Begin())
        {
            for (int i = state.FirstShown(); i < state.Count; i++)
            {
                Toast(state, i, changed);
            }
        }

        return stack;
    }

    private void Toast(ToastState state, int index, TMsg changed)
    {
        ref ToastState.Entry entry = ref state.EntryAt(index);
        Toast toast = entry.Toast;
        ColorF color = NoticeColor(toast.Kind);
        // The slot: it shrinks to nothing as the toast leaves, and the toasts above slide down.
        Element<TMsg> slot = ColumnCore().Key(toast.Id).FillWidth()
            .Padding(new Edges(ToastShadowRoom, 2, ToastShadowRoom, ToastShadowRoom)).Clip();
        ref ElementDesc<TMsg> slotDesc = ref Items[slot.Index];
        slotDesc.Part = ControlPart.Toast;
        slotDesc.Control = state;
        slotDesc.OptionIndex = toast.Id;
        if (entry.Leaving)
        {
            slot.Height(0).Opacity(0);
            slotDesc.Inert = true;
        }
        else if (!entry.Entered)
        {
            slot.Opacity(0).Translate(0, 24); // springs up into place on the next pass
        }

        using (slot.Begin())
        {
            Element<TMsg> card = RowCore().Key(1).FillWidth().Gap(10).AlignItems(Align.Center)
                .Padding(new Edges(12, 10, 6, 10)).Radius(8).Fill(Theme.RaisedSurface).HoverFill(Theme.RaisedSurface)
                .Border(1, Theme.Border).Shadow(0, 2, 8, new ColorF(0, 0, 0, Theme.IsDark ? 0.4f : 0.14f))
                .Role(toast.Kind == NoticeKind.Error ? Role.Alert : Role.Notification).LabelledBy(NoticeTextKey);
            using (card.Begin())
            {
                Icon(NoticeIcon(toast.Kind)).Key("gpu-cs.notice.icon").Size(20, 20).TextColor(color)
                    .Role(Role.Decoration);
                Text(toast.Text).Key(NoticeTextKey).Grow().Wrap();
                if (toast.Action is { } action)
                {
                    Element<TMsg> button = Text(action).Key("gpu-cs.toast.action").Padding(10, 5).Radius(Theme.Radius)
                        .Bold().TextColor(Theme.AccentText).HoverFill(Theme.Hover).PressedFill(Theme.Pressed)
                        .OnClick(changed).Role(Role.Button);
                    ToastPart(button, ControlPart.ToastAction, state, toast.Id);
                }

                Element<TMsg> close = CloseButton(changed).Key("gpu-cs.notice.close");
                ToastPart(close, ControlPart.ToastClose, state, toast.Id);
            }
        }
    }

    private void ToastPart(Element<TMsg> element, ControlPart part, ToastState state, int id)
    {
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.Part = part;
        desc.Control = state;
        desc.OptionIndex = id;
    }
}
