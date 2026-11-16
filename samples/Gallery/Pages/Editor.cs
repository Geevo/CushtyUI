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
        public readonly string TabKey;
        public float TabWidth = 140; // as last laid out, for where a dragged tab lands
        public readonly RichTextState State;
        public int Saved;
        public int CountedAt = -1, Words, Chars;

        public EdDoc(string name, string? path, RichTextState state)
        {
            Key = "ed-doc-" + Id;
            TabKey = "ed-tab-" + Id;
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
        "The biggest risk is pacing on real hardware: a nested compositor flatters it. Check on the laptop, at 60 Hz, " +
        "and on the desktop at 240 Hz.\n\n" +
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

    private static readonly FileFilter[] EdFilters =
        [new("Markdown", "md;markdown"), new("HTML", "html;htm"), new("Plain text", "txt"), new("Every file", "*")];
    private static readonly string[] EdExtensions = [".md", ".html", ".txt"];
    private static readonly string[] EdMenus = ["File", "Edit", "Format", "View", "Help"];
    private static readonly int[] EdZooms = [75, 90, 100, 110, 125, 150, 175, 200];
    private const int EdZoomDefault = 2;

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
        ("Ctrl+W", "Close the tab"), ("Ctrl+Tab, Ctrl+PgDn", "Next tab"), ("Ctrl+Shift+PgUp, PgDn", "Move the tab"), ("Ctrl+F", "Find"), ("F3, Shift+F3", "Next, previous match"),
        ("Ctrl+B, I, U", "Bold, italic, underline"), ("Ctrl+K", "Link"), ("Ctrl+= , Ctrl+-", "Zoom in, out"), ("Ctrl+0", "Actual size"),
        ("# , ## , ###", "Headings as you type"), ("- , 1. , >", "Lists and quotes"), ("Tab, Shift+Tab", "Nest a list item"), ("Ctrl+Z, Ctrl+Y", "Undo, redo"),
    ];

    private readonly List<EdDoc> _edDocs = [];
    private readonly RichTextState _edNone = new();   // what the toolbar reads with no document open
    private int _edAt, _edUntitled;
    private bool _edReady;
    private int _edMenu = -1, _edSub = -1;
    private int _edZoom = EdZoomDefault;
    private bool _edOutline = true, _edStatus = true;
    private readonly SplitState _edSplit = new(220, 150, 360);
    private readonly SelectState _edStyle = new();

    private bool _edFindOpen, _edFindCase;
    private readonly TextEditor _edFind = new(64) { KeepsUndo = false };
    private readonly KeyState _edFindKey = new();

    private int[] _edHeads = new int[16];
    private int _edHeadCount, _edHeadsOf = -1;
    private EdDoc? _edHeadsDoc;

    private int _edClosing = -1;        // the tab the Save / Don't save / Cancel dialog asks about
    private bool _edCloseAfterSave;     // Save in that dialog went to a save dialog first
    private int _edSaving = -1, _edExport = -1;
    private bool _edKeysOpen, _edAboutOpen;

    private bool _edContext;
    private Misspelling? _edMisspelling;
    private char[] _edClip = new char[256];
    private SpellChecker? _edChecker;

    private RichTextState EdState => _edDocs.Count > 0 ? _edDocs[_edAt].State : _edNone;
    private EdDoc? EdCurrent => _edDocs.Count > 0 ? _edDocs[_edAt] : null;

    private void InitEditor()
    {
        _edReady = true;
        _edDocs.Add(new EdDoc("Launch plan.md", null, RichTextState.FromMarkdown(EdLaunchPlan)));
        _edDocs.Add(new EdDoc("Meeting notes.md", null, RichTextState.FromMarkdown(EdMeetingNotes)));
        // Spelling from the system's dictionaries, loaded off the app thread; until then every word counts as right.
        _edChecker = new SpellChecker();
        _ = _edChecker.LoadAsync();
        Spelling = _edChecker;
    }

    private void EditorPage(Ui<Msg> ui)
    {
        if (!_edReady) InitEditor();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Editor",
            "A writing app on the rich editor. Open and save real files as Markdown, HTML or plain text, or drop one on the page. The outline follows the headings and jumps to them; Ctrl+F lights every match; right-click a misspelled word for suggestions.");
        EdShortcuts(ui);

        bool over = ui.IsDragOver(new Msg(Act.EdDrop));
        using (ui.Column().Key(2).FillWidth().Height(680).Radius(Look.CardRadius).Fill(t.Surface).Border(over ? 2 : 1, over ? t.Accent : t.Border).Clip()
            .Shadow(0, 1, 2, new ColorF(0, 0, 0, t.IsDark ? 0.25f : 0.04f)).OnFileDrop(new Msg(Act.EdDrop)).Begin())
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
                    using (ui.Split(_edSplit, new Msg(Act.EdSplit)).Key(6).FillWidth().Grow().Label("Outline and document").Begin())
                    {
                        EdOutlinePane(ui, t, doc);
                        EdPaper(ui, t, doc);
                    }
                else
                    using (ui.Column().Key(7).FillWidth().Grow().Begin())
                        EdPaper(ui, t, doc);
            }
            else EdEmpty(ui, t);
            if (_edStatus)
            {
                ui.Box().Key(8).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
                EdStatusBar(ui, t);
            }
            if (over)
                using (ui.Column().Key(10).Absolute(0, 0).FillWidth().FillHeight().Center().Gap(10).Fill(t.Surface.WithAlpha(0.88f)).Role(Role.Decoration).Begin())
                {
                    ui.Icon(Look.Open).Key(1).Size(32, 32).TextColor(t.Accent);
                    ui.Text("Drop to open it in a new tab").Key(2).FontSize(Look.Lead).Bold();
                    ui.Text("Markdown, HTML or plain text").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
                }
        }

        EdTabPreview(ui, t);
        if (_edContext && EdCurrent != null) EdContextMenu(ui);
        if (_richLinkOpen) RichLinkDialog(ui);
        if ((uint)_edClosing < (uint)_edDocs.Count) EdCloseDialog(ui, t);
        if (_edKeysOpen) EdKeysDialog(ui, t);
        if (_edAboutOpen)
            ui.MessageBox("About Editor", "A gpu-cs showcase: the rich editor with tabs, menus, an outline, find, spelling and real files. Every part of it is drawn on the GPU.",
                new Msg(Act.EdDialogClose)).Key(905);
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
            for (int m = 0; m < EdMenus.Length; m++)
                using (ui.MenuTitle(_edMenu == m, new Msg(_edMenu == m ? Act.EdMenuClose : Act.EdMenu, m), EdMenus[m]).Key(m + 1).Begin())
                    if (_edMenu == m) EdMenu(ui, m);
    }

    private void EdMenu(Ui<Msg> ui, int m)
    {
        RichTextState s = EdState;
        bool open = EdCurrent != null;
        using (ui.Menu().Key(50).OnDismiss(new Msg(Act.EdMenuClose)).Begin())
        {
            switch (m)
            {
                case 0:
                    ui.MenuItem(new Msg(Act.EdNew), "New", new KeyChord(Keys.N, KeyModifiers.Ctrl), Look.Plus).Key(1);
                    ui.MenuItem(new Msg(Act.EdOpen), "Open…", new KeyChord(Keys.O, KeyModifiers.Ctrl), Look.Open).Key(2);
                    ui.MenuSeparator().Key(3);
                    ui.MenuItem(new Msg(Act.EdSave), "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl)).Key(4).Disabled(!open);
                    ui.MenuItem(new Msg(Act.EdSaveAs), "Save as…", new KeyChord(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift)).Key(5).Disabled(!open);
                    using (ui.SubMenu(_edSub == 0, new Msg(_edSub == 0 ? Act.EdSubClose : Act.EdSub, 0), "Export").Key(6).Disabled(!open).Begin())
                        if (_edSub == 0)
                            using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EdSubClose)).Begin())
                            {
                                ui.MenuItem(new Msg(Act.EdExport, 0), "Markdown…").Key(1);
                                ui.MenuItem(new Msg(Act.EdExport, 1), "HTML…").Key(2);
                                ui.MenuItem(new Msg(Act.EdExport, 2), "Plain text…").Key(3);
                            }
                    ui.MenuSeparator().Key(7);
                    ui.MenuItem(new Msg(Act.EdClose, -1), "Close", new KeyChord(Keys.W, KeyModifiers.Ctrl)).Key(8).Disabled(!open);
                    break;
                case 1:
                    ui.MenuItem(new Msg(Act.RichUndo), "Undo", new KeyChord(Keys.Z, KeyModifiers.Ctrl), Look.Undo).Key(1).Disabled(!s.CanUndo);
                    ui.MenuItem(new Msg(Act.RichRedo), "Redo", new KeyChord(Keys.Y, KeyModifiers.Ctrl), Look.Redo).Key(2).Disabled(!s.CanRedo);
                    ui.MenuSeparator().Key(3);
                    ui.MenuItem(new Msg(Act.EdCut), "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl)).Key(4).Disabled(!s.HasSelection);
                    ui.MenuItem(new Msg(Act.EdCopy), "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy).Key(5).Disabled(!s.HasSelection);
                    ui.MenuItem(new Msg(Act.EdPaste), "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl)).Key(6).Disabled(!open);
                    ui.MenuItem(new Msg(Act.EdSelectAll), "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl)).Key(7).Disabled(!open);
                    ui.MenuSeparator().Key(8);
                    ui.MenuItem(new Msg(Act.EdFind), "Find…", new KeyChord(Keys.F, KeyModifiers.Ctrl), Look.Search).Key(9).Disabled(!open);
                    ui.MenuItem(new Msg(Act.EdFindNext), "Find next", new KeyChord(Keys.F3)).Key(10).Disabled(s.MatchCount == 0);
                    ui.MenuItem(new Msg(Act.EdFindPrev), "Find previous", new KeyChord(Keys.F3, KeyModifiers.Shift)).Key(11).Disabled(s.MatchCount == 0);
                    break;
                case 2:
                    EdMarkCheck(ui, 1, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
                    EdMarkCheck(ui, 2, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
                    EdMarkCheck(ui, 3, RichMark.Underline, "Underline", new KeyChord(Keys.U, KeyModifiers.Ctrl));
                    EdMarkCheck(ui, 4, RichMark.Strikethrough, "Strikethrough", default);
                    EdMarkCheck(ui, 5, RichMark.Code, "Code", default);
                    ui.MenuSeparator().Key(6);
                    using (ui.SubMenu(_edSub == 1, new Msg(_edSub == 1 ? Act.EdSubClose : Act.EdSub, 1), "Paragraph style").Key(7).Disabled(!open).Begin())
                        if (_edSub == 1)
                            using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EdSubClose)).Begin())
                            {
                                int style = EdStyleOf(s);
                                for (int i = 0; i < EdStyles.Length; i++)
                                    ui.MenuCheck(style == i, new Msg(Act.EdStyle, i), EdStyles[i].Label).Key(i + 1);
                            }
                    ui.MenuSeparator().Key(8);
                    ui.MenuItem(new Msg(Act.RichLinkOpen), s.LinkAt(s.Caret) != null ? "Edit link…" : "Link…", new KeyChord(Keys.K, KeyModifiers.Ctrl), Look.Link).Key(9).Disabled(!open);
                    ui.MenuItem(new Msg(Act.RichClear), "Clear formatting", default, Look.Eraser).Key(10).Disabled(!open);
                    break;
                case 3:
                    ui.MenuCheck(_edOutline, new Msg(Act.EdOutlineToggle), "Outline").Key(1);
                    ui.MenuCheck(_edStatus, new Msg(Act.EdStatusToggle), "Status bar").Key(2);
                    ui.MenuSeparator().Key(3);
                    using (ui.SubMenu(_edSub == 2, new Msg(_edSub == 2 ? Act.EdSubClose : Act.EdSub, 2), "Zoom").Key(4).Begin())
                        if (_edSub == 2)
                            using (ui.Menu(PopupPlacement.Right).Key(1).OnDismiss(new Msg(Act.EdSubClose)).Begin())
                            {
                                ui.MenuItem(new Msg(Act.EdZoom, 1), "Zoom in", new KeyChord('=', KeyModifiers.Ctrl)).Key(1).Disabled(_edZoom == EdZooms.Length - 1);
                                ui.MenuItem(new Msg(Act.EdZoom, -1), "Zoom out", new KeyChord('-', KeyModifiers.Ctrl)).Key(2).Disabled(_edZoom == 0);
                                ui.MenuItem(new Msg(Act.EdZoom, 0), "Actual size", new KeyChord(Keys.D0, KeyModifiers.Ctrl)).Key(3);
                                ui.MenuSeparator().Key(4);
                                Span<char> buf = stackalloc char[8];
                                for (int i = 0; i < EdZooms.Length; i++)
                                    ui.MenuCheck(_edZoom == i, new Msg(Act.EdZoomTo, i), Format(buf, $"{EdZooms[i]}%")).Key(10 + i);
                            }
                    break;
                case 4:
                    ui.MenuItem(new Msg(Act.EdKeys), "Keyboard shortcuts").Key(1);
                    ui.MenuItem(new Msg(Act.EdAbout), "About Editor").Key(2);
                    break;
            }
        }
    }

    private void EdMarkCheck(Ui<Msg> ui, int key, RichMark mark, string label, KeyChord chord) =>
        ui.MenuCheck(EdState.MarkState(mark) == RichMarkState.On, new Msg(Act.RichMark, (int)mark), label, chord).Key(key).Disabled(EdCurrent == null);

    private const int EdTabPayload = 100_000, EdTabMorph = 20_000, EdTabGap = 4, EdTabPad = 8;
    private int _edTabSlot = -1; // where a dragged tab would land, among the others, as last drawn

    // The open document dragged by its tab, or null.
    private EdDoc? EdDraggedTab()
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External || drag.Payload < EdTabPayload) return null;
        foreach (EdDoc d in _edDocs)
            if (d.Id == drag.Payload - EdTabPayload) return d;
        return null;
    }

    // The tabs: one per document, a dot while it has unsaved changes, a close button, and + for a new one. Drag a
    // tab along the strip and the others part to make room, as cards do on the board; it lands where the gap is.
    private void EdTabs(Ui<Msg> ui, Theme t)
    {
        EdDoc? dragged = EdDraggedTab();
        var drop = new Msg(Act.EdTabDrop);
        bool over = dragged != null && ui.IsDragOver(drop);
        int gap = -1;
        if (over)
        {
            // Where the dragged tab's middle falls among the middles of the others, laid out without it.
            DragState drag = Drag;
            float middle = drag.TargetPoint.X - drag.Grab.X + drag.SourceSize.X / 2 - EdTabPad, x = 0;
            gap = 0;
            foreach (EdDoc d in _edDocs)
            {
                if (d == dragged) continue;
                if (middle < x + d.TabWidth / 2) break;
                x += d.TabWidth + EdTabGap;
                gap++;
            }
        }
        else if (dragged != null) gap = _edDocs.IndexOf(dragged); // off the strip: the gap waits where it came from
        _edTabSlot = over ? gap : -1;

        using (ui.Row().Key(2).FillWidth().Padding(new Edges(EdTabPad, 2, 8, 6)).Gap(EdTabGap).AlignItems(Align.Center)
            .OnDrop(drop).Animate(t.Spring).Role(Role.TabList).Label("Documents").Begin())
        {
            int shown = 0;
            for (int i = 0; i <= _edDocs.Count; i++)
            {
                if (shown == gap && dragged != null)
                {
                    ui.Box().Key(-2).Size(Drag.SourceSize.X, 32).Radius(8).Fill(t.Accent.WithAlpha(t.IsDark ? 0.10f : 0.07f)).Role(Role.Decoration);
                    gap = -1;
                }
                if (i == _edDocs.Count) break;
                EdDoc d = _edDocs[i];
                if (d == dragged) continue;
                shown++;
                bool on = i == _edAt;
                using (ui.Row().Key(d.TabKey).Height(32).MaxWidth(220).Padding(new Edges(12, 0, 6, 0)).Gap(6).AlignItems(Align.Center)
                    .Radius(8).Fill(on ? t.Background : ColorF.Transparent).HoverFill(on ? t.Background : t.Hover)
                    .Border(on ? 1 : 0, on ? t.Border : ColorF.Transparent).Morph(EdTabMorph + d.Id).Draggable(EdTabPayload + d.Id, DragAxis.Horizontal)
                    .OnClick(new Msg(Act.EdTab, i)).Role(Role.Tab, on).Label(d.Name).Begin())
                    EdTabFace(ui, t, d, i, on);
                RectF r = BoundsOf(d.TabKey);
                if (r.Width > 0) d.TabWidth = r.Width;
            }
            using (ui.Box().Key(-1).Size(30, 30).Radius(8).Center().HoverFill(t.Hover).PressedFill(t.Pressed).OnClick(new Msg(Act.EdNew))
                .Role(Role.Button).Label("New document").Tooltip("New document (Ctrl+N)").Begin())
                ui.Icon(Look.Plus).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
        }
    }

    private void EdTabFace(Ui<Msg> ui, Theme t, EdDoc d, int i, bool on)
    {
        ui.Icon(Look.Doc).Key(1).Size(14, 14).TextColor(on ? t.Accent : t.MutedText).Role(Role.Decoration);
        ui.Text(d.Name).Key(2).FontSize(Look.Small).Bold(on).TextColor(on ? t.Text : t.MutedText).Ellipsis();
        bool dirty = d.Dirty;
        using (ui.Box().Key(3).Size(22, 22).Radius(6).Center().HoverFill(t.Hover).PressedFill(t.Pressed)
            .OnClick(new Msg(Act.EdClose, i)).Role(Role.Button).Label(dirty ? "Close (not saved)" : "Close").Tooltip(dirty ? "Not saved. Close" : "Close").Begin())
        {
            if (dirty) ui.Box().Key(1).Size(8, 8).Radius(4).Fill(t.Accent).Role(Role.Decoration);
            else ui.Icon(Look.Plus).Key(2).Size(14, 14).Rotate(45).TextColor(t.MutedText).Role(Role.Decoration);
        }
    }

    // The tab under the pointer: lifted, a little larger, on a soft shadow, flat. On a drop it settles into its place.
    private void EdTabPreview(Ui<Msg> ui, Theme t)
    {
        if (EdDraggedTab() is not { } d) return;
        int i = _edDocs.IndexOf(d);
        DragState drag = Drag;
        using (ui.DragPreview().Key(907).Begin())
        using (ui.Row().Key(1).Size(drag.SourceSize.X, drag.SourceSize.Y).Padding(new Edges(12, 0, 6, 0)).Gap(6).AlignItems(Align.Center)
            .Radius(8).Fill(t.Background).Border(1, t.Accent.WithAlpha(0.6f)).Scale(1.03f).Morph(EdTabMorph + d.Id)
            .Shadow(0, 8, 22, new ColorF(0, 0, 0, t.IsDark ? 0.6f : 0.18f)).Begin())
            EdTabFace(ui, t, d, i, i == _edAt);
    }

    private void EdToolbar(Ui<Msg> ui, Theme t)
    {
        RichTextState s = EdState;
        _edStyle.Selected = EdStyleOf(s);
        using (ui.Row().Key(4).FillWidth().Padding(10, 6).Gap(10).AlignItems(Align.Center).Role(Role.ToolBar).Label("Formatting").Begin())
        {
            using (ui.Box().Key(1).Width(160).Begin())
                ui.Select(_edStyle, EdStyles, new Msg(Act.EdStyle, -1)).Key(1).FillWidth().Label("Paragraph style").Disabled(EdCurrent == null);
            using (ui.Row().Key(2).Grow().Begin())
                RichToolbar(ui);
            IconButton(ui, 3, Look.Search, "Find (Ctrl+F)", _edFindOpen ? t.Accent : t.Text, new Msg(Act.EdFind)).Disabled(EdCurrent == null);
        }
    }

    // Find: slides open under the toolbar. Typing finds as you go; Enter and Shift+Enter step, Escape closes.
    private void EdFindBar(Ui<Msg> ui, Theme t)
    {
        using (ui.Row().Key(9).FillWidth().Height(_edFindOpen ? 46 : 0).Clip().Padding(new Edges(12, 0, 12, 0)).Gap(8).AlignItems(Align.Center)
            .Fill(t.IsDark ? new ColorF(1, 1, 1, 0.03f) : new ColorF(0, 0, 0, 0.025f)).Role(Role.Group).Label("Find").Begin())
        {
            if (!_edFindOpen) return;
            RichTextState s = EdState;
            using (ui.Row().Key(1).Width(300).Height(32).Gap(8).AlignItems(Align.Center).Padding(10, 0).Radius(Look.ControlRadius)
                .Fill(t.Field).Border(1, _edFind.Text.Length > 0 && s.MatchCount == 0 ? t.Error : t.FieldBorder).RingsFocus().Begin())
            {
                ui.Icon(Look.Search).Key(1).Size(15, 15).TextColor(t.MutedText).Role(Role.Decoration);
                ui.TextField(_edFind, "Find in document").Key("ed-find").Grow().Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .Padding(0, 4).Label("Find in document").OnChange(new Msg(Act.EdFindText)).OnKey(_edFindKey, new Msg(Act.EdFindKey));
            }
            int k = s.CurrentMatch, n = s.MatchCount;
            if (_edFind.Text.Length == 0) ui.Text("").Key(2).Width(110);
            else if (n == 0) ui.Text("No matches").Key(3).Width(110).FontSize(Look.Small).TextColor(t.Error);
            else if (k >= 0) ui.Text($"{k + 1} of {n}").Key(4).Width(110).FontSize(Look.Small).TextColor(t.MutedText);
            else ui.Text($"{n} matches").Key(5).Width(110).FontSize(Look.Small).TextColor(t.MutedText);
            IconButton(ui, 6, Look.Up, "Previous match (Shift+Enter)", t.Text, new Msg(Act.EdFindPrev)).Disabled(n == 0);
            IconButton(ui, 7, Look.Up, "Next match (Enter)", t.Text, new Msg(Act.EdFindNext)).Disabled(n == 0).Rotate(180);
            using (ui.Box().Key(8).Height(30).Padding(10, 0).Center().Radius(8).Fill(_edFindCase ? t.Accent.WithAlpha(t.IsDark ? 0.24f : 0.14f) : ColorF.Transparent)
                .HoverFill(_edFindCase ? t.Accent.WithAlpha(0.2f) : t.Hover).PressedFill(t.Pressed).OnClick(new Msg(Act.EdFindCase))
                .Role(Role.Checkbox, _edFindCase).Label("Match case").Tooltip("Match case").KeepsFocus().Begin())
                ui.Text("Aa").Key(1).FontSize(Look.Small).Bold().TextColor(_edFindCase ? t.Accent : t.Text).Role(Role.Decoration);
            ui.Box().Key(9).Grow();
            IconButton(ui, 10, Look.Plus, "Close (Escape)", t.MutedText, new Msg(Act.EdFindClose)).Rotate(45);
        }
    }

    // The outline: each heading, indented by its level, the section the caret is in lit. A click jumps there.
    private void EdOutlinePane(Ui<Msg> ui, Theme t, EdDoc doc)
    {
        RichTextState s = doc.State;
        EdScanHeadings(doc);
        int caretBlock = s.BlockOf(s.Caret), current = -1;
        for (int i = 0; i < _edHeadCount && _edHeads[i] <= caretBlock; i++) current = i;
        using (ui.Column().Key(1).Fill(t.IsDark ? new ColorF(1, 1, 1, 0.02f) : new ColorF(0, 0, 0, 0.015f)).Begin())
        {
            ui.Text("OUTLINE").Key(1).FontSize(Look.Caption - 1).Bold().TextColor(t.MutedText).Padding(new Edges(16, 14, 12, 8)).Role(Role.Decoration);
            using (ui.Column().Key(2).Grow().FillWidth().Scroll().Padding(new Edges(8, 0, 8, 12)).Gap(1).Role(Role.Tree).Label("Outline").Begin())
            {
                for (int i = 0; i < _edHeadCount; i++)
                {
                    int b = _edHeads[i];
                    int level = s.Block(b).HeadingLevel;
                    bool on = i == current;
                    ReadOnlySpan<char> text = s.BlockText(b);
                    using (ui.Row().Key(s.BlockId(b) + 1).FillWidth().Padding(new Edges(8 + (level - 1) * 14, 6, 8, 6)).Gap(8).AlignItems(Align.Center)
                        .Radius(7).Fill(on ? t.Accent.WithAlpha(t.IsDark ? 0.20f : 0.11f) : ColorF.Transparent).HoverFill(on ? t.Accent.WithAlpha(0.16f) : t.Hover)
                        .PressedFill(t.Pressed).OnClick(new Msg(Act.EdOutlineGo, s.BlockId(b))).Role(Role.TreeItem, on).Begin())
                    {
                        ui.Box().Key(1).Size(3, level == 1 ? 14 : 10).Radius(2).Fill(on ? t.Accent : level == 1 ? t.MutedText.WithAlpha(0.5f) : ColorF.Transparent).Role(Role.Decoration);
                        ui.Text(text.IsEmpty ? "Untitled section" : text).Key(2).Grow().Ellipsis()
                            .FontSize(level == 1 ? Look.Small + 0.5f : Look.Small).Bold(level == 1 || on)
                            .TextColor(on ? t.Text : level == 1 ? t.Text : t.MutedText);
                    }
                }
                if (_edHeadCount == 0)
                    ui.Text("Headings show here. Start a line with # and a space to add one.").Key(-1).Padding(8, 6).Wrap()
                        .FontSize(Look.Small).TextColor(t.MutedText).LineHeight(1.4f);
            }
        }
    }

    // The document: a page that scrolls, its text at the zoom. Switching tabs fades one page into the next.
    private void EdPaper(Ui<Msg> ui, Theme t, EdDoc doc)
    {
        float size = MathF.Round(Look.Body * EdZooms[_edZoom] / 100f * 2) / 2;
        var style = new RichTextStyle { Code = GalleryFonts.Code, Size = size };
        using (ui.Column().Key(2).Grow().FillHeight().Clip().Fill(t.Background).Begin())
        using (ui.Column().Key(doc.Id).Morph("ed-page").Transition(Transition.Fade()).Grow().FillWidth().FillHeight().Begin())
            ui.RichTextEditor(doc.State, new Msg(Act.EdChanged), new Msg(Act.RichLinkKey), style, "Start writing…").Key(doc.Key)
                .FillWidth().Grow().Padding(new Edges(48, 28, 48, 64)).Fill(ColorF.Transparent).Border(0, ColorF.Transparent).Radius(0)
                .Spellcheck().OnContextMenu(new Msg(Act.EdContext)).Label(doc.Name);
    }

    private void EdEmpty(Ui<Msg> ui, Theme t)
    {
        using (ui.Column().Key(7).FillWidth().Grow().Center().Gap(14).Fill(t.Background).Begin())
        {
            ui.Icon(Look.Doc).Key(1).Size(40, 40).TextColor(t.MutedText.WithAlpha(0.6f)).Role(Role.Decoration);
            ui.Text("No document open").Key(2).FontSize(Look.Lead).Bold();
            ui.Text("Start a new one, open a file, or drop one here.").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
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
            RichTextState s = doc.State;
            if (doc.CountedAt != s.TextVersion) EdCount(doc);
            RichBlock block = s.BlockAt(s.Caret);
            if (block.IsList) ui.Text($"{BlockNames[(int)block.Kind]}, level {block.Level + 1}").Key(1).FontSize(Look.Caption).TextColor(t.MutedText);
            else ui.Text(BlockNames[(int)block.Kind]).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
            if (doc.Words == 1) ui.Text("1 word").Key(3).FontSize(Look.Caption).TextColor(t.MutedText);
            else ui.Text($"{doc.Words:N0} words").Key(4).FontSize(Look.Caption).TextColor(t.MutedText);
            ui.Text($"{doc.Chars:N0} characters").Key(5).FontSize(Look.Caption).TextColor(t.MutedText);
            ui.Box().Key(6).Grow();
            ui.Text($"{EdZooms[_edZoom]}%").Key(7).FontSize(Look.Caption).TextColor(t.MutedText).Padding(6, 2).Radius(5)
                .HoverFill(t.Hover).OnClick(new Msg(Act.EdZoom, 0)).Role(Role.Button).Label("Actual size").Tooltip("Actual size (Ctrl+0)");
            bool dirty = doc.Dirty;
            using (ui.Row().Key(8).Gap(6).AlignItems(Align.Center).MaxWidth(420).Begin())
            {
                ui.Box().Key(1).Size(7, 7).Radius(4).Fill(dirty ? t.Warning : doc.Path != null ? t.Success : t.MutedText.WithAlpha(0.5f)).Role(Role.Decoration);
                ui.Text(dirty ? "Edited" : doc.Path != null ? "Saved" : "Not saved yet").Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                if (doc.Path != null) ui.Text(doc.Shown!).Key(3).FontSize(Look.Caption).TextColor(t.MutedText.WithAlpha(0.75f)).Ellipsis();
            }
        }
    }

    // Right-click in the page: a misspelled word's suggestions first, then the clipboard and marks.
    private void EdContextMenu(Ui<Msg> ui)
    {
        RichTextState s = EdState;
        using (ui.ContextMenu().Key(906).OnDismiss(new Msg(Act.EdContextClose)).Label("Edit").Begin())
        {
            if (_edMisspelling is { } m)
            {
                for (int i = 0; i < m.Suggestions.Length && i < 6; i++)
                    ui.MenuItem(new Msg(Act.EdSuggest, i), m.Suggestions[i]).Key(20 + i).Bold();
                if (m.Suggestions.Length == 0) ui.MenuItem(new Msg(Act.EdContextClose), "No suggestions").Key(19).Disabled();
                ui.MenuItem(new Msg(Act.EdLearn), $"Add “{m.Word}” to the dictionary").Key(30);
                ui.MenuItem(new Msg(Act.EdIgnore), "Ignore").Key(31);
                ui.MenuSeparator().Key(32);
            }
            ui.MenuItem(new Msg(Act.EdCut), "Cut", new KeyChord(Keys.X, KeyModifiers.Ctrl)).Key(1).Disabled(!s.HasSelection);
            ui.MenuItem(new Msg(Act.EdCopy), "Copy", new KeyChord(Keys.C, KeyModifiers.Ctrl), Look.Copy).Key(2).Disabled(!s.HasSelection);
            ui.MenuItem(new Msg(Act.EdPaste), "Paste", new KeyChord(Keys.V, KeyModifiers.Ctrl)).Key(3);
            ui.MenuSeparator().Key(4);
            EdMarkCheck(ui, 5, RichMark.Bold, "Bold", new KeyChord(Keys.B, KeyModifiers.Ctrl));
            EdMarkCheck(ui, 6, RichMark.Italic, "Italic", new KeyChord(Keys.I, KeyModifiers.Ctrl));
            ui.MenuItem(new Msg(Act.RichLinkOpen), s.LinkAt(s.Caret) != null ? "Edit link…" : "Link…", new KeyChord(Keys.K, KeyModifiers.Ctrl), Look.Link).Key(7);
            ui.MenuItem(new Msg(Act.RichClear), "Clear formatting", default, Look.Eraser).Key(8);
        }
    }

    private void EdCloseDialog(Ui<Msg> ui, Theme t)
    {
        EdDoc d = _edDocs[_edClosing];
        using (ui.Dialog().Key(903).OnDismiss(new Msg(Act.EdCloseCancel)).LabelledBy("gpu-cs.dialog.title").Begin())
        {
            ui.DialogTitle($"Save changes to {d.Name}?");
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
        using (ui.Dialog().Key(904).OnDismiss(new Msg(Act.EdDialogClose)).LabelledBy("gpu-cs.dialog.title").MinWidth(560).Begin())
        {
            ui.DialogTitle("Keyboard shortcuts");
            using (ui.Grid().Key(2).Columns(2).Gap(10).Begin())
                for (int i = 0; i < EdKeys.Length; i++)
                    using (ui.Row().Key(i + 1).Gap(10).AlignItems(Align.Center).Begin())
                    {
                        ui.Text(EdKeys[i].Keys).Key(1).FontSize(Look.Caption).Bold().Padding(6, 2).Radius(6).Fill(t.Hover).Border(1, t.Border);
                        ui.Text(EdKeys[i].Does).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                    }
            using (ui.Row().Key(3).Begin())
            {
                ui.Box().Key(1).Grow();
                ui.Button(new Msg(Act.EdDialogClose), "Done", ButtonKind.Primary).Key(2).Default().MinWidth(80);
            }
        }
    }

    // The style list's entry for the caret's block.
    private static int EdStyleOf(RichTextState s)
    {
        RichBlockKind kind = s.BlockAt(s.Caret).Kind;
        return Math.Max(0, Array.IndexOf(EdStyleKinds, kind));
    }

    private void EdScanHeadings(EdDoc doc)
    {
        RichTextState s = doc.State;
        if (_edHeadsDoc == doc && _edHeadsOf == s.TextVersion) return;
        _edHeadsDoc = doc;
        _edHeadsOf = s.TextVersion;
        _edHeadCount = 0;
        for (int b = 0; b < s.BlockCount; b++)
        {
            if (!s.Block(b).IsHeading) continue;
            if (_edHeadCount == _edHeads.Length) Array.Resize(ref _edHeads, _edHeads.Length * 2);
            _edHeads[_edHeadCount++] = b;
        }
    }

    // Words and characters, counted once per change of the text.
    private static void EdCount(EdDoc doc)
    {
        ReadOnlySpan<char> text = doc.State.Text;
        int words = 0, chars = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            if (c == RichTextState.BlockSeparator) { inWord = false; continue; }
            chars++;
            bool w = char.IsLetterOrDigit(c) || ((c == '\'' || c == '’') && inWord);
            if (w && !inWord) words++;
            inWord = w;
        }
        doc.Words = words;
        doc.Chars = chars;
        doc.CountedAt = doc.State.TextVersion;
    }

    private void EdFocusPaper()
    {
        if (EdCurrent is { } d) Focus(d.Key);
    }

    private void EdSwitch(int at)
    {
        if ((uint)at >= (uint)_edDocs.Count || at == _edAt) return;
        EdState.ClearFind();
        _edAt = at;
        if (_edFindOpen) EdFindRun();
        EdFocusPaper();
    }

    // Moves a tab to index to among the others, and opens it there.
    private void EdMoveTab(EdDoc d, int to)
    {
        EdDoc? current = EdCurrent;
        _edDocs.Remove(d);
        _edDocs.Insert(Math.Clamp(to, 0, _edDocs.Count), d);
        _edAt = current == null ? -1 : _edDocs.IndexOf(current);
        EdSwitch(_edDocs.IndexOf(d));
    }

    // A new tab after the open one, opened.
    private void EdAdd(EdDoc doc)
    {
        if ((uint)_edAt < (uint)_edDocs.Count) _edDocs[_edAt].State.ClearFind();
        int at = Math.Clamp(_edAt + 1, 0, _edDocs.Count);
        _edDocs.Insert(at, doc);
        _edAt = at;
        if (_edFindOpen) EdFindRun();
        EdFocusPaper();
    }

    private void EdNew()
    {
        _edUntitled++;
        EdAdd(new EdDoc(_edUntitled == 1 ? "Untitled.md" : $"Untitled {_edUntitled}.md", null, new RichTextState()));
    }

    // Opens a file in a new tab, or shows its tab if it is open already. Markdown, HTML or plain text, by its name.
    private void EdOpenFile(string path)
    {
        for (int i = 0; i < _edDocs.Count; i++)
            if (_edDocs[i].Path == path) { EdSwitch(i); return; }
        string text;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 8 << 20) { _toasts.Show($"{info.Name} is too big to open here.", NoticeKind.Error); return; }
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _toasts.Show($"Couldn't open {System.IO.Path.GetFileName(path)}: {e.Message}", NoticeKind.Error);
            return;
        }
        if (text.AsSpan().Contains('\0')) { _toasts.Show($"{System.IO.Path.GetFileName(path)} isn't text.", NoticeKind.Error); return; }
        RichTextState state = EdFormatOf(path) switch
        {
            0 => RichTextState.FromMarkdown(text),
            1 => RichTextState.FromHtml(text),
            _ => new RichTextState(text),
        };
        // An untouched blank tab gives way to the file, as in most editors.
        if (EdCurrent is { Path: null, Dirty: false } blank && blank.State.IsEmpty) _edDocs.RemoveAt(_edAt--);
        var opened = new EdDoc("", null, state);
        EdSetPath(opened, path);
        EdAdd(opened);
    }

    // 0 Markdown, 1 HTML, 2 plain text: by the file's extension.
    private static int EdFormatOf(string path)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext is ".md" or ".markdown" ? 0 : ext is ".html" or ".htm" ? 1 : ext is ".txt" ? 2 : 0;
    }

    private static string EdWrite(RichTextState s, int format) => format switch
    {
        0 => s.ToMarkdown(),
        1 => "<!DOCTYPE html>\n<meta charset=\"utf-8\">\n" + s.ToHtml() + "\n",
        _ => s.ToPlainText(),
    };

    private static void EdSetPath(EdDoc d, string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        d.Path = path;
        d.Name = System.IO.Path.GetFileName(path);
        d.Shown = home.Length > 0 && path.StartsWith(home + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    private bool EdSaveTo(EdDoc d, string path, bool asDocument, int format)
    {
        try
        {
            File.WriteAllText(path, EdWrite(d.State, format));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _toasts.Show($"Couldn't save {System.IO.Path.GetFileName(path)}: {e.Message}", NoticeKind.Error);
            return false;
        }
        if (asDocument)
        {
            // Saving again to the same file only turns the status dot green, as in any editor.
            bool moved = d.Path != path;
            EdSetPath(d, path);
            d.Saved = d.State.TextVersion;
            if (moved) _toasts.Show($"Saved {d.Name}", NoticeKind.Success, timeout: 3);
        }
        else _toasts.Show($"Exported {System.IO.Path.GetFileName(path)}", NoticeKind.Success, timeout: 3);
        return true;
    }

    // A save dialog for a document (or an export of it), in its own format first.
    private void EdAskPath(UiContext ctx, int doc, int export)
    {
        EdDoc d = _edDocs[doc];
        _edSaving = doc;
        _edExport = export;
        int format = export >= 0 ? export : EdFormatOf(d.Name);
        string name = System.IO.Path.ChangeExtension(d.Name, EdExtensions[format]);
        string folder = d.Path != null ? System.IO.Path.GetDirectoryName(d.Path)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var filters = new FileFilter[export >= 0 ? 1 : 3];
        filters[0] = EdFilters[format];
        for (int f = 0, k = 1; export < 0 && f < 3; f++)
            if (f != format) filters[k++] = EdFilters[f];
        ShowFileDialog(ctx, new FileDialog
        {
            Kind = FileDialogKind.Save,
            Title = export >= 0 ? "Export " + d.Name : "Save " + d.Name,
            Location = System.IO.Path.Combine(folder, name),
            Filters = filters,
        }, new Msg(Act.EdSaved));
    }

    private void EdSave(UiContext ctx, int doc)
    {
        EdDoc d = _edDocs[doc];
        if (d.Path == null) { EdAskPath(ctx, doc, -1); return; }
        if (EdSaveTo(d, d.Path, true, EdFormatOf(d.Path)) && _edCloseAfterSave) EdCloseNow(doc);
    }

    private void EdCloseNow(int i)
    {
        _edCloseAfterSave = false;
        if ((uint)i >= (uint)_edDocs.Count) return;
        bool current = i == _edAt;
        if (current) EdState.ClearFind();
        _edDocs.RemoveAt(i);
        if (_edAt > i || _edAt >= _edDocs.Count) _edAt = Math.Max(0, _edAt - 1);
        if (current && _edFindOpen && _edDocs.Count > 0) EdState.Find(_edFind.Text, _edFindCase);
        if (_edDocs.Count == 0) _edFindOpen = false;
        EdFocusPaper();
    }

    private void EdFindRun() => EdState.Find(_edFind.Text, _edFindCase);

    private void UpdateEditor(UiContext ctx, Msg msg)
    {
        // Anything picked in a menu closes it.
        if (_edMenu >= 0 && msg.Action is not (Act.EdMenu or Act.EdSub or Act.EdSubClose or Act.RichChanged or Act.EdChanged))
        {
            _edMenu = -1;
            _edSub = -1;
        }
        switch (msg.Action)
        {
            case Act.EdMenu: _edMenu = msg.Id; _edSub = -1; break;
            case Act.EdMenuClose: break;
            case Act.EdSub: _edSub = msg.Id; break;
            case Act.EdSubClose: _edSub = -1; break;
            case Act.EdChanged or Act.EdSplit: break; // the toolbar, outline and status read the state as they render
            case Act.EdNew: EdNew(); break;
            case Act.EdOpen:
                ShowFileDialog(ctx, new FileDialog { Kind = FileDialogKind.Open, Title = "Open", AllowMany = true, Filters = EdFilters }, new Msg(Act.EdOpened));
                break;
            case Act.EdOpened:
                foreach (string path in FileDialogAnswer.Paths) EdOpenFile(path);
                if (FileDialogAnswer.Error is { } openError) _toasts.Show("The dialog couldn't open: " + openError, NoticeKind.Error);
                break;
            case Act.EdDrop:
            {
                DragState drag = Drag;
                for (int i = 0; i < drag.Files.Count; i++)
                    if (File.Exists(drag.Files[i])) EdOpenFile(drag.Files[i]);
                break;
            }
            case Act.EdSave when EdCurrent != null: EdSave(ctx, _edAt); break;
            case Act.EdSaveAs when EdCurrent != null: EdAskPath(ctx, _edAt, -1); break;
            case Act.EdExport when EdCurrent != null: EdAskPath(ctx, _edAt, msg.Id); break;
            case Act.EdSaved:
            {
                FileDialogResult answer = FileDialogAnswer;
                int doc = _edSaving;
                _edSaving = -1;
                if (answer.Error is { } saveError) _toasts.Show("The dialog couldn't open: " + saveError, NoticeKind.Error);
                if (answer.Path is not { } path || (uint)doc >= (uint)_edDocs.Count) { _edCloseAfterSave = false; break; }
                // No extension typed: the format the dialog had chosen, else the document's own.
                int format = _edExport >= 0 ? _edExport : EdFormatOf(_edDocs[doc].Name);
                if (!System.IO.Path.HasExtension(path)) path += EdExtensions[format];
                else format = EdFormatOf(path);
                if (EdSaveTo(_edDocs[doc], path, _edExport < 0, _edExport >= 0 ? _edExport : format) && _edCloseAfterSave) EdCloseNow(doc);
                break;
            }
            case Act.EdClose:
            {
                int i = msg.Id < 0 ? _edAt : msg.Id;
                if ((uint)i >= (uint)_edDocs.Count) break;
                if (_edDocs[i].Dirty) _edClosing = i;
                else EdCloseNow(i);
                break;
            }
            case Act.EdCloseSave:
            {
                int i = _edClosing;
                _edClosing = -1;
                _edCloseAfterSave = true;
                if ((uint)i < (uint)_edDocs.Count) EdSave(ctx, i);
                break;
            }
            case Act.EdCloseDiscard: EdCloseNow(_edClosing); _edClosing = -1; break;
            case Act.EdCloseCancel: _edClosing = -1; break;
            case Act.EdTab: EdSwitch(msg.Id); break;
            case Act.EdTabDrop when EdDraggedTab() is { } d && _edTabSlot >= 0:
                EdMoveTab(d, _edTabSlot);
                break;
            case Act.EdTabMove when EdCurrent is { } d:
                EdMoveTab(d, Math.Clamp(_edAt + msg.Id, 0, _edDocs.Count - 1));
                break;
            case Act.EdTabStep when _edDocs.Count > 1: EdSwitch((_edAt + msg.Id + _edDocs.Count) % _edDocs.Count); break;
            case Act.EdStyle when EdCurrent != null:
            {
                int i = msg.Id < 0 ? _edStyle.Selected : msg.Id;
                if ((uint)i < (uint)EdStyleKinds.Length) EdState.SetBlock(new RichBlock(EdStyleKinds[i], 0));
                if (msg.Id < 0) EdFocusPaper();
                break;
            }
            case Act.EdSelectAll when EdCurrent != null: EdState.SelectAll(); EdFocusPaper(); break;
            case Act.EdCut or Act.EdCopy when EdCurrent != null:
                _edContext = false;
                if (!EdState.HasSelection) break;
                ctx.TextInput?.SetClipboard(EdState.SelectedText(), EdState.SelectedHtml());
                if (msg.Action == Act.EdCut) EdState.DeleteBackward();
                EdFocusPaper();
                break;
            case Act.EdPaste when EdCurrent != null:
            {
                _edContext = false;
                if (ctx.TextInput is not { } input) break;
                int html = input.GetClipboardHtml(ref _edClip);
                if (html > 0) EdState.PasteHtml(new string(_edClip, 0, html));
                else EdState.Paste(_edClip.AsSpan(0, input.GetClipboardText(ref _edClip)));
                EdFocusPaper();
                break;
            }
            case Act.EdFind when EdCurrent != null:
            {
                // Opens with the selected word, if it is a short one on one line.
                RichTextState s = EdState;
                if (s.HasSelection && s.SelectionEnd - s.SelectionStart <= 60 && s.BlockOf(s.SelectionStart) == s.BlockOf(s.SelectionEnd))
                    _edFind.SetText(s.Text[s.SelectionStart..s.SelectionEnd]);
                _edFindOpen = true;
                EdFindRun();
                _edFind.SelectAll();
                Focus("ed-find");
                break;
            }
            case Act.EdFindText: EdFindRun(); break;
            case Act.EdFindCase: _edFindCase = !_edFindCase; EdFindRun(); break;
            case Act.EdFindNext: EdState.FindNext(); break;
            case Act.EdFindPrev: EdState.FindPrevious(); break;
            case Act.EdFindKey:
                if (_edFindKey.Is(Keys.Enter) || _edFindKey.Is(Keys.KeypadEnter)) EdState.FindNext();
                else if (_edFindKey.Is(Keys.Enter, KeyModifiers.Shift)) EdState.FindPrevious();
                else if (_edFindKey.Is(Keys.Escape)) goto case Act.EdFindClose;
                else _edFindKey.Handled = false;
                break;
            case Act.EdFindClose:
                // The selection stays on the match, as in a browser, and the page takes the focus to carry on there.
                _edFindOpen = false;
                EdState.ClearFind();
                EdFocusPaper();
                break;
            case Act.EdOutlineGo when EdCurrent is { } doc:
            {
                RichTextState s = doc.State;
                for (int b = 0; b < s.BlockCount; b++)
                    if (s.BlockId(b) == msg.Id)
                    {
                        s.MoveTo(s.BlockStart(b));
                        Tree.ScrollRichToBlock(doc.Key, b, ctx.Now);
                        Focus(doc.Key);
                        break;
                    }
                break;
            }
            case Act.EdOutlineToggle: _edOutline = !_edOutline; break;
            case Act.EdStatusToggle: _edStatus = !_edStatus; break;
            case Act.EdZoom:
                _edZoom = msg.Id == 0 ? EdZoomDefault : Math.Clamp(_edZoom + msg.Id, 0, EdZooms.Length - 1);
                break;
            case Act.EdZoomTo: _edZoom = Math.Clamp(msg.Id, 0, EdZooms.Length - 1); break;
            case Act.EdContext when EdCurrent != null:
                _edContext = true;
                _edMisspelling = EdState.SpellingAt(EdState.Caret);
                break;
            case Act.EdContextClose: _edContext = false; break;
            case Act.EdSuggest when _edMisspelling is { } m && msg.Id < m.Suggestions.Length:
                EdState.ReplaceSpelling(m, m.Suggestions[msg.Id]);
                _edContext = false;
                break;
            case Act.EdLearn when _edMisspelling is { } m: _edChecker?.Learn(m.Word); _edContext = false; break;
            case Act.EdIgnore when _edMisspelling is { } m: _edChecker?.Ignore(m.Word); _edContext = false; break;
            case Act.EdKeys: _edKeysOpen = true; break;
            case Act.EdAbout: _edAboutOpen = true; break;
            case Act.EdDialogClose: _edKeysOpen = _edAboutOpen = false; break;
            case Act.RichMark or Act.RichLinkOpen or Act.RichClear when _page == Page.Editor:
                _edContext = false; // UpdateRich does the rest, on RichTarget
                break;
        }
    }
}
