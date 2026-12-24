using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

public static partial class UiComponents
{
    private static readonly VectorPath MenuTick =
        VectorPath.Parse("M1.6 7.4l3.8 3.8 7.2-9.2", 14).WithStroke(2.7f, LineCap.Round, LineJoin.Round);

    private const float MenuIconSize = 16;
    private const float MenuIconGap = 10;
    private const float MenuCheckWidth = 14;
    private const float MenuRowGap = 24;

    /// <summary>
    /// Opens a menu bar (<c>using (MenuBar()) { ... }</c>) holding <see cref="MenuTitleCore{TMsg}">MenuTitle</see>s
    /// across the top of a window.
    /// </summary>
    private static Element<TMsg> MenuBarCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Element<TMsg> bar = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Role(Role.MenuBar)
            .Control<MenuBarState>();
        if (UiContext.SystemMenuBar)
        {
            // The system's menu bar shows it (a Mac's): here it takes no room and draws nothing, its titles and their
            // menus still in the tree, where the host reads them.
            return bar.Absolute(0, 0).Size(0, 0).Clip();
        }

        return bar
            .Direction(Axis.Row)
            .Gap(2)
            .PadX(4).PadY(3)
            .Fill(ui.Theme.Surface)
            .AlignItems(Align.Center)
            .FocusKey(new KeyChord(Keys.F10));
    }

    /// <summary>
    /// Opens a title in a <see cref="MenuBar{TMsg}"/>: shaded while <paramref name="open"/>. Describe its
    /// <see cref="Menu{TMsg}"/> inside its <c>using</c> block while <paramref name="open"/> is true.
    /// </summary>
    private static Element<TMsg> MenuTitleCore<TMsg>(
        Ui<TMsg> ui,
        bool open,
        TMsg toggle,
        ReadOnlySpan<char> label,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> title = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .PadX(10).PadY(4)
            .Radius(theme.Radius)
            .OnClick(toggle)
            .Role(Role.MenuItem)
            .Fill(open ? theme.Pressed : ColorF.Transparent)
            .HoverFill(open ? theme.Pressed : theme.Hover)
            .ClickPart()
            .FocusOnPress(false)
            .TabIndex(-1) // F10 reaches the bar, and the arrows go along it
            .Expanded(open);
        using (ui.Open(title))
        {
            ui.Text(label);
        }

        return title;
    }

    /// <summary>
    /// A button that opens a menu, its label and a small chevron, pressed while <paramref name="open"/>: an agent or
    /// model picker. Put the <see cref="Menu{TMsg}"/> inside it while open,
    /// <c>using (MenuButton("Build", _open, ToggleCommand)) { if (_open) { using (Menu(PopupPlacement.Above)
    /// .OnDismiss(CloseCommand)) { ... } } }</c>, as a <see cref="MenuTitleCore{TMsg}">MenuTitle</see> takes its menu.
    /// <paramref name="color"/> draws the label and chevron (muted, say; the theme's text if null) and
    /// <paramref name="chevron"/> sizes the chevron; padding and the rest chain on the button it returns.
    /// </summary>
    private static Element<TMsg> MenuButtonCore<TMsg>(
        Ui<TMsg> ui,
        bool open,
        TMsg toggle,
        ReadOnlySpan<char> label,
        ColorF? color = null,
        float chevron = 12,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> button = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(4)
            .PadX(8).PadY(4)
            .MinHeight(28)
            .NaturalWidth()
            .AlignItems(Align.Center)
            .Radius(theme.Radius)
            .OnClick(toggle)
            .Role(Role.Button)
            .Fill(open ? theme.Pressed : ColorF.Transparent)
            .HoverFill(open ? theme.Pressed : theme.Hover)
            .PressedFill(theme.Pressed)
            .Expanded(open);
        using (ui.Open(button))
        {
            ui.Text(label).TextColor(color ?? theme.Text);
            ui.Icon(Icons.ChevronDown)
                .Size(chevron, chevron)
                .TextColor(color ?? theme.MutedText)
                .Role(Role.Decoration);
        }

        return button;
    }

    /// <summary>
    /// Opens a menu popup (<c>using (Menu().OnDismiss(...)) { ... }</c>) inside an open
    /// <see cref="MenuTitleCore{TMsg}">MenuTitle</see> or <see cref="SubMenuCore{TMsg}">SubMenu</see>. Put
    /// <see cref="MenuItemCore{TMsg}">MenuItem</see>, <see cref="MenuCheckCore{TMsg}">MenuCheck</see>,
    /// <see cref="MenuHeadingCore{TMsg}">MenuHeading</see>, <see cref="MenuSeparator{TMsg}"/>, and
    /// <see cref="SubMenuCore{TMsg}">SubMenu</see> calls inside its <c>using</c> block.
    /// </summary>
    private static Element<TMsg> MenuCore<TMsg>(
        Ui<TMsg> ui,
        PopupPlacement placement = PopupPlacement.Below,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Popup(
                placement, callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .MinWidth(200)
            .Shadow(ui.Theme.PopupShadow)
            .MatchAnchorWidth(false)
            .Control<MenuState>()
            .PressGoesOn()
            .OnClose(AlignMenu)
            .Role(Role.Menu);
    }

    private static Element<TMsg> MenuRow<TMsg>(
        Ui<TMsg> ui,
        TMsg click,
        MenuRowLook look,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct =>
        ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Gap(MenuRowGap)
            .PadX(10).PadY(5)
            .Radius(ui.Theme.Radius - 2)
            .HoverFill(ui.Theme.Hover)
            .AlignItems(Align.Center)
            .OnClick(click)
            .ClickPart()
            .FocusOnPress(false)
            .Tag(look);

    // Lines a menu's items up. When any item has an icon, those without one move their labels over; when any is a check
    // item, the plain ones keep the check mark's room at the right, so every shortcut ends at one edge.
    private static void AlignMenu<TMsg>(Ui<TMsg> ui, Element<TMsg> menu) where TMsg : struct
    {
        bool icons = false;
        bool checks = false;
        for (Element<TMsg>? item = menu.FirstChild; item is { } row; item = row.NextSibling)
        {
            if (row.TagObject is MenuRowLook look)
            {
                icons |= look.HasIcon;
                checks |= look.HasCheck;
            }
        }

        if (!icons && !checks)
        {
            return;
        }

        for (Element<TMsg>? item = menu.FirstChild; item is { } row; item = row.NextSibling)
        {
            if (row.TagObject is MenuRowLook look)
            {
                float left = icons && !look.HasIcon ? MenuIconSize + MenuIconGap : 0;
                float right = checks && look.KeepsCheckRoom ? MenuCheckWidth + MenuRowGap : 0;
                row.PadMore(new Edges(Start: left, End: right));
            }
        }
    }

    // What AlignMenu goes by, put on a menu's rows as they're made.
    private sealed record MenuRowLook(bool HasIcon, bool HasCheck = false, bool KeepsCheckRoom = false)
    {
        public static readonly MenuRowLook Item = new(false, KeepsCheckRoom: true);
        public static readonly MenuRowLook ItemWithIcon = new(true, KeepsCheckRoom: true);
        public static readonly MenuRowLook Check = new(false, HasCheck: true);
        public static readonly MenuRowLook CheckWithIcon = new(true, HasCheck: true);
        public static readonly MenuRowLook Plain = new(false);
        public static readonly MenuRowLook PlainWithIcon = new(true);
    }

    extension<TMsg>(UiApp<TMsg>) where TMsg : struct
    {
        /// <summary>
        /// How long the pointer rests on a submenu item before it opens (or on another item before an open one
        /// closes), in seconds.
        /// </summary>
        public static double MenuHoverDelay => MenuState.HoverDelay;
    }

    /// <summary>
    /// A menu item: <paramref name="icon"/> if given, its label, and <paramref name="shortcut"/>'s name at the right.
    /// Choosing it closes the menu: its <c>OnDismiss</c> is sent once the item's command has run, if that left it open.
    /// </summary>
    private static Element<TMsg> MenuItemCore<TMsg>(
        Ui<TMsg> ui,
        TMsg click,
        ReadOnlySpan<char> label,
        KeyChord shortcut = default,
        VectorPath? icon = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        MenuRowLook look = icon == null ? MenuRowLook.Item : MenuRowLook.ItemWithIcon;
        Element<TMsg> item = MenuRow(ui, click, look, callerFile, callerLine, callerMember)
            .Role(Role.MenuItem)
            .Shortcut(shortcut);
        using (ui.Open(item))
        {
            MenuLabel(ui, label, icon);
            MenuChord(ui, shortcut);
        }

        return item;
    }

    /// <summary>
    /// A menu item that is checked or not, with a check mark at the right while <paramref name="isChecked"/>.
    /// </summary>
    private static Element<TMsg> MenuCheckCore<TMsg>(
        Ui<TMsg> ui,
        bool isChecked,
        TMsg toggle,
        ReadOnlySpan<char> label,
        KeyChord shortcut = default,
        VectorPath? icon = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        MenuRowLook look = icon == null ? MenuRowLook.Check : MenuRowLook.CheckWithIcon;
        Element<TMsg> item = MenuRow(ui, toggle, look, callerFile, callerLine, callerMember)
            .Role(Role.CheckMenuItem, isChecked)
            .Shortcut(shortcut);
        using (ui.Open(item))
        {
            MenuLabel(ui, label, icon);
            MenuChord(ui, shortcut);
            ui.Icon(MenuTick).Size(MenuCheckWidth, MenuCheckWidth)
                .TextColor(isChecked ? theme.Accent : ColorF.Transparent)
                .Animate(theme.Spring)
                .Role(Role.Decoration);
        }

        return item;
    }

    private static void MenuLabel<TMsg>(Ui<TMsg> ui, ReadOnlySpan<char> label, VectorPath? icon)
        where TMsg : struct
    {
        if (icon == null)
        {
            ui.Text(label).Grow(1);
            return;
        }

        using (ui.Row().Grow(1).Gap(MenuIconGap).AlignItems(Align.Center))
        {
            ui.Icon(icon).Size(MenuIconSize, MenuIconSize).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
            ui.Text(label).Grow(1);
        }
    }

    private static void MenuChord<TMsg>(Ui<TMsg> ui, KeyChord shortcut) where TMsg : struct
    {
        if (shortcut.IsNone)
        {
            return;
        }

        ui.ShortcutKeys(shortcut);
    }

    /// <summary>A heading over a group of menu items, muted and small.</summary>
    private static Element<TMsg> MenuHeadingCore<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> heading,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Text(heading, callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .PadX(10).PadY(5)
            .FontSize(ui.Theme.FontSize - 2)
            .Bold()
            .TextColor(ui.Theme.MutedText)
            .Role(Role.Heading)
            .Tag(MenuRowLook.Plain);
    }

    /// <summary>A line between groups of menu items.</summary>
    private static Element<TMsg> MenuSeparatorCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Element<TMsg> gap = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .PadX(6).PadY(4)
            .Role(Role.Decoration);
        using (ui.Open(gap))
        {
            ui.Box().Height(1).Fill(ui.Theme.Border);
        }

        return gap;
    }

    /// <summary>A menu item that opens a submenu, with a chevron at the right; shaded while open.</summary>
    private static Element<TMsg> SubMenuCore<TMsg>(
        Ui<TMsg> ui,
        bool open,
        TMsg toggle,
        ReadOnlySpan<char> label,
        VectorPath? icon = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        MenuRowLook look = icon == null ? MenuRowLook.Plain : MenuRowLook.PlainWithIcon;
        Element<TMsg> item = MenuRow(ui, toggle, look, callerFile, callerLine, callerMember)
            .Role(Role.MenuItem)
            .Expanded(open);
        if (open)
        {
            item.Fill(ui.Theme.Hover);
        }

        using (ui.Open(item))
        {
            MenuLabel(ui, label, icon);
            if (ui.Theme.SubMenuMark is { } mark)
            {
                ui.Icon(mark).Size(10, 10).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
            }
            else
            {
                ui.Text("›").TextColor(ui.Theme.MutedText).Role(Role.Decoration);
            }
        }

        return item;
    }

    /// <summary>
    /// Opens a context menu popup at <see cref="Ui{TMsg}.ContextPoint"/> (<c>using (ContextMenu().OnDismiss(...))</c>).
    /// Put <see cref="MenuItemCore{TMsg}">MenuItem</see>, <see cref="MenuCheckCore{TMsg}">MenuCheck</see>,
    /// <see cref="MenuHeadingCore{TMsg}">MenuHeading</see>, <see cref="MenuSeparator{TMsg}"/>, and
    /// <see cref="SubMenuCore{TMsg}">SubMenu</see> calls inside its <c>using</c> block.
    /// </summary>
    private static Element<TMsg> ContextMenuCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Popup(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .At(ui.ContextPoint.X, ui.ContextPoint.Y)
            .MinWidth(160)
            .Shadow(ui.Theme.PopupShadow)
            .Control<MenuState>()
            .PressGoesOn()
            .OnClose(AlignMenu)
            .Role(Role.Menu);
    }
}
