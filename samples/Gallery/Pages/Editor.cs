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
    private sealed class EdDoc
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

        public EdDoc(string name, string? path, RichTextState state)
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

    private const string EdLaunchPlan =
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

    private const string EdMeetingNotes =
        "# Meeting notes\n\n" +
        "Monday, with the gallery team.\n\n" +
        "## Decisions\n\n" +
        "- The Editor page reads and writes real files\n" +
        "- Drag previews stay flat: no tilt\n\n" +
        "## Actions\n\n" +
        "1. Check pacing on the laptop\n" +
        "2. Finish the outline and find\n" +
        "3. Book the next review\n";

    // The file formats, as indices into EdFilters and EdExtensions and as the Export menu's ids.
    private const int EdMarkdown = 0;
    private const int EdHtml = 1;
    private const int EdPlainText = 2;

    private static readonly FileFilter[] EdFilters =
        [new("Markdown", "md;markdown"), new("HTML", "html;htm"), new("Plain text", "txt"), new("Every file", "*")];
    private static readonly string[] EdExtensions = [".md", ".html", ".txt"];
    private static readonly string[] EdMenus = ["File", "Edit", "Format", "View", "Help"];
    private static readonly int[] EdZooms = [75, 90, 100, 110, 125, 150, 175, 200];
    private const int EdZoomDefault = 2; // 100%

    // The paragraph styles, in the order of the style list and the Format menu.
    private static readonly RichBlockKind[] EdStyleKinds =
    [
        RichBlockKind.Paragraph, RichBlockKind.Heading1, RichBlockKind.Heading2, RichBlockKind.Heading3,
        RichBlockKind.Bullet, RichBlockKind.Numbered, RichBlockKind.Quote, RichBlockKind.Code,
    ];
    private static readonly SelectOption[] EdStyles =
    [
        new("Paragraph"), new("Heading 1"), new("Heading 2"), new("Heading 3"),
        new("Bulleted list"), new("Numbered list"), new("Quote"), new("Code block"),
    ];

    private static readonly (string Keys, string Does)[] EdKeys =
    [
        ("Ctrl+N", "New document"), ("Ctrl+O", "Open"), ("Ctrl+S", "Save"), ("Ctrl+Shift+S", "Save as"),
        ("Ctrl+W", "Close the tab"), ("Ctrl+Tab, Ctrl+PgDn", "Next tab"), ("Ctrl+Shift+PgUp, PgDn", "Move the tab"),
        ("Ctrl+F", "Find"), ("F3, Shift+F3", "Next, previous match"),
        ("Ctrl+B, I, U", "Bold, italic, underline"), ("Ctrl+K", "Link"), ("Ctrl+= , Ctrl+-", "Zoom in, out"),
        ("Ctrl+0", "Actual size"),
        ("# , ## , ###", "Headings as you type"), ("- , 1. , >", "Lists and quotes"),
        ("Tab, Shift+Tab", "Nest a list item"), ("Ctrl+Z, Ctrl+Y", "Undo, redo"),
    ];

    private readonly List<EdDoc> _edDocs = [];
    private readonly RichTextState _edNone = new();   // what the toolbar reads with no document open
    private int _edAt;                                // the open tab
    private int _edUntitled;                          // untitled documents made so far, to number the next
    private bool _edReady;
    private int _edMenu = -1;                         // the open menu, or -1
    private int _edSub = -1;                          // the open submenu, or -1
    private int _edZoom = EdZoomDefault;
    private bool _edOutline = true;
    private bool _edStatus = true;
    private readonly SplitState _edSplit = new(220, 150, 360);
    private readonly SelectState _edStyle = new();

    private bool _edFindOpen;
    private bool _edFindCase;
    private readonly TextEditor _edFind = new(64) { KeepsUndo = false };
    private readonly KeyState _edFindKey = new();

    // The blocks that are headings, scanned once per text version of one document.
    private int[] _edHeads = new int[16];
    private int _edHeadCount;
    private int _edHeadsOf = -1;
    private EdDoc? _edHeadsDoc;

    private int _edClosing = -1;        // the tab the Save / Don't save / Cancel dialog asks about
    private bool _edCloseAfterSave;     // Save in that dialog went to a save dialog first
    private int _edSaving = -1;         // the tab a save dialog is open for
    private int _edExport = -1;         // the format that dialog exports to, or -1 to save the document itself
    private bool _edKeysOpen;
    private bool _edAboutOpen;

    private bool _edContext;
    private Misspelling? _edMisspelling;
    private char[] _edClip = new char[256];
    private SpellChecker? _edChecker;

    private RichTextState EdState => _edDocs.Count > 0 ? _edDocs[_edAt].State : _edNone;
    private EdDoc? EdCurrent => _edDocs.Count > 0 ? _edDocs[_edAt] : null;

    private bool EdHasDoc(int at) => at >= 0 && at < _edDocs.Count;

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
            _edChecker = value;
            Spelling = value;
        }
    }

    private SpellChecker GallerySpelling()
    {
        if (_edChecker == null)
        {
            _edChecker = new SpellChecker();
            if (LoadDictionaries)
                _ = _edChecker.LoadAsync();
            Spelling = _edChecker;
        }
        return _edChecker;
    }

    private void InitEditor()
    {
        _edReady = true;
        _edDocs.Add(new EdDoc("Launch plan.md", null, RichTextState.FromMarkdown(EdLaunchPlan)));
        _edDocs.Add(new EdDoc("Meeting notes.md", null, RichTextState.FromMarkdown(EdMeetingNotes)));
        // Spelling from the system's dictionaries, loaded off the app thread; until then every word counts as right.
        GallerySpelling();
    }

    private void EditorPage(Ui<Msg> ui)
    {
        if (!_edReady)
            InitEditor();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Editor",
            "A writing app on the rich editor. Open and save real files as Markdown, HTML or plain text, or drop " +
            "one on the page. The outline follows the headings and jumps to them; Ctrl+F lights every match; " +
            "right-click a misspelled word for suggestions.");
        EdShortcuts(ui);

        // A file dragged over the page thickens the border in the accent and lays a veil saying what a drop does.
        bool over = ui.IsDragOver(new Msg(Act.EdDrop));
        float borderWidth = over ? 2 : 1;
        ColorF border = over ? t.Accent : t.Border;
        var shadow = new ColorF(0, 0, 0, t.IsDark ? 0.25f : 0.04f);
        using (ui.Column().Key(2)
            .FillWidth().Height(680)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(borderWidth, border).Clip().Shadow(0, 1, 2, shadow)
            .OnFileDrop(new Msg(Act.EdDrop))
            .Begin())
        {
            EdMenuBar(ui);
            EdTabs(ui, t);
            ui.Box().Key(3).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            EdToolbar(ui, t);
            EdFindBar(ui, t);
            ui.Box().Key(5).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            if (EdCurrent is { } doc)
            {
                if (_edOutline)
                {
                    using (ui.Split(_edSplit, new Msg(Act.EdSplit)).Key(6).Label("Outline and document")
                        .FillWidth().Grow()
                        .Begin())
                    {
                        EdOutlinePane(ui, t, doc);
                        EdPaper(ui, t, doc);
                    }
                }
                else
                {
                    using (ui.Column().Key(7).FillWidth().Grow().Begin())
                        EdPaper(ui, t, doc);
                }
            }
            else
            {
                EdEmpty(ui, t);
            }
            if (_edStatus)
            {
                ui.Box().Key(8).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
                EdStatusBar(ui, t);
            }
            if (over)
            {
                ColorF veil = t.Surface.WithAlpha(0.88f);
                using (ui.Column().Key(10).Role(Role.Decoration)
                    .Absolute(0, 0).FillWidth().FillHeight().Center().Gap(10)
                    .Fill(veil)
                    .Begin())
                {
                    ui.Icon(Look.Open).Key(1).Size(32, 32).TextColor(t.AccentText);
                    ui.Text("Drop to open it in a new tab").Key(2).FontSize(Look.Lead).Bold();
                    ui.Text("Markdown, HTML or plain text").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
                }
            }
        }

        EdTabPreview(ui, t);
        if (_edContext && EdCurrent != null)
            EdContextMenu(ui);
        if (_richLinkOpen)
            RichLinkDialog(ui);
        if (EdHasDoc(_edClosing))
            EdCloseDialog(ui, t);
        if (_edKeysOpen)
            EdKeysDialog(ui, t);
        if (_edAboutOpen)
        {
            ui.MessageBox("About Editor",
                "A gpu-cs showcase: the rich editor with tabs, menus, an outline, find, spelling and real files. " +
                "Every part of it is drawn on the GPU.",
                new Msg(Act.EdDialogClose)).Key(905);
        }
    }

    private static void EdShortcuts(Ui<Msg> ui)
    {
        ui.Shortcut(Keys.N, KeyModifiers.Ctrl, new Msg(Act.EdNew));
        ui.Shortcut(Keys.O, KeyModifiers.Ctrl, new Msg(Act.EdOpen));
        ui.Shortcut(Keys.S, KeyModifiers.Ctrl, new Msg(Act.EdSave));
        ui.Shortcut(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EdSaveAs));
        ui.Shortcut(Keys.W, KeyModifiers.Ctrl, new Msg(Act.EdClose, -1));
        ui.Shortcut(Keys.F, KeyModifiers.Ctrl, new Msg(Act.EdFind));
        ui.Shortcut(Keys.F3, KeyModifiers.None, new Msg(Act.EdFindNext));
        ui.Shortcut(Keys.F3, KeyModifiers.Shift, new Msg(Act.EdFindPrev));
        ui.Shortcut('=', KeyModifiers.Ctrl, new Msg(Act.EdZoom, 1));
        ui.Shortcut('=', KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EdZoom, 1));
        ui.Shortcut('-', KeyModifiers.Ctrl, new Msg(Act.EdZoom, -1));
        ui.Shortcut(Keys.D0, KeyModifiers.Ctrl, new Msg(Act.EdZoom, 0));
        ui.Shortcut(Keys.Tab, KeyModifiers.Ctrl, new Msg(Act.EdTabStep, 1));
        ui.Shortcut(Keys.Tab, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EdTabStep, -1));
        ui.Shortcut(Keys.PageUp, KeyModifiers.Ctrl, new Msg(Act.EdTabStep, -1));
        ui.Shortcut(Keys.PageDown, KeyModifiers.Ctrl, new Msg(Act.EdTabStep, 1));
        ui.Shortcut(Keys.PageUp, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EdTabMove, -1));
        ui.Shortcut(Keys.PageDown, KeyModifiers.Ctrl | KeyModifiers.Shift, new Msg(Act.EdTabMove, 1));
    }

    private void EdMenuBar(Ui<Msg> ui)
    {
        using (ui.MenuBar().Key(1).FillWidth().Fill(ColorF.Transparent).Padding(8, 4).Begin())
        {
            for (int menu = 0; menu < EdMenus.Length; menu++)
            {
                bool open = _edMenu == menu;
                var click = new Msg(open ? Act.EdMenuClose : Act.EdMenu, menu);
                using (ui.MenuTitle(open, click, EdMenus[menu]).Key(menu + 1).Begin())
                {
                    if (open)
                        EdMenu(ui, menu);
                }
            }
        }
    }

    private void EdMenu(Ui<Msg> ui, int menu)
    {
        RichTextState state = EdState;
        bool open = EdCurrent != null;
        using (ui.Menu().Key(50).OnDismiss(new Msg(Act.EdMenuClose)).Begin())
        {
            switch (menu)
            {
                case 0:
                    EdFileMenu(ui, open);
                    break;
                case 1:
                    EdEditMenu(ui, state, open);
                    break;
                case 2:
                    EdFormatMenu(ui, state, open);
                    break;
                case 3:
                    EdViewMenu(ui);
                    break;
                case 4:
                    ui.MenuItem(new Msg(Act.EdKeys), "Keyboard shortcuts").Key(1);
                    ui.MenuItem(new Msg(Act.EdAbout), "About Editor").Key(2);
                    break;
            }
        }
    }

    private void EdFileMenu(Ui<Msg> ui, bool open)
    {
        var saveAsChord = new KeyChord(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift);
        ui.MenuItem(new Msg(Act.EdNew), "New", new KeyChord(Keys.N, KeyModifiers.Ctrl), Look.Plus).Key(1);
        ui.MenuItem(new Msg(Act.EdOpen), "Open…", new KeyChord(Keys.O, KeyModifiers.Ctrl), Look.Open).Key(2);
        ui.MenuSeparator().Key(3);
        ui.MenuItem(new Msg(Act.EdSave), "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl)).Key(4).Disabled(!open);
        ui.MenuItem(new Msg(Act.EdSaveAs), "Save as…", saveAsChord).Key(5).Disabled(!open);
        bool exportOpen = _edSub == 0;
        var exportClick = new Msg(exportOpen ? Act.EdSubClose : Act.EdSub, 0);
        using (ui.SubMenu(exportOpen, exportClick, "Export").Key(6).Disabled(!open).Begin())
        {
            if (exportOpen)
            {
                using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EdSubClose)).Begin())
                {
                    ui.MenuItem(new Msg(Act.EdExport, EdMarkdown), "Markdown…").Key(1);
                    ui.MenuItem(new Msg(Act.EdExport, EdHtml), "HTML…").Key(2);
                    ui.MenuItem(new Msg(Act.EdExport, EdPlainText), "Plain text…").Key(3);
                }
            }
        }
        ui.MenuSeparator().Key(7);
        ui.MenuItem(new Msg(Act.EdClose, -1), "Close", new KeyChord(Keys.W, KeyModifiers.Ctrl)).Key(8).Disabled(!open);
    }

    private static void EdEditMenu(Ui<Msg> ui, RichTextState state, bool open)
    {
        bool noMatches = state.MatchCount == 0;
        ui.MenuItem(new Msg(Act.RichUndo), "Undo", new KeyChord(Keys.Z, KeyModifiers.Ctrl), Look.Undo)
            .Key(1).Disabled(!state.CanUndo);
        ui.MenuItem(new Msg(Act.RichRedo), "Redo", new KeyChord(Keys.Y, KeyModifiers.Ctrl), Look.Redo)
            .Key(2).Disabled(!state.CanRedo);
        ui.MenuSeparator().Key(3);
        ui.MenuItem(new Msg(Act.EdCut), "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl))
            .Key(4).Disabled(!state.HasSelection);
        ui.MenuItem(new Msg(Act.EdCopy), "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy)
            .Key(5).Disabled(!state.HasSelection);
        ui.MenuItem(new Msg(Act.EdPaste), "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl))
            .Key(6).Disabled(!open);
        ui.MenuItem(new Msg(Act.EdSelectAll), "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl))
            .Key(7).Disabled(!open);
        ui.MenuSeparator().Key(8);
        ui.MenuItem(new Msg(Act.EdFind), "Find…", new KeyChord(Keys.F, KeyModifiers.Ctrl), Look.Search)
            .Key(9).Disabled(!open);
        ui.MenuItem(new Msg(Act.EdFindNext), "Find next", new KeyChord(Keys.F3))
            .Key(10).Disabled(noMatches);
        ui.MenuItem(new Msg(Act.EdFindPrev), "Find previous", new KeyChord(Keys.F3, KeyModifiers.Shift))
            .Key(11).Disabled(noMatches);
    }

    private void EdFormatMenu(Ui<Msg> ui, RichTextState state, bool open)
    {
        EdMarkCheck(ui, 1, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
        EdMarkCheck(ui, 2, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
        EdMarkCheck(ui, 3, RichMark.Underline, "Underline", new KeyChord(Keys.U, KeyModifiers.Ctrl));
        EdMarkCheck(ui, 4, RichMark.Strikethrough, "Strikethrough", default);
        EdMarkCheck(ui, 5, RichMark.Code, "Code", default);
        ui.MenuSeparator().Key(6);
        bool stylesOpen = _edSub == 1;
        var stylesClick = new Msg(stylesOpen ? Act.EdSubClose : Act.EdSub, 1);
        using (ui.SubMenu(stylesOpen, stylesClick, "Paragraph style").Key(7).Disabled(!open).Begin())
        {
            if (stylesOpen)
            {
                using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EdSubClose)).Begin())
                {
                    int style = EdStyleOf(state);
                    for (int i = 0; i < EdStyles.Length; i++)
                        ui.MenuCheck(style == i, new Msg(Act.EdStyle, i), EdStyles[i].Label).Key(i + 1);
                }
            }
        }
        ui.MenuSeparator().Key(8);
        string linkLabel = state.LinkAt(state.Caret) != null ? "Edit link…" : "Link…";
        ui.MenuItem(new Msg(Act.RichLinkOpen), linkLabel, new KeyChord(Keys.K, KeyModifiers.Ctrl), Look.Link)
            .Key(9).Disabled(!open);
        ui.MenuItem(new Msg(Act.RichClear), "Clear formatting", default, Look.Eraser).Key(10).Disabled(!open);
    }

    private void EdViewMenu(Ui<Msg> ui)
    {
        ui.MenuCheck(_edOutline, new Msg(Act.EdOutlineToggle), "Outline").Key(1);
        ui.MenuCheck(_edStatus, new Msg(Act.EdStatusToggle), "Status bar").Key(2);
        ui.MenuSeparator().Key(3);
        bool zoomOpen = _edSub == 2;
        var zoomClick = new Msg(zoomOpen ? Act.EdSubClose : Act.EdSub, 2);
        using (ui.SubMenu(zoomOpen, zoomClick, "Zoom").Key(4).Begin())
        {
            if (zoomOpen)
            {
                using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EdSubClose)).Begin())
                {
                    ui.MenuItem(new Msg(Act.EdZoom, 1), "Zoom in", new KeyChord('=', KeyModifiers.Ctrl))
                        .Key(1).Disabled(_edZoom == EdZooms.Length - 1);
                    ui.MenuItem(new Msg(Act.EdZoom, -1), "Zoom out", new KeyChord('-', KeyModifiers.Ctrl))
                        .Key(2).Disabled(_edZoom == 0);
                    ui.MenuItem(new Msg(Act.EdZoom, 0), "Actual size", new KeyChord(Keys.D0, KeyModifiers.Ctrl))
                        .Key(3);
                    ui.MenuSeparator().Key(4);
                    Span<char> buffer = stackalloc char[8];
                    for (int i = 0; i < EdZooms.Length; i++)
                    {
                        ui.MenuCheck(_edZoom == i, new Msg(Act.EdZoomTo, i), Format(buffer, $"{EdZooms[i]}%"))
                            .Key(10 + i);
                    }
                }
            }
        }
    }

    private void EdMarkCheck(Ui<Msg> ui, int key, RichMark mark, string label, KeyChord chord)
    {
        bool on = EdState.MarkState(mark) == RichMarkState.On;
        ui.MenuCheck(on, new Msg(Act.RichMark, (int)mark), label, chord).Key(key).Disabled(EdCurrent == null);
    }

    // A tab's drag payload is EdTabPayload + its document's id, and its morph id EdTabMorph + the same.
    private const int EdTabPayload = 100_000;
    private const int EdTabMorph = 20_000;

    // The open document dragged by its tab, or null.
    private EdDoc? EdDraggedTab()
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External || drag.Payload < EdTabPayload)
            return null;
        foreach (EdDoc doc in _edDocs)
        {
            if (doc.Id == drag.Payload - EdTabPayload)
                return doc;
        }
        return null;
    }

    // The tabs: one per document, a dot while it has unsaved changes, a close button, and + for a new one. Drag a
    // tab along the strip and the others part to make room, as cards do on the board; it lands where the gap is.
    private void EdTabs(Ui<Msg> ui, Theme t)
    {
        EdDoc? dragged = EdDraggedTab();
        var drop = new Msg(Act.EdTabDrop);
        // The gap: where the tab would land, read by gpu-cs from the tabs' own widths.
        int gap = dragged == null ? -1 : ui.DropSlot(drop, _edDocs.IndexOf(dragged));

        using (ui.Row().Key(2).Role(Role.TabList).Label("Documents")
            .FillWidth().Padding(new Edges(8, 2, 8, 6)).Gap(4).AlignItems(Align.Center)
            .OnDrop(drop)
            .Begin())
        {
            int shown = 0;
            for (int i = 0; i <= _edDocs.Count; i++)
            {
                if (shown == gap && dragged != null)
                {
                    ui.DropGap().Key(-2);
                    gap = -1;
                }
                if (i == _edDocs.Count)
                    break;
                EdDoc doc = _edDocs[i];
                if (doc == dragged)
                    continue;
                shown++;
                bool selected = i == _edAt;
                ColorF fill = selected ? t.Background : ColorF.Transparent;
                ColorF hoverFill = selected ? t.Background : t.Hover;
                float borderWidth = selected ? 1 : 0;
                ColorF border = selected ? t.Border : ColorF.Transparent;
                using (ui.Row().Key(10 + doc.Id).Role(Role.Tab, selected).Label(doc.Name)
                    .Height(32).MaxWidth(220).Padding(new Edges(12, 0, 6, 0)).Gap(6).AlignItems(Align.Center)
                    .Radius(8).Fill(fill).HoverFill(hoverFill).Border(borderWidth, border)
                    .Morph(EdTabMorph + doc.Id).Draggable(EdTabPayload + doc.Id, DragAxis.Horizontal)
                    .OnClick(new Msg(Act.EdTab, i))
                    .Begin())
                {
                    EdTabFace(ui, t, doc, i, selected);
                }
            }
            using (ui.Box().Key(-1).Role(Role.Button).Label("New document").Tooltip("New document (Ctrl+N)")
                .Size(30, 30).Center()
                .Radius(8).HoverFill(t.Hover).PressedFill(t.Pressed)
                .OnClick(new Msg(Act.EdNew))
                .Begin())
            {
                ui.Icon(Look.Plus).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
            }
        }
    }

    private void EdTabFace(Ui<Msg> ui, Theme t, EdDoc doc, int i, bool selected)
    {
        ColorF iconColor = selected ? t.AccentText : t.MutedText;
        ColorF nameColor = selected ? t.Text : t.MutedText;
        ui.Icon(Look.Doc).Key(1).Size(14, 14).TextColor(iconColor).Role(Role.Decoration);
        ui.Text(doc.Name).Key(2).FontSize(Look.Small).Bold(selected).TextColor(nameColor).Ellipsis();
        bool dirty = doc.Dirty;
        string closeLabel = dirty ? "Close (not saved)" : "Close";
        string closeTip = dirty ? "Not saved. Close" : "Close";
        using (ui.Box().Key(3).Role(Role.Button).Label(closeLabel).Tooltip(closeTip)
            .Size(22, 22).Center()
            .Radius(6).HoverFill(t.Hover).PressedFill(t.Pressed)
            .OnClick(new Msg(Act.EdClose, i))
            .Begin())
        {
            // A dot while the document has unsaved changes, else a cross: a plus turned 45 degrees.
            if (dirty)
                ui.Box().Key(1).Size(8, 8).Radius(4).Fill(t.Accent).Role(Role.Decoration);
            else
                ui.Icon(Look.Plus).Key(2).Size(14, 14).Rotate(45).TextColor(t.MutedText).Role(Role.Decoration);
        }
    }

    // The tab under the pointer: lifted, a little larger, on a soft shadow, flat. On a drop it settles into its place.
    private void EdTabPreview(Ui<Msg> ui, Theme t)
    {
        if (EdDraggedTab() is not { } doc)
            return;
        int i = _edDocs.IndexOf(doc);
        DragState drag = Drag;
        using (ui.DragPreview().Key(907).Begin())
        using (ui.Row().Key(1)
            .Size(drag.SourceSize.X, drag.SourceSize.Y).Padding(new Edges(12, 0, 6, 0)).Gap(6).AlignItems(Align.Center)
            .Radius(8).Fill(t.Background).Lifted().Morph(EdTabMorph + doc.Id)
            .Begin())
        {
            EdTabFace(ui, t, doc, i, i == _edAt);
        }
    }

    private void EdToolbar(Ui<Msg> ui, Theme t)
    {
        RichTextState state = EdState;
        _edStyle.Selected = EdStyleOf(state);
        bool noDocument = EdCurrent == null;
        ColorF findColor = _edFindOpen ? t.Accent : t.Text;
        using (ui.Row().Key(4).Role(Role.ToolBar).Label("Formatting")
            .FillWidth().Padding(10, 6).Gap(10).AlignItems(Align.Center)
            .Begin())
        {
            using (ui.Box().Key(1).Width(160).Begin())
            {
                ui.Select(_edStyle, EdStyles, new Msg(Act.EdStyle, -1)).Key(1).Label("Paragraph style")
                    .FillWidth().Disabled(noDocument);
            }
            using (ui.Row().Key(2).Grow().Begin())
                RichToolbar(ui);
            IconButton(ui, 3, Look.Search, "Find (Ctrl+F)", findColor, new Msg(Act.EdFind)).Disabled(noDocument);
        }
    }

    // Find: slides open under the toolbar. Typing finds as you go; Enter and Shift+Enter step, Escape closes.
    private void EdFindBar(Ui<Msg> ui, Theme t)
    {
        float height = _edFindOpen ? 46 : 0;
        ColorF tint = t.IsDark ? new ColorF(1, 1, 1, 0.03f) : new ColorF(0, 0, 0, 0.025f);
        using (ui.Row().Key(9).Role(Role.Group).Label("Find")
            .FillWidth().Height(height).Clip().Padding(new Edges(12, 0, 12, 0)).Gap(8).AlignItems(Align.Center)
            .Fill(tint)
            .Begin())
        {
            if (!_edFindOpen)
                return;
            RichTextState state = EdState;
            bool nothingFound = _edFind.Text.Length > 0 && state.MatchCount == 0;
            ColorF fieldBorder = nothingFound ? t.Error : t.FieldBorder;
            using (ui.Row().Key(1)
                .Width(300).Height(32).Gap(8).AlignItems(Align.Center).Padding(10, 0)
                .Radius(Look.ControlRadius).Fill(t.Field).Border(1, fieldBorder).RingsFocus()
                .Begin())
            {
                ui.Icon(Look.Search).Key(1).Size(15, 15).TextColor(t.MutedText).Role(Role.Decoration);
                ui.TextField(_edFind, "Find in document").Key("ed-find").Label("Find in document")
                    .Grow().Padding(0, 4)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .OnChange(new Msg(Act.EdFindText)).OnKey(_edFindKey, new Msg(Act.EdFindKey));
            }

            int current = state.CurrentMatch;
            int matches = state.MatchCount;
            if (_edFind.Text.Length == 0)
                ui.Text("").Key(2).Width(110);
            else if (matches == 0)
                ui.Text("No matches").Key(3).Width(110).FontSize(Look.Small).TextColor(t.Error);
            else if (current >= 0)
                ui.Text($"{current + 1} of {matches}").Key(4).Width(110).FontSize(Look.Small).TextColor(t.MutedText);
            else
                ui.Text($"{matches} matches").Key(5).Width(110).FontSize(Look.Small).TextColor(t.MutedText);

            bool none = matches == 0;
            IconButton(ui, 6, Look.Up, "Previous match (Shift+Enter)", t.Text, new Msg(Act.EdFindPrev)).Disabled(none);
            IconButton(ui, 7, Look.Up, "Next match (Enter)", t.Text, new Msg(Act.EdFindNext))
                .Disabled(none).Rotate(180);

            float caseAlpha = t.IsDark ? 0.24f : 0.14f;
            ColorF caseFill = _edFindCase ? t.Accent.WithAlpha(caseAlpha) : ColorF.Transparent;
            ColorF caseHover = _edFindCase ? t.Accent.WithAlpha(0.2f) : t.Hover;
            ColorF caseText = _edFindCase ? t.AccentText : t.Text;
            using (ui.Box().Key(8).Role(Role.Checkbox, _edFindCase).Label("Match case").Tooltip("Match case")
                .Height(30).Padding(10, 0).Center()
                .Radius(8).Fill(caseFill).HoverFill(caseHover).PressedFill(t.Pressed)
                .OnClick(new Msg(Act.EdFindCase)).KeepsFocus()
                .Begin())
            {
                ui.Text("Aa").Key(1).FontSize(Look.Small).Bold().TextColor(caseText).Role(Role.Decoration);
            }
            ui.Box().Key(9).Grow();
            IconButton(ui, 10, Look.Plus, "Close (Escape)", t.MutedText, new Msg(Act.EdFindClose)).Rotate(45);
        }
    }

    // The outline: each heading, indented by its level, the section the caret is in lit. A click jumps there.
    private void EdOutlinePane(Ui<Msg> ui, Theme t, EdDoc doc)
    {
        RichTextState state = doc.State;
        EdScanHeadings(doc);
        // The caret's section: the last heading at or before the caret's block.
        int caretBlock = state.BlockOf(state.Caret);
        int current = -1;
        for (int i = 0; i < _edHeadCount && _edHeads[i] <= caretBlock; i++)
            current = i;
        ColorF tint = t.IsDark ? new ColorF(1, 1, 1, 0.02f) : new ColorF(0, 0, 0, 0.015f);
        using (ui.Column().Key(1).Fill(tint).Begin())
        {
            ui.Text("OUTLINE").Key(1).Role(Role.Decoration)
                .Padding(new Edges(16, 14, 12, 8))
                .FontSize(Look.Caption - 1).Bold().TextColor(t.MutedText);
            using (ui.Column().Key(2).Role(Role.Tree).Label("Outline")
                .Grow().FillWidth().Scroll().Padding(new Edges(8, 0, 8, 12)).Gap(1)
                .Begin())
            {
                float selectedAlpha = t.IsDark ? 0.20f : 0.11f;
                for (int i = 0; i < _edHeadCount; i++)
                {
                    int block = _edHeads[i];
                    int id = state.BlockId(block);
                    int level = state.Block(block).HeadingLevel;
                    bool top = level == 1;
                    bool selected = i == current;
                    ReadOnlySpan<char> text = state.BlockText(block);
                    float indent = 8 + ((level - 1) * 14); // 14 px a level below the top
                    ColorF fill = selected ? t.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
                    ColorF hoverFill = selected ? t.Accent.WithAlpha(0.16f) : t.Hover;
                    // A bar before the heading: the accent on the caret's section, grey on the other top-level ones.
                    ColorF bar = (selected, top) switch
                    {
                        (true, _) => t.Accent,
                        (false, true) => t.MutedText.WithAlpha(0.5f),
                        _ => ColorF.Transparent,
                    };
                    float barHeight = top ? 14 : 10;
                    float textSize = top ? Look.Small + 0.5f : Look.Small;
                    ColorF textColor = top || selected ? t.Text : t.MutedText;
                    using (ui.Row().Key(id + 1).Role(Role.TreeItem, selected)
                        .FillWidth().Padding(new Edges(indent, 6, 8, 6)).Gap(8).AlignItems(Align.Center)
                        .Radius(7).Fill(fill).HoverFill(hoverFill).PressedFill(t.Pressed)
                        .OnClick(new Msg(Act.EdOutlineGo, id))
                        .Begin())
                    {
                        ui.Box().Key(1).Size(3, barHeight).Radius(2).Fill(bar).Role(Role.Decoration);
                        ui.Text(text.IsEmpty ? "Untitled section" : text).Key(2).Grow().Ellipsis()
                            .FontSize(textSize).Bold(top || selected)
                            .TextColor(textColor);
                    }
                }
                if (_edHeadCount == 0)
                {
                    ui.Text("Headings show here. Start a line with # and a space to add one.").Key(-1)
                        .Padding(8, 6).Wrap()
                        .FontSize(Look.Small).TextColor(t.MutedText).LineHeight(1.4f);
                }
            }
        }
    }

    // The document: a page that scrolls, its text at the zoom. Switching tabs fades one page into the next.
    private void EdPaper(Ui<Msg> ui, Theme t, EdDoc doc)
    {
        // The body size at the zoom, to the nearest half point.
        float size = MathF.Round(Look.Body * EdZooms[_edZoom] / 100f * 2) / 2;
        var style = new RichTextStyle { Code = GalleryFonts.Code, Size = size };
        using (ui.Column().Key(2).Grow().FillHeight().Clip().Fill(t.Background).Begin())
        using (ui.Column().Key(doc.Id).Morph("ed-page").Transition(Transition.Fade())
            .Grow().FillWidth().FillHeight()
            .Begin())
        {
            ui.RichTextEditor(doc.State, new Msg(Act.EdChanged), new Msg(Act.RichLinkKey), style, "Start writing…")
                .Key(doc.Key)
                .FillWidth().Grow().Padding(new Edges(48, 28, 48, 64))
                .Fill(ColorF.Transparent).Border(0, ColorF.Transparent).Radius(0)
                .Spellcheck().OnContextMenu(new Msg(Act.EdContext)).Label(doc.Name);
        }
    }

    private void EdEmpty(Ui<Msg> ui, Theme t)
    {
        using (ui.Column().Key(7).FillWidth().Grow().Center().Gap(14).Fill(t.Background).Begin())
        {
            ui.Icon(Look.Doc).Key(1).Size(40, 40).TextColor(t.MutedText.WithAlpha(0.6f)).Role(Role.Decoration);
            ui.Text("No document open").Key(2).FontSize(Look.Lead).Bold();
            ui.Text("Start a new one, open a file, or drop one here.").Key(3)
                .FontSize(Look.Small).TextColor(t.MutedText);
            using (ui.Row().Key(4).Gap(8).Begin())
            {
                ui.Button(new Msg(Act.EdNew), "New document", ButtonKind.Primary).Key(1);
                ui.Button(new Msg(Act.EdOpen), "Open…").Key(2);
            }
        }
    }

    private void EdStatusBar(Ui<Msg> ui, Theme t)
    {
        using (ui.Row().Key(11).FillWidth().Padding(14, 7).Gap(18).AlignItems(Align.Center).Begin())
        {
            if (EdCurrent is not { } doc)
            {
                ui.Text("Ready").Key(1).FontSize(Look.Caption).TextColor(t.MutedText);
                return;
            }
            RichTextState state = doc.State;
            if (doc.CountedAt != state.TextVersion)
                EdCount(doc);
            RichBlock block = state.BlockAt(state.Caret);
            string kind = BlockNames[(int)block.Kind];
            if (block.IsList)
                ui.Text($"{kind}, level {block.Level + 1}").Key(1).FontSize(Look.Caption).TextColor(t.MutedText);
            else
                ui.Text(kind).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
            if (doc.Words == 1)
                ui.Text("1 word").Key(3).FontSize(Look.Caption).TextColor(t.MutedText);
            else
                ui.Text($"{doc.Words:N0} words").Key(4).FontSize(Look.Caption).TextColor(t.MutedText);
            ui.Text($"{doc.Chars:N0} characters").Key(5).FontSize(Look.Caption).TextColor(t.MutedText);
            ui.Box().Key(6).Grow();
            ui.Text($"{EdZooms[_edZoom]}%").Key(7)
                .Role(Role.Button).Label("Actual size").Tooltip("Actual size (Ctrl+0)")
                .Padding(6, 2)
                .FontSize(Look.Caption).TextColor(t.MutedText).Radius(5).HoverFill(t.Hover)
                .OnClick(new Msg(Act.EdZoom, 0));

            // A dot and a word for where the document stands: edited, saved to its file, or never saved.
            bool onDisk = doc.Path != null;
            (ColorF dot, string status) = (doc.Dirty, onDisk) switch
            {
                (true, _) => (t.Warning, "Edited"),
                (false, true) => (t.Success, "Saved"),
                _ => (t.MutedText.WithAlpha(0.5f), "Not saved yet"),
            };
            using (ui.Row().Key(8).Gap(6).AlignItems(Align.Center).MaxWidth(420).Begin())
            {
                ui.Box().Key(1).Size(7, 7).Radius(4).Fill(dot).Role(Role.Decoration);
                ui.Text(status).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                if (onDisk)
                {
                    ui.Text(doc.Shown!).Key(3)
                        .FontSize(Look.Caption).TextColor(t.MutedText.WithAlpha(0.75f)).Ellipsis();
                }
            }
        }
    }

    // Right-click in the page: a misspelled word's suggestions first, then the clipboard and marks.
    private void EdContextMenu(Ui<Msg> ui)
    {
        const int MaxSuggestions = 6;
        RichTextState state = EdState;
        using (ui.ContextMenu().Key(906).OnDismiss(new Msg(Act.EdContextClose)).Label("Edit").Begin())
        {
            if (_edMisspelling is { } misspelling)
            {
                for (int i = 0; i < misspelling.Suggestions.Length && i < MaxSuggestions; i++)
                    ui.MenuItem(new Msg(Act.EdSuggest, i), misspelling.Suggestions[i]).Key(20 + i).Bold();
                if (misspelling.Suggestions.Length == 0)
                    ui.MenuItem(new Msg(Act.EdContextClose), "No suggestions").Key(19).Disabled();
                ui.MenuItem(new Msg(Act.EdLearn), ui.Format($"Add “{misspelling.Word}” to the dictionary")).Key(30);
                ui.MenuItem(new Msg(Act.EdIgnore), "Ignore").Key(31);
                ui.MenuSeparator().Key(32);
            }
            ui.MenuItem(new Msg(Act.EdCut), "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl))
                .Key(1).Disabled(!state.HasSelection);
            ui.MenuItem(new Msg(Act.EdCopy), "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy)
                .Key(2).Disabled(!state.HasSelection);
            ui.MenuItem(new Msg(Act.EdPaste), "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl)).Key(3);
            ui.MenuSeparator().Key(4);
            EdMarkCheck(ui, 5, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
            EdMarkCheck(ui, 6, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
            string linkLabel = state.LinkAt(state.Caret) != null ? "Edit link…" : "Link…";
            ui.MenuItem(new Msg(Act.RichLinkOpen), linkLabel, new KeyChord(Keys.K, KeyModifiers.Ctrl), Look.Link)
                .Key(7);
            ui.MenuItem(new Msg(Act.RichClear), "Clear formatting", default, Look.Eraser).Key(8);
        }
    }

    private void EdCloseDialog(Ui<Msg> ui, Theme t)
    {
        EdDoc doc = _edDocs[_edClosing];
        using (ui.Dialog().Key(903).OnDismiss(new Msg(Act.EdCloseCancel)).LabelledBy("gpu-cs.dialog.title").Begin())
        {
            ui.DialogTitle(ui.Format($"Save changes to {doc.Name}?"));
            ui.Text("Your changes are lost if you don't save them.").Key(2).Wrap().TextColor(t.MutedText);
            using (ui.Row().Key(3).Gap(8).Begin())
            {
                ui.Button(new Msg(Act.EdCloseDiscard), "Don't save").Key(1).MinWidth(96);
                ui.Box().Key(2).Grow();
                ui.Button(new Msg(Act.EdCloseCancel), "Cancel").Key(3).MinWidth(80);
                ui.Button(new Msg(Act.EdCloseSave), "Save", ButtonKind.Primary).Key(4).Default().MinWidth(80);
            }
        }
    }

    private void EdKeysDialog(Ui<Msg> ui, Theme t)
    {
        using (ui.Dialog().Key(904).OnDismiss(new Msg(Act.EdDialogClose)).LabelledBy("gpu-cs.dialog.title")
            .MinWidth(560)
            .Begin())
        {
            ui.DialogTitle("Keyboard shortcuts");
            using (ui.Grid().Key(2).Columns(2).Gap(10).Begin())
            {
                for (int i = 0; i < EdKeys.Length; i++)
                {
                    using (ui.Row().Key(i + 1).Gap(10).AlignItems(Align.Center).Begin())
                    {
                        ui.Text(EdKeys[i].Keys).Key(1)
                            .Padding(6, 2)
                            .FontSize(Look.Caption).Bold().Radius(6).Fill(t.Hover).Border(1, t.Border);
                        ui.Text(EdKeys[i].Does).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                    }
                }
            }
            using (ui.Row().Key(3).Begin())
            {
                ui.Box().Key(1).Grow();
                ui.Button(new Msg(Act.EdDialogClose), "Done", ButtonKind.Primary).Key(2).Default().MinWidth(80);
            }
        }
    }

    // The style list's entry for the caret's block.
    private static int EdStyleOf(RichTextState state)
    {
        RichBlockKind kind = state.BlockAt(state.Caret).Kind;
        return Math.Max(0, Array.IndexOf(EdStyleKinds, kind));
    }

    private void EdScanHeadings(EdDoc doc)
    {
        RichTextState state = doc.State;
        if (_edHeadsDoc == doc && _edHeadsOf == state.TextVersion)
            return;
        _edHeadsDoc = doc;
        _edHeadsOf = state.TextVersion;
        _edHeadCount = 0;
        for (int block = 0; block < state.BlockCount; block++)
        {
            if (!state.Block(block).IsHeading)
                continue;
            if (_edHeadCount == _edHeads.Length)
                Array.Resize(ref _edHeads, _edHeads.Length * 2);
            _edHeads[_edHeadCount++] = block;
        }
    }

    // Words and characters, counted once per change of the text.
    private static void EdCount(EdDoc doc)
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

    private void EdFocusPaper()
    {
        if (EdCurrent is { } doc)
            Focus(doc.Key);
    }

    private void EdSwitch(int at)
    {
        if (!EdHasDoc(at) || at == _edAt)
            return;
        EdState.ClearFind();
        _edAt = at;
        if (_edFindOpen)
            EdFindRun();
        EdFocusPaper();
    }

    // Moves a tab to index to among the others, and opens it there.
    private void EdMoveTab(EdDoc doc, int to)
    {
        EdDoc? current = EdCurrent;
        Reorder.Move(_edDocs, _edDocs.IndexOf(doc), to);
        _edAt = current == null ? -1 : _edDocs.IndexOf(current);
        EdSwitch(_edDocs.IndexOf(doc));
    }

    // A new tab after the open one, opened.
    private void EdAdd(EdDoc doc)
    {
        if (EdHasDoc(_edAt))
            _edDocs[_edAt].State.ClearFind();
        int at = Math.Clamp(_edAt + 1, 0, _edDocs.Count);
        _edDocs.Insert(at, doc);
        _edAt = at;
        if (_edFindOpen)
            EdFindRun();
        EdFocusPaper();
    }

    private void EdNew()
    {
        _edUntitled++;
        string name = _edUntitled == 1 ? "Untitled.md" : $"Untitled {_edUntitled}.md";
        EdAdd(new EdDoc(name, null, new RichTextState()));
    }

    // Opens a file in a new tab, or shows its tab if it is open already. Markdown, HTML or plain text, by its name.
    private void EdOpenFile(string path)
    {
        const long MaxBytes = 8 << 20; // 8 MB
        for (int i = 0; i < _edDocs.Count; i++)
        {
            if (_edDocs[i].Path == path)
            {
                EdSwitch(i);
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _toasts.Show($"Couldn't open {fileName}: {e.Message}", NoticeKind.Error);
            return;
        }
        if (text.AsSpan().Contains('\0'))
        {
            _toasts.Show($"{fileName} isn't text.", NoticeKind.Error);
            return;
        }
        RichTextState state = EdFormatOf(path) switch
        {
            EdMarkdown => RichTextState.FromMarkdown(text),
            EdHtml => RichTextState.FromHtml(text),
            _ => new RichTextState(text),
        };
        // An untouched blank tab gives way to the file, as in most editors.
        if (EdCurrent is { Path: null, Dirty: false } blank && blank.State.IsEmpty)
        {
            _edDocs.RemoveAt(_edAt);
            _edAt--;
        }
        var opened = new EdDoc("", null, state);
        EdSetPath(opened, path);
        EdAdd(opened);
    }

    // Markdown, HTML or plain text, by the file's extension; Markdown for any other.
    private static int EdFormatOf(string path)
    {
        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".html" or ".htm" => EdHtml,
            ".txt" => EdPlainText,
            _ => EdMarkdown,
        };
    }

    private static string EdWrite(RichTextState state, int format) => format switch
    {
        EdMarkdown => state.ToMarkdown(),
        EdHtml => "<!DOCTYPE html>\n<meta charset=\"utf-8\">\n" + state.ToHtml() + "\n",
        _ => state.ToPlainText(),
    };

    private static void EdSetPath(EdDoc doc, string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        doc.Path = path;
        doc.Name = System.IO.Path.GetFileName(path);
        bool inHome = home.Length > 0
            && path.StartsWith(home + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
        doc.Shown = inHome ? "~" + path[home.Length..] : path;
    }

    private bool EdSaveTo(EdDoc doc, string path, bool asDocument, int format)
    {
        try
        {
            File.WriteAllText(path, EdWrite(doc.State, format));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _toasts.Show($"Couldn't save {System.IO.Path.GetFileName(path)}: {e.Message}", NoticeKind.Error);
            return false;
        }
        if (asDocument)
        {
            // Saving again to the same file only turns the status dot green, as in any editor.
            bool moved = doc.Path != path;
            EdSetPath(doc, path);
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
    private void EdAskPath(UiContext ctx, int at, int export)
    {
        EdDoc doc = _edDocs[at];
        _edSaving = at;
        _edExport = export;
        bool exporting = export >= 0;
        int format = exporting ? export : EdFormatOf(doc.Name);
        string name = System.IO.Path.ChangeExtension(doc.Name, EdExtensions[format]);
        string folder = doc.Path != null
            ? System.IO.Path.GetDirectoryName(doc.Path)!
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // An export offers its one format; a save offers the document's own first, then the other two.
        var filters = new FileFilter[exporting ? 1 : 3];
        filters[0] = EdFilters[format];
        if (!exporting)
        {
            int next = 1;
            for (int other = 0; other < 3; other++)
            {
                if (other != format)
                    filters[next++] = EdFilters[other];
            }
        }
        var dialog = new FileDialog
        {
            Kind = FileDialogKind.Save,
            Title = exporting ? "Export " + doc.Name : "Save " + doc.Name,
            Location = System.IO.Path.Combine(folder, name),
            Filters = filters,
        };
        ShowFileDialog(ctx, dialog, new Msg(Act.EdSaved));
    }

    private void EdSave(UiContext ctx, int at)
    {
        EdDoc doc = _edDocs[at];
        if (doc.Path == null)
        {
            EdAskPath(ctx, at, -1);
            return;
        }
        if (EdSaveTo(doc, doc.Path, true, EdFormatOf(doc.Path)) && _edCloseAfterSave)
            EdCloseNow(at);
    }

    private void EdCloseNow(int i)
    {
        _edCloseAfterSave = false;
        if (!EdHasDoc(i))
            return;
        bool current = i == _edAt;
        if (current)
            EdState.ClearFind();
        _edDocs.RemoveAt(i);
        if (_edAt > i || _edAt >= _edDocs.Count)
            _edAt = Math.Max(0, _edAt - 1);
        if (current && _edFindOpen && _edDocs.Count > 0)
            EdState.Find(_edFind.Text, _edFindCase);
        if (_edDocs.Count == 0)
            _edFindOpen = false;
        EdFocusPaper();
    }

    private void EdFindRun() => EdState.Find(_edFind.Text, _edFindCase);

    private void UpdateEditor(UiContext ctx, Msg msg)
    {
        // Anything picked in a menu closes it.
        bool keepsMenu = msg.Action is Act.EdMenu or Act.EdSub or Act.EdSubClose or Act.RichChanged or Act.EdChanged;
        if (_edMenu >= 0 && !keepsMenu)
        {
            _edMenu = -1;
            _edSub = -1;
        }
        switch (msg.Action)
        {
            case Act.EdMenu:
                _edMenu = msg.Id;
                _edSub = -1;
                break;
            case Act.EdMenuClose:
                break;
            case Act.EdSub:
                _edSub = msg.Id;
                break;
            case Act.EdSubClose:
                _edSub = -1;
                break;
            case Act.EdChanged or Act.EdSplit:
                break; // the toolbar, outline and status read the state as they render
            case Act.EdNew:
                EdNew();
                break;
            case Act.EdOpen:
                {
                    var dialog = new FileDialog
                    {
                        Kind = FileDialogKind.Open,
                        Title = "Open",
                        AllowMany = true,
                        Filters = EdFilters,
                    };
                    ShowFileDialog(ctx, dialog, new Msg(Act.EdOpened));
                    break;
                }
            case Act.EdOpened:
                foreach (string path in FileDialogAnswer.Paths)
                    EdOpenFile(path);
                if (FileDialogAnswer.Error is { } openError)
                    _toasts.Show("The dialog couldn't open: " + openError, NoticeKind.Error);
                break;
            case Act.EdDrop:
                {
                    DragState drag = Drag;
                    for (int i = 0; i < drag.Files.Count; i++)
                    {
                        if (File.Exists(drag.Files[i]))
                            EdOpenFile(drag.Files[i]);
                    }
                    break;
                }
            case Act.EdSave when EdCurrent != null:
                EdSave(ctx, _edAt);
                break;
            case Act.EdSaveAs when EdCurrent != null:
                EdAskPath(ctx, _edAt, -1);
                break;
            case Act.EdExport when EdCurrent != null:
                EdAskPath(ctx, _edAt, msg.Id);
                break;
            case Act.EdSaved:
                {
                    FileDialogResult answer = FileDialogAnswer;
                    int at = _edSaving;
                    _edSaving = -1;
                    if (answer.Error is { } saveError)
                        _toasts.Show("The dialog couldn't open: " + saveError, NoticeKind.Error);
                    if (answer.Path is not { } path || !EdHasDoc(at))
                    {
                        _edCloseAfterSave = false;
                        break;
                    }
                    // No extension typed: the format the dialog had chosen, else the document's own.
                    bool exporting = _edExport >= 0;
                    int format = exporting ? _edExport : EdFormatOf(_edDocs[at].Name);
                    if (!System.IO.Path.HasExtension(path))
                        path += EdExtensions[format];
                    else
                        format = EdFormatOf(path);
                    // An export is written in the format asked for, whatever the name typed.
                    int written = exporting ? _edExport : format;
                    if (EdSaveTo(_edDocs[at], path, !exporting, written) && _edCloseAfterSave)
                        EdCloseNow(at);
                    break;
                }
            case Act.EdClose:
                {
                    int i = msg.Id < 0 ? _edAt : msg.Id;
                    if (!EdHasDoc(i))
                        break;
                    if (_edDocs[i].Dirty)
                        _edClosing = i;
                    else
                        EdCloseNow(i);
                    break;
                }
            case Act.EdCloseSave:
                {
                    int i = _edClosing;
                    _edClosing = -1;
                    _edCloseAfterSave = true;
                    if (EdHasDoc(i))
                        EdSave(ctx, i);
                    break;
                }
            case Act.EdCloseDiscard:
                EdCloseNow(_edClosing);
                _edClosing = -1;
                break;
            case Act.EdCloseCancel:
                _edClosing = -1;
                break;
            case Act.EdTab:
                EdSwitch(msg.Id);
                break;
            case Act.EdTabDrop when EdDraggedTab() is { } dragged && Drag.Slot >= 0:
                EdMoveTab(dragged, Drag.Slot);
                break;
            case Act.EdTabMove when EdCurrent is { } current:
                EdMoveTab(current, Math.Clamp(_edAt + msg.Id, 0, _edDocs.Count - 1));
                break;
            case Act.EdTabStep when _edDocs.Count > 1:
                // Round the tabs, from the last to the first and back.
                EdSwitch((_edAt + msg.Id + _edDocs.Count) % _edDocs.Count);
                break;
            case Act.EdStyle when EdCurrent != null:
                {
                    // From the Format menu, the style's index; from the style list, -1 and the list's choice.
                    int i = msg.Id < 0 ? _edStyle.Selected : msg.Id;
                    if (i >= 0 && i < EdStyleKinds.Length)
                        EdState.SetBlock(new RichBlock(EdStyleKinds[i], 0));
                    if (msg.Id < 0)
                        EdFocusPaper();
                    break;
                }
            case Act.EdSelectAll when EdCurrent != null:
                EdState.SelectAll();
                EdFocusPaper();
                break;
            case Act.EdCut or Act.EdCopy when EdCurrent != null:
                _edContext = false;
                if (!EdState.HasSelection)
                    break;
                ctx.TextInput?.SetClipboard(EdState.SelectedText(), EdState.SelectedHtml());
                if (msg.Action == Act.EdCut)
                    EdState.DeleteBackward();
                EdFocusPaper();
                break;
            case Act.EdPaste when EdCurrent != null:
                {
                    _edContext = false;
                    if (ctx.TextInput is not { } input)
                        break;
                    // HTML when the clipboard has it, to keep the marks; else its plain text.
                    int htmlLength = input.GetClipboardHtml(ref _edClip);
                    if (htmlLength > 0)
                    {
                        EdState.PasteHtml(new string(_edClip, 0, htmlLength));
                    }
                    else
                    {
                        int textLength = input.GetClipboardText(ref _edClip);
                        EdState.Paste(_edClip.AsSpan(0, textLength));
                    }
                    EdFocusPaper();
                    break;
                }
            case Act.EdFind when EdCurrent != null:
                {
                    // Opens with the selected text, if it is a short one within one paragraph.
                    RichTextState state = EdState;
                    int start = state.SelectionStart;
                    int end = state.SelectionEnd;
                    bool shortOneLine = state.HasSelection
                        && (end - start) <= 60
                        && state.BlockOf(start) == state.BlockOf(end);
                    if (shortOneLine)
                        _edFind.SetText(state.Text[start..end]);
                    _edFindOpen = true;
                    EdFindRun();
                    _edFind.SelectAll();
                    Focus("ed-find");
                    break;
                }
            case Act.EdFindText:
                EdFindRun();
                break;
            case Act.EdFindCase:
                _edFindCase = !_edFindCase;
                EdFindRun();
                break;
            case Act.EdFindNext:
                EdState.FindNext();
                break;
            case Act.EdFindPrev:
                EdState.FindPrevious();
                break;
            case Act.EdFindKey:
                if (_edFindKey.Is(Keys.Enter) || _edFindKey.Is(Keys.KeypadEnter))
                    EdState.FindNext();
                else if (_edFindKey.Is(Keys.Enter, KeyModifiers.Shift))
                    EdState.FindPrevious();
                else if (_edFindKey.Is(Keys.Escape))
                    goto case Act.EdFindClose;
                else
                    _edFindKey.Handled = false;
                break;
            case Act.EdFindClose:
                // The selection stays on the match, as in a browser, and the page takes the focus to carry on there.
                _edFindOpen = false;
                EdState.ClearFind();
                EdFocusPaper();
                break;
            case Act.EdOutlineGo when EdCurrent is { } doc:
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
            case Act.EdOutlineToggle:
                _edOutline = !_edOutline;
                break;
            case Act.EdStatusToggle:
                _edStatus = !_edStatus;
                break;
            case Act.EdZoom:
                // A step in or out, or 0 for actual size.
                _edZoom = msg.Id == 0 ? EdZoomDefault : Math.Clamp(_edZoom + msg.Id, 0, EdZooms.Length - 1);
                break;
            case Act.EdZoomTo:
                _edZoom = Math.Clamp(msg.Id, 0, EdZooms.Length - 1);
                break;
            case Act.EdContext when EdCurrent != null:
                _edContext = true;
                _edMisspelling = EdState.SpellingAt(EdState.Caret);
                break;
            case Act.EdContextClose:
                _edContext = false;
                break;
            case Act.EdSuggest when _edMisspelling is { } misspelling && msg.Id < misspelling.Suggestions.Length:
                EdState.ReplaceSpelling(misspelling, misspelling.Suggestions[msg.Id]);
                _edContext = false;
                break;
            case Act.EdLearn when _edMisspelling is { } misspelling:
                _edChecker?.Learn(misspelling.Word);
                _edContext = false;
                break;
            case Act.EdIgnore when _edMisspelling is { } misspelling:
                _edChecker?.Ignore(misspelling.Word);
                _edContext = false;
                break;
            case Act.EdKeys:
                _edKeysOpen = true;
                break;
            case Act.EdAbout:
                _edAboutOpen = true;
                break;
            case Act.EdDialogClose:
                _edKeysOpen = false;
                _edAboutOpen = false;
                break;
            case Act.RichMark or Act.RichLinkOpen or Act.RichClear when _page == Page.Editor:
                _edContext = false; // UpdateRich does the rest, on RichTarget
                break;
        }
    }
}
