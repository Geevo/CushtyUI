// Editor: a writing app on the rich editor. Documents in tabs, a menu bar, a toolbar that follows the caret, an
// outline of the headings that jumps to them, find with every match lit, spelling with suggestions, zoom, and real
// files: Open and Save go through the system's dialogs and read and write Markdown, HTML or plain text, and a file
// dropped on the page opens in a new tab.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    /// <summary>An open document: its state, where it lives, and the text version it was last saved at.</summary>
    private sealed class EditorDoc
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

        public EditorDoc(string name, string? path, RichTextState state)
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

    private const string EditorLaunchPlan =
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

    private const string EditorMeetingNotes =
        "# Meeting notes\n\n" +
        "Monday, with the gallery team.\n\n" +
        "## Decisions\n\n" +
        "- The Editor page reads and writes real files\n" +
        "- Drag previews stay flat: no tilt\n\n" +
        "## Actions\n\n" +
        "1. Check pacing on the laptop\n" +
        "2. Finish the outline and find\n" +
        "3. Book the next review\n";

    // The file formats, as indices into EditorFilters and EditorExtensions and as the Export menu's ids.
    private const int EditorMarkdown = 0;
    private const int EditorHtml = 1;
    private const int EditorPlainText = 2;

    private static readonly FileFilter[] EditorFilters =
        [new("Markdown", "md;markdown"), new("HTML", "html;htm"), new("Plain text", "txt"), new("Every file", "*")];
    private static readonly string[] EditorExtensions = [".md", ".html", ".txt"];
    private static readonly string[] EditorMenus = ["File", "Edit", "Format", "View", "Help"];
    private static readonly int[] EditorZooms = [75, 90, 100, 110, 125, 150, 175, 200];
    private const int EditorZoomDefault = 2; // 100%

    // The paragraph styles, in the order of the style list and the Format menu.
    private static readonly RichBlockKind[] EditorStyleKinds =
    [
        RichBlockKind.Paragraph, RichBlockKind.Heading1, RichBlockKind.Heading2, RichBlockKind.Heading3,
        RichBlockKind.Bullet, RichBlockKind.Numbered, RichBlockKind.Quote, RichBlockKind.Code,
    ];
    private static readonly SelectOption[] EditorStyles =
    [
        new("Paragraph"), new("Heading 1"), new("Heading 2"), new("Heading 3"),
        new("Bulleted list"), new("Numbered list"), new("Quote"), new("Code block"),
    ];

    private static readonly (string Keys, string Does)[] EditorKeys =
    [
        ("Ctrl+N", "New document"), ("Ctrl+O", "Open"), ("Ctrl+S", "Save"), ("Ctrl+Shift+S", "Save as"),
        ("Ctrl+W", "Close the tab"), ("Ctrl+Tab, Ctrl+PgDn", "Next tab"), ("Ctrl+Shift+PgUp, PgDn", "Move the tab"),
        ("Ctrl+F", "Find"), ("F3, Shift+F3", "Next, previous match"),
        ("Ctrl+B, I, U", "Bold, italic, underline"), ("Ctrl+K", "Link"), ("Ctrl+= , Ctrl+-", "Zoom in, out"),
        ("Ctrl+0", "Actual size"),
        ("# , ## , ###", "Headings as you type"), ("- , 1. , >", "Lists and quotes"),
        ("Tab, Shift+Tab", "Nest a list item"), ("Ctrl+Z, Ctrl+Y", "Undo, redo"),
    ];

    private readonly List<EditorDoc> _editorDocs = [];
    private readonly RichTextState _editorNone = new();   // what the toolbar reads with no document open
    private int _editorAt;                                // the open tab
    private int _editorUntitled;                          // untitled documents made so far, to number the next
    private bool _editorReady;
    private int _editorMenu = -1;                         // the open menu, or -1
    private int _editorSub = -1;                          // the open submenu, or -1
    private int _editorZoom = EditorZoomDefault;
    private bool _editorOutline = true;
    private bool _editorStatus = true;
    private readonly SplitState _editorSplit = new(220, 150, 360);
    private readonly SelectState _editorStyle = new();

    private bool _editorFindOpen;
    private bool _editorFindCase;
    private readonly TextEditor _editorFind = new(64) { KeepsUndo = false };
    private readonly KeyState _editorFindKey = new();

    // The blocks that are headings, scanned once per text version of one document.
    private int[] _editorHeads = new int[16];
    private int _editorHeadCount;
    private int _editorHeadsOf = -1;
    private EditorDoc? _editorHeadsDoc;

    private int _editorClosing = -1;        // the tab the Save / Don't save / Cancel dialog asks about
    private bool _editorCloseAfterSave;     // Save in that dialog went to a save dialog first
    private int _editorSaving = -1;         // the tab a save dialog is open for
    private int _editorExport = -1;         // the format that dialog exports to, or -1 to save the document itself
    private bool _editorKeysOpen;
    private bool _editorAboutOpen;

    private bool _editorContext;
    private Misspelling? _editorMisspelling;
    private char[] _editorClip = new char[256];
    private SpellChecker? _editorChecker;

    private RichTextState EditorState => _editorDocs.Count > 0 ? _editorDocs[_editorAt].State : _editorNone;
    private EditorDoc? EditorCurrent => _editorDocs.Count > 0 ? _editorDocs[_editorAt] : null;

    private bool EditorHasDoc(int at) => at >= 0 && at < _editorDocs.Count;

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

    private SpellChecker GallerySpelling()
    {
        if (_editorChecker == null)
        {
            _editorChecker = new SpellChecker();
            if (LoadDictionaries)
                _ = _editorChecker.LoadAsync();
            Spelling = _editorChecker;
        }
        return _editorChecker;
    }

    private void InitEditor()
    {
        _editorReady = true;
        _editorDocs.Add(new EditorDoc("Launch plan.md", null, RichTextState.FromMarkdown(EditorLaunchPlan)));
        _editorDocs.Add(new EditorDoc("Meeting notes.md", null, RichTextState.FromMarkdown(EditorMeetingNotes)));
        // Spelling from the system's dictionaries, loaded off the app thread; until then every word counts as right.
        GallerySpelling();
    }

    private void EditorPage(Ui<Command> ui)
    {
        if (!_editorReady)
            InitEditor();
        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "Editor",
            "A writing app on the rich editor. Open and save real files as Markdown, HTML or plain text, or drop " +
            "one on the page. The outline follows the headings and jumps to them; Ctrl+F lights every match; " +
            "right-click a misspelled word for suggestions.");
        EditorShortcuts(ui);

        // A file dragged over the page thickens the border in the accent and lays a veil saying what a drop does.
        bool over = ui.IsDragOver(new Msg(Act.EditorDrop));
        float borderWidth = over ? 2 : 1;
        ColorF border = over ? theme.Accent : theme.Border;
        var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Column().Key(2)
            .FillWidth().Height(680)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(borderWidth, border).Clip().Shadow(0, 1, 2, shadow)
            .OnFileDrop(new Msg(Act.EditorDrop))
            .Begin())
        {
            EditorMenuBar(ui);
            EditorTabs(ui, theme);
            ui.Box().Key(3).FillWidth().Height(1).Fill(theme.Border).Role(Role.Decoration);
            EditorToolbar(ui, theme);
            EditorFindBar(ui, theme);
            ui.Box().Key(5).FillWidth().Height(1).Fill(theme.Border).Role(Role.Decoration);
            if (EditorCurrent is { } doc)
            {
                if (_editorOutline)
                {
                    using (ui.Split(_editorSplit, new Msg(Act.EditorSplit)).Key(6).Label("Outline and document")
                        .FillWidth().Grow()
                        .Begin())
                    {
                        EditorOutlinePane(ui, theme, doc);
                        EditorPaper(ui, theme, doc);
                    }
                }
                else
                {
                    using (ui.Column().Key(7).FillWidth().Grow().Begin())
                        EditorPaper(ui, theme, doc);
                }
            }
            else
            {
                EditorEmpty(ui, theme);
            }
            if (_editorStatus)
            {
                ui.Box().Key(8).FillWidth().Height(1).Fill(theme.Border).Role(Role.Decoration);
                EditorStatusBar(ui, theme);
            }
            if (over)
            {
                ColorF veil = theme.Surface.WithAlpha(0.88f);
                using (ui.Column().Key(10).Role(Role.Decoration)
                    .Absolute(0, 0).FillWidth().FillHeight().Center().Gap(10)
                    .Fill(veil)
                    .Begin())
                {
                    ui.Icon(Look.Open).Key(1).Size(32, 32).TextColor(theme.AccentText);
                    ui.Text("Drop to open it in a new tab").Key(2).FontSize(Look.Lead).Bold();
                    ui.Text("Markdown, HTML or plain text").Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
        }

        EditorTabPreview(ui, theme);
        if (_editorContext && EditorCurrent != null)
            EditorContextMenu(ui);
        if (_richLinkOpen)
            RichLinkDialog(ui);
        if (EditorHasDoc(_editorClosing))
            EditorCloseDialog(ui, theme);
        if (_editorKeysOpen)
            EditorKeysDialog(ui, theme);
        if (_editorAboutOpen)
        {
            ui.MessageBox("About Editor",
                "A gpu-cs showcase: the rich editor with tabs, menus, an outline, find, spelling and real files. " +
                "Every part of it is drawn on the GPU.",
                new Msg(Act.EditorDialogClose)).Key(905);
        }
    }

    private static void EditorShortcuts(Ui<Command> ui)
    {
        ui.Shortcut(Keys.N, KeyModifiers.Ctrl, new Msg(Act.EditorNew));
        ui.Shortcut(Keys.O, KeyModifiers.Ctrl, new Msg(Act.EditorOpen));
        ui.Shortcut(Keys.S, KeyModifiers.Ctrl, new Msg(Act.EditorSave));
        ui.Shortcut(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EditorSaveAs));
        ui.Shortcut(Keys.W, KeyModifiers.Ctrl, new Msg(Act.EditorClose, -1));
        ui.Shortcut(Keys.F, KeyModifiers.Ctrl, new Msg(Act.EditorFind));
        ui.Shortcut(Keys.F3, KeyModifiers.None, new Msg(Act.EditorFindNext));
        ui.Shortcut(Keys.F3, KeyModifiers.Shift, new Msg(Act.EditorFindPrev));
        ui.Shortcut('=', KeyModifiers.Ctrl, new Msg(Act.EditorZoom, 1));
        ui.Shortcut('=', KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EditorZoom, 1));
        ui.Shortcut('-', KeyModifiers.Ctrl, new Msg(Act.EditorZoom, -1));
        ui.Shortcut(Keys.D0, KeyModifiers.Ctrl, new Msg(Act.EditorZoom, 0));
        ui.Shortcut(Keys.Tab, KeyModifiers.Ctrl, new Msg(Act.EditorTabStep, 1));
        ui.Shortcut(Keys.Tab, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EditorTabStep, -1));
        ui.Shortcut(Keys.PageUp, KeyModifiers.Ctrl, new Msg(Act.EditorTabStep, -1));
        ui.Shortcut(Keys.PageDown, KeyModifiers.Ctrl, new Msg(Act.EditorTabStep, 1));
        ui.Shortcut(Keys.PageUp, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EditorTabMove, -1));
        ui.Shortcut(Keys.PageDown, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EditorTabMove, 1));
    }

    private void EditorMenuBar(Ui<Command> ui)
    {
        using (ui.MenuBar().Key(1).FillWidth().Fill(ColorF.Transparent).Padding(8, 4).Begin())
        {
            for (int menu = 0; menu < EditorMenus.Length; menu++)
            {
                bool open = _editorMenu == menu;
                var click = new Msg(open ? Act.EditorMenuClose : Act.EditorMenu, menu);
                using (ui.MenuTitle(open, click, EditorMenus[menu]).Key(menu + 1).Begin())
                {
                    if (open)
                        EditorMenu(ui, menu);
                }
            }
        }
    }

    private void EditorMenu(Ui<Command> ui, int menu)
    {
        RichTextState state = EditorState;
        bool open = EditorCurrent != null;
        using (ui.Menu().Key(50).OnDismiss(new Msg(Act.EditorMenuClose)).Begin())
        {
            switch (menu)
            {
                case 0:
                    EditorFileMenu(ui, open);
                    break;
                case 1:
                    EditorEditMenu(ui, state, open);
                    break;
                case 2:
                    EditorFormatMenu(ui, state, open);
                    break;
                case 3:
                    EditorViewMenu(ui);
                    break;
                case 4:
                    ui.MenuItem(new Msg(Act.EditorKeys), "Keyboard shortcuts").Key(1);
                    ui.MenuItem(new Msg(Act.EditorAbout), "About Editor").Key(2);
                    break;
            }
        }
    }

    private void EditorFileMenu(Ui<Command> ui, bool open)
    {
        var saveAsChord = new KeyChord(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift);
        ui.MenuItem(new Msg(Act.EditorNew), "New", new KeyChord(Keys.N, KeyModifiers.Ctrl), Look.Plus).Key(1);
        ui.MenuItem(new Msg(Act.EditorOpen), "Open…", new KeyChord(Keys.O, KeyModifiers.Ctrl), Look.Open).Key(2);
        ui.MenuSeparator().Key(3);
        ui.MenuItem(new Msg(Act.EditorSave), "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl)).Key(4).Disabled(!open);
        ui.MenuItem(new Msg(Act.EditorSaveAs), "Save as…", saveAsChord).Key(5).Disabled(!open);
        bool exportOpen = _editorSub == 0;
        var exportClick = new Msg(exportOpen ? Act.EditorSubClose : Act.EditorSub, 0);
        using (ui.SubMenu(exportOpen, exportClick, "Export").Key(6).Disabled(!open).Begin())
        {
            if (exportOpen)
            {
                using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EditorSubClose)).Begin())
                {
                    ui.MenuItem(new Msg(Act.EditorExport, EditorMarkdown), "Markdown…").Key(1);
                    ui.MenuItem(new Msg(Act.EditorExport, EditorHtml), "HTML…").Key(2);
                    ui.MenuItem(new Msg(Act.EditorExport, EditorPlainText), "Plain text…").Key(3);
                }
            }
        }
        ui.MenuSeparator().Key(7);
        ui.MenuItem(new Msg(Act.EditorClose, -1), "Close", new KeyChord(Keys.W, KeyModifiers.Ctrl)).Key(8)
            .Disabled(!open);
    }

    private static void EditorEditMenu(Ui<Command> ui, RichTextState state, bool open)
    {
        bool noMatches = state.MatchCount == 0;
        ui.MenuItem(new Msg(Act.RichUndo), "Undo", new KeyChord(Keys.Z, KeyModifiers.Ctrl), Look.Undo)
            .Key(1).Disabled(!state.CanUndo);
        ui.MenuItem(new Msg(Act.RichRedo), "Redo", new KeyChord(Keys.Y, KeyModifiers.Ctrl), Look.Redo)
            .Key(2).Disabled(!state.CanRedo);
        ui.MenuSeparator().Key(3);
        ui.MenuItem(new Msg(Act.EditorCut), "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl))
            .Key(4).Disabled(!state.HasSelection);
        ui.MenuItem(new Msg(Act.EditorCopy), "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy)
            .Key(5).Disabled(!state.HasSelection);
        ui.MenuItem(new Msg(Act.EditorPaste), "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl))
            .Key(6).Disabled(!open);
        ui.MenuItem(new Msg(Act.EditorSelectAll), "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl))
            .Key(7).Disabled(!open);
        ui.MenuSeparator().Key(8);
        ui.MenuItem(new Msg(Act.EditorFind), "Find…", new KeyChord(Keys.F, KeyModifiers.Ctrl), Look.Search)
            .Key(9).Disabled(!open);
        ui.MenuItem(new Msg(Act.EditorFindNext), "Find next", new KeyChord(Keys.F3))
            .Key(10).Disabled(noMatches);
        ui.MenuItem(new Msg(Act.EditorFindPrev), "Find previous", new KeyChord(Keys.F3, KeyModifiers.Shift))
            .Key(11).Disabled(noMatches);
    }

    private void EditorFormatMenu(Ui<Command> ui, RichTextState state, bool open)
    {
        EditorMarkCheck(ui, 1, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
        EditorMarkCheck(ui, 2, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
        EditorMarkCheck(ui, 3, RichMark.Underline, "Underline", new KeyChord(Keys.U, KeyModifiers.Ctrl));
        EditorMarkCheck(ui, 4, RichMark.Strikethrough, "Strikethrough", default);
        EditorMarkCheck(ui, 5, RichMark.Code, "Code", default);
        ui.MenuSeparator().Key(6);
        bool stylesOpen = _editorSub == 1;
        var stylesClick = new Msg(stylesOpen ? Act.EditorSubClose : Act.EditorSub, 1);
        using (ui.SubMenu(stylesOpen, stylesClick, "Paragraph style").Key(7).Disabled(!open).Begin())
        {
            if (stylesOpen)
            {
                using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EditorSubClose)).Begin())
                {
                    int style = EditorStyleOf(state);
                    for (int i = 0; i < EditorStyles.Length; i++)
                        ui.MenuCheck(style == i, new Msg(Act.EditorStyle, i), EditorStyles[i].Label).Key(i + 1);
                }
            }
        }
        ui.MenuSeparator().Key(8);
        string linkLabel = state.LinkAt(state.Caret) != null ? "Edit link…" : "Link…";
        ui.MenuItem(new Msg(Act.RichLinkOpen), linkLabel, new KeyChord(Keys.K, KeyModifiers.Ctrl), Look.Link)
            .Key(9).Disabled(!open);
        ui.MenuItem(new Msg(Act.RichClear), "Clear formatting", default, Look.Eraser).Key(10).Disabled(!open);
    }

    private void EditorViewMenu(Ui<Command> ui)
    {
        ui.MenuCheck(_editorOutline, new Msg(Act.EditorOutlineToggle), "Outline").Key(1);
        ui.MenuCheck(_editorStatus, new Msg(Act.EditorStatusToggle), "Status bar").Key(2);
        ui.MenuSeparator().Key(3);
        bool zoomOpen = _editorSub == 2;
        var zoomClick = new Msg(zoomOpen ? Act.EditorSubClose : Act.EditorSub, 2);
        using (ui.SubMenu(zoomOpen, zoomClick, "Zoom").Key(4).Begin())
        {
            if (zoomOpen)
            {
                using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EditorSubClose)).Begin())
                {
                    ui.MenuItem(new Msg(Act.EditorZoom, 1), "Zoom in", new KeyChord('=', KeyModifiers.Ctrl))
                        .Key(1).Disabled(_editorZoom == EditorZooms.Length - 1);
                    ui.MenuItem(new Msg(Act.EditorZoom, -1), "Zoom out", new KeyChord('-', KeyModifiers.Ctrl))
                        .Key(2).Disabled(_editorZoom == 0);
                    ui.MenuItem(new Msg(Act.EditorZoom, 0), "Actual size", new KeyChord(Keys.D0, KeyModifiers.Ctrl))
                        .Key(3);
                    ui.MenuSeparator().Key(4);
                    Span<char> buffer = stackalloc char[8];
                    for (int i = 0; i < EditorZooms.Length; i++)
                    {
                        ReadOnlySpan<char> zoomLabel = Format(buffer, $"{EditorZooms[i]}%");
                        ui.MenuCheck(_editorZoom == i, new Msg(Act.EditorZoomTo, i), zoomLabel)
                            .Key(10 + i);
                    }
                }
            }
        }
    }

    private void EditorMarkCheck(Ui<Command> ui, int key, RichMark mark, string label, KeyChord chord)
    {
        bool on = EditorState.MarkState(mark) == RichMarkState.On;
        ui.MenuCheck(on, new Msg(Act.RichMark, (int)mark), label, chord).Key(key).Disabled(EditorCurrent == null);
    }

    // A tab's drag payload is EditorTabPayload + its document's id, and its morph id EditorTabMorph + the same.
    private const int EditorTabPayload = 100_000;
    private const int EditorTabMorph = 20_000;

    // The open document dragged by its tab, or null.
    private EditorDoc? EditorDraggedTab()
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External || drag.Payload < EditorTabPayload)
            return null;
        foreach (EditorDoc doc in _editorDocs)
        {
            if (doc.Id == drag.Payload - EditorTabPayload)
                return doc;
        }
        return null;
    }

    // The tabs: one per document, a dot while it has unsaved changes, a close button, and + for a new one. Drag a
    // tab along the strip and the others part to make room, as cards do on the board; it lands where the gap is.
    private void EditorTabs(Ui<Command> ui, Theme theme)
    {
        EditorDoc? dragged = EditorDraggedTab();
        var drop = new Msg(Act.EditorTabDrop);
        // The gap: where the tab would land, read by gpu-cs from the tabs' own widths.
        int gap = dragged == null ? -1 : ui.DropSlot(drop, _editorDocs.IndexOf(dragged));

        using (ui.Row().Key(2).Role(Role.TabList).Label("Documents")
            .FillWidth().Padding(new Edges(8, 2, 8, 6)).Gap(4).AlignItems(Align.Center)
            .OnDrop(drop)
            .Begin())
        {
            int shown = 0;
            for (int i = 0; i <= _editorDocs.Count; i++)
            {
                if (shown == gap && dragged != null)
                {
                    ui.DropGap().Key(-2);
                    gap = -1;
                }
                if (i == _editorDocs.Count)
                    break;
                EditorDoc doc = _editorDocs[i];
                if (doc == dragged)
                    continue;
                shown++;
                bool selected = i == _editorAt;
                ColorF fill = selected ? theme.Background : ColorF.Transparent;
                ColorF hoverFill = selected ? theme.Background : theme.Hover;
                float borderWidth = selected ? 1 : 0;
                ColorF border = selected ? theme.Border : ColorF.Transparent;
                using (ui.Row().Key(10 + doc.Id).Role(Role.Tab, selected).Label(doc.Name)
                    .Height(32).MaxWidth(220).Padding(new Edges(12, 0, 6, 0)).Gap(6).AlignItems(Align.Center)
                    .Radius(8).Fill(fill).HoverFill(hoverFill).Border(borderWidth, border)
                    .Morph(EditorTabMorph + doc.Id).Draggable(EditorTabPayload + doc.Id, DragAxis.Horizontal)
                    .OnClick(new Msg(Act.EditorTab, i))
                    .Begin())
                {
                    EditorTabFace(ui, theme, doc, i, selected);
                }
            }
            using (ui.Box().Key(-1).Role(Role.Button).Label("New document").Tooltip("New document (Ctrl+N)")
                .Size(30, 30).Center()
                .Radius(8).HoverFill(theme.Hover).PressedFill(theme.Pressed)
                .OnClick(new Msg(Act.EditorNew))
                .Begin())
            {
                ui.Icon(Look.Plus).Key(1).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
            }
        }
    }

    private void EditorTabFace(Ui<Command> ui, Theme theme, EditorDoc doc, int tab, bool selected)
    {
        ColorF iconColor = selected ? theme.AccentText : theme.MutedText;
        ColorF nameColor = selected ? theme.Text : theme.MutedText;
        ui.Icon(Look.Doc).Key(1).Size(14, 14).TextColor(iconColor).Role(Role.Decoration);
        ui.Text(doc.Name).Key(2).FontSize(Look.Small).Bold(selected).TextColor(nameColor).Ellipsis();
        bool dirty = doc.Dirty;
        string closeLabel = dirty ? "Close (not saved)" : "Close";
        string closeTip = dirty ? "Not saved. Close" : "Close";
        using (ui.Box().Key(3).Role(Role.Button).Label(closeLabel).Tooltip(closeTip)
            .Size(22, 22).Center()
            .Radius(6).HoverFill(theme.Hover).PressedFill(theme.Pressed)
            .OnClick(new Msg(Act.EditorClose, tab))
            .Begin())
        {
            // A dot while the document has unsaved changes, else a cross: a plus turned 45 degrees.
            if (dirty)
                ui.Box().Key(1).Size(8, 8).Radius(4).Fill(theme.Accent).Role(Role.Decoration);
            else
                ui.Icon(Look.Plus).Key(2).Size(14, 14).Rotate(45).TextColor(theme.MutedText).Role(Role.Decoration);
        }
    }

    // The tab under the pointer: lifted, a little larger, on a soft shadow, flat. On a drop it settles into its place.
    private void EditorTabPreview(Ui<Command> ui, Theme theme)
    {
        if (EditorDraggedTab() is not { } doc)
            return;
        int tab = _editorDocs.IndexOf(doc);
        DragState drag = Drag;
        using (ui.DragPreview().Key(907).Begin())
        using (ui.Row().Key(1)
            .Size(drag.SourceSize.X, drag.SourceSize.Y).Padding(new Edges(12, 0, 6, 0)).Gap(6).AlignItems(Align.Center)
            .Radius(8).Fill(theme.Background).Lifted().Morph(EditorTabMorph + doc.Id)
            .Begin())
        {
            EditorTabFace(ui, theme, doc, tab, tab == _editorAt);
        }
    }

    private void EditorToolbar(Ui<Command> ui, Theme theme)
    {
        RichTextState state = EditorState;
        _editorStyle.Selected = EditorStyleOf(state);
        bool noDocument = EditorCurrent == null;
        ColorF findColor = _editorFindOpen ? theme.Accent : theme.Text;
        using (ui.Row().Key(4).Role(Role.ToolBar).Label("Formatting")
            .FillWidth().Padding(10, 6).Gap(10).AlignItems(Align.Center)
            .Begin())
        {
            using (ui.Box().Key(1).Width(160).Begin())
            {
                ui.Select(_editorStyle, EditorStyles, new Msg(Act.EditorStyle, -1)).Key(1).Label("Paragraph style")
                    .FillWidth().Disabled(noDocument);
            }
            using (ui.Row().Key(2).Grow().Begin())
                RichToolbar(ui);
            IconButton(ui, 3, Look.Search, "Find (Ctrl+F)", findColor, new Msg(Act.EditorFind)).Disabled(noDocument);
        }
    }

    // Find: slides open under the toolbar. Typing finds as you go; Enter and Shift+Enter step, Escape closes.
    private void EditorFindBar(Ui<Command> ui, Theme theme)
    {
        float height = _editorFindOpen ? 46 : 0;
        ColorF tint = theme.IsDark ? new ColorF(1, 1, 1, 0.03f) : new ColorF(0, 0, 0, 0.025f);
        using (ui.Row().Key(9).Role(Role.Group).Label("Find")
            .FillWidth().Height(height).Clip().Padding(new Edges(12, 0, 12, 0)).Gap(8).AlignItems(Align.Center)
            .Fill(tint)
            .Begin())
        {
            if (!_editorFindOpen)
                return;
            RichTextState state = EditorState;
            bool nothingFound = _editorFind.Text.Length > 0 && state.MatchCount == 0;
            ColorF fieldBorder = nothingFound ? theme.Error : theme.FieldBorder;
            using (ui.Row().Key(1)
                .Width(300).Height(32).Gap(8).AlignItems(Align.Center).Padding(10, 0)
                .Radius(Look.ControlRadius).Fill(theme.Field).Border(1, fieldBorder).RingsFocus()
                .Begin())
            {
                ui.Icon(Look.Search).Key(1).Size(15, 15).TextColor(theme.MutedText).Role(Role.Decoration);
                ui.TextField(_editorFind, "Find in document").Key("ed-find").Label("Find in document")
                    .Grow().Padding(0, 4)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .OnChange(new Msg(Act.EditorFindText)).OnKey(_editorFindKey, new Msg(Act.EditorFindKey));
            }

            int current = state.CurrentMatch;
            int matches = state.MatchCount;
            if (_editorFind.Text.Length == 0)
                ui.Text("").Key(2).Width(110);
            else if (matches == 0)
                ui.Text("No matches").Key(3).Width(110).FontSize(Look.Small).TextColor(theme.Error);
            else if (current >= 0)
                ui.Text($"{current + 1} of {matches}").Key(4).Width(110).FontSize(Look.Small)
                    .TextColor(theme.MutedText);
            else
                ui.Text($"{matches} matches").Key(5).Width(110).FontSize(Look.Small).TextColor(theme.MutedText);

            bool none = matches == 0;
            IconButton(ui, 6, Look.Up, "Previous match (Shift+Enter)", theme.Text, new Msg(Act.EditorFindPrev))
                .Disabled(none);
            IconButton(ui, 7, Look.Up, "Next match (Enter)", theme.Text, new Msg(Act.EditorFindNext))
                .Disabled(none).Rotate(180);

            float caseAlpha = theme.IsDark ? 0.24f : 0.14f;
            ColorF caseFill = _editorFindCase ? theme.Accent.WithAlpha(caseAlpha) : ColorF.Transparent;
            ColorF caseHover = _editorFindCase ? theme.Accent.WithAlpha(0.2f) : theme.Hover;
            ColorF caseText = _editorFindCase ? theme.AccentText : theme.Text;
            using (ui.Box().Key(8).Role(Role.Checkbox, _editorFindCase).Label("Match case").Tooltip("Match case")
                .Height(30).Padding(10, 0).Center()
                .Radius(8).Fill(caseFill).HoverFill(caseHover).PressedFill(theme.Pressed)
                .OnClick(new Msg(Act.EditorFindCase)).KeepsFocus()
                .Begin())
            {
                ui.Text("Aa").Key(1).FontSize(Look.Small).Bold().TextColor(caseText).Role(Role.Decoration);
            }
            ui.Box().Key(9).Grow();
            IconButton(ui, 10, Look.Plus, "Close (Escape)", theme.MutedText, new Msg(Act.EditorFindClose)).Rotate(45);
        }
    }

    // The outline: each heading, indented by its level, the section the caret is in lit. A click jumps there.
    private void EditorOutlinePane(Ui<Command> ui, Theme theme, EditorDoc doc)
    {
        RichTextState state = doc.State;
        EditorScanHeadings(doc);
        // The caret's section: the last heading at or before the caret's block.
        int caretBlock = state.BlockOf(state.Caret);
        int current = -1;
        for (int i = 0; i < _editorHeadCount && _editorHeads[i] <= caretBlock; i++)
            current = i;
        ColorF tint = theme.IsDark ? new ColorF(1, 1, 1, 0.02f) : new ColorF(0, 0, 0, 0.015f);
        using (ui.Column().Key(1).Fill(tint).Begin())
        {
            ui.Text("OUTLINE").Key(1).Role(Role.Decoration)
                .Padding(new Edges(16, 14, 12, 8))
                .FontSize(Look.Caption - 1).Bold().TextColor(theme.MutedText);
            using (ui.Column().Key(2).Role(Role.Tree).Label("Outline")
                .Grow().FillWidth().Scroll().Padding(new Edges(8, 0, 8, 12)).Gap(1)
                .Begin())
            {
                float selectedAlpha = theme.IsDark ? 0.20f : 0.11f;
                for (int i = 0; i < _editorHeadCount; i++)
                {
                    int block = _editorHeads[i];
                    int id = state.BlockId(block);
                    int level = state.Block(block).HeadingLevel;
                    bool top = level == 1;
                    bool selected = i == current;
                    ReadOnlySpan<char> text = state.BlockText(block);
                    float indent = 8 + ((level - 1) * 14); // 14 px a level below the top
                    ColorF fill = selected ? theme.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
                    ColorF hoverFill = selected ? theme.Accent.WithAlpha(0.16f) : theme.Hover;
                    // A bar before the heading: the accent on the caret's section, grey on the other top-level ones.
                    ColorF bar = (selected, top) switch
                    {
                        (true, _) => theme.Accent,
                        (false, true) => theme.MutedText.WithAlpha(0.5f),
                        _ => ColorF.Transparent,
                    };
                    float barHeight = top ? 14 : 10;
                    float textSize = top ? Look.Small + 0.5f : Look.Small;
                    ColorF textColor = top || selected ? theme.Text : theme.MutedText;
                    using (ui.Row().Key(id + 1).Role(Role.TreeItem, selected)
                        .FillWidth().Padding(new Edges(indent, 6, 8, 6)).Gap(8).AlignItems(Align.Center)
                        .Radius(7).Fill(fill).HoverFill(hoverFill).PressedFill(theme.Pressed)
                        .OnClick(new Msg(Act.EditorOutlineGo, id))
                        .Begin())
                    {
                        ui.Box().Key(1).Size(3, barHeight).Radius(2).Fill(bar).Role(Role.Decoration);
                        ui.Text(text.IsEmpty ? "Untitled section" : text).Key(2).Grow().Ellipsis()
                            .FontSize(textSize).Bold(top || selected)
                            .TextColor(textColor);
                    }
                }
                if (_editorHeadCount == 0)
                {
                    ui.Text("Headings show here. Start a line with # and a space to add one.").Key(-1)
                        .Padding(8, 6).Wrap()
                        .FontSize(Look.Small).TextColor(theme.MutedText).LineHeight(1.4f);
                }
            }
        }
    }

    // The document: a page that scrolls, its text at the zoom. Switching tabs fades one page into the next.
    private void EditorPaper(Ui<Command> ui, Theme theme, EditorDoc doc)
    {
        // The body size at the zoom, to the nearest half point.
        float size = MathF.Round(Look.Body * EditorZooms[_editorZoom] / 100f * 2) / 2;
        var style = new RichTextStyle { Code = GalleryFonts.Code, Size = size };
        using (ui.Column().Key(2).Grow().FillHeight().Clip().Fill(theme.Background).Begin())
        using (ui.Column().Key(doc.Id).Morph("ed-page").Transition(Transition.Fade())
            .Grow().FillWidth().FillHeight()
            .Begin())
        {
            ui.RichTextEditor(doc.State, new Msg(Act.EditorChanged), new Msg(Act.RichLinkKey), style, "Start writing…")
                .Key(doc.Key)
                .FillWidth().Grow().Padding(new Edges(48, 28, 48, 64))
                .Fill(ColorF.Transparent).Border(0, ColorF.Transparent).Radius(0)
                .Spellcheck().OnContextMenu(new Msg(Act.EditorContext)).Label(doc.Name);
        }
    }

    private void EditorEmpty(Ui<Command> ui, Theme theme)
    {
        using (ui.Column().Key(7).FillWidth().Grow().Center().Gap(14).Fill(theme.Background).Begin())
        {
            ui.Icon(Look.Doc).Key(1).Size(40, 40).TextColor(theme.MutedText.WithAlpha(0.6f)).Role(Role.Decoration);
            ui.Text("No document open").Key(2).FontSize(Look.Lead).Bold();
            ui.Text("Start a new one, open a file, or drop one here.").Key(3)
                .FontSize(Look.Small).TextColor(theme.MutedText);
            using (ui.Row().Key(4).Gap(8).Begin())
            {
                ui.Button(new Msg(Act.EditorNew), "New document", ButtonKind.Primary).Key(1);
                ui.Button(new Msg(Act.EditorOpen), "Open…").Key(2);
            }
        }
    }

    private void EditorStatusBar(Ui<Command> ui, Theme theme)
    {
        using (ui.Row().Key(11).FillWidth().Padding(14, 7).Gap(18).AlignItems(Align.Center).Begin())
        {
            if (EditorCurrent is not { } doc)
            {
                ui.Text("Ready").Key(1).FontSize(Look.Caption).TextColor(theme.MutedText);
                return;
            }
            RichTextState state = doc.State;
            if (doc.CountedAt != state.TextVersion)
                EditorCount(doc);
            RichBlock block = state.BlockAt(state.Caret);
            string kind = BlockNames[(int)block.Kind];
            if (block.IsList)
                ui.Text($"{kind}, level {block.Level + 1}").Key(1).FontSize(Look.Caption).TextColor(theme.MutedText);
            else
                ui.Text(kind).Key(2).FontSize(Look.Caption).TextColor(theme.MutedText);
            if (doc.Words == 1)
                ui.Text("1 word").Key(3).FontSize(Look.Caption).TextColor(theme.MutedText);
            else
                ui.Text($"{doc.Words:N0} words").Key(4).FontSize(Look.Caption).TextColor(theme.MutedText);
            ui.Text($"{doc.Chars:N0} characters").Key(5).FontSize(Look.Caption).TextColor(theme.MutedText);
            ui.Box().Key(6).Grow();
            ui.Text($"{EditorZooms[_editorZoom]}%").Key(7)
                .Role(Role.Button).Label("Actual size").Tooltip("Actual size (Ctrl+0)")
                .Padding(6, 2)
                .FontSize(Look.Caption).TextColor(theme.MutedText).Radius(5).HoverFill(theme.Hover)
                .OnClick(new Msg(Act.EditorZoom, 0));

            // A dot and a word for where the document stands: edited, saved to its file, or never saved.
            bool onDisk = doc.Path != null;
            (ColorF dot, string status) = (doc.Dirty, onDisk) switch
            {
                (true, _) => (theme.Warning, "Edited"),
                (false, true) => (theme.Success, "Saved"),
                _ => (theme.MutedText.WithAlpha(0.5f), "Not saved yet"),
            };
            using (ui.Row().Key(8).Gap(6).AlignItems(Align.Center).MaxWidth(420).Begin())
            {
                ui.Box().Key(1).Size(7, 7).Radius(4).Fill(dot).Role(Role.Decoration);
                ui.Text(status).Key(2).FontSize(Look.Caption).TextColor(theme.MutedText);
                if (onDisk)
                {
                    ui.Text(doc.Shown!).Key(3)
                        .FontSize(Look.Caption).TextColor(theme.MutedText.WithAlpha(0.75f)).Ellipsis();
                }
            }
        }
    }

    // Right-click in the page: a misspelled word's suggestions first, then the clipboard and marks.
    private void EditorContextMenu(Ui<Command> ui)
    {
        const int MaxSuggestions = 6;
        RichTextState state = EditorState;
        using (ui.ContextMenu().Key(906).OnDismiss(new Msg(Act.EditorContextClose)).Label("Edit").Begin())
        {
            if (_editorMisspelling is { } misspelling)
            {
                for (int i = 0; i < misspelling.Suggestions.Length && i < MaxSuggestions; i++)
                    ui.MenuItem(new Msg(Act.EditorSuggest, i), misspelling.Suggestions[i]).Key(20 + i).Bold();
                if (misspelling.Suggestions.Length == 0)
                    ui.MenuItem(new Msg(Act.EditorContextClose), "No suggestions").Key(19).Disabled();
                ui.MenuItem(new Msg(Act.EditorLearn), ui.Format($"Add “{misspelling.Word}” to the dictionary")).Key(30);
                ui.MenuItem(new Msg(Act.EditorIgnore), "Ignore").Key(31);
                ui.MenuSeparator().Key(32);
            }
            ui.MenuItem(new Msg(Act.EditorCut), "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl))
                .Key(1).Disabled(!state.HasSelection);
            ui.MenuItem(new Msg(Act.EditorCopy), "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy)
                .Key(2).Disabled(!state.HasSelection);
            ui.MenuItem(new Msg(Act.EditorPaste), "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl)).Key(3);
            ui.MenuSeparator().Key(4);
            EditorMarkCheck(ui, 5, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
            EditorMarkCheck(ui, 6, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
            string linkLabel = state.LinkAt(state.Caret) != null ? "Edit link…" : "Link…";
            ui.MenuItem(new Msg(Act.RichLinkOpen), linkLabel, new KeyChord(Keys.K, KeyModifiers.Ctrl), Look.Link)
                .Key(7);
            ui.MenuItem(new Msg(Act.RichClear), "Clear formatting", default, Look.Eraser).Key(8);
        }
    }

    private void EditorCloseDialog(Ui<Command> ui, Theme theme)
    {
        EditorDoc doc = _editorDocs[_editorClosing];
        using (ui.Dialog().Key(903).OnDismiss(new Msg(Act.EditorCloseCancel)).LabelledBy("gpu-cs.dialog.title").Begin())
        {
            ui.DialogTitle(ui.Format($"Save changes to {doc.Name}?"));
            ui.Text("Your changes are lost if you don't save them.").Key(2).Wrap().TextColor(theme.MutedText);
            using (ui.Row().Key(3).Gap(8).Begin())
            {
                ui.Button(new Msg(Act.EditorCloseDiscard), "Don't save").Key(1).MinWidth(96);
                ui.Box().Key(2).Grow();
                ui.Button(new Msg(Act.EditorCloseCancel), "Cancel").Key(3).MinWidth(80);
                ui.Button(new Msg(Act.EditorCloseSave), "Save", ButtonKind.Primary).Key(4).Default().MinWidth(80);
            }
        }
    }

    private void EditorKeysDialog(Ui<Command> ui, Theme theme)
    {
        using (ui.Dialog().Key(904).OnDismiss(new Msg(Act.EditorDialogClose)).LabelledBy("gpu-cs.dialog.title")
            .MinWidth(560)
            .Begin())
        {
            ui.DialogTitle("Keyboard shortcuts");
            using (ui.Grid().Key(2).Columns(2).Gap(10).Begin())
            {
                for (int i = 0; i < EditorKeys.Length; i++)
                {
                    using (ui.Row().Key(i + 1).Gap(10).AlignItems(Align.Center).Begin())
                    {
                        ui.Text(EditorKeys[i].Keys).Key(1)
                            .Padding(6, 2)
                            .FontSize(Look.Caption).Bold().Radius(6).Fill(theme.Hover).Border(1, theme.Border);
                        ui.Text(EditorKeys[i].Does).Key(2).FontSize(Look.Small).TextColor(theme.MutedText).Ellipsis();
                    }
                }
            }
            using (ui.Row().Key(3).Begin())
            {
                ui.Box().Key(1).Grow();
                ui.Button(new Msg(Act.EditorDialogClose), "Done", ButtonKind.Primary).Key(2).Default().MinWidth(80);
            }
        }
    }

    // The style list's entry for the caret's block.
    private static int EditorStyleOf(RichTextState state)
    {
        RichBlockKind kind = state.BlockAt(state.Caret).Kind;
        return Math.Max(0, Array.IndexOf(EditorStyleKinds, kind));
    }

    private void EditorScanHeadings(EditorDoc doc)
    {
        RichTextState state = doc.State;
        if (_editorHeadsDoc == doc && _editorHeadsOf == state.TextVersion)
            return;
        _editorHeadsDoc = doc;
        _editorHeadsOf = state.TextVersion;
        _editorHeadCount = 0;
        for (int block = 0; block < state.BlockCount; block++)
        {
            if (!state.Block(block).IsHeading)
                continue;
            if (_editorHeadCount == _editorHeads.Length)
                Array.Resize(ref _editorHeads, _editorHeads.Length * 2);
            _editorHeads[_editorHeadCount++] = block;
        }
    }

    // Words and characters, counted once per change of the text.
    private static void EditorCount(EditorDoc doc)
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
                words++;
            inWord = wordCharacter;
        }
        doc.Words = words;
        doc.Chars = chars;
        doc.CountedAt = doc.State.TextVersion;
    }

    private void EditorFocusPaper()
    {
        if (EditorCurrent is { } doc)
            Focus(doc.Key);
    }

    private void EditorSwitch(int at)
    {
        if (!EditorHasDoc(at) || at == _editorAt)
            return;
        EditorState.ClearFind();
        _editorAt = at;
        if (_editorFindOpen)
            EditorFindRun();
        EditorFocusPaper();
    }

    // Moves a tab to index to among the others, and opens it there.
    private void EditorMoveTab(EditorDoc doc, int to)
    {
        EditorDoc? current = EditorCurrent;
        Reorder.Move(_editorDocs, _editorDocs.IndexOf(doc), to);
        _editorAt = current == null ? -1 : _editorDocs.IndexOf(current);
        EditorSwitch(_editorDocs.IndexOf(doc));
    }

    // A new tab after the open one, opened.
    private void EditorAdd(EditorDoc doc)
    {
        if (EditorHasDoc(_editorAt))
            _editorDocs[_editorAt].State.ClearFind();
        int at = Math.Clamp(_editorAt + 1, 0, _editorDocs.Count);
        _editorDocs.Insert(at, doc);
        _editorAt = at;
        if (_editorFindOpen)
            EditorFindRun();
        EditorFocusPaper();
    }

    private void EditorNew()
    {
        _editorUntitled++;
        string name = _editorUntitled == 1 ? "Untitled.md" : $"Untitled {_editorUntitled}.md";
        EditorAdd(new EditorDoc(name, null, new RichTextState()));
    }

    // Opens a file in a new tab, or shows its tab if it is open already. Markdown, HTML or plain text, by its name.
    private void EditorOpenFile(string path)
    {
        const long MaxBytes = 8 << 20; // 8 MB
        for (int i = 0; i < _editorDocs.Count; i++)
        {
            if (_editorDocs[i].Path == path)
            {
                EditorSwitch(i);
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
                _toasts.Show($"{info.Name} is too big to open here.", NoticeKind.Error);
                return;
            }
            text = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _toasts.Show($"Couldn't open {fileName}: {error.Message}", NoticeKind.Error);
            return;
        }
        if (text.AsSpan().Contains('\0'))
        {
            _toasts.Show($"{fileName} isn't text.", NoticeKind.Error);
            return;
        }
        RichTextState state = EditorFormatOf(path) switch
        {
            EditorMarkdown => RichTextState.FromMarkdown(text),
            EditorHtml => RichTextState.FromHtml(text),
            _ => new RichTextState(text),
        };
        // An untouched blank tab gives way to the file, as in most editors.
        if (EditorCurrent is { Path: null, Dirty: false } blank && blank.State.IsEmpty)
        {
            _editorDocs.RemoveAt(_editorAt);
            _editorAt--;
        }
        var opened = new EditorDoc("", null, state);
        EditorSetPath(opened, path);
        EditorAdd(opened);
    }

    // Markdown, HTML or plain text, by the file's extension; Markdown for any other.
    private static int EditorFormatOf(string path)
    {
        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".html" or ".htm" => EditorHtml,
            ".txt" => EditorPlainText,
            _ => EditorMarkdown,
        };
    }

    private static string EditorWrite(RichTextState state, int format) => format switch
    {
        EditorMarkdown => state.ToMarkdown(),
        EditorHtml => "<!DOCTYPE html>\n<meta charset=\"utf-8\">\n" + state.ToHtml() + "\n",
        _ => state.ToPlainText(),
    };

    private static void EditorSetPath(EditorDoc doc, string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        doc.Path = path;
        doc.Name = System.IO.Path.GetFileName(path);
        bool inHome = home.Length > 0
            && path.StartsWith(home + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
        doc.Shown = inHome ? "~" + path[home.Length..] : path;
    }

    private bool EditorSaveTo(EditorDoc doc, string path, bool asDocument, int format)
    {
        try
        {
            File.WriteAllText(path, EditorWrite(doc.State, format));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _toasts.Show($"Couldn't save {System.IO.Path.GetFileName(path)}: {error.Message}", NoticeKind.Error);
            return false;
        }
        if (asDocument)
        {
            // Saving again to the same file only turns the status dot green, as in any editor.
            bool moved = doc.Path != path;
            EditorSetPath(doc, path);
            doc.Saved = doc.State.TextVersion;
            if (moved)
                _toasts.Show($"Saved {doc.Name}", NoticeKind.Success, timeout: 3);
        }
        else
        {
            _toasts.Show($"Exported {System.IO.Path.GetFileName(path)}", NoticeKind.Success, timeout: 3);
        }
        return true;
    }

    // A save dialog for the document at `at` (or an export of it, in format `export`), in its own format first.
    private void EditorAskPath(UiContext ctx, int at, int export)
    {
        EditorDoc doc = _editorDocs[at];
        _editorSaving = at;
        _editorExport = export;
        bool exporting = export >= 0;
        int format = exporting ? export : EditorFormatOf(doc.Name);
        string name = System.IO.Path.ChangeExtension(doc.Name, EditorExtensions[format]);
        string folder = doc.Path != null
            ? System.IO.Path.GetDirectoryName(doc.Path)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // An export offers its one format; a save offers the document's own first, then the other two.
        var filters = new FileFilter[exporting ? 1 : 3];
        filters[0] = EditorFilters[format];
        if (!exporting)
        {
            int next = 1;
            for (int other = 0; other < 3; other++)
            {
                if (other != format)
                    filters[next++] = EditorFilters[other];
            }
        }
        var dialog = new FileDialog
        {
            Kind = FileDialogKind.Save,
            Title = exporting ? "Export " + doc.Name : "Save " + doc.Name,
            Location = System.IO.Path.Combine(folder, name),
            Filters = filters,
        };
        ShowFileDialog(ctx, dialog, new Msg(Act.EditorSaved));
    }

    private void EditorSave(UiContext ctx, int at)
    {
        EditorDoc doc = _editorDocs[at];
        if (doc.Path == null)
        {
            EditorAskPath(ctx, at, -1);
            return;
        }
        if (EditorSaveTo(doc, doc.Path, true, EditorFormatOf(doc.Path)) && _editorCloseAfterSave)
            EditorCloseNow(at);
    }

    private void EditorCloseNow(int tab)
    {
        _editorCloseAfterSave = false;
        if (!EditorHasDoc(tab))
            return;
        bool current = tab == _editorAt;
        if (current)
            EditorState.ClearFind();
        _editorDocs.RemoveAt(tab);
        if (_editorAt > tab || _editorAt >= _editorDocs.Count)
            _editorAt = Math.Max(0, _editorAt - 1);
        if (current && _editorFindOpen && _editorDocs.Count > 0)
            EditorState.Find(_editorFind.Text, _editorFindCase);
        if (_editorDocs.Count == 0)
            _editorFindOpen = false;
        EditorFocusPaper();
    }

    private void EditorFindRun() => EditorState.Find(_editorFind.Text, _editorFindCase);

    private void UpdateEditor(UiContext ctx, Msg msg)
    {
        // Anything picked in a menu closes it.
        bool keepsMenu = msg.Action is Act.EditorMenu or Act.EditorSub or Act.EditorSubClose
            or Act.RichChanged or Act.EditorChanged;
        if (_editorMenu >= 0 && !keepsMenu)
        {
            _editorMenu = -1;
            _editorSub = -1;
        }
        switch (msg.Action)
        {
            case Act.EditorMenu:
                _editorMenu = msg.Id;
                _editorSub = -1;
                break;
            case Act.EditorMenuClose:
                break;
            case Act.EditorSub:
                _editorSub = msg.Id;
                break;
            case Act.EditorSubClose:
                _editorSub = -1;
                break;
            case Act.EditorChanged or Act.EditorSplit:
                break; // the toolbar, outline and status read the state as they render
            case Act.EditorNew:
                EditorNew();
                break;
            case Act.EditorOpen:
                {
                    var dialog = new FileDialog
                    {
                        Kind = FileDialogKind.Open,
                        Title = "Open",
                        AllowMany = true,
                        Filters = EditorFilters,
                    };
                    ShowFileDialog(ctx, dialog, new Msg(Act.EditorOpened));
                    break;
                }
            case Act.EditorOpened:
                foreach (string path in FileDialogAnswer.Paths)
                    EditorOpenFile(path);
                if (FileDialogAnswer.Error is { } openError)
                    _toasts.Show("The dialog couldn't open: " + openError, NoticeKind.Error);
                break;
            case Act.EditorDrop:
                {
                    DragState drag = Drag;
                    for (int i = 0; i < drag.Files.Count; i++)
                    {
                        if (File.Exists(drag.Files[i]))
                            EditorOpenFile(drag.Files[i]);
                    }
                    break;
                }
            case Act.EditorSave when EditorCurrent != null:
                EditorSave(ctx, _editorAt);
                break;
            case Act.EditorSaveAs when EditorCurrent != null:
                EditorAskPath(ctx, _editorAt, -1);
                break;
            case Act.EditorExport when EditorCurrent != null:
                EditorAskPath(ctx, _editorAt, msg.Id);
                break;
            case Act.EditorSaved:
                {
                    FileDialogResult answer = FileDialogAnswer;
                    int at = _editorSaving;
                    _editorSaving = -1;
                    if (answer.Error is { } saveError)
                        _toasts.Show("The dialog couldn't open: " + saveError, NoticeKind.Error);
                    if (answer.Path is not { } path || !EditorHasDoc(at))
                    {
                        _editorCloseAfterSave = false;
                        break;
                    }
                    // No extension typed: the format the dialog had chosen, else the document's own.
                    bool exporting = _editorExport >= 0;
                    int format = exporting ? _editorExport : EditorFormatOf(_editorDocs[at].Name);
                    if (!System.IO.Path.HasExtension(path))
                        path += EditorExtensions[format];
                    else
                        format = EditorFormatOf(path);
                    // An export is written in the format asked for, whatever the name typed.
                    int written = exporting ? _editorExport : format;
                    if (EditorSaveTo(_editorDocs[at], path, !exporting, written) && _editorCloseAfterSave)
                        EditorCloseNow(at);
                    break;
                }
            case Act.EditorClose:
                {
                    int tab = msg.Id < 0 ? _editorAt : msg.Id;
                    if (!EditorHasDoc(tab))
                        break;
                    if (_editorDocs[tab].Dirty)
                        _editorClosing = tab;
                    else
                        EditorCloseNow(tab);
                    break;
                }
            case Act.EditorCloseSave:
                {
                    int tab = _editorClosing;
                    _editorClosing = -1;
                    _editorCloseAfterSave = true;
                    if (EditorHasDoc(tab))
                        EditorSave(ctx, tab);
                    break;
                }
            case Act.EditorCloseDiscard:
                EditorCloseNow(_editorClosing);
                _editorClosing = -1;
                break;
            case Act.EditorCloseCancel:
                _editorClosing = -1;
                break;
            case Act.EditorTab:
                EditorSwitch(msg.Id);
                break;
            case Act.EditorTabDrop when EditorDraggedTab() is { } dragged && Drag.Slot >= 0:
                EditorMoveTab(dragged, Drag.Slot);
                break;
            case Act.EditorTabMove when EditorCurrent is { } current:
                EditorMoveTab(current, Math.Clamp(_editorAt + msg.Id, 0, _editorDocs.Count - 1));
                break;
            case Act.EditorTabStep when _editorDocs.Count > 1:
                // Round the tabs, from the last to the first and back.
                EditorSwitch((_editorAt + msg.Id + _editorDocs.Count) % _editorDocs.Count);
                break;
            case Act.EditorStyle when EditorCurrent != null:
                {
                    // From the Format menu, the style's index; from the style list, -1 and the list's choice.
                    int style = msg.Id < 0 ? _editorStyle.Selected : msg.Id;
                    if (style >= 0 && style < EditorStyleKinds.Length)
                        EditorState.SetBlock(new RichBlock(EditorStyleKinds[style], 0));
                    if (msg.Id < 0)
                        EditorFocusPaper();
                    break;
                }
            case Act.EditorSelectAll when EditorCurrent != null:
                EditorState.SelectAll();
                EditorFocusPaper();
                break;
            case Act.EditorCut or Act.EditorCopy when EditorCurrent != null:
                _editorContext = false;
                if (!EditorState.HasSelection)
                    break;
                ctx.TextInput?.SetClipboard(EditorState.SelectedText(), EditorState.SelectedHtml());
                if (msg.Action == Act.EditorCut)
                    EditorState.DeleteBackward();
                EditorFocusPaper();
                break;
            case Act.EditorPaste when EditorCurrent != null:
                {
                    _editorContext = false;
                    if (ctx.TextInput is not { } input)
                        break;
                    // HTML when the clipboard has it, to keep the marks; else its plain text.
                    int htmlLength = input.GetClipboardHtml(ref _editorClip);
                    if (htmlLength > 0)
                    {
                        EditorState.PasteHtml(new string(_editorClip, 0, htmlLength));
                    }
                    else
                    {
                        int textLength = input.GetClipboardText(ref _editorClip);
                        EditorState.Paste(_editorClip.AsSpan(0, textLength));
                    }
                    EditorFocusPaper();
                    break;
                }
            case Act.EditorFind when EditorCurrent != null:
                {
                    // Opens with the selected text, if it is a short one within one paragraph.
                    RichTextState state = EditorState;
                    int start = state.SelectionStart;
                    int end = state.SelectionEnd;
                    bool shortOneLine = state.HasSelection
                        && (end - start) <= 60
                        && state.BlockOf(start) == state.BlockOf(end);
                    if (shortOneLine)
                        _editorFind.SetText(state.Text[start..end]);
                    _editorFindOpen = true;
                    EditorFindRun();
                    _editorFind.SelectAll();
                    Focus("ed-find");
                    break;
                }
            case Act.EditorFindText:
                EditorFindRun();
                break;
            case Act.EditorFindCase:
                _editorFindCase = !_editorFindCase;
                EditorFindRun();
                break;
            case Act.EditorFindNext:
                EditorState.FindNext();
                break;
            case Act.EditorFindPrev:
                EditorState.FindPrevious();
                break;
            case Act.EditorFindKey:
                if (_editorFindKey.Is(Keys.Enter) || _editorFindKey.Is(Keys.KeypadEnter))
                    EditorState.FindNext();
                else if (_editorFindKey.Is(Keys.Enter, KeyModifiers.Shift))
                    EditorState.FindPrevious();
                else if (_editorFindKey.Is(Keys.Escape))
                    goto case Act.EditorFindClose;
                else
                    _editorFindKey.Handled = false;
                break;
            case Act.EditorFindClose:
                // The selection stays on the match, as in a browser, and the page takes the focus to carry on there.
                _editorFindOpen = false;
                EditorState.ClearFind();
                EditorFocusPaper();
                break;
            case Act.EditorOutlineGo when EditorCurrent is { } doc:
                {
                    RichTextState state = doc.State;
                    for (int block = 0; block < state.BlockCount; block++)
                    {
                        if (state.BlockId(block) == msg.Id)
                        {
                            state.MoveTo(state.BlockStart(block));
                            Tree.ScrollRichToBlock(doc.Key, block, ctx.Now);
                            Focus(doc.Key);
                            break;
                        }
                    }
                    break;
                }
            case Act.EditorOutlineToggle:
                _editorOutline = !_editorOutline;
                break;
            case Act.EditorStatusToggle:
                _editorStatus = !_editorStatus;
                break;
            case Act.EditorZoom:
                // A step in or out, or 0 for actual size.
                _editorZoom = msg.Id == 0
                    ? EditorZoomDefault
                    : Math.Clamp(_editorZoom + msg.Id, 0, EditorZooms.Length - 1);
                break;
            case Act.EditorZoomTo:
                _editorZoom = Math.Clamp(msg.Id, 0, EditorZooms.Length - 1);
                break;
            case Act.EditorContext when EditorCurrent != null:
                _editorContext = true;
                _editorMisspelling = EditorState.SpellingAt(EditorState.Caret);
                break;
            case Act.EditorContextClose:
                _editorContext = false;
                break;
            case Act.EditorSuggest
                when _editorMisspelling is { } misspelling && msg.Id < misspelling.Suggestions.Length:
                EditorState.ReplaceSpelling(misspelling, misspelling.Suggestions[msg.Id]);
                _editorContext = false;
                break;
            case Act.EditorLearn when _editorMisspelling is { } misspelling:
                _editorChecker?.Learn(misspelling.Word);
                _editorContext = false;
                break;
            case Act.EditorIgnore when _editorMisspelling is { } misspelling:
                _editorChecker?.Ignore(misspelling.Word);
                _editorContext = false;
                break;
            case Act.EditorKeys:
                _editorKeysOpen = true;
                break;
            case Act.EditorAbout:
                _editorAboutOpen = true;
                break;
            case Act.EditorDialogClose:
                _editorKeysOpen = false;
                _editorAboutOpen = false;
                break;
            case Act.RichMark or Act.RichLinkOpen or Act.RichClear when _page == Page.Editor:
                _editorContext = false; // UpdateRich does the rest, on RichTarget
                break;
        }
    }
}
