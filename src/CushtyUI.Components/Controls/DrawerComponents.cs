using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

public static partial class UiComponents
{
    // A panel at the start of a window, its edge a line: the drawer, open or closed, mirrored right to left.
    private static readonly VectorPath DrawerIcon = VectorPath.Parse(
            "M5 4.5h14a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-11a2 2 0 0 1 2-2zM9.5 4.5v15")
        .WithStroke(1.75f, LineCap.Round, LineJoin.Round)
        .Directional();

    /// <summary>
    /// Opens a drawer (<c>using (Drawer(state, ToggleCommand)) { ... }</c>): a panel of the app's at the start, beside
    /// what follows it, that closes and opens again on a spring, the rest widening as it goes. Describe two children
    /// inside its <c>using</c>: the panel, then the page. In a window narrower than the state's
    /// <see cref="DrawerState.OverlayBelow"/> the panel opens over the page, with a shade that closes it, as Escape
    /// does, and the page out of reach meanwhile. <paramref name="toggle"/> is sent to close it; open and close it with
    /// <see cref="DrawerState.Toggle"/>, from a <c>DrawerButton</c>.
    /// </summary>
    private static Element<TMsg> DrawerCore<TMsg>(
        Ui<TMsg> ui,
        DrawerState state,
        TMsg toggle,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        FollowWindow(ui, state);
        if (state.Overlay && state.Open)
        {
            ui.Shortcut(Keys.Escape, toggle);
        }

        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .FillWidth()
            .Grow()
            .AlignItems(Align.Stretch)
            .Clip()
            .Tag(state)
            .ClickMessage(toggle)
            .Layout(state.Layout)
            .OnClose(ArrangeDrawer);
    }

    // Whether the window is narrow enough for the drawer to go over the page, asked as the window is now.
    private static void FollowWindow<TMsg>(Ui<TMsg> ui, DrawerState state) where TMsg : struct =>
        state.SetOverlay(state.OverlayBelow > 0 && ui.Below(state.OverlayBelow));

    // Closing a drawer: a closed panel is out of reach; over the page, the page goes first, the shade over it and the
    // panel over both.
    private static void ArrangeDrawer<TMsg>(Ui<TMsg> ui, Element<TMsg> drawer) where TMsg : struct
    {
        // A dialog a panel's view describes after its column is over the window, not the page.
        if (InFlow(drawer.FirstChild) is not { } panel || InFlow(panel.NextSibling) is not { } page)
        {
            return;
        }

        var state = (DrawerState)drawer.TagObject!;
        bool open = state.Open;
        panel.Inert(!open);
        if (!state.Overlay)
        {
            return;
        }

        Theme theme = ui.Theme;
        Element<TMsg> shade = ui.Box(id: "cushtyui.drawer.shade", role: Role.Decoration)
            .Fill(theme.Scrim)
            .Opacity(open ? 1 : 0)
            .Focusable(false)
            .OnClick(ui.ParentClick)
            .Inert(!open);
        page.Inert(open);
        shade.MoveAfter(page);
        panel.MoveAfter(shade);
    }

    // This child, or the first after it that is laid out beside the others.
    private static Element<TMsg>? InFlow<TMsg>(Element<TMsg>? child) where TMsg : struct
    {
        while (child is { IsInFlow: false } over)
        {
            child = over.NextSibling;
        }

        return child;
    }

    /// <summary>
    /// The button that opens and closes a <c>Drawer</c>: the drawer's icon, read as expanded while the drawer shows,
    /// and Ctrl+B (⌘B on a Mac) from anywhere in the window. Named "Sidebar" unless given a <c>label:</c>.
    /// </summary>
    private static Element<TMsg> DrawerButtonCore<TMsg>(
        Ui<TMsg> ui,
        DrawerState state,
        TMsg toggle,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        FollowWindow(ui, state); // a button above the drawer is described before it
        Theme theme = ui.Theme;
        Element<TMsg> button = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Justify(Justify.Center).AlignItems(Align.Center)
            .Pad(6)
            .Radius(theme.Radius)
            .OnClick(toggle)
            .Shortcut(Keys.B, KeyModifiers.Ctrl)
            .Role(Role.Button)
            .Expanded(state.Open)
            .Label(CushtyWords.Sidebar)
            .Tooltip(state.Open ? CushtyWords.HideSidebar : CushtyWords.ShowSidebar);
        ColorF look = ApplyButtonLook(button, theme, ButtonKind.Ghost);
        using (ui.Open(button))
        {
            ui.Icon(DrawerIcon, role: Role.Decoration).Size(18).TextColor(look);
        }

        return button;
    }
}
