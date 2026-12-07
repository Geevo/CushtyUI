// Editor: a writing app on the rich editor. Documents in tabs, a menu bar, a toolbar that follows the caret, an
// outline of the headings that jumps to them, find with every match lit, spelling with suggestions, zoom, and real
// files: Open and Save go through the system's dialogs and read and write Markdown, HTML or plain text, and a file
// dropped on the page opens in a new tab.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class EditorPage : GalleryView
{
    /// <summary>An open document: its state, where it lives, and the text version it was last saved at.</summary>
    private sealed class Document
    {
        private static int s_ids;
        public readonly int Id = ++s_ids;
        public readonly string Key;
        public string Name;
        public string? Path;
        public string? Shown; // the path as the status bar shows it, with ~ for home
        public readonly RichTextState State;
        public int Saved;
        public int CountedAt = -1; // the text version Words and Chars were counted at
        public int Words;
        public int Chars;

        public Document(string name, string? path, RichTextState state)
        {
            Key = "ed-doc-" + Id;
            Name = name;
            Path = path;
            State = state;
            state.MarkdownShortcuts = true;
            Saved = state.TextVersion;
        }

        public bool Dirty => State.TextVersion != Saved;
    }

    private const string LaunchPlan =
        "# Launch plan\n\n" +
        "Everything we need to ship **version 2.4** on the first of December. Use the outline on the left to jump " +
        "between sections, Ctrl+F to find, and right-click a word with a squiggle for suggestions.\n\n" +
        "## Goals\n\n" +
        "- Ship the gallery with *every* showcase working for real\n" +
        "- Keep idle frames at zero allocations\n" +
        "  - checked under NativeAOT\n" +
        "  - on NVIDIA, Intel and lavapipe\n" +
        "- Write the release notes in plain, short sentences\n\n" +
        "## Schedule\n\n" +
        "1. Freeze features on the 17th\n" +
        "2. Two weeks of fixes, then a release candidate\n" +
        "3. Ship, and definately celebrate\n\n" +
        "### Risks\n\n" +
        "> A demo has to feel real. If something only looks like it works, it doesn't.\n\n" +
        "The biggest risk is pacing on real hardware: a nested compositor flatters it. Check on the laptop, at " +
        "60 Hz, and on the desktop at 240 Hz.\n\n" +
        "### Owners\n\n" +
        "- Rendering and text: the core team\n" +
        "- Gallery pages: whoever wrote the component\n" +
        "- Docs: [the docs folder](https://example.com/gpu-cs/docs)\n\n" +
        "## Build\n\n" +
        "Publish a single file with no runtime to install:\n\n" +
        "```\ndotnet publish samples/Gallery -c Release -p:PublishAot=true\n```\n\n" +
        "## After launch\n\n" +
        "Watch the issues for a week. Anything that crashes or leaks comes first; anything that looks wrong comes " +
        "next; ideas wait for 2.5.\n";

    private const string MeetingNotes =
        "# Meeting notes\n\n" +
        "Monday, with the gallery team.\n\n" +
        "## Decisions\n\n" +
        "- The Editor page reads and writes real files\n" +
        "- Drag previews stay flat: no tilt\n\n" +
        "## Actions\n\n" +
        "1. Check pacing on the laptop\n" +
        "2. Finish the outline and find\n" +
        "3. Book the next review\n";

    // The file formats, as indices into Filters and Extensions and as the Export menu's ids.
    private const int MarkdownFormat = 0;
    private const int Html = 1;
    private const int PlainText = 2;

    private static readonly FileFilter[] Filters =
        [new("Markdown", "md;markdown"), new("HTML", "html;htm"), new("Plain text", "txt"), new("Every file", "*")];
    private static readonly string[] Extensions = [".md", ".html", ".txt"];
    private static readonly string[] Menus = ["File", "Edit", "Format", "View", "Help"];
    private static readonly int[] Zooms = [75, 90, 100, 110, 125, 150, 175, 200];
    private const int ZoomDefault = 2; // 100%

    // The paragraph styles, in the order of the style list and the Format menu.
    private static readonly RichBlockKind[] StyleKinds =
    [
        RichBlockKind.Paragraph, RichBlockKind.Heading1, RichBlockKind.Heading2, RichBlockKind.Heading3,
        RichBlockKind.Bullet, RichBlockKind.Numbered, RichBlockKind.Quote, RichBlockKind.Code,
    ];
    private static readonly SelectOption[] Styles =
    [
        new("Paragraph"), new("Heading 1"), new("Heading 2"), new("Heading 3"),
        new("Bulleted list"), new("Numbered list"), new("Quote"), new("Code block"),
    ];

    private static readonly (string Keys, string Does)[] Shortcuts =
    [
        ("Ctrl+N", "New document"), ("Ctrl+O", "Open"), ("Ctrl+S", "Save"), ("Ctrl+Shift+S", "Save as"),
        ("Ctrl+W", "Close the tab"), ("Ctrl+Tab, Ctrl+PgDn", "Next tab"), ("Ctrl+Shift+PgUp, PgDn", "Move the tab"),
        ("Ctrl+F", "Find"), ("F3, Shift+F3", "Next, previous match"),
        ("Ctrl+B, I, U", "Bold, italic, underline"), ("Ctrl+K", "Link"), ("Ctrl+= , Ctrl+-", "Zoom in, out"),
        ("Ctrl+0", "Actual size"),
        ("# , ## , ###", "Headings as you type"), ("- , 1. , >", "Lists and quotes"),
        ("Tab, Shift+Tab", "Nest a list item"), ("Ctrl+Z, Ctrl+Y", "Undo, redo"),
    ];

    private readonly GalleryApp _app;
    private readonly RichToolbar _toolbar;
    private readonly List<Document> _documents = [];
    private readonly RichTextState _none = new(); // what the toolbar reads with no document open
    private int _tab;                             // the open tab
    private int _untitled;                        // untitled documents made so far, to number the next
    private bool _ready;
    private int _menu = -1;                       // the open menu, or -1
    private int _subMenu = -1;                    // the open submenu, or -1
    private int _zoom = ZoomDefault;
    private bool _outline = true;
    private bool _statusBar = true;
    private readonly SplitState _split = new(220, 150, 360);
    private readonly SelectState _style = new();

    private bool _findOpen;
    private bool _findCase;
    private readonly TextEditor _find = new(64) { KeepsUndo = false };
    private readonly KeyState _findKey = new();

    // The blocks that are headings, scanned once per text version of one document.
    private int[] _heads = new int[16];
    private int _headCount;
    private int _headsOf = -1;
    private Document? _headsDocument;

    private int _closing = -1;    // the tab the Save / Don't save / Cancel dialog asks about
    private bool _closeAfterSave; // Save in that dialog went to a save dialog first
    private int _saving = -1;     // the tab a save dialog is open for
    private int _export = -1;     // the format that dialog exports to, or -1 to save the document itself
    private bool _keysOpen;
    private bool _aboutOpen;

    private bool _context;
    private Misspelling? _misspelling;
    private char[] _clip = new char[256];

    public EditorPage(GalleryApp app)
    {
        _app = app;
        _toolbar = new RichToolbar(app, () => CurrentState);
    }

    private RichTextState CurrentState => _documents.Count > 0 ? _documents[_tab].State : _none;
    private Document? Current => _documents.Count > 0 ? _documents[_tab] : null;

    private bool HasDocument(int at) => at >= 0 && at < _documents.Count;

    private void Init()
    {
        _ready = true;
        _documents.Add(new Document("Launch plan.md", null, RichTextState.FromMarkdown(LaunchPlan)));
        _documents.Add(new Document("Meeting notes.md", null, RichTextState.FromMarkdown(MeetingNotes)));
        // Spelling from the system's dictionaries, loaded off the app thread; until then every word counts as right.
        _app.GallerySpelling();
    }

    protected override void Render()
    {
        if (!_ready)
        {
            Init();
        }

        Header(
            "SHOWCASE",
            "Editor",
            "A writing app on the rich editor. Open and save real files as Markdown, HTML or plain text, or drop " +
            "one on the page. The outline follows the headings and jumps to them; Ctrl+F lights every match; " +
            "right-click a misspelled word for suggestions.");
        AddShortcuts();

        // A file dragged over the page thickens the border in the accent and lays a veil saying what a drop does.
        bool over = IsDragOver(DropCommand);
        float borderWidth = over ? 2 : 1;
        ColorF border = over ? Colors.Accent : Colors.Border;
        var shadow = new ColorF(0, 0, 0, Colors.IsDark ? 0.25f : 0.04f);
        using (Column()
            .Height(680).FillWidth()
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(borderWidth, border)
            .Shadow(new BoxShadow(0, 1, 2, shadow)).Clip().OnFileDrop(DropCommand))
        {
            EditorMenuBar();
            DocumentTabs();
            Box(role: Role.Decoration).Height(1).FillWidth().Fill(Colors.Border);
            Toolbar();
            FindBar();
            Box(role: Role.Decoration).Height(1).FillWidth().Fill(Colors.Border);
            if (Current is { } doc)
            {
                if (_outline)
                {
                    using (Split(_split, label: "Outline and document").FillWidth().Grow())
                    {
                        OutlinePane(doc);
                        Paper(doc);
                    }
                }
                else
                {
                    using (Column().FillWidth().Grow())
                    {
                        Paper(doc);
                    }
                }
            }
            else
            {
                NoDocument();
            }

            if (_statusBar)
            {
                Box(role: Role.Decoration).Height(1).FillWidth().Fill(Colors.Border);
                StatusBar();
            }

            if (over)
            {
                ColorF veil = Colors.Surface.WithAlpha(0.88f);
                using (Column(role: Role.Decoration)
                    .FillWidth().FillHeight().Gap(10).Center().Absolute(0, 0)
                    .Fill(veil))
                {
                    Icon(Look.Open).Size(32).TextColor(Colors.AccentText);
                    Text("Drop to open it in a new tab").FontSize(Look.Lead).Bold();
                    Text("Markdown, HTML or plain text").FontSize(Look.Small).TextColor(Colors.MutedText);
                }
            }
        }

        TabPreview();
        if (_context && Current != null)
        {
            EditorContextMenu();
        }

        if (_toolbar.LinkOpen)
        {
            _toolbar.LinkDialog(CurrentUi);
        }

        if (HasDocument(_closing))
        {
            SaveChangesDialog();
        }

        if (_keysOpen)
        {
            KeysDialog();
        }

        if (_aboutOpen)
        {
            MessageBox(
                "About Editor",
                "A gpu-cs showcase: the rich editor with tabs, menus, an outline, find, spelling and real files. " +
                "Every part of it is drawn on the GPU.",
                CloseDialogsCommand);
        }
    }

    private void AddShortcuts()
    {
        Shortcut(Keys.N, KeyModifiers.Ctrl, NewCommand);
        Shortcut(Keys.O, KeyModifiers.Ctrl, OpenFilesCommand);
        Shortcut(Keys.S, KeyModifiers.Ctrl, SaveCommand);
        Shortcut(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift, SaveAsCommand);
        Shortcut(Keys.W, KeyModifiers.Ctrl, CloseCommand(-1));
        Shortcut(Keys.F, KeyModifiers.Ctrl, FindCommand);
        Shortcut(Keys.F3, KeyModifiers.None, FindNextCommand);
        Shortcut(Keys.F3, KeyModifiers.Shift, FindPreviousCommand);
        Shortcut('=', KeyModifiers.Ctrl, ZoomCommand(1));
        Shortcut('=', KeyModifiers.Ctrl | KeyModifiers.Shift, ZoomCommand(1));
        Shortcut('-', KeyModifiers.Ctrl, ZoomCommand(-1));
        Shortcut(Keys.D0, KeyModifiers.Ctrl, ZoomCommand(0));
        Shortcut(Keys.Tab, KeyModifiers.Ctrl, StepTabCommand(1));
        Shortcut(Keys.Tab, KeyModifiers.Ctrl | KeyModifiers.Shift, StepTabCommand(-1));
        Shortcut(Keys.PageUp, KeyModifiers.Ctrl, StepTabCommand(-1));
        Shortcut(Keys.PageDown, KeyModifiers.Ctrl, StepTabCommand(1));
        Shortcut(Keys.PageUp, KeyModifiers.Ctrl | KeyModifiers.Shift, MoveTabByCommand(-1));
        Shortcut(Keys.PageDown, KeyModifiers.Ctrl | KeyModifiers.Shift, MoveTabByCommand(1));
    }

    private void EditorMenuBar()
    {
        using (MenuBar().FillWidth().Pad(8, 4).Fill(ColorF.Transparent))
        {
            for (int menu = 0; menu < Menus.Length; menu++)
            {
                bool open = _menu == menu;
                Command click = open ? CloseMenuCommand : OpenMenuCommand(menu);
                using (MenuTitle(open, click, Menus[menu], id: menu + 1))
                {
                    if (open)
                    {
                        MenuPopup(menu);
                    }
                }
            }
        }
    }

    private void MenuPopup(int menu)
    {
        RichTextState state = CurrentState;
        bool open = Current != null;
        using (Menu().OnDismiss(CloseMenuCommand))
        {
            switch (menu)
            {
                case 0:
                    FileMenu(open);
                    break;
                case 1:
                    EditMenu(state, open);
                    break;
                case 2:
                    FormatMenu(state, open);
                    break;
                case 3:
                    ViewMenu();
                    break;
                case 4:
                    MenuItem(ShowKeysCommand, "Keyboard shortcuts");
                    MenuItem(ShowAboutCommand, "About Editor");
                    break;
            }
        }
    }

    private void FileMenu(bool open)
    {
        var saveAsChord = new KeyChord(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift);
        MenuItem(NewCommand, "New", new KeyChord(Keys.N, KeyModifiers.Ctrl), Look.Plus);
        MenuItem(OpenFilesCommand, "Open…", new KeyChord(Keys.O, KeyModifiers.Ctrl), Look.Open);
        MenuSeparator();
        MenuItem(SaveCommand, "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl)).Disabled(!open);
        MenuItem(SaveAsCommand, "Save as…", saveAsChord).Disabled(!open);
        bool exportOpen = _subMenu == 0;
        Command exportClick = exportOpen ? CloseSubMenuCommand : OpenSubMenuCommand(0);
        using (SubMenu(exportOpen, exportClick, "Export").Disabled(!open))
        {
            if (exportOpen)
            {
                using (Menu(PopupPlacement.Right).OnDismiss(CloseSubMenuCommand))
                {
                    MenuItem(ExportCommand(MarkdownFormat), "Markdown…");
                    MenuItem(ExportCommand(Html), "HTML…");
                    MenuItem(ExportCommand(PlainText), "Plain text…");
                }
            }
        }

        MenuSeparator();
        MenuItem(CloseCommand(-1), "Close", new KeyChord(Keys.W, KeyModifiers.Ctrl)).Disabled(!open);
    }

    private void EditMenu(RichTextState state, bool open)
    {
        bool noMatches = state.MatchCount == 0;
        MenuItem(UndoCommand, "Undo", new KeyChord(Keys.Z, KeyModifiers.Ctrl), Look.Undo)
            .Disabled(!state.CanUndo);
        MenuItem(RedoCommand, "Redo", new KeyChord(Keys.Y, KeyModifiers.Ctrl), Look.Redo)
            .Disabled(!state.CanRedo);
        MenuSeparator();
        MenuItem(CutCommand, "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl)).Disabled(!state.HasSelection);
        MenuItem(CopyCommand, "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy)
            .Disabled(!state.HasSelection);
        MenuItem(PasteCommand, "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl)).Disabled(!open);
        MenuItem(SelectAllCommand, "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl)).Disabled(!open);
        MenuSeparator();
        MenuItem(FindCommand, "Find…", new KeyChord(Keys.F, KeyModifiers.Ctrl), Look.Search).Disabled(!open);
        MenuItem(FindNextCommand, "Find next", new KeyChord(Keys.F3)).Disabled(noMatches);
        MenuItem(FindPreviousCommand, "Find previous", new KeyChord(Keys.F3, KeyModifiers.Shift))
            .Disabled(noMatches);
    }

    private void FormatMenu(RichTextState state, bool open)
    {
        MarkCheck(1, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
        MarkCheck(2, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
        MarkCheck(3, RichMark.Underline, "Underline", new KeyChord(Keys.U, KeyModifiers.Ctrl));
        MarkCheck(4, RichMark.Strikethrough, "Strikethrough", default);
        MarkCheck(5, RichMark.Code, "Code", default);
        MenuSeparator();
        bool stylesOpen = _subMenu == 1;
        Command stylesClick = stylesOpen ? CloseSubMenuCommand : OpenSubMenuCommand(1);
        using (SubMenu(stylesOpen, stylesClick, "Paragraph style").Disabled(!open))
        {
            if (stylesOpen)
            {
                using (Menu(PopupPlacement.Right).OnDismiss(CloseSubMenuCommand))
                {
                    int style = StyleOf(state);
                    for (int i = 0; i < Styles.Length; i++)
                    {
                        MenuCheck(style == i, SetStyleCommand(i), Styles[i].Label, id: i + 1);
                    }
                }
            }
        }

        MenuSeparator();
        string linkLabel = state.LinkAt(state.Caret) != null ? "Edit link…" : "Link…";
        MenuItem(OpenLinkCommand, linkLabel, new KeyChord(Keys.K, KeyModifiers.Ctrl), Look.Link)
            .Disabled(!open);
        MenuItem(ClearFormattingCommand, "Clear formatting", default, Look.Eraser).Disabled(!open);
    }

    private void ViewMenu()
    {
        MenuCheck(_outline, ToggleOutlineCommand, "Outline");
        MenuCheck(_statusBar, ToggleStatusBarCommand, "Status bar");
        MenuSeparator();
        bool zoomOpen = _subMenu == 2;
        Command zoomClick = zoomOpen ? CloseSubMenuCommand : OpenSubMenuCommand(2);
        using (SubMenu(zoomOpen, zoomClick, "Zoom"))
        {
            if (zoomOpen)
            {
                using (Menu(PopupPlacement.Right).OnDismiss(CloseSubMenuCommand))
                {
                    MenuItem(ZoomCommand(1), "Zoom in", new KeyChord('=', KeyModifiers.Ctrl))
                        .Disabled(_zoom == Zooms.Length - 1);
                    MenuItem(ZoomCommand(-1), "Zoom out", new KeyChord('-', KeyModifiers.Ctrl))
                        .Disabled(_zoom == 0);
                    MenuItem(
                        ZoomCommand(0),
                        "Actual size",
                        new KeyChord(Keys.D0, KeyModifiers.Ctrl));
                    MenuSeparator();
                    for (int i = 0; i < Zooms.Length; i++)
                    {
                        ReadOnlySpan<char> zoomLabel = Format($"{Zooms[i]}%");
                        MenuCheck(_zoom == i, ZoomToCommand(i), zoomLabel, id: 10 + i);
                    }
                }
            }
        }
    }

    private void MarkCheck(int key, RichMark mark, string label, KeyChord chord)
    {
        bool on = CurrentState.MarkState(mark) == RichMarkState.On;
        MenuCheck(on, ToggleMarkCommand(mark), label, chord, id: key).Disabled(Current == null);
    }

    // A tab's drag payload is TabPayload + its document's id, and its morph id TabMorph + the same.
    private const int TabPayload = 100_000;
    private const int TabMorph = 20_000;

    // The open document dragged by its tab, or null.
    private Document? DraggedTab()
    {
        DragState drag = _app.Drag;
        if (!drag.Active || drag.External || drag.Payload < TabPayload)
        {
            return null;
        }

        foreach (Document doc in _documents)
        {
            if (doc.Id == drag.Payload - TabPayload)
            {
                return doc;
            }
        }

        return null;
    }

    // The tabs: one per document, a dot while it has unsaved changes, a close button, and + for a new one. Drag a
    // tab along the strip and the others part to make room, as cards do on the board; it lands where the gap is.
    private void DocumentTabs()
    {
        Document? dragged = DraggedTab();
        Command drop = DropTabCommand;
        // The gap: where the tab would land, read by gpu-cs from the tabs' own widths.
        int gap = dragged == null ? -1 : DropSlot(drop, _documents.IndexOf(dragged));

        using (Row(role: Role.TabList, label: "Documents")
            .FillWidth().Pad(8, 2, 8, 6).Gap(4).ItemsCenter().OnDrop(drop))
        {
            int shown = 0;
            for (int i = 0; i <= _documents.Count; i++)
            {
                if (shown == gap && dragged != null)
                {
                    DropGap(id: -2);
                    gap = -1;
                }

                if (i == _documents.Count)
                {
                    break;
                }

                Document doc = _documents[i];
                if (doc == dragged)
                {
                    continue;
                }

                shown++;
                bool selected = i == _tab;
                ColorF fill = selected ? Colors.Background : ColorF.Transparent;
                ColorF hoverFill = selected ? Colors.Background : Colors.Hover;
                float borderWidth = selected ? 1 : 0;
                ColorF border = selected ? Colors.Border : ColorF.Transparent;
                using (Row(id: 10 + doc.Id, label: doc.Name)
                    .Height(32).MaxWidth(220).Pad(12, 0, 6, 0).Gap(6).ItemsCenter()
                    .Fill(fill).HoverFill(hoverFill).Radius(8).Border(borderWidth, border).Morph(TabMorph + doc.Id)
                    .OnClick(SelectTabCommand(i))
                    .Role(Role.Tab, selected)
                    .Draggable(TabPayload + doc.Id, DragAxis.Horizontal))
                {
                    TabFace(doc, i, selected);
                }
            }

            using (Column(id: -1, role: Role.Button, label: "New document")
                .Size(30).Center()
                .HoverFill(Colors.Hover).PressedFill(Colors.Pressed).Radius(8)
                .Tooltip("New document (Ctrl+N)").OnClick(NewCommand))
            {
                Icon(Look.Plus, role: Role.Decoration).Size(16).TextColor(Colors.MutedText);
            }
        }
    }

    private void TabFace(Document doc, int tab, bool selected)
    {
        ColorF iconColor = selected ? Colors.AccentText : Colors.MutedText;
        ColorF nameColor = selected ? Colors.Text : Colors.MutedText;
        Icon(Look.Doc, role: Role.Decoration).Size(14).TextColor(iconColor);
        Text(doc.Name).FontSize(Look.Small).TextColor(nameColor).Ellipsis().Bold(selected);
        bool dirty = doc.Dirty;
        string closeLabel = dirty ? "Close (not saved)" : "Close";
        string closeTip = dirty ? "Not saved. Close" : "Close";
        using (Column(role: Role.Button, label: closeLabel)
            .Size(22).Center()
            .HoverFill(Colors.Hover).PressedFill(Colors.Pressed).Radius(6)
            .Tooltip(closeTip).OnClick(CloseCommand(tab)))
        {
            // A dot while the document has unsaved changes, else a cross: a plus turned 45 degrees.
            if (dirty)
            {
                Box(role: Role.Decoration).Size(8).Fill(Colors.Accent).Radius(4);
            }
            else
            {
                Icon(Look.Plus, role: Role.Decoration).Size(14).TextColor(Colors.MutedText).Rotate(45);
            }
        }
    }

    // The tab under the pointer: lifted, a little larger, on a soft shadow, flat. On a drop it settles into its place.
    private void TabPreview()
    {
        if (DraggedTab() is not { } doc)
        {
            return;
        }

        int tab = _documents.IndexOf(doc);
        DragState drag = _app.Drag;
        using (DragPreview())
        using (Row()
            .Width(drag.SourceSize.X).Height(drag.SourceSize.Y).Pad(12, 0, 6, 0).Gap(6)
            .ItemsCenter()
            .Fill(Colors.Background).Radius(8).Lifted().Morph(TabMorph + doc.Id))
        {
            TabFace(doc, tab, tab == _tab);
        }
    }

    private void Toolbar()
    {
        RichTextState state = CurrentState;
        _style.Selected = StyleOf(state);
        bool noDocument = Current == null;
        ColorF findColor = _findOpen ? Colors.Accent : Colors.Text;
        using (Row(role: Role.ToolBar, label: "Formatting")
            .FillWidth().Pad(10, 6).Gap(10).ItemsCenter())
        {
            using (Column().Width(160))
            {
                Select(_style, Styles, SetStyleCommand(-1), label: "Paragraph style")
                    .FillWidth()
                    .Disabled(noDocument);
            }

            using (Row().Grow())
            {
                Show(_toolbar);
            }

            IconButton(3, Look.Search, "Find (Ctrl+F)", findColor, FindCommand).Disabled(noDocument);
        }
    }

    // Find: slides open under the toolbar. Typing finds as you go; Enter and Shift+Enter step, Escape closes.
    private void FindBar()
    {
        float height = _findOpen ? 46 : 0;
        ColorF tint = Colors.IsDark ? new ColorF(1, 1, 1, 0.03f) : new ColorF(0, 0, 0, 0.025f);
        using (Row(role: Role.Group, label: "Find")
            .Height(height).FillWidth().Pad(12, 0).Gap(8).ItemsCenter()
            .Fill(tint).Clip())
        {
            if (!_findOpen)
            {
                return;
            }

            RichTextState state = CurrentState;
            bool nothingFound = _find.Text.Length > 0 && state.MatchCount == 0;
            ColorF fieldBorder = nothingFound ? Colors.Error : Colors.FieldBorder;
            using (Row()
                .Width(300).Height(32).Pad(10, 0).Gap(8).ItemsCenter()
                .Fill(Colors.Field).Radius(Look.ControlRadius).Border(1, fieldBorder).RingsFocus())
            {
                Icon(Look.Search, role: Role.Decoration).Size(15).TextColor(Colors.MutedText);
                TextField(_find, "Find in document", id: "ed-find", label: "Find in document")
                    .Grow().Pad(0, 4)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .OnChange(FindChangedCommand).OnKey(_findKey, FindKeyCommand);
            }

            int current = state.CurrentMatch;
            int matches = state.MatchCount;
            if (_find.Text.Length == 0)
            {
                Text("").Width(110);
            }
            else if (matches == 0)
            {
                Text("No matches").Width(110).FontSize(Look.Small).TextColor(Colors.Error);
            }
            else if (current >= 0)
            {
                Text($"{current + 1} of {matches}")
                    .Width(110)
                    .FontSize(Look.Small).TextColor(Colors.MutedText);
            }
            else
            {
                Text($"{matches} matches").Width(110).FontSize(Look.Small).TextColor(Colors.MutedText);
            }

            bool none = matches == 0;
            IconButton(6, Look.Up, "Previous match (Shift+Enter)", Colors.Text, FindPreviousCommand)
                .Disabled(none);
            IconButton(7, Look.Up, "Next match (Enter)", Colors.Text, FindNextCommand)
                .Disabled(none).Rotate(180);

            float caseAlpha = Colors.IsDark ? 0.24f : 0.14f;
            ColorF caseFill = _findCase ? Colors.Accent.WithAlpha(caseAlpha) : ColorF.Transparent;
            ColorF caseHover = _findCase ? Colors.Accent.WithAlpha(0.2f) : Colors.Hover;
            ColorF caseText = _findCase ? Colors.AccentText : Colors.Text;
            using (Column(label: "Match case")
                .Height(30).Pad(10, 0).Center()
                .Fill(caseFill).HoverFill(caseHover).PressedFill(Colors.Pressed).Radius(8)
                .Tooltip("Match case").OnClick(ToggleMatchCaseCommand).Role(Role.Checkbox, _findCase).KeepsFocus())
            {
                Text("Aa", role: Role.Decoration).FontSize(Look.Small).Bold().TextColor(caseText);
            }

            Box().Grow();
            IconButton(10, Look.Plus, "Close (Escape)", Colors.MutedText, CloseFindCommand).Rotate(45);
        }
    }

    // The outline: each heading, indented by its level, the section the caret is in lit. A click jumps there.
    private void OutlinePane(Document doc)
    {
        RichTextState state = doc.State;
        ScanHeadings(doc);
        // The caret's section: the last heading at or before the caret's block.
        int caretBlock = state.BlockOf(state.Caret);
        int current = -1;
        for (int i = 0; i < _headCount && _heads[i] <= caretBlock; i++)
        {
            current = i;
        }

        ColorF tint = Colors.IsDark ? new ColorF(1, 1, 1, 0.02f) : new ColorF(0, 0, 0, 0.015f);
        using (Column().Fill(tint))
        {
            Text("OUTLINE", role: Role.Decoration)
                .Pad(16, 14, 12, 8)
                .FontSize(Look.Caption - 1).Bold().TextColor(Colors.MutedText);
            using (Column(role: Role.Tree, label: "Outline")
                .FillWidth().Grow().Pad(8, 0, 8, 12).Gap(1).ScrollY())
            {
                float selectedAlpha = Colors.IsDark ? 0.20f : 0.11f;
                for (int i = 0; i < _headCount; i++)
                {
                    int block = _heads[i];
                    int id = state.BlockId(block);
                    int level = state.Block(block).HeadingLevel;
                    bool top = level == 1;
                    bool selected = i == current;
                    ReadOnlySpan<char> text = state.BlockText(block);
                    float indent = 8 + ((level - 1) * 14); // 14 px a level below the top
                    ColorF fill = selected ? Colors.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
                    ColorF hoverFill = selected ? Colors.Accent.WithAlpha(0.16f) : Colors.Hover;
                    // A bar before the heading: the accent on the caret's section, grey on the other top-level ones.
                    ColorF bar = (selected, top) switch
                    {
                        (true, _) => Colors.Accent,
                        (false, true) => Colors.MutedText.WithAlpha(0.5f),
                        _ => ColorF.Transparent,
                    };
                    float barHeight = top ? 14 : 10;
                    float textSize = top ? Look.Small + 0.5f : Look.Small;
                    ColorF textColor = top || selected ? Colors.Text : Colors.MutedText;
                    using (Row(id: id + 1)
                        .FillWidth().Pad(indent, 6, 8, 6).Gap(8).ItemsCenter()
                        .Fill(fill).HoverFill(hoverFill).PressedFill(Colors.Pressed).Radius(7)
                        .OnClick(GoToHeadingCommand(id)).Role(Role.TreeItem, selected))
                    {
                        Box(role: Role.Decoration).Width(3).Height(barHeight).Fill(bar).Radius(2);
                        Text(text.IsEmpty ? "Untitled section" : text)
                            .Grow()
                            .FontSize(textSize).TextColor(textColor).Ellipsis().Bold(top || selected);
                    }
                }

                if (_headCount == 0)
                {
                    Text("Headings show here. Start a line with # and a space to add one.", id: -1)
                        .Pad(8, 6)
                        .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap().LineHeight(1.4f);
                }
            }
        }
    }

    // The document: a page that scrolls, its text at the zoom. Switching tabs fades one page into the next.
    private void Paper(Document doc)
    {
        // The body size at the zoom, to the nearest half point.
        float size = MathF.Round(Look.Body * Zooms[_zoom] / 100f * 2) / 2;
        var style = new RichTextStyle { Code = GalleryFonts.Code, Size = size };
        using (Column().FillHeight().Grow().Fill(Colors.Background).Clip())
        using (Column(id: doc.Id).FillWidth().FillHeight().Grow().Morph("ed-page").Transition(Transition.Fade()))
        {
            RichTextEditor(
                doc.State, ChangedCommand, _toolbar.LinkKeyCommand, style, "Start writing…", id: doc.Key,
                label: doc.Name)
                .FillWidth().Grow().Pad(48, 28, 48, 64)
                .Fill(ColorF.Transparent).Radius(0).Border(0, ColorF.Transparent).Spellcheck()
                .OnContextMenu(OpenContextMenuCommand);
        }
    }

    private void NoDocument()
    {
        using (Column().FillWidth().Grow().Gap(14).Center().Fill(Colors.Background))
        {
            Icon(Look.Doc, role: Role.Decoration).Size(40).TextColor(Colors.MutedText.WithAlpha(0.6f));
            Text("No document open").FontSize(Look.Lead).Bold();
            Text("Start a new one, open a file, or drop one here.")
                .FontSize(Look.Small).TextColor(Colors.MutedText);
            using (Row().Gap(8))
            {
                Button(NewCommand, "New document", ButtonKind.Primary);
                Button(OpenFilesCommand, "Open…");
            }
        }
    }

    private void StatusBar()
    {
        using (Row().FillWidth().Pad(14, 7).Gap(18).ItemsCenter())
        {
            if (Current is not { } doc)
            {
                Text("Ready").FontSize(Look.Caption).TextColor(Colors.MutedText);
                return;
            }

            RichTextState state = doc.State;
            if (doc.CountedAt != state.TextVersion)
            {
                CountWords(doc);
            }

            RichBlock block = state.BlockAt(state.Caret);
            string kind = RichToolbar.BlockNames[(int)block.Kind];
            if (block.IsList)
            {
                Text($"{kind}, level {block.Level + 1}").FontSize(Look.Caption).TextColor(Colors.MutedText);
            }
            else
            {
                Text(kind).FontSize(Look.Caption).TextColor(Colors.MutedText);
            }

            if (doc.Words == 1)
            {
                Text("1 word").FontSize(Look.Caption).TextColor(Colors.MutedText);
            }
            else
            {
                Text($"{doc.Words:N0} words").FontSize(Look.Caption).TextColor(Colors.MutedText);
            }

            Text($"{doc.Chars:N0} characters").FontSize(Look.Caption).TextColor(Colors.MutedText);
            Box().Grow();
            Text($"{Zooms[_zoom]}%", role: Role.Button, label: "Actual size")
                .Pad(6, 2)
                .HoverFill(Colors.Hover).Radius(5).FontSize(Look.Caption).TextColor(Colors.MutedText)
                .Tooltip("Actual size (Ctrl+0)").OnClick(ZoomCommand(0));

            // A dot and a word for where the document stands: edited, saved to its file, or never saved.
            bool onDisk = doc.Path != null;
            (ColorF dot, string status) = (doc.Dirty, onDisk) switch
            {
                (true, _) => (Colors.Warning, "Edited"),
                (false, true) => (Colors.Success, "Saved"),
                _ => (Colors.MutedText.WithAlpha(0.5f), "Not saved yet"),
            };
            using (Row().MaxWidth(420).Gap(6).ItemsCenter())
            {
                Box(role: Role.Decoration).Size(7).Fill(dot).Radius(4);
                Text(status).FontSize(Look.Caption).TextColor(Colors.MutedText);
                if (onDisk)
                {
                    Text(doc.Shown!)
                        .FontSize(Look.Caption).TextColor(Colors.MutedText.WithAlpha(0.75f)).Ellipsis();
                }
            }
        }
    }

    // Right-click in the page: a misspelled word's suggestions first, then the clipboard and marks.
    private void EditorContextMenu()
    {
        const int MaxSuggestions = 6;
        RichTextState state = CurrentState;
        using (ContextMenu(label: "Edit").OnDismiss(CloseContextMenuCommand))
        {
            if (_misspelling is { } misspelling)
            {
                for (int i = 0; i < misspelling.Suggestions.Length && i < MaxSuggestions; i++)
                {
                    MenuItem(SuggestCommand(i), misspelling.Suggestions[i], id: 20 + i).Bold();
                }

                if (misspelling.Suggestions.Length == 0)
                {
                    MenuItem(CloseContextMenuCommand, "No suggestions").Disabled();
                }

                MenuItem(
                    LearnCommand,
                    Format($"Add “{misspelling.Word}” to the dictionary"));
                MenuItem(IgnoreCommand, "Ignore");
                MenuSeparator();
            }

            MenuItem(CutCommand, "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl))
                .Disabled(!state.HasSelection);
            MenuItem(CopyCommand, "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy)
                .Disabled(!state.HasSelection);
            MenuItem(PasteCommand, "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl));
            MenuSeparator();
            MarkCheck(5, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
            MarkCheck(6, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
            string linkLabel = state.LinkAt(state.Caret) != null ? "Edit link…" : "Link…";
            MenuItem(
                OpenLinkCommand,
                linkLabel,
                new KeyChord(Keys.K, KeyModifiers.Ctrl),
                Look.Link);
            MenuItem(ClearFormattingCommand, "Clear formatting", default, Look.Eraser);
        }
    }

    private void SaveChangesDialog()
    {
        Document doc = _documents[_closing];
        using (Dialog().OnDismiss(CancelCloseCommand).LabelledBy("gpu-cs.dialog.title"))
        {
            DialogTitle(Format($"Save changes to {doc.Name}?"));
            Text("Your changes are lost if you don't save them.").TextColor(Colors.MutedText).Wrap();
            using (Row().Gap(8))
            {
                Button(DiscardAndCloseCommand, "Don't save").MinWidth(96);
                Box().Grow();
                Button(CancelCloseCommand, "Cancel").MinWidth(80);
                Button(SaveAndCloseCommand, "Save", ButtonKind.Primary).MinWidth(80).Default();
            }
        }
    }

    private void KeysDialog()
    {
        using (Dialog().MinWidth(560).OnDismiss(CloseDialogsCommand).LabelledBy("gpu-cs.dialog.title"))
        {
            DialogTitle("Keyboard shortcuts");
            using (Grid().Gap(10).Columns(2))
            {
                for (int i = 0; i < Shortcuts.Length; i++)
                {
                    using (Row(id: i + 1).Gap(10).ItemsCenter())
                    {
                        Text(Shortcuts[i].Keys)
                            .Pad(6, 2)
                            .Fill(Colors.Hover).Radius(6).Border(1, Colors.Border).FontSize(Look.Caption).Bold();
                        Text(Shortcuts[i].Does).FontSize(Look.Small).TextColor(Colors.MutedText).Ellipsis();
                    }
                }
            }

            using (Row())
            {
                Box().Grow();
                Button(CloseDialogsCommand, "Done", ButtonKind.Primary).MinWidth(80).Default();
            }
        }
    }

    // The style list's entry for the caret's block.
    private static int StyleOf(RichTextState state)
    {
        RichBlockKind kind = state.BlockAt(state.Caret).Kind;
        return Math.Max(0, Array.IndexOf(StyleKinds, kind));
    }

    private void ScanHeadings(Document doc)
    {
        RichTextState state = doc.State;
        if (_headsDocument == doc && _headsOf == state.TextVersion)
        {
            return;
        }

        _headsDocument = doc;
        _headsOf = state.TextVersion;
        _headCount = 0;
        for (int block = 0; block < state.BlockCount; block++)
        {
            if (!state.Block(block).IsHeading)
            {
                continue;
            }

            if (_headCount == _heads.Length)
            {
                Array.Resize(ref _heads, _heads.Length * 2);
            }

            _heads[_headCount++] = block;
        }
    }

    // Words and characters, counted once per change of the text.
    private static void CountWords(Document doc)
    {
        ReadOnlySpan<char> text = doc.State.Text;
        int words = 0;
        int chars = 0;
        bool inWord = false;
        foreach (char character in text)
        {
            if (character == RichTextState.BlockSeparator)
            {
                inWord = false;
                continue;
            }

            chars++;
            // An apostrophe inside a word (don't, it’s) keeps it one word.
            bool apostrophe = character is '\'' or '’';
            bool wordCharacter = char.IsLetterOrDigit(character) || (apostrophe && inWord);
            if (wordCharacter && !inWord)
            {
                words++;
            }

            inWord = wordCharacter;
        }

        doc.Words = words;
        doc.Chars = chars;
        doc.CountedAt = doc.State.TextVersion;
    }

    private void FocusPaper()
    {
        if (Current is { } doc)
        {
            _app.Focus(doc.Key);
        }
    }

    private void SwitchTo(int at)
    {
        if (!HasDocument(at) || at == _tab)
        {
            return;
        }

        CurrentState.ClearFind();
        _tab = at;
        if (_findOpen)
        {
            RunFind();
        }

        FocusPaper();
    }

    // Moves a tab to index to among the others, and opens it there.
    private void MoveTab(Document doc, int to)
    {
        Document? current = Current;
        Reorder.Move(_documents, _documents.IndexOf(doc), to);
        _tab = current == null ? -1 : _documents.IndexOf(current);
        SwitchTo(_documents.IndexOf(doc));
    }

    // A new tab after the open one, opened.
    private void AddTab(Document doc)
    {
        if (HasDocument(_tab))
        {
            _documents[_tab].State.ClearFind();
        }

        int at = Math.Clamp(_tab + 1, 0, _documents.Count);
        _documents.Insert(at, doc);
        _tab = at;
        if (_findOpen)
        {
            RunFind();
        }

        FocusPaper();
    }

    private void AddUntitled()
    {
        _untitled++;
        string name = _untitled == 1 ? "Untitled.md" : $"Untitled {_untitled}.md";
        AddTab(new Document(name, null, new RichTextState()));
    }

    // Opens a file in a new tab, or shows its tab if it is open already. Markdown, HTML or plain text, by its name.
    private void OpenFile(string path)
    {
        const long MaxBytes = 8 << 20; // 8 MB
        for (int i = 0; i < _documents.Count; i++)
        {
            if (_documents[i].Path == path)
            {
                SwitchTo(i);
                return;
            }
        }

        string fileName = System.IO.Path.GetFileName(path);
        string text;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxBytes)
            {
                _app.Toasts.Show($"{info.Name} is too big to open here.", NoticeKind.Error);
                return;
            }

            text = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _app.Toasts.Show($"Couldn't open {fileName}: {error.Message}", NoticeKind.Error);
            return;
        }

        if (text.AsSpan().Contains('\0'))
        {
            _app.Toasts.Show($"{fileName} isn't text.", NoticeKind.Error);
            return;
        }

        RichTextState state = FormatOf(path) switch
        {
            MarkdownFormat => RichTextState.FromMarkdown(text),
            Html => RichTextState.FromHtml(text),
            _ => new RichTextState(text),
        };
        // An untouched blank tab gives way to the file, as in most editors.
        if (Current is { Path: null, Dirty: false } blank && blank.State.IsEmpty)
        {
            _documents.RemoveAt(_tab);
            _tab--;
        }

        var opened = new Document("", null, state);
        SetPath(opened, path);
        AddTab(opened);
    }

    // Markdown, HTML or plain text, by the file's extension; Markdown for any other.
    private static int FormatOf(string path)
    {
        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".html" or ".htm" => Html,
            ".txt" => PlainText,
            _ => MarkdownFormat,
        };
    }

    private static string WriteAs(RichTextState state, int format) => format switch
    {
        MarkdownFormat => state.ToMarkdown(),
        Html => "<!DOCTYPE html>\n<meta charset=\"utf-8\">\n" + state.ToHtml() + "\n",
        _ => state.ToPlainText(),
    };

    private static void SetPath(Document doc, string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        doc.Path = path;
        doc.Name = System.IO.Path.GetFileName(path);
        bool inHome = home.Length > 0
            && path.StartsWith(home + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
        doc.Shown = inHome ? "~" + path[home.Length..] : path;
    }

    private bool SaveTo(Document doc, string path, bool asDocument, int format)
    {
        try
        {
            File.WriteAllText(path, WriteAs(doc.State, format));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _app.Toasts.Show($"Couldn't save {System.IO.Path.GetFileName(path)}: {error.Message}", NoticeKind.Error);
            return false;
        }

        if (asDocument)
        {
            // Saving again to the same file only turns the status dot green, as in any editor.
            bool moved = doc.Path != path;
            SetPath(doc, path);
            doc.Saved = doc.State.TextVersion;
            if (moved)
            {
                _app.Toasts.Show($"Saved {doc.Name}", NoticeKind.Success, timeout: 3);
            }
        }
        else
        {
            _app.Toasts.Show($"Exported {System.IO.Path.GetFileName(path)}", NoticeKind.Success, timeout: 3);
        }

        return true;
    }

    // A save dialog for the document at `at` (or an export of it, in format `export`), in its own format first.
    private void AskPath(UiContext ui, int at, int export)
    {
        Document doc = _documents[at];
        _saving = at;
        _export = export;
        bool exporting = export >= 0;
        int format = exporting ? export : FormatOf(doc.Name);
        string name = System.IO.Path.ChangeExtension(doc.Name, Extensions[format]);
        string folder = doc.Path != null
            ? System.IO.Path.GetDirectoryName(doc.Path)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!Directory.Exists(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        // An export offers its one format; a save offers the document's own first, then the other two.
        var filters = new FileFilter[exporting ? 1 : 3];
        filters[0] = Filters[format];
        if (!exporting)
        {
            int next = 1;
            for (int other = 0; other < 3; other++)
            {
                if (other != format)
                {
                    filters[next++] = Filters[other];
                }
            }
        }

        var dialog = new FileDialog
        {
            Kind = FileDialogKind.Save,
            Title = exporting ? "Export " + doc.Name : "Save " + doc.Name,
            Location = System.IO.Path.Combine(folder, name),
            Filters = filters,
        };
        _app.ShowFileDialog(ui, dialog, SavedCommand);
    }

    private void SaveTab(UiContext ui, int at)
    {
        Document doc = _documents[at];
        if (doc.Path == null)
        {
            AskPath(ui, at, -1);
            return;
        }

        if (SaveTo(doc, doc.Path, true, FormatOf(doc.Path)) && _closeAfterSave)
        {
            CloseNow(at);
        }
    }

    private void CloseNow(int tab)
    {
        _closeAfterSave = false;
        if (!HasDocument(tab))
        {
            return;
        }

        bool current = tab == _tab;
        if (current)
        {
            CurrentState.ClearFind();
        }

        _documents.RemoveAt(tab);
        if (_tab > tab || _tab >= _documents.Count)
        {
            _tab = Math.Max(0, _tab - 1);
        }

        if (current && _findOpen && _documents.Count > 0)
        {
            CurrentState.Find(_find.Text, _findCase);
        }

        if (_documents.Count == 0)
        {
            _findOpen = false;
        }

        FocusPaper();
    }

    private void RunFind() => CurrentState.Find(_find.Text, _findCase);

    // ---- Commands. Anything picked in a menu closes it; opening one and the editor's own changes leave it open ----

    private void CloseMenus()
    {
        _menu = -1;
        _subMenu = -1;
    }

    [Command]
    private void OpenMenu(int menu)
    {
        _menu = menu;
        _subMenu = -1;
    }

    [Command]
    private void CloseMenu() => CloseMenus();

    [Command]
    private void OpenSubMenu(int subMenu) => _subMenu = subMenu;

    [Command]
    private void CloseSubMenu() => _subMenu = -1;

    // The toolbar, outline and status bar read the document as they render.
    [Command]
    private void Changed()
    {
    }

    [Command]
    private void New()
    {
        CloseMenus();
        AddUntitled();
    }

    [Command]
    private void OpenFiles(UiContext ui)
    {
        CloseMenus();
        var dialog = new FileDialog
        {
            Kind = FileDialogKind.Open,
            Title = "Open",
            AllowMany = true,
            Filters = Filters,
        };
        _app.ShowFileDialog(ui, dialog, OpenedCommand);
    }

    [Command]
    private void Opened()
    {
        CloseMenus();
        FileDialogResult answer = _app.FileDialogAnswer;
        foreach (string path in answer.Paths)
        {
            OpenFile(path);
        }

        if (answer.Error is { } openError)
        {
            _app.Toasts.Show("The dialog couldn't open: " + openError, NoticeKind.Error);
        }
    }

    [Command]
    private void Drop()
    {
        CloseMenus();
        DragState drag = _app.Drag;
        for (int i = 0; i < drag.Files.Count; i++)
        {
            if (File.Exists(drag.Files[i]))
            {
                OpenFile(drag.Files[i]);
            }
        }
    }

    [Command]
    private void Save(UiContext ui)
    {
        CloseMenus();
        if (Current != null)
        {
            SaveTab(ui, _tab);
        }
    }

    [Command]
    private void SaveAs(UiContext ui)
    {
        CloseMenus();
        if (Current != null)
        {
            AskPath(ui, _tab, -1);
        }
    }

    [Command]
    private void Export(UiContext ui, int format)
    {
        CloseMenus();
        if (Current != null)
        {
            AskPath(ui, _tab, format);
        }
    }

    // A save dialog's answer: the document saved there, or exported.
    [Command]
    private void Saved()
    {
        CloseMenus();
        FileDialogResult answer = _app.FileDialogAnswer;
        int at = _saving;
        _saving = -1;
        if (answer.Error is { } saveError)
        {
            _app.Toasts.Show("The dialog couldn't open: " + saveError, NoticeKind.Error);
        }

        if (answer.Path is not { } path || !HasDocument(at))
        {
            _closeAfterSave = false;
            return;
        }

        // No extension typed: the format the dialog had chosen, else the document's own.
        bool exporting = _export >= 0;
        int format = exporting ? _export : FormatOf(_documents[at].Name);
        if (!System.IO.Path.HasExtension(path))
        {
            path += Extensions[format];
        }
        else
        {
            format = FormatOf(path);
        }

        // An export is written in the format asked for, whatever the name typed.
        int written = exporting ? _export : format;
        if (SaveTo(_documents[at], path, !exporting, written) && _closeAfterSave)
        {
            CloseNow(at);
        }
    }

    // Closes a tab, the open one for -1, asking first if it has changes not saved.
    [Command]
    private void Close(int tab)
    {
        CloseMenus();
        int closing = tab < 0 ? _tab : tab;
        if (!HasDocument(closing))
        {
            return;
        }

        if (_documents[closing].Dirty)
        {
            _closing = closing;
        }
        else
        {
            CloseNow(closing);
        }
    }

    [Command]
    private void SaveAndClose(UiContext ui)
    {
        CloseMenus();
        int tab = _closing;
        _closing = -1;
        _closeAfterSave = true;
        if (HasDocument(tab))
        {
            SaveTab(ui, tab);
        }
    }

    [Command]
    private void DiscardAndClose()
    {
        CloseMenus();
        CloseNow(_closing);
        _closing = -1;
    }

    [Command]
    private void CancelClose()
    {
        CloseMenus();
        _closing = -1;
    }

    [Command]
    private void SelectTab(int tab)
    {
        CloseMenus();
        SwitchTo(tab);
    }

    [Command]
    private void DropTab()
    {
        CloseMenus();
        int slot = _app.Drag.Slot;
        if (DraggedTab() is { } dragged && slot >= 0)
        {
            MoveTab(dragged, slot);
        }
    }

    // Moves the open tab a place left (-1) or right (1).
    [Command]
    private void MoveTabBy(int step)
    {
        CloseMenus();
        if (Current is { } current)
        {
            MoveTab(current, Math.Clamp(_tab + step, 0, _documents.Count - 1));
        }
    }

    // Round the tabs, from the last to the first and back.
    [Command]
    private void StepTab(int step)
    {
        CloseMenus();
        if (_documents.Count > 1)
        {
            SwitchTo((_tab + step + _documents.Count) % _documents.Count);
        }
    }

    // From the Format menu, the style's index; from the style list, -1 and the list's choice.
    [Command]
    private void SetStyle(int style)
    {
        CloseMenus();
        if (Current == null)
        {
            return;
        }

        int chosen = style < 0 ? _style.Selected : style;
        if (chosen >= 0 && chosen < StyleKinds.Length)
        {
            CurrentState.SetBlock(new RichBlock(StyleKinds[chosen], 0));
        }

        if (style < 0)
        {
            FocusPaper();
        }
    }

    [Command]
    private void SelectAll()
    {
        CloseMenus();
        if (Current == null)
        {
            return;
        }

        CurrentState.SelectAll();
        FocusPaper();
    }

    [Command]
    private void Cut(UiContext ui) => CopySelection(ui, cut: true);

    [Command]
    private void Copy(UiContext ui) => CopySelection(ui, cut: false);

    private void CopySelection(UiContext ui, bool cut)
    {
        CloseMenus();
        if (Current == null)
        {
            return;
        }

        _context = false;
        RichTextState state = CurrentState;
        if (!state.HasSelection)
        {
            return;
        }

        ui.TextInput?.SetClipboard(state.SelectedText(), state.SelectedHtml());
        if (cut)
        {
            state.DeleteBackward();
        }

        FocusPaper();
    }

    [Command]
    private void Paste(UiContext ui)
    {
        CloseMenus();
        if (Current == null)
        {
            return;
        }

        _context = false;
        if (ui.TextInput is not { } input)
        {
            return;
        }

        // HTML when the clipboard has it, to keep the marks; else its plain text.
        int htmlLength = input.GetClipboardHtml(ref _clip);
        if (htmlLength > 0)
        {
            CurrentState.PasteHtml(new string(_clip, 0, htmlLength));
        }
        else
        {
            int textLength = input.GetClipboardText(ref _clip);
            CurrentState.Paste(_clip.AsSpan(0, textLength));
        }

        FocusPaper();
    }

    // Opens with the selected text, if it is a short one within one paragraph.
    [Command]
    private void Find()
    {
        CloseMenus();
        if (Current == null)
        {
            return;
        }

        RichTextState state = CurrentState;
        int start = state.SelectionStart;
        int end = state.SelectionEnd;
        bool shortOneLine = state.HasSelection
            && (end - start) <= 60
            && state.BlockOf(start) == state.BlockOf(end);
        if (shortOneLine)
        {
            _find.SetText(state.Text[start..end]);
        }

        _findOpen = true;
        RunFind();
        _find.SelectAll();
        _app.Focus("ed-find");
    }

    [Command]
    private void FindChanged()
    {
        CloseMenus();
        RunFind();
    }

    [Command]
    private void ToggleMatchCase()
    {
        CloseMenus();
        _findCase = !_findCase;
        RunFind();
    }

    [Command]
    private void FindNext()
    {
        CloseMenus();
        CurrentState.FindNext();
    }

    [Command]
    private void FindPrevious()
    {
        CloseMenus();
        CurrentState.FindPrevious();
    }

    // In the find field: Enter and Shift+Enter step through the matches, Escape closes the bar.
    [Command]
    private void FindKey()
    {
        CloseMenus();
        if (_findKey.Is(Keys.Enter) || _findKey.Is(Keys.KeypadEnter))
        {
            CurrentState.FindNext();
        }
        else if (_findKey.Is(Keys.Enter, KeyModifiers.Shift))
        {
            CurrentState.FindPrevious();
        }
        else if (_findKey.Is(Keys.Escape))
        {
            CloseFind();
        }
        else
        {
            _findKey.Handled = false;
        }
    }

    // The selection stays on the match, as in a browser, and the page takes the focus to carry on there.
    [Command]
    private void CloseFind()
    {
        CloseMenus();
        _findOpen = false;
        CurrentState.ClearFind();
        FocusPaper();
    }

    // Jumps to the heading whose block has the id given, scrolling it into view.
    [Command]
    private void GoToHeading(UiContext ui, int blockId)
    {
        CloseMenus();
        if (Current is not { } doc)
        {
            return;
        }

        RichTextState state = doc.State;
        for (int block = 0; block < state.BlockCount; block++)
        {
            if (state.BlockId(block) == blockId)
            {
                state.MoveTo(state.BlockStart(block));
                _app.Tree.ScrollRichToBlock(doc.Key, block, ui.Now);
                _app.Focus(doc.Key);
                return;
            }
        }
    }

    [Command]
    private void ToggleOutline()
    {
        CloseMenus();
        _outline = !_outline;
    }

    [Command]
    private void ToggleStatusBar()
    {
        CloseMenus();
        _statusBar = !_statusBar;
    }

    // A step in or out, or 0 for actual size.
    [Command]
    private void Zoom(int step)
    {
        CloseMenus();
        _zoom = step == 0 ? ZoomDefault : Math.Clamp(_zoom + step, 0, Zooms.Length - 1);
    }

    [Command]
    private void ZoomTo(int zoom)
    {
        CloseMenus();
        _zoom = Math.Clamp(zoom, 0, Zooms.Length - 1);
    }

    [Command]
    private void OpenContextMenu()
    {
        CloseMenus();
        if (Current == null)
        {
            return;
        }

        _context = true;
        _misspelling = CurrentState.SpellingAt(CurrentState.Caret);
    }

    [Command]
    private void CloseContextMenu()
    {
        CloseMenus();
        _context = false;
    }

    [Command]
    private void Suggest(int suggestion)
    {
        CloseMenus();
        if (_misspelling is { } misspelling && suggestion < misspelling.Suggestions.Length)
        {
            CurrentState.ReplaceSpelling(misspelling, misspelling.Suggestions[suggestion]);
            _context = false;
        }
    }

    [Command]
    private void Learn()
    {
        CloseMenus();
        if (_misspelling is { } misspelling)
        {
            _app.GallerySpelling().Learn(misspelling.Word);
            _context = false;
        }
    }

    [Command]
    private void Ignore()
    {
        CloseMenus();
        if (_misspelling is { } misspelling)
        {
            _app.GallerySpelling().Ignore(misspelling.Word);
            _context = false;
        }
    }

    [Command]
    private void ShowKeys()
    {
        CloseMenus();
        _keysOpen = true;
    }

    [Command]
    private void ShowAbout()
    {
        CloseMenus();
        _aboutOpen = true;
    }

    [Command]
    private void CloseDialogs()
    {
        CloseMenus();
        _keysOpen = false;
        _aboutOpen = false;
    }

    // The menus' and the context menu's formatting: the toolbar's, closing the menu it was picked in.
    [Command]
    private void ToggleMark(RichMark mark)
    {
        CloseMenus();
        _context = false;
        _toolbar.ToggleMark(mark);
    }

    [Command]
    private void OpenLink()
    {
        CloseMenus();
        _context = false;
        _toolbar.OpenLink();
    }

    [Command]
    private void ClearFormatting()
    {
        CloseMenus();
        _context = false;
        _toolbar.ClearFormatting();
    }

    [Command]
    private void Undo()
    {
        CloseMenus();
        _toolbar.Undo();
    }

    [Command]
    private void Redo()
    {
        CloseMenus();
        _toolbar.Redo();
    }
}
