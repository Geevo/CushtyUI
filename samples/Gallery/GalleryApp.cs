// The gallery's shell: a glass sidebar of pages over a soft glow of the accent that closes into the title bar's
// button, the page beside it, and the look (light, dark or system, the page transition and the accent) in a popover
// at the sidebar's foot. The pages are in Pages/.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public enum Screen : byte
{
    Home,
    Text, Buttons, Fields, Rich, Lists, Layout, Menus, Dialogs,
    Web, Drag,
    Glass, Springs, Motion, Drawing, Custom,
    Board, Inbox, Files, Editor, Stocks, Rmm, Chat, Mail, Settings,
}

public sealed partial class GalleryApp : App
{
    public const int Width = 1320;
    public const int Height = 860;

    internal readonly record struct Entry(Screen Page, string Name, string Group, VectorPath Icon)
    {
        // What its tab is found by, to scroll it into view.
        public string Key { get; } = "page-" + Name;
    }

    internal static readonly Entry[] Pages =
    [
        new(Screen.Home, "Home", "", Look.Home),
        new(Screen.Text, "Text", "Components", Look.TextIcon),
        new(Screen.Buttons, "Buttons and choices", "Components", Look.Toggle),
        new(Screen.Fields, "Fields", "Components", Look.Field),
        new(Screen.Rich, "Rich editor", "Components", Look.Pen),
        new(Screen.Lists, "Lists and data", "Components", Look.List),
        new(Screen.Layout, "Layout", "Components", Look.Layout),
        new(Screen.Menus, "Menus and popups", "Components", Look.Menu),
        new(Screen.Dialogs, "Dialogs and notices", "Components", Look.Dialog),
        new(Screen.Web, "Web view", "Native", Look.Globe),
        new(Screen.Drag, "Drag and drop", "Native", Look.Move),
        new(Screen.Glass, "Glass", "Effects", Look.Drop),
        new(Screen.Springs, "Springs", "Effects", Look.Spring),
        new(Screen.Motion, "Motion", "Effects", Look.Wave),
        new(Screen.Drawing, "Drawing", "Effects", Look.Shapes),
        new(Screen.Custom, "Make your own", "Effects", Look.Knob),
        new(Screen.Board, "Board", "Showcase apps", Look.Board),
        new(Screen.Inbox, "Inbox", "Showcase apps", Look.Inbox),
        new(Screen.Files, "Files", "Showcase apps", Look.Folder),
        new(Screen.Editor, "Editor", "Showcase apps", Look.Doc),
        new(Screen.Stocks, "Stocks", "Showcase apps", Look.Chart),
        new(Screen.Rmm, "RMM", "Showcase apps", Look.Server),
        new(Screen.Chat, "Chat", "Showcase apps", Look.Bubble),
        new(Screen.Mail, "Mail", "Showcase apps", Look.Mail),
        new(Screen.Settings, "Settings", "Showcase apps", Look.Sliders),
    ];

    // The search's shortcut as the hint shows it: ⌘K on a Mac, Ctrl K elsewhere.
    private static readonly string SearchKeys = KeyChord.MacStyle ? "⌘K" : "Ctrl K";

    private static readonly string[] Modes = ["Light", "Dark", "System"];
    private static readonly string[] Motions = ["Fade", "Slide", "Push", "Zoom"];

    private Screen _page;
    private Screen _from;
    private int _mode;
    private int _accent;
    private int _motion = 1;
    private readonly TextEditor _search = new();
    private bool _lookOpen;

    // The sidebar: beside the page, closed and opened by its button in the title bar or Ctrl B, which the session
    // keeps; under 1000 px it starts closed and opens over the page.
    private readonly DrawerState _drawer = new(width: 260, overlayBelow: 1000);

    // The stack of toasts in the window's corner, which the shell draws and every page can add to.
    private readonly ToastState _toasts = new(3);

    // Each page is made the first time it's shown, and keeps its state from then on.
    private HomePage? _home;
    private TextPage? _text;
    private ButtonsPage? _buttons;
    private FieldsPage? _fields;
    private RichPage? _rich;
    private ListsPage? _lists;
    private LayoutPage? _layout;
    private MenusPage? _menus;
    private DialogsPage? _dialogs;
    private DrawingPage? _drawing;
    private MotionPage? _motionPage;
    private DragPage? _drag;
    private CustomPage? _custom;
    private BoardPage? _board;
    private InboxPage? _inbox;
    private FilesPage? _files;
    private EditorPage? _editor;
    private StocksPage? _stocks;
    private RmmPage? _rmm;
    private ChatPage? _chat;
    private MailPage? _mail;
    private SettingsPage? _settings;
    private GlassPage? _glass;
    private SpringsPage? _springs;
    private WebPage? _web;

    public GalleryApp(Screen page = Screen.Home, int mode = 2, int accent = 0, int motion = 1)
    {
        _page = page;
        _motion = motion;
        _mode = mode;
        _accent = accent;
        Theme = Look.Make(_mode, _accent);
    }

    public Screen CurrentPage => _page;
    public int Accent => _accent;
    internal ToastState Notices => _toasts;

    // What the tests drive on the pages that have them.
    internal CustomPage Custom => _custom ??= new CustomPage(this);
    internal ListsPage Lists => _lists ??= new ListsPage(this);
    internal MailPage Mail => _mail ??= new MailPage(this);

    protected override void Render()
    {
        Shortcut('k', KeyModifiers.Ctrl, FocusSearchCommand);
        Glow();
        TopBar();
        // The sidebar, then the page beside it, which widens as the sidebar closes; in a narrow window the sidebar
        // opens over the page.
        using (Drawer(_drawer, ToggleDrawerCommand))
        {
            Sidebar();
            // Each page has its own scroller, so a new page starts at the top, and its transition brings it in over
            // the last; the frame clips them, so neither moves over the sidebar.
            Edges pagePadding = ByWidth(Wide, new Edges(20, 28, 28, 40), new Edges(40, 36, 48, 56));
            // What the window shows: the page, named after it in the title bar, the task switcher and for a
            // screen reader.
            using (Content(NameOf(_page)).FillHeight().Clip())
            using (Column(id: (int)_page + 1000)
                .FillWidth().Grow().Pad(pagePadding).ItemsCenter().ScrollY()
                .Scrollbars()
                .Morph(1).Transition(PageTransition()))
            using (Column().MaxWidth(1060).FillWidth().Gap(28))
            {
                ShowPage();
            }
        }

        if (_code >= 0)
        {
            CodeDialog();
        }

        Toasts(_toasts, ToastChangedCommand);
    }

    private static string KeyOf(Screen screen)
    {
        foreach (Entry entry in Pages)
        {
            if (entry.Page == screen)
            {
                return entry.Key;
            }
        }

        return "";
    }

    private static string NameOf(Screen screen)
    {
        foreach (Entry entry in Pages)
        {
            if (entry.Page == screen)
            {
                return entry.Name;
            }
        }

        return "Gallery";
    }

    // The example whose code is open over the page, -1 for none, and that code.
    private int _code = -1;
    private string _codeText = "";

    private static readonly Action<GalleryApp, UiContext, int> ShowCodeHandler =
        static (app, ui, spot) => app.ShowCode(spot);

    /// <summary>Opens the code of an example: a card's or page header's button, which knows its place but not the
    /// app it is in.</summary>
    internal static Command ShowCodeCommandFor(int spot) => Command.ForApp(ShowCodeHandler, spot);

    private void ShowCode(int spot)
    {
        _code = spot;
        _codeText = CodeBehind.CodeOf(CodeBehind.SpotFor(spot));
    }

    [Command]
    private void CloseCode() => _code = -1;

    [Command]
    private void CopyCode()
    {
        SetClipboard(_codeText);
        _toasts.Show("Copied the code.", NoticeKind.Success, timeout: 2);
    }

    // The code of an example, as the app was built from it: where it is, then the code, which scrolls.
    private void CodeDialog()
    {
        CodeBehind.Spot spot = CodeBehind.SpotFor(_code);
        RichTextStyle style = GalleryFonts.Code is FontId mono ? new RichTextStyle { Code = mono } : default;
        using (Dialog(label: spot.Label)
            .Width(ByWidth(Wide, 760, 920)).MaxWidth(920).Gap(14)
            .OnDismiss(CloseCodeCommand))
        {
            using (Row().Gap(12).ItemsCenter())
            {
                using (Column().Grow().Gap(2))
                {
                    DialogTitle(spot.Title);
                    ReadOnlySpan<char> where = spot.Line > 0
                        ? Format($"Pages/{spot.File}, from line {spot.Line}")
                        : Format($"Pages/{spot.File}, the whole page");
                    Text(where).Small().Muted();
                }

                Button("Copy", CopyCodeCommand);
                Button("Close", CloseCodeCommand, ButtonKind.Primary).Default();
            }

            // The block scrolls both ways itself, so its sideways bar is at the foot of what shows, not of the code,
            // and its code keeps out from under the bars.
            CodeBlock(_codeText, "cs", style)
                .MaxHeight(560)
                .ScrollBoth()
                .Scrollbars(gutter: true);
        }
    }

    private void ShowPage()
    {
        switch (_page)
        {
            case Screen.Home:
                Place(_home ??= new HomePage(this));
                break;
            case Screen.Text:
                Place(_text ??= new TextPage());
                break;
            case Screen.Buttons:
                Place(_buttons ??= new ButtonsPage(this));
                break;
            case Screen.Fields:
                Place(_fields ??= new FieldsPage());
                break;
            case Screen.Rich:
                Place(_rich ??= new RichPage(this));
                break;
            case Screen.Lists:
                Place(Lists);
                break;
            case Screen.Layout:
                Place(_layout ??= new LayoutPage(this));
                break;
            case Screen.Menus:
                Place(_menus ??= new MenusPage());
                break;
            case Screen.Dialogs:
                Place(Dialogs);
                break;
            case Screen.Drawing:
                Place(_drawing ??= new DrawingPage(this));
                break;
            case Screen.Motion:
                Place(_motionPage ??= new MotionPage(this));
                break;
            case Screen.Drag:
                Place(_drag ??= new DragPage(Drag));
                break;
            case Screen.Custom:
                Place(Custom);
                break;
            case Screen.Board:
                Place(_board ??= new BoardPage(this));
                break;
            case Screen.Inbox:
                Place(_inbox ??= new InboxPage());
                break;
            case Screen.Files:
                Place(_files ??= new FilesPage(this));
                break;
            case Screen.Editor:
                Place(_editor ??= new EditorPage(this));
                break;
            case Screen.Stocks:
                Place(_stocks ??= new StocksPage(_toasts, Tree, Drag));
                break;
            case Screen.Rmm:
                Place(_rmm ??= new RmmPage(_toasts, ScrollToRow));
                break;
            case Screen.Chat:
                Place(_chat ??= new ChatPage(this));
                break;
            case Screen.Mail:
                Place(Mail);
                break;
            case Screen.Settings:
                Place(_settings ??= new SettingsPage(_toasts));
                break;
            case Screen.Glass:
                Place(_glass ??= new GlassPage(this));
                break;
            case Screen.Springs:
                Place(_springs ??= new SpringsPage(this));
                break;
            case Screen.Web:
                Place(_web ??= new WebPage());
                break;
        }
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
    private void Glow()
    {
        float alpha = Colors.IsDark ? 0.30f : 0.22f;
        ColorF accent = Colors.Accent;
        ColorF partner = Look.Partner(_accent);
        Box().Decorative()
            .Size(900).Absolute(-260, -320)
            .Radius(450).RadialGradient(accent.WithAlpha(alpha), accent.WithAlpha(0), RadialExtent.Edges);
        Box().Decorative()
            .Size(720).Absolute(-200, 420)
            .Radius(360).RadialGradient(partner.WithAlpha(alpha * 0.8f), partner.WithAlpha(0), RadialExtent.Edges);
        Box().Decorative().Size(900).Absolute(Width - 520, -360).Radius(450)
            .RadialGradient(partner.WithAlpha(alpha * 0.45f), partner.WithAlpha(0), RadialExtent.Edges);
    }

    // Below 1200 px, at the window's smallest, the page takes room from the margins.
    // Under this the Gallery narrows its padding and stacks what sits side by side (Below, ByWidth).
    internal const float Wide = 1200;

    // The bar across the top: the window's own title bar where the Gallery draws its frame (WindowFrame.Custom), so
    // it runs across the glow, with the sidebar's button after the window's buttons at the start (a Mac's traffic
    // lights), then the Gallery's mark and where in it the page is.
    private void TopBar()
    {
        bool custom = Window.Frame != WindowFrame.System;
        using (custom ? TitleBar() : Row().FillWidth().Height(44))
        {
            WindowButtons(TitleBarSide.Start);
            using (Row().PadStart(8).Gap(10).ItemsCenter().Grow())
            {
                DrawerButton(_drawer, ToggleDrawerCommand);
                using (Column().Decorative().Size(20).Center().Radius(6)
                    .LinearGradient(Colors.Accent, Look.Partner(_accent), 135))
                {
                    Icon(Look.Sparkle).Size(12).TextColor(Colors.OnAccent);
                }

                Text("Gallery").Small().Bold().TextColor(Colors.Text);
                if (_page != Screen.Home)
                {
                    Text("/").Decorative().Small().Muted();
                    Text(NameOf(_page), id: "where").Small().Muted();
                }
            }

            WindowButtons();
        }
    }

    // The sidebar: search, the pages by group, and the look of the Gallery in a popover at its foot.
    private void Sidebar()
    {
        using (Column(role: Role.Navigation, label: "Gallery").Pad(10).PadTop(2))
        using (Column().Grow().Pad(10).Gap(10).Radius(Look.PanelRadius).Glass())
        {
            SearchBox();
            PageList();
            using (Column().PadTop(8).BorderTop(1, Colors.Border))
            {
                LookButton();
            }
        }
    }

    private void SearchBox()
    {
        using (Row()
            .Height(34).PadX(10).Gap(8).ItemsCenter()
            .Fill(Colors.Well).Radius(Look.ControlRadius).Border(1, Colors.Border).RingsFocus())
        {
            Icon(Look.Search).Decorative().Size(15).Muted();
            // Escape clears the search, and with nothing to clear leaves the field, as a field's Escape does.
            Command? clear = _search.Text.Length > 0 ? ClearSearchCommand : null;
            TextField(_search, "Search pages", id: "search", label: "Search pages")
                .Grow().PadX(0).PadY(6)
                .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                .OnKey(Keys.Enter, OpenFirstMatchCommand).OnKey(Keys.Escape, clear);
            if (_search.Text.Length == 0)
            {
                Text(SearchKeys).Decorative()
                    .PadX(6).PadY(1)
                    .Radius(6).Border(1, Colors.Border).FontSize(Look.Caption - 1).Muted();
            }
        }
    }

    // The pages, by group: a quiet heading over each group, the page shown tinted in the accent.
    private void PageList()
    {
        using (Tabs(TabLook.Sidebar, label: "Pages").Grow().Gap(1).ScrollY())
        {
            ReadOnlySpan<char> query = _search.Text.Trim();
            string group = "";
            int shown = 0;
            for (int i = 0; i < Pages.Length; i++)
            {
                Entry entry = Pages[i];
                if (query.Length > 0 && !entry.Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry.Group != group)
                {
                    group = entry.Group;
                    Text(group, id: 500 + i).Decorative()
                        .PadX(10).PadTop(16).PadBottom(4)
                        .Caption().Muted();
                }

                Tab(entry.Name, entry.Page == _page, GoCommand(entry.Page), entry.Icon, id: entry.Key).PadY(7);
                shown++;
            }

            if (shown == 0)
            {
                Text("No page matches.")
                    .PadX(10).PadY(8)
                    .Small().Muted();
            }
        }
    }

    // The look at the sidebar's foot: a button naming the mode, with the accent beside it, that opens the pickers for
    // light, dark or system, the page transition and the accent.
    private void LookButton()
    {
        using (Within(Row(label: "Appearance")
            .PadX(10).PadY(8).Gap(10).ItemsCenter()
            .Radius(Look.ControlRadius).HoverFill(Colors.Hover).PressedFill(Colors.Pressed)
            .OnClick(ToggleLookCommand).Role(Role.Button).Expanded(_lookOpen)))
        {
            Icon(Look.Palette).Decorative().Size(18).Muted();
            Text("Appearance").Grow().Small();
            Text(Modes[_mode]).Decorative().Caption().Muted();
            Box().Decorative().Size(12).Radius(6).Fill(Colors.Accent);
            if (_lookOpen)
            {
                LookPopover();
            }
        }
    }

    private void LookPopover()
    {
        using (Popup(PopupPlacement.Above).OnDismiss(ToggleLookCommand).Width(244).Pad(14).Gap(10).Radius(14))
        {
            Text("Mode").Caption().Muted();
            using (Segmented(label: "Mode"))
            {
                for (int i = 0; i < Modes.Length; i++)
                {
                    Segment(Modes[i], _mode == i, PickModeCommand(i), id: i + 1).Grow();
                }
            }

            Text("Page transition").Caption().Muted().PadTop(4);
            using (Segmented(label: "Page transition"))
            {
                for (int i = 0; i < Motions.Length; i++)
                {
                    Segment(Motions[i], _motion == i, PickMotionCommand(i), id: i + 1).Grow();
                }
            }

            Text("Accent").Caption().Muted().PadTop(4);
            using (Row(role: Role.RadioGroup, label: "Accent").Gap(8).ItemsCenter())
            {
                for (int accent = 0; accent < Look.Accents.Length; accent++)
                {
                    bool on = accent == _accent;
                    ColorF ring = on ? Colors.Text : ColorF.Transparent;
                    string name = Look.AccentNames[accent];
                    using (Column(id: accent + 1, label: name)
                        .Size(28).Center()
                        .Radius(14).Border(2, ring)
                        .Tooltip(name).OnClick(PickAccentCommand(accent)).Role(Role.RadioButton, on))
                    {
                        Box().Decorative().Size(20).Fill(Look.Accents[accent]).Radius(10);
                    }
                }
            }
        }
    }

    [Command]
    private void ToggleLook() => _lookOpen = !_lookOpen;

    [Command]
    private void ToggleDrawer() => _drawer.Toggle();

    // Enter in the search opens the first page that matches.
    [Command]
    private void OpenFirstMatch()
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

    [Command]
    private void ClearSearch() => _search.SetText("");

    [Command]
    internal void Go(Screen page)
    {
        if (page == _page)
        {
            return;
        }

        _from = _page;
        _page = page;
        // Over the page, the sidebar has done its job once a page is picked; beside it, it shows the page's tab.
        if (_drawer.Overlay)
        {
            _drawer.Open = false;
        }
        else if (_drawer.Open)
        {
            ScrollIntoView(KeyOf(page));
        }
    }

    // The app's spellchecker, shared by Editor and Mail: the system's dictionaries, loaded off the app thread on first
    // use; until then every word counts as right.
    /// <summary>Whether spelling loads the system's dictionaries; tests and goldens turn it off, so every word is right
    /// on every machine.</summary>
    public bool LoadDictionaries { get; init; } = true;

    /// <summary>A spellchecker of the caller's own for Editor and Mail, in place of the system's
    /// dictionaries.</summary>
    public SpellChecker? Checker
    {
        init
        {
            _editorChecker = value;
            Spelling = value;
        }
    }

    private SpellChecker? _editorChecker;

    internal SpellChecker GallerySpelling()
    {
        if (_editorChecker == null)
        {
            _editorChecker = new SpellChecker();
            if (LoadDictionaries)
            {
                _ = _editorChecker.LoadAsync();
            }

            Spelling = _editorChecker;
        }

        return _editorChecker;
    }


    [Command]
    private void PickMotion(int motion) => _motion = motion;

    [Command]
    private void PickMode(int mode)
    {
        _mode = mode;
        Theme = Look.Make(_mode, _accent);
        ThemeWindows();
    }

    // The sidebar's swatches and the palette window pick the accent.
    [Command]
    internal void PickAccent(int accent)
    {
        _accent = accent;
        Theme = Look.Make(_mode, _accent);
        ThemeWindows();
    }

    // Keeps the windows Dialogs opened in this window's look when its mode or accent changes.
    private void ThemeWindows() => _dialogs?.ThemeWindows(Theme);

    // Ctrl K opens a closed sidebar to search it.
    [Command]
    private void FocusSearch()
    {
        _drawer.Open = true;
        Focus("search");
    }

    // A toast closed or its action was pressed: the pages whose toasts have an Undo, or count what closed, hear it.
    [Command]
    private void ToastChanged()
    {
        _dialogs?.ToastChanged();
        _mail?.ToastChanged();
    }

    private DialogsPage Dialogs => _dialogs ??= new DialogsPage(this, _toasts);
}
