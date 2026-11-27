// The gallery's shell: a glass sidebar of pages over a soft glow of the accent, the page on the right, and the
// switches for light, dark or system and for the accent. The pages are in Pages/.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public enum Page : byte
{
    Home,
    Text, Buttons, Fields, Rich, Lists, Layout, Menus, Dialogs, Drawing, Motion, Drag, Custom,
    Board, Inbox, Files, Editor, Stocks, Rmm, Chat, Mail, Settings, Glass, Springs,
}

public sealed partial class GalleryApp : UiApp
{
    public const int Width = 1320;
    public const int Height = 860;

    internal readonly record struct Entry(Page Page, string Name, string Group, VectorPath Icon);

    internal static readonly Entry[] Pages =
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

    public GalleryApp(Page page = Page.Home, int mode = 2, int accent = 0, int motion = 1)
    {
        _page = page;
        _motion = motion;
        _mode = mode;
        _accent = accent;
        Theme = Look.Make(_mode, _accent);
    }

    public Page CurrentPage => _page;
    public int Accent => _accent;
    internal ToastState Toasts => _toasts;

    // What the tests drive on the pages that have them.
    internal CustomPage Custom => _custom ??= new CustomPage(this);
    internal MailPage Mail => _mail ??= new MailPage(this);

    protected override void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        ui.Root.Fill(theme.Background);
        ui.Shortcut('k', KeyModifiers.Ctrl, FocusSearchCommand);
        Glow(ui);
        if (ui.CustomFrame)
        {
            TitleBar(ui);
        }

        using (ui.Row(key: 10, grow: true, fillWidth: true))
        {
            Sidebar(ui);
            // Each page has its own scroller, so a new page starts at the top, and its transition brings it in over
            // the last; the frame clips them, so neither moves over the sidebar.
            Edges pagePadding = ui.ByWidth(Wide, new Edges(20, 28, 28, 40), new Edges(40, 36, 48, 56));
            using (ui.Column(key: 11, grow: true, fillHeight: true, clip: true))
            using (ui.Column(
                key: (int)_page + 1000,
                transition: PageTransition(),
                grow: true,
                fillWidth: true,
                scroll: ScrollMode.Vertical,
                scrollbars: true,
                padding: pagePadding,
                alignItems: Align.Center,
                morph: 1))
            using (ui.Column(key: 1, fillWidth: true, maxWidth: 1060, gap: 28))
            {
                ShowPage(ui);
            }
        }

        if (_code >= 0)
        {
            CodeDialog(ui);
        }

        ui.Toasts(_toasts, ToastChangedCommand);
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
    private void CopyCode(UiContext ui)
    {
        ui.TextInput?.SetClipboardText(_codeText);
        _toasts.Show("Copied the code.", NoticeKind.Success, timeout: 2);
    }

    // The code of an example, as the app was built from it: where it is, then the code, which scrolls.
    private void CodeDialog(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        CodeBehind.Spot spot = CodeBehind.SpotFor(_code);
        RichTextStyle style = GalleryFonts.Code is FontId mono ? new RichTextStyle { Code = mono } : default;
        using (ui.Dialog(
            key: 950,
            label: spot.Label,
            onDismiss: CloseCodeCommand,
            width: ui.ByWidth(Wide, 760, 920),
            maxWidth: 920,
            gap: 14))
        {
            using (ui.Row(key: 1, gap: 12, alignItems: Align.Center))
            {
                using (ui.Column(key: 1, grow: true, gap: 2))
                {
                    ui.DialogTitle(spot.Title);
                    ReadOnlySpan<char> where = spot.Line > 0
                        ? ui.Format($"Pages/{spot.File}, from line {spot.Line}")
                        : ui.Format($"Pages/{spot.File}, the whole page");
                    ui.Text(where, key: 2, fontSize: Look.Small, textColor: theme.MutedText);
                }

                ui.Button(CopyCodeCommand, "Copy", key: 2);
                ui.Button(CloseCodeCommand, "Close", ButtonKind.Primary, key: 3).Default();
            }

            // The block scrolls both ways itself, so its sideways bar is at the foot of what shows, not of the code.
            ui.CodeBlock(_codeText, "cs", style, key: 2, maxHeight: 560, scroll: ScrollMode.Both);
        }
    }

    private void ShowPage(Ui<Command> ui)
    {
        switch (_page)
        {
            case Page.Home:
                (_home ??= new HomePage(this)).Render(ui);
                break;
            case Page.Text:
                (_text ??= new TextPage()).Render(ui);
                break;
            case Page.Buttons:
                (_buttons ??= new ButtonsPage(this)).Render(ui);
                break;
            case Page.Fields:
                (_fields ??= new FieldsPage()).Render(ui);
                break;
            case Page.Rich:
                (_rich ??= new RichPage(this)).Render(ui);
                break;
            case Page.Lists:
                (_lists ??= new ListsPage()).Render(ui);
                break;
            case Page.Layout:
                (_layout ??= new LayoutPage(this)).Render(ui);
                break;
            case Page.Menus:
                (_menus ??= new MenusPage()).Render(ui);
                break;
            case Page.Dialogs:
                Dialogs.Render(ui);
                break;
            case Page.Drawing:
                (_drawing ??= new DrawingPage(this)).Render(ui);
                break;
            case Page.Motion:
                (_motionPage ??= new MotionPage(this)).Render(ui);
                break;
            case Page.Drag:
                (_drag ??= new DragPage(Drag, this)).Render(ui);
                break;
            case Page.Custom:
                Custom.Render(ui);
                break;
            case Page.Board:
                (_board ??= new BoardPage(this)).Render(ui);
                break;
            case Page.Inbox:
                (_inbox ??= new InboxPage(this)).Render(ui);
                break;
            case Page.Files:
                (_files ??= new FilesPage(this)).Render(ui);
                break;
            case Page.Editor:
                (_editor ??= new EditorPage(this)).Render(ui);
                break;
            case Page.Stocks:
                (_stocks ??= new StocksPage(_toasts, Tree, Drag)).Render(ui);
                break;
            case Page.Rmm:
                (_rmm ??= new RmmPage(_toasts, ScrollToRow)).Render(ui);
                break;
            case Page.Chat:
                (_chat ??= new ChatPage(this)).Render(ui);
                break;
            case Page.Mail:
                Mail.Render(ui);
                break;
            case Page.Settings:
                (_settings ??= new SettingsPage(_toasts)).Render(ui);
                break;
            case Page.Glass:
                (_glass ??= new GlassPage(this)).Render(ui);
                break;
            case Page.Springs:
                (_springs ??= new SpringsPage(this)).Render(ui);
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
    private void Glow(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        float alpha = theme.IsDark ? 0.30f : 0.22f;
        ColorF accent = theme.Accent;
        ColorF partner = Look.Partner(_accent);
        ui.Box(
            key: 1,
            role: Role.Decoration,
            size: 900,
            radius: 450,
            absolute: (-260, -320)).RadialGradient(accent.WithAlpha(alpha), accent.WithAlpha(0), toEdges: true);
        ui.Box(
            key: 2,
            role: Role.Decoration,
            size: 720,
            radius: 360,
            absolute: (-200, 420)).RadialGradient(partner.WithAlpha(alpha * 0.8f), partner.WithAlpha(0), toEdges: true);
        ui.Box(
            key: 3,
            role: Role.Decoration,
            size: 900,
            radius: 450,
            absolute: (Width - 520, -360))
            .RadialGradient(partner.WithAlpha(alpha * 0.45f), partner.WithAlpha(0), toEdges: true);
    }

    // Below 1200 px, at the window's smallest, the page takes room from the margins.
    // Under this the Gallery narrows its padding and stacks what sits side by side (ui.Below, ui.ByWidth).
    internal const float Wide = 1200;

    // The window's own title bar: the Gallery draws its frame (WindowFrame.Custom), so the bar runs across the glow.
    private static void TitleBar(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.TitleBar(key: 9, padding: new Edges(16, 0, 0, 0)))
        {
            ui.WindowButtons(TitleBarSide.Start);
            ui.Text("gpu-cs · Gallery", key: 1, grow: true, fontSize: Look.Small, textColor: theme.Text);
            ui.WindowButtons();
        }
    }

    private void Sidebar(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        // One width at every window size: 248 under 1200 px and 284 over it jumped 36 px in a frame as a resize
        // crossed the breakpoint, which the user saw as the sidebar stretching.
        using (ui.Column(key: 1, width: 248, fillHeight: true, padding: 14))
        using (ui.Column(
            key: 1,
            grow: true,
            padding: new Edges(14, 18, 14, 14),
            gap: 14,
            radius: Look.PanelRadius).Glass())
        {
            // The mark and the name.
            using (ui.Row(key: 1, gap: 12, alignItems: Align.Center, padding: (6, 2)))
            {
                using (ui.Column(
                    key: 1,
                    role: Role.Decoration,
                    size: 36,
                    center: true,
                    radius: 11)
                    .LinearGradient(theme.Accent, Look.Partner(_accent), 135)
                    .Shadow(0, 6, 16, theme.Accent.WithAlpha(0.35f)))
                {
                    ui.Icon(Look.Sparkle, key: 1, size: 20, textColor: theme.OnAccent);
                }

                using (ui.Column(key: 2, gap: 1))
                {
                    ui.Text("gpu-cs", key: 1, fontSize: Look.Lead, bold: true);
                    ui.Text("Gallery", key: 2, fontSize: Look.Caption, textColor: theme.MutedText);
                }
            }

            // Search.
            // A faint wash over the glass: white in the dark theme, black in the light.
            ColorF searchFill = theme.IsDark ? new ColorF(1, 1, 1, 0.05f) : new ColorF(0, 0, 0, 0.04f);
            using (ui.Row(
                key: 2,
                gap: 8,
                alignItems: Align.Center,
                padding: (10, 0),
                height: 36,
                radius: Look.ControlRadius,
                fill: searchFill,
                border: (1, theme.Border)).RingsFocus())
            {
                ui.Icon(Look.Search, key: 1, role: Role.Decoration, size: 16, textColor: theme.MutedText);
                ui.TextField(
                    _search,
                    "Search pages",
                    key: "search",
                    label: "Search pages",
                    grow: true,
                    padding: (0, 6),
                    fill: ColorF.Transparent,
                    border: (0, ColorF.Transparent)).OnKey(_searchKey, SearchKeyCommand);
                if (_search.Text.Length == 0)
                {
                    ui.Text(
                        "Ctrl K",
                        key: 3,
                        role: Role.Decoration,
                        padding: (6, 2),
                        fontSize: Look.Caption - 1,
                        textColor: theme.MutedText,
                        radius: 6,
                        border: (1, theme.Border));
                }
            }

            // The pages, by group.
            using (ui.Column(key: 3, grow: true, scroll: ScrollMode.Vertical, gap: 2))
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
                        ui.Text(
                            group,
                            key: 500 + i,
                            role: Role.Decoration,
                            padding: new Edges(10, 14, 10, 6),
                            fontSize: Look.Caption,
                            bold: true,
                            textColor: theme.MutedText);
                    }

                    NavItem(ui, i, entry);
                    shown++;
                }

                if (shown == 0)
                {
                    ui.Text(
                        "No page matches.",
                        key: 999,
                        fontSize: Look.Small,
                        textColor: theme.MutedText,
                        padding: (10, 8));
                }
            }

            // Look: light, dark or system, and the accent.
            using (ui.Column(
                key: 4,
                gap: 12,
                padding: new Edges(4, 12, 4, 4),
                border: (new Edges(0, 1, 0, 0), theme.Border)))
            {
                using (ui.Segmented(key: 1, label: "Appearance"))
                {
                    for (int i = 0; i < Modes.Length; i++)
                    {
                        ui.Segment(_mode == i, PickModeCommand(i), Modes[i], key: i + 1, grow: true);
                    }
                }

                using (ui.Segmented(key: 3, label: "Page transition"))
                {
                    for (int i = 0; i < Motions.Length; i++)
                    {
                        ui.Segment(_motion == i, PickMotionCommand(i), Motions[i], key: i + 1, grow: true);
                    }
                }

                using (ui.Row(key: 2, role: Role.RadioGroup, label: "Accent", gap: 8, alignItems: Align.Center))
                {
                    for (int accent = 0; accent < Look.Accents.Length; accent++)
                    {
                        bool on = accent == _accent;
                        ColorF ring = on ? theme.Text : ColorF.Transparent;
                        string name = Look.AccentNames[accent];
                        using (ui.Column(
                            key: accent + 1,
                            label: name,
                            tooltip: name,
                            size: 26,
                            center: true,
                            radius: 13,
                            border: (2, ring),
                            onClick: PickAccentCommand(accent)).Role(Role.RadioButton, on))
                        {
                            ui.Box(key: 1, role: Role.Decoration, size: 18, radius: 9, fill: Look.Accents[accent]);
                        }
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
        using (ui.Row(
            key: key + 1,
            label: entry.Name,
            gap: 11,
            padding: (10, 8),
            alignItems: Align.Center,
            radius: Look.ControlRadius,
            fill: fill,
            hoverFill: hoverFill,
            pressedFill: theme.Pressed,
            onClick: GoCommand(entry.Page)).Role(Role.Tab, selected))
        {
            ui.Icon(entry.Icon, key: 1, role: Role.Decoration, size: 18, textColor: iconColor);
            ui.Text(
                entry.Name,
                key: 2,
                role: Role.Decoration,
                fontSize: Look.Small + 0.5f,
                textColor: theme.Text).Bold(selected);
        }
    }

    // Enter opens the first page that matches; Escape clears the search, or leaves the field when it is empty.
    [Command]
    private void SearchKey(UiContext ui)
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
            {
                _search.SetText("");
            }
            else
            {
                Tree.Focus(-1, ui.Now);
            }
        }
        else
        {
            _searchKey.Handled = false;
        }
    }

    [Command]
    internal void Go(Page page)
    {
        if (page == _page)
        {
            return;
        }

        _from = _page;
        _page = page;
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

    [Command]
    private void FocusSearch(UiContext ui) => Tree.FocusKeyed("search", ui.Now);

    // A toast closed or its action was pressed: the pages whose toasts have an Undo, or count what closed, hear it.
    [Command]
    private void ToastChanged()
    {
        _dialogs?.ToastChanged();
        _mail?.ToastChanged();
    }

    private DialogsPage Dialogs => _dialogs ??= new DialogsPage(this, _toasts);

    // The soonest of the pages' timers: the window sleeps until then. Stocks and RMM move only while shown.
    protected override double NextTick(UiContext ui)
    {
        double next = double.PositiveInfinity;
        if (_dialogs != null)
        {
            next = Math.Min(next, _dialogs.NextTick());
        }

        if (_motionPage != null)
        {
            next = Math.Min(next, _motionPage.SaveDue);
        }

        if (_chat != null)
        {
            next = Math.Min(next, _chat.NextTick());
        }

        if (_page == Page.Stocks && _stocks != null)
        {
            next = Math.Min(next, _stocks.NextTick());
        }

        if (_page == Page.Rmm && _rmm != null)
        {
            next = Math.Min(next, _rmm.NextTick());
        }

        return next;
    }

    protected override void OnTick(UiContext ui)
    {
        double now = ui.Now;
        if (_page == Page.Stocks)
        {
            _stocks?.Tick(now);
        }

        if (_page == Page.Rmm)
        {
            _rmm?.Tick(now);
        }

        _chat?.Tick(now);
        _dialogs?.Tick(now);
        _motionPage?.Tick(now);
        Invalidate();
    }
}
