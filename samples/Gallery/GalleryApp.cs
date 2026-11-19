// The gallery's shell: a glass sidebar of pages over a soft glow of the accent, the page on the right, and the
// switches for light, dark or system and for the accent. The pages are in Pages/.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public enum Page : byte
{
    Home,
    Text, Buttons, Fields, Rich, Lists, Layout, Menus, Dialogs, Drawing, Motion, Drag, Custom,
    Board, Inbox, Files, Editor, Stocks, Rmm, Chat, Mail, Settings, Glass, Springs,
}

public enum Act : ushort
{
    None, Go, Mode, Accent, Motion, Search, FocusSearch, SearchKey,
    Click, Like, Check, Radio, Switch, Segment, RemoveChip, ResetChips,
    HeroSwitch, HeroSlider,
    TextWidth, Link,
    Field, Reveal, City, Labels,
    PeopleSearch, Person, OrderTable, Folders, Tile,
    FlexDirection, FlexJustify, FlexAlign, FlexGap, GrowWeight, GrowReset, GridPreset, WrapWidth, Split, Place,
    SectionTab, Expand, Question, LayoutCheck, LayoutRoom,
    MenuOpen, MenuClose, SubOpen, SubClose,
    NoteBold, NoteItalic, NoteSize, NoteAlign, NotePaper, NoteBlank, NoteRevert, NoteUndo, NoteCount,
    FileSelect, FileMenu, FileMenuClose, FileSubOpen, FileSubClose,
    FileOpen, FileStar, FileColour, FileDuplicate, FileDelete, FilesReset,
    SideOpen, SideClose, ReminderOpen, ReminderClose, ReminderPick,
    ToolLike, ToolBoost, ToolWatch, ToolAdd,
    DialogOpen, DialogCancel, RenameEdit, RenameSave, DeleteYes, DiscardYes, DocRestore,
    BannerClose, BannerAction, BannersReset,
    ToastSave, ToastArchive, ToastFail, ToastBurst, ToastChanged,
    UploadRun, UploadReset, SyncRun, PickFile, FilePicked,
    PaletteOpen, ExportOpen, Exported, WindowClosed,
    RichChanged, RichNote, RichMark, RichBlock, RichIndent, RichOutdent, RichClear, RichUndo, RichRedo, RichView,
    RichPaste, RichReset,
    RichLinkKey, RichLinkOpen, RichLinkSave, RichLinkRemove, RichLinkCancel,
    DrawLift, DrawAngle, DrawCorner, DrawLine, DrawIcon, DrawFit, DrawPick, DrawPicked, DrawOwnClear,
    DrawTurn, DrawGrow, DrawNudge, DrawFade, DrawTransformReset, DrawPress,
    MotionPill, MotionAllPills, MotionSend, MotionSlide, MotionSave, MotionSaveReset, MotionPanel, MotionKind,
    MotionNext, MotionPrev, MotionCluster, MotionClusterPick,
    MotionGlass, MotionReduce, MotionMode, MotionMove,
    DragListDrop, DragRowKey, DragListReset, DragBucket, DragTray, DragSortReset, DragBoard, DragBin, DragBoardClear,
    DragSwipe, DragSwipeKey, DragSwipeReset, DragFiles, DragFilesClear,
    CustomKnob, CustomRate, CustomStarKey, CustomStarHover, CustomPad, CustomPadKey, CustomPadX, CustomPadY, CustomSky,
    CustomAlarm, CustomLoad, CustomLoaded,
    CustomLoadFailed, CustomLoadClear,
    BoardSearch, BoardTag, BoardDrop, BoardKey, BoardOpen, BoardClose, BoardStep, BoardMoveTo, BoardDelete, BoardAdd,
    InboxFolder, InboxUnreadOnly, InboxSearch, InboxOpen, InboxStar, InboxUnread, InboxArchive, InboxKey,
    BrowserTree, BrowserTable, BrowserSplit, BrowserBack, BrowserForward, BrowserUp, BrowserCrumb, BrowserFilter,
    BrowserNewFolder, BrowserDelete, BrowserDeleteYes,
    BrowserDeleteNo,
    BrowserMenu, BrowserMenuClose, BrowserOpen, BrowserSelectAll, BrowserKey,
    EditorMenu, EditorMenuClose, EditorSub, EditorSubClose, EditorChanged, EditorSplit, EditorNew, EditorOpen,
    EditorOpened, EditorDrop, EditorSave, EditorSaveAs,
    EditorExport, EditorSaved,
    EditorClose, EditorCloseSave, EditorCloseDiscard, EditorCloseCancel, EditorTab, EditorTabStep, EditorTabDrop,
    EditorTabMove, EditorStyle, EditorSelectAll,
    EditorCut, EditorCopy, EditorPaste,
    EditorFind, EditorFindText, EditorFindCase, EditorFindNext, EditorFindPrev, EditorFindKey, EditorFindClose,
    EditorOutlineGo, EditorOutlineToggle,
    EditorStatusToggle,
    EditorZoom, EditorZoomTo, EditorContext, EditorContextClose, EditorSuggest, EditorLearn, EditorIgnore, EditorKeys,
    EditorAbout, EditorDialogClose,
    StockSelect, StockRange, StockResize, StockHover, StockDrop, StockKey, StockSide, StockType, StockShares,
    StockLimit, StockReview, StockReviewClose,
    StockPlace, StockCancelOrder,
    ChatOpen, ChatEdges, ChatLatest, ChatKey, ChatSend, ChatDraft, ChatHeart, ChatCheck, ChatReply, ChatReplyCancel,
    ChatQuote,
    GlassTab, GlassTabLook, GlassLook, GlassSolid, GlassPlayer, GlassCluster, GlassPlay, GlassNotify, GlassDismiss,
    LabPreset, LabSlide, LabStage,
    ComposeTo, ComposeCc, ComposeBcc, ComposeCopies, ComposeSend, ComposeDiscard, ComposeSentClose, ComposeBody,
    ComposeMenu, ComposeMenuClose, ComposeFamily, ComposeSize,
    ComposeColour,
    ComposeMark, ComposeBlock, ComposeClear, ComposeLink, ComposeLinkOk, ComposeLinkRemove, ComposeLinkCancel,
    ComposeContext, ComposeContextClose, ComposeCut, ComposeCopy,
    ComposePaste,
    ComposeSuggestion, ComposeLearn, ComposeIgnore, ComposeSpelling, ComposeLanguage,
    FleetFilter, FleetSearch, FleetTable, FleetAlertOpen, FleetAck, FleetAckAll, FleetRestart, FleetRestartYes,
    FleetRestartNo, FleetWake, FleetMenu,
    FleetMenuClose, FleetScript, FleetUpdates,
}

// The pages that aren't classes of their own yet still send these, each a command that calls Handle.
public readonly record struct Msg(Act Action, int Id = 0)
{
    private static readonly Action<GalleryApp, UiContext, Msg> HandleMsg = static (app, ui, msg) => app.Handle(ui, msg);

    public static implicit operator Command(Msg msg) => Command.ForApp(HandleMsg, msg);
}

public sealed partial class GalleryApp : UiApp
{
    public const int Width = 1320;
    public const int Height = 860;

    private readonly record struct Entry(Page Page, string Name, string Group, VectorPath Icon);

    private static readonly Entry[] Pages =
    [
        new(Page.Home, "Home", "", Look.Home),
        new(Page.Text, "Text", "Components", Look.TextIcon),
        new(Page.Buttons, "Buttons and choices", "Components", Look.Toggle),
        new(Page.Fields, "Fields", "Components", Look.Field),
        new(Page.Rich, "Rich editor", "Components", Look.Pen),
        new(Page.Lists, "Lists and data", "Components", Look.List),
        new(Page.Layout, "Layout", "Components", Look.Layout),
        new(Page.Menus, "Menus and popups", "Components", Look.Menu),
        new(Page.Dialogs, "Dialogs and notices", "Components", Look.Dialog),
        new(Page.Drawing, "Drawing", "Components", Look.Shapes),
        new(Page.Motion, "Motion", "Components", Look.Wave),
        new(Page.Drag, "Drag and drop", "Components", Look.Move),
        new(Page.Custom, "Make your own", "Components", Look.Knob),
        new(Page.Board, "Board", "Showcase", Look.Board),
        new(Page.Inbox, "Inbox", "Showcase", Look.Inbox),
        new(Page.Files, "Files", "Showcase", Look.Folder),
        new(Page.Editor, "Editor", "Showcase", Look.Doc),
        new(Page.Stocks, "Stocks", "Showcase", Look.Chart),
        new(Page.Rmm, "RMM", "Showcase", Look.Server),
        new(Page.Chat, "Chat", "Showcase", Look.Bubble),
        new(Page.Mail, "Mail", "Showcase", Look.Mail),
        new(Page.Settings, "Settings", "Showcase", Look.Sliders),
        new(Page.Glass, "Glass", "Showcase", Look.Drop),
        new(Page.Springs, "Springs", "Showcase", Look.Spring),
    ];

    private static readonly string[] Modes = ["Light", "Dark", "System"];
    private static readonly string[] Motions = ["Fade", "Slide", "Push", "Zoom"];

    private Page _page;
    private Page _from;
    private int _mode;
    private int _accent;
    private int _motion = 1;
    private readonly TextEditor _search = new();
    private readonly KeyState _searchKey = new();
    private double _now;
    private readonly SettingsPage _settings;

    public GalleryApp(Page page = Page.Home, int mode = 2, int accent = 0, int motion = 1)
    {
        _settings = new SettingsPage(_toasts);
        _page = page;
        _motion = motion;
        _mode = mode;
        _accent = accent;
        Theme = Look.Make(_mode, _accent);
        Match(Cities, "", _cityMatches);
        Match(Labels, "", _labelMatches, _labels.Chips);
        InitLists();
        InitMenus();
    }

    public Page CurrentPage => _page;
    public int Accent => _accent;

    protected override void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        ui.Root.Fill(theme.Background);
        ui.Shortcut('k', KeyModifiers.Ctrl, new Msg(Act.FocusSearch));
        Glow(ui);
        if (ui.CustomFrame)
            TitleBar(ui);
        using (ui.Row().Key(10).Grow().FillWidth().Begin())
        {
            Sidebar(ui);
            // Each page has its own scroller, so a new page starts at the top, and its transition brings it in over
            // the last; the frame clips them, so neither moves over the sidebar.
            Edges pagePadding = ui.ByWidth(Wide, new Edges(20, 28, 28, 40), new Edges(40, 36, 48, 56));
            using (ui.Column().Key(11).Grow().FillHeight().Clip().Begin())
            using (ui.Column().Key((int)_page + 1000)
                .Morph(1).Transition(PageTransition())
                .Grow().FillWidth().Scroll().Scrollbars().Padding(pagePadding).AlignItems(Align.Center)
                .Begin())
            using (ui.Column().Key(1).FillWidth().MaxWidth(1060).Gap(28).Begin())
            {
                switch (_page)
                {
                    case Page.Home:
                        HomePage(ui);
                        break;
                    case Page.Text:
                        TextPage(ui);
                        break;
                    case Page.Buttons:
                        ButtonsPage(ui);
                        break;
                    case Page.Fields:
                        FieldsPage(ui);
                        break;
                    case Page.Rich:
                        RichPage(ui);
                        break;
                    case Page.Lists:
                        ListsPage(ui);
                        break;
                    case Page.Layout:
                        LayoutPage(ui);
                        break;
                    case Page.Menus:
                        MenusPage(ui);
                        break;
                    case Page.Dialogs:
                        DialogsPage(ui);
                        break;
                    case Page.Drawing:
                        DrawingPage(ui);
                        break;
                    case Page.Motion:
                        MotionPage(ui);
                        break;
                    case Page.Drag:
                        DragPage(ui);
                        break;
                    case Page.Custom:
                        CustomPage(ui);
                        break;
                    case Page.Board:
                        BoardPage(ui);
                        break;
                    case Page.Inbox:
                        InboxPage(ui);
                        break;
                    case Page.Files:
                        FilesPage(ui);
                        break;
                    case Page.Editor:
                        EditorPage(ui);
                        break;
                    case Page.Stocks:
                        StocksPage(ui);
                        break;
                    case Page.Rmm:
                        RmmPage(ui);
                        break;
                    case Page.Chat:
                        ChatPage(ui);
                        break;
                    case Page.Mail:
                        MailPage(ui);
                        break;
                    case Page.Settings:
                        _settings.Render(ui);
                        break;
                    case Page.Glass:
                        GlassPage(ui);
                        break;
                    case Page.Springs:
                        SpringsPage(ui);
                        break;
                }
            }
        }
        ui.Toasts(_toasts, new Msg(Act.ToastChanged));
    }

    // Down the sidebar the new page comes up from below; back up it, down from above.
    private Transition PageTransition()
    {
        TransitionEdge from = _page >= _from ? TransitionEdge.Bottom : TransitionEdge.Top;
        return _motion switch
        {
            0 => Transition.Fade(),
            1 => Transition.Slide(from),
            2 => Transition.Push(from),
            _ => Transition.Zoom(inward: _page >= _from),
        };
    }

    // Two soft pools of the accent and its partner behind everything, which the glass sidebar bends.
    private void Glow(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        float alpha = theme.IsDark ? 0.30f : 0.22f;
        ColorF accent = theme.Accent;
        ColorF partner = Look.Partner(_accent);
        ui.Box().Key(1).Role(Role.Decoration)
            .Absolute(-260, -320).Size(900, 900)
            .Radius(450).RadialGradient(accent.WithAlpha(alpha), accent.WithAlpha(0), toEdges: true);
        ui.Box().Key(2).Role(Role.Decoration)
            .Absolute(-200, 420).Size(720, 720)
            .Radius(360).RadialGradient(partner.WithAlpha(alpha * 0.8f), partner.WithAlpha(0), toEdges: true);
        ui.Box().Key(3).Role(Role.Decoration)
            .Absolute(Width - 520, -360).Size(900, 900)
            .Radius(450).RadialGradient(partner.WithAlpha(alpha * 0.45f), partner.WithAlpha(0), toEdges: true);
    }

    // Below 1200 px, at the window's smallest, the page takes room from the margins.
    // Under this the Gallery narrows its padding and stacks what sits side by side (ui.Below, ui.ByWidth).
    internal const float Wide = 1200;

    // The window's own title bar: the Gallery draws its frame (WindowFrame.Custom), so the bar runs across the glow.
    private static void TitleBar(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.TitleBar().Key(9).Padding(new Edges(16, 0, 0, 0)).Begin())
        {
            ui.WindowButtons(TitleBarSide.Start);
            ui.Text("gpu-cs · Gallery").Key(1).Grow().FontSize(Look.Small).TextColor(theme.Text);
            ui.WindowButtons();
        }
    }

    private void Sidebar(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        // One width at every window size: 248 under 1200 px and 284 over it jumped 36 px in a frame as a resize
        // crossed the breakpoint, which the user saw as the sidebar stretching.
        using (ui.Column().Key(1).Width(248).FillHeight().Padding(14).Begin())
        using (ui.Column().Key(1)
            .Grow().Padding(new Edges(14, 18, 14, 14)).Gap(14)
            .Radius(Look.PanelRadius).Glass()
            .Begin())
        {
            // The mark and the name.
            using (ui.Row().Key(1).Gap(12).AlignItems(Align.Center).Padding(6, 2).Begin())
            {
                using (ui.Box().Key(1).Role(Role.Decoration)
                    .Size(36, 36).Center()
                    .Radius(11).LinearGradient(theme.Accent, Look.Partner(_accent), 135)
                    .Shadow(0, 6, 16, theme.Accent.WithAlpha(0.35f))
                    .Begin())
                    ui.Icon(Look.Sparkle).Key(1).Size(20, 20).TextColor(theme.OnAccent);
                using (ui.Column().Key(2).Gap(1).Begin())
                {
                    ui.Text("gpu-cs").Key(1).FontSize(Look.Lead).Bold();
                    ui.Text("Gallery").Key(2).FontSize(Look.Caption).TextColor(theme.MutedText);
                }
            }

            // Search.
            // A faint wash over the glass: white in the dark theme, black in the light.
            ColorF searchFill = theme.IsDark ? new ColorF(1, 1, 1, 0.05f) : new ColorF(0, 0, 0, 0.04f);
            using (ui.Row().Key(2)
                .Gap(8).AlignItems(Align.Center).Padding(10, 0).Height(36)
                .Radius(Look.ControlRadius).Fill(searchFill).Border(1, theme.Border).RingsFocus()
                .Begin())
            {
                ui.Icon(Look.Search).Key(1).Role(Role.Decoration).Size(16, 16).TextColor(theme.MutedText);
                ui.TextField(_search, "Search pages").Key("search").Label("Search pages")
                    .Grow().Padding(0, 6)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .OnChange(new Msg(Act.Search)).OnKey(_searchKey, new Msg(Act.SearchKey));
                if (_search.Text.Length == 0)
                {
                    ui.Text("Ctrl K").Key(3).Role(Role.Decoration)
                        .Padding(6, 2)
                        .FontSize(Look.Caption - 1).TextColor(theme.MutedText).Radius(6).Border(1, theme.Border);
                }
            }

            // The pages, by group.
            using (ui.Column().Key(3).Grow().Scroll().Gap(2).Begin())
            {
                ReadOnlySpan<char> query = _search.Text.Trim();
                string group = "";
                int shown = 0;
                for (int i = 0; i < Pages.Length; i++)
                {
                    Entry entry = Pages[i];
                    if (query.Length > 0 && !entry.Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (entry.Group != group)
                    {
                        group = entry.Group;
                        ui.Text(group).Key(500 + i).Role(Role.Decoration)
                            .Padding(new Edges(10, 14, 10, 6))
                            .FontSize(Look.Caption).Bold().TextColor(theme.MutedText);
                    }
                    NavItem(ui, i, entry);
                    shown++;
                }
                if (shown == 0)
                    ui.Text("No page matches.").Key(999).FontSize(Look.Small).TextColor(theme.MutedText).Padding(10, 8);
            }

            // Look: light, dark or system, and the accent.
            using (ui.Column().Key(4)
                .Gap(12).Padding(new Edges(4, 12, 4, 4))
                .Border(new Edges(0, 1, 0, 0), theme.Border)
                .Begin())
            {
                using (ui.Segmented().Key(1).Label("Appearance").Begin())
                {
                    for (int i = 0; i < Modes.Length; i++)
                        ui.Segment(_mode == i, new Msg(Act.Mode, i), Modes[i]).Key(i + 1).Grow();
                }
                using (ui.Segmented().Key(3).Label("Page transition").Begin())
                {
                    for (int i = 0; i < Motions.Length; i++)
                        ui.Segment(_motion == i, new Msg(Act.Motion, i), Motions[i]).Key(i + 1).Grow();
                }
                using (ui.Row().Key(2).Role(Role.RadioGroup).Label("Accent").Gap(8).AlignItems(Align.Center).Begin())
                {
                    for (int accent = 0; accent < Look.Accents.Length; accent++)
                    {
                        bool on = accent == _accent;
                        ColorF ring = on ? theme.Text : ColorF.Transparent;
                        string name = Look.AccentNames[accent];
                        using (ui.Box().Key(accent + 1).Role(Role.RadioButton, on).Label(name).Tooltip(name)
                            .Size(26, 26).Center()
                            .Radius(13).Border(2, ring)
                            .OnClick(new Msg(Act.Accent, accent))
                            .Begin())
                            ui.Box().Key(1).Role(Role.Decoration).Size(18, 18).Radius(9).Fill(Look.Accents[accent]);
                    }
                }
            }
        }
    }

    private void NavItem(Ui<Command> ui, int key, in Entry entry)
    {
        Theme theme = ui.Theme;
        bool selected = entry.Page == _page;
        float selectedAlpha = theme.IsDark ? 0.20f : 0.12f;
        ColorF fill = selected ? theme.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
        ColorF hoverFill = selected ? fill : theme.Hover;
        ColorF iconColor = selected ? theme.AccentText : theme.MutedText;
        using (ui.Row().Key(key + 1).Role(Role.Tab, selected).Label(entry.Name)
            .Gap(11).Padding(10, 8).AlignItems(Align.Center)
            .Radius(Look.ControlRadius).Fill(fill).HoverFill(hoverFill).PressedFill(theme.Pressed)
            .OnClick(new Msg(Act.Go, (int)entry.Page))
            .Begin())
        {
            ui.Icon(entry.Icon).Key(1).Role(Role.Decoration).Size(18, 18).TextColor(iconColor);
            ui.Text(entry.Name).Key(2).Role(Role.Decoration)
                .FontSize(Look.Small + 0.5f).TextColor(theme.Text).Bold(selected);
        }
    }

    // Enter opens the first page that matches; Escape clears the search, or leaves the field when it is empty.
    private void SearchKey()
    {
        if (_searchKey.Is(Keys.Enter) || _searchKey.Is(Keys.KeypadEnter))
        {
            ReadOnlySpan<char> query = _search.Text.Trim();
            for (int i = 0; i < Pages.Length; i++)
            {
                if (Pages[i].Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    Go(Pages[i].Page);
                    _search.SetText("");
                    return;
                }
            }
        }
        else if (_searchKey.Is(Keys.Escape))
        {
            if (_search.Text.Length > 0)
                _search.SetText("");
            else
                Tree.Focus(-1, _now);
        }
        else
        {
            _searchKey.Handled = false;
        }
    }

    private void Go(Page page)
    {
        if (page == _page)
            return;
        _from = _page;
        _page = page;
    }

    /// <summary>The top of a page: what kind of page, its name and what it shows.</summary>
    internal static void Header(Ui<Command> ui, string kind, string title, string text)
    {
        Theme theme = ui.Theme;
        using (ui.Column().Key(1).Gap(10).Begin())
        {
            ui.Text(kind).Key(1).FontSize(Look.Caption).Bold().TextColor(theme.AccentText);
            ui.Text(title).Key(2).FontSize(Look.Title).Bold().LineHeight(1.1f);
            ui.Text(text).Key(3).FontSize(Look.Lead).TextColor(theme.MutedText).Wrap().MaxWidth(680).LineHeight(1.45f);
        }
    }

    /// <summary>A card on a page: a title, a line on what it is for, then its stage.</summary>
    private static ChildScope<Command> Card(Ui<Command> ui, int key, string title, string text)
    {
        Theme theme = ui.Theme;
        ColorF shadow = new(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        ChildScope<Command> card = ui.Column().Key(key)
            .Gap(18).Padding(24)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border).Shadow(0, 1, 2, shadow)
            .Begin();
        using (ui.Column().Key(100).Gap(4).Begin())
        {
            ui.Text(title).Key(1).FontSize(Look.Lead).Bold();
            ui.Text(text).Key(2).FontSize(Look.Small).TextColor(theme.MutedText).Wrap().LineHeight(1.4f);
        }
        return card;
    }

    internal void Handle(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.Go:
                Go((Page)msg.Id);
                break;
            case Act.Motion:
                _motion = msg.Id;
                break;
            case Act.Mode:
                _mode = msg.Id;
                Theme = Look.Make(_mode, _accent);
                ThemeWindows();
                break;
            case Act.Accent:
                _accent = msg.Id;
                Theme = Look.Make(_mode, _accent);
                ThemeWindows();
                break;
            case Act.Search:
                break; // the sidebar filters as it renders
            case Act.FocusSearch:
                Tree.FocusKeyed("search", ctx.Now);
                break;
            case Act.SearchKey:
                _now = ctx.Now;
                SearchKey();
                break;
            default:
                UpdateButtons(msg);
                UpdateHome(msg);
                UpdateText(msg);
                UpdateFields(msg);
                UpdateRich(msg);
                UpdateLists(msg);
                UpdateLayout(msg);
                UpdateMenus(msg);
                UpdateDialogs(ctx, msg);
                UpdateDrawing(ctx, msg);
                UpdateMotion(ctx, msg);
                UpdateDrag(msg);
                UpdateCustom(msg);
                UpdateBoard(msg);
                UpdateInbox(msg);
                UpdateFiles(msg);
                UpdateEditor(ctx, msg);
                UpdateStocks(ctx, msg);
                UpdateRmm(ctx, msg);
                UpdateChat(ctx, msg);
                UpdateMail(ctx, msg);
                UpdateGlass(msg);
                UpdateSprings(msg);
                break;
        }
    }
}
