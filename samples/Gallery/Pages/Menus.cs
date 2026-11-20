// Menus and popups: a menu bar that formats a note, context menus on files, popups on each side of their button,
// and tooltips. Everything in them does what it says.

using GpuCs;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly string[] MenuNames = ["File", "Format", "View"];
    private static readonly string[] NoteSizes = ["Small", "Medium", "Large", "Huge"];
    private static readonly float[] NoteSizePx = [13, 15, 19, 24];
    private static readonly string[] NoteAligns = ["Left", "Centre", "Right"];
    private static readonly string[] Papers = ["Plain", "Sepia", "Night"];
    private const string NoteTitle = "Things to bring";
    private const string NoteText =
        "A torch, two spare batteries and the long rope. Water for a day, the map in its case, "
        + "and something warm for the evening, when the wind comes off the hill.";
    private static readonly KeyChord BoldChord = new(Keys.B, KeyModifiers.Ctrl);
    private static readonly KeyChord ItalicChord = new(Keys.I, KeyModifiers.Ctrl);
    private static readonly KeyChord NewChord = new(Keys.N, KeyModifiers.Ctrl | KeyModifiers.Alt);
    private static readonly KeyChord UndoChord = new(Keys.Z, KeyModifiers.Ctrl);
    private static readonly KeyChord CountChord = new(Keys.W, KeyModifiers.Ctrl | KeyModifiers.Shift);

    // The folders' shortcuts: in the menu while it is open, and on the selected folder while it is closed.
    private static readonly KeyChord OpenChord = new(Keys.O, KeyModifiers.Ctrl);
    private static readonly KeyChord StarChord = new(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift);
    private static readonly KeyChord DuplicateChord = new(Keys.D, KeyModifiers.Ctrl);
    private static readonly KeyChord DeleteChord = new(Keys.Delete);

    private static readonly string[] Sides = ["Above", "Below", "Left", "Right"];
    private static readonly PopupPlacement[] SidePlacements =
        [PopupPlacement.Above, PopupPlacement.Below, PopupPlacement.Left, PopupPlacement.Right];
    private static readonly string[] Reminders =
        ["In 20 minutes", "In an hour", "This evening", "Tomorrow morning", "Next week"];
    private static readonly string[] ColourNames = ["No colour", "Violet", "Blue", "Teal", "Green", "Amber", "Rose"];

    // The note's look: what the Format and View menus change, and Undo puts back.
    private record struct NoteLook(bool Bold, bool Italic, int Size, int Align, int Paper, bool Blank);

    private NoteLook _note = new(false, false, 1, 0, 0, false);
    private readonly NoteLook[] _noteHistory = new NoteLook[32];
    private int _noteUndo;
    private bool _wordCount = true;
    private int _menuOpen = -1;
    private int _subOpen = -1;
    private string _lastCommand = "";

    private readonly string[] _files = new string[24];
    private readonly int[] _fileColour = new int[24];
    private readonly bool[] _fileStar = new bool[24];
    private int _fileCount;
    private int _fileMenu = -1;
    private int _fileSub = -1;
    private int _fileSelected = -1;
    private string _fileStatus = "";

    private int _sidePopup = -1;
    private int _reminder = -1;
    private bool _reminderOpen;
    private int _likes;
    private int _boosts;
    private int _adds;
    private bool _watching;

    private void InitMenus() => ResetFiles();

    private void ResetFiles()
    {
        ReadOnlySpan<string> names =
            ["Holiday photos", "Taxes 2026", "Recipes", "Band practice", "Garden plans", "Old drafts"];
        _fileCount = names.Length;
        for (int i = 0; i < names.Length; i++)
        {
            _files[i] = names[i];
            // An index into ColourNames: the taxes amber, band practice blue, the rest no colour.
            _fileColour[i] = i switch
            {
                1 => 5,
                3 => 2,
                _ => 0,
            };
            _fileStar[i] = i == 0;
        }
        _fileSelected = -1;
        _fileStatus = "";
    }

    private void MenusPage(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Menus and popups",
            "A menu bar with submenus and shortcuts, context menus, popups that open beside what opened them, and "
            + "tooltips. Open them with the mouse or the keyboard: Down opens a menu, the arrows move, Escape closes.");
        ui.Shortcut(BoldChord.Key, BoldChord.Modifiers, new Msg(Act.NoteBold));
        ui.Shortcut(ItalicChord.Key, ItalicChord.Modifiers, new Msg(Act.NoteItalic));
        ui.Shortcut(NewChord.Key, NewChord.Modifiers, new Msg(Act.NoteBlank));
        ui.Shortcut(UndoChord.Key, UndoChord.Modifiers, new Msg(Act.NoteUndo));
        ui.Shortcut(CountChord.Key, CountChord.Modifiers, new Msg(Act.NoteCount));
        if (_fileSelected >= 0 && _fileMenu < 0)
        {
            ui.Shortcut(OpenChord.Key, OpenChord.Modifiers, new Msg(Act.FileOpen, _fileSelected));
            ui.Shortcut(StarChord.Key, StarChord.Modifiers, new Msg(Act.FileStar, _fileSelected));
            if (_fileCount < _files.Length)
                ui.Shortcut(DuplicateChord.Key, DuplicateChord.Modifiers, new Msg(Act.FileDuplicate, _fileSelected));
            ui.Shortcut(DeleteChord.Key, DeleteChord.Modifiers, new Msg(Act.FileDelete, _fileSelected));
        }
        MenuBarCard(ui, 2);
        ContextCard(ui, 3);
        using (ui.Grid(key: 4, gap: 16, columns: 2))
        {
            PopupCard(ui, 1);
            TooltipCard(ui, 2);
        }
    }

    // A note in a small window with its own menu bar. The menus change how the note looks.
    private void MenuBarCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Menu bar",
            "Titles that open menus of items with icons, check marks, submenus and shortcuts. "
            + "The shortcuts work with the menus shut, too."))
        {
            using (ui.Column(
                key: 1,
                fillWidth: true,
                radius: Look.ControlRadius,
                border: (1, theme.Border),
                clip: true))
            {
                using (ui.Row(
                    key: 1,
                    fillWidth: true,
                    padding: (6, 4),
                    fill: StageFill(theme),
                    border: (new Edges(0, 0, 0, 1), theme.Border)))
                using (ui.MenuBar(key: 1, label: "Note", padding: 0, fill: ColorF.Transparent))
                {
                    for (int menu = 0; menu < MenuNames.Length; menu++)
                    {
                        bool open = _menuOpen == menu;
                        var toggle = new Msg(open ? Act.MenuClose : Act.MenuOpen, menu);
                        using (ui.MenuTitle(open, toggle, MenuNames[menu], key: menu + 1))
                        {
                            if (open)
                                NoteMenu(ui, menu);
                        }
                    }
                }
                Note(ui, 2);
            }
            using (ui.Row(key: 2, gap: 8, alignItems: Align.Center, wrapItems: true))
            {
                bool picked = _lastCommand.Length > 0;
                ui.Box(key: 1, role: Role.Decoration, size: 8, radius: 4, fill: picked ? theme.Success : theme.Track);
                ui.Text(
                    picked ? _lastCommand : "Nothing picked yet.",
                    key: 2,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    private void NoteMenu(Ui<Command> ui, int menu)
    {
        using (ui.Menu(onDismiss: new Msg(Act.MenuClose)))
        {
            switch (menu)
            {
                case 0:
                    FileMenuItems(ui);
                    break;
                case 1:
                    FormatMenuItems(ui);
                    break;
                case 2:
                    ViewMenuItems(ui);
                    break;
            }
        }
    }

    private void FileMenuItems(Ui<Command> ui)
    {
        ui.MenuItem(new Msg(Act.NoteBlank), "New note", NewChord, Look.Plus, key: 1);
        ui.MenuItem(new Msg(Act.NoteRevert), "Revert to the sample", icon: Look.Revert, key: 2, disabled: !_note.Blank);
        ui.MenuSeparator(key: 3);
        ui.MenuItem(
            new Msg(Act.NoteUndo),
            "Undo the last change",
            UndoChord,
            Look.Undo,
            key: 4,
            disabled: _noteUndo == 0);
    }

    private void FormatMenuItems(Ui<Command> ui)
    {
        ui.MenuCheck(_note.Bold, new Msg(Act.NoteBold), "Bold", BoldChord, Look.Bold, key: 1);
        ui.MenuCheck(_note.Italic, new Msg(Act.NoteItalic), "Italic", ItalicChord, Look.Italic, key: 2);
        ui.MenuSeparator(key: 3);
        using (NoteSubMenu(ui, 0, "Size", Look.TextSize).Key(4))
        {
            if (_subOpen == 0)
            {
                using (ui.Menu(PopupPlacement.Right, onDismiss: new Msg(Act.SubClose)))
                {
                    for (int i = 0; i < NoteSizes.Length; i++)
                        ui.MenuCheck(_note.Size == i, new Msg(Act.NoteSize, i), NoteSizes[i], key: i + 1);
                }
            }
        }
        using (NoteSubMenu(ui, 1, "Align", Look.Align).Key(5))
        {
            if (_subOpen == 1)
            {
                using (ui.Menu(PopupPlacement.Right, onDismiss: new Msg(Act.SubClose)))
                {
                    for (int i = 0; i < NoteAligns.Length; i++)
                        ui.MenuCheck(_note.Align == i, new Msg(Act.NoteAlign, i), NoteAligns[i], key: i + 1);
                }
            }
        }
    }

    private void ViewMenuItems(Ui<Command> ui)
    {
        using (NoteSubMenu(ui, 2, "Paper", Look.Doc).Key(1))
        {
            if (_subOpen == 2)
            {
                using (ui.Menu(PopupPlacement.Right, onDismiss: new Msg(Act.SubClose)))
                {
                    for (int i = 0; i < Papers.Length; i++)
                        ui.MenuCheck(_note.Paper == i, new Msg(Act.NotePaper, i), Papers[i], key: i + 1);
                }
            }
        }
        ui.MenuCheck(_wordCount, new Msg(Act.NoteCount), "Word count", CountChord, Look.Hash, key: 2);
    }

    // A submenu's item in the note's menus, opening or closing submenu number `sub`.
    private Element<Command> NoteSubMenu(Ui<Command> ui, int sub, string text, GpuCs.Imaging.VectorPath icon)
    {
        bool open = _subOpen == sub;
        return ui.SubMenu(open, new Msg(open ? Act.SubClose : Act.SubOpen, sub), text, icon);
    }

    private void Note(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        // Sepia and Night are papers of their own, in fixed colours whatever the theme.
        (ColorF paper, ColorF ink, ColorF muted) = _note.Paper switch
        {
            1 => (ColorF.FromRgb(0xF4ECD8), ColorF.FromRgb(0x4A3B28), ColorF.FromRgb(0x8C7656)),
            2 => (ColorF.FromRgb(0x10131A), ColorF.FromRgb(0xD8DCE6), ColorF.FromRgb(0x7C8396)),
            _ => (theme.Surface, theme.Text, theme.MutedText),
        };
        TextAlign align = (TextAlign)_note.Align;
        float size = NoteSizePx[_note.Size];
        using (ui.Column(
            key: key,
            fillWidth: true,
            minHeight: 190,
            padding: new Edges(28, 22, 28, 16),
            gap: 10,
            fill: paper))
        {
            if (_note.Blank)
            {
                ui.Text(
                    "An empty note. Revert brings the sample back.",
                    key: 1,
                    fillWidth: true,
                    textAlign: align,
                    textColor: muted,
                    fontSize: size).Italic();
            }
            else
            {
                ui.Text(
                    NoteTitle,
                    key: 2,
                    fillWidth: true,
                    textAlign: align,
                    textColor: ink,
                    fontSize: size + 6,
                    bold: true);
                Element<Command> body = ui.Text(
                    NoteText,
                    key: 3,
                    fillWidth: true,
                    textAlign: align,
                    textColor: ink,
                    fontSize: size,
                    wrap: true,
                    lineHeight: 1.5f);
                if (_note.Bold)
                    body.Bold();
                if (_note.Italic)
                    body.Italic();
            }
            ui.Spacer(key: 4);
            if (_wordCount)
            {
                ui.Text(
                    _note.Blank ? "0 words" : NoteWords,
                    key: 5,
                    fillWidth: true,
                    textAlign: TextAlign.End,
                    fontSize: Look.Caption,
                    textColor: muted);
            }
        }
    }

    private static readonly string NoteWords = $"{CountWords(NoteTitle) + CountWords(NoteText)} words";

    private static int CountWords(string text)
    {
        int count = 0;
        bool inWord = false;
        foreach (char character in text)
        {
            bool isWordChar = !char.IsWhiteSpace(character);
            if (isWordChar && !inWord)
                count++;
            inWord = isWordChar;
        }
        return count;
    }

    // Files as tiles: right-click one (or focus it and press the Menu key or Shift+F10) for its menu.
    private void ContextCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Context menus",
            "Right-click a folder, or focus one and press Shift+F10 or the Menu key. Star it, colour it, duplicate "
            + "it or delete it, from the menu or with its shortcut on the selected folder."))
        {
            using (ui.Row(
                key: 1,
                role: Role.Group,
                label: "Folders",
                gap: 12,
                animate: theme.Spring).WrapItems(balance: true))
            {
                for (int i = 0; i < _fileCount; i++)
                    FileTile(ui, i);
            }
            using (ui.Row(key: 2, gap: 12, alignItems: Align.Center))
            {
                ui.Button(new Msg(Act.FilesReset), "Put them back", key: 1);
                ui.Text(
                    _fileStatus.Length == 0 ? "Right-click a folder." : _fileStatus,
                    key: 2,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    private void FileTile(Ui<Command> ui, int file)
    {
        Theme theme = ui.Theme;
        bool selected = _fileSelected == file;
        ColorF tint = _fileColour[file] == 0 ? theme.MutedText : Look.Accents[_fileColour[file] - 1];
        ColorF fill = selected ? theme.Accent.WithAlpha(theme.IsDark ? 0.18f : 0.10f) : StageFill(theme);
        ColorF border = selected ? theme.Accent.WithAlpha(0.6f) : theme.Border;
        ColorF hoverFill = selected ? theme.Accent.WithAlpha(theme.IsDark ? 0.22f : 0.14f) : theme.Hover;
        // Keyed by name, so a duplicate or a delete moves the others rather than renaming them.
        using (ui.Column(
            key: _files[file],
            role: Role.Button,
            label: _files[file],
            width: 150,
            padding: 14,
            gap: 10,
            radius: 12,
            fill: fill,
            border: (1, border),
            hoverFill: hoverFill,
            onClick: new Msg(Act.FileSelect, file)).OnContextMenu(new Msg(Act.FileMenu, file)))
        {
            using (ui.Row(key: 1, fillWidth: true, alignItems: Align.Center))
            {
                ui.Icon(Look.Folder, key: 1, role: Role.Decoration, size: 28, textColor: tint);
                ui.Spacer(key: 2);
                if (_fileStar[file])
                    ui.Icon(Look.Star, key: 3, role: Role.Decoration, size: 16, textColor: theme.AccentText);
            }
            ui.Text(
                _files[file],
                key: 2,
                role: Role.Decoration,
                fillWidth: true,
                fontSize: Look.Small,
                bold: true,
                ellipsis: true);
            if (_fileMenu == file)
                FileMenu(ui, file);
        }
    }

    // A menu at the point the context menu was asked for, so the arrows, letters and the submenu work as in any
    // menu.
    private void FileMenu(Ui<Command> ui, int file)
    {
        using (ui.Menu(
            key: 3,
            label: _files[file],
            onDismiss: new Msg(Act.FileMenuClose)).At(ui.ContextPoint.X, ui.ContextPoint.Y))
        {
            ui.MenuItem(new Msg(Act.FileOpen, file), "Open", OpenChord, Look.Open, key: 1);
            ui.MenuCheck(_fileStar[file], new Msg(Act.FileStar, file), "Starred", StarChord, Look.Star, key: 2);
            bool colourOpen = _fileSub == 0;
            var colourToggle = new Msg(colourOpen ? Act.FileSubClose : Act.FileSubOpen, 0);
            using (ui.SubMenu(colourOpen, colourToggle, "Colour", Look.Palette, key: 3))
            {
                if (colourOpen)
                {
                    using (ui.Menu(PopupPlacement.Right, onDismiss: new Msg(Act.FileSubClose)))
                    {
                        for (int colour = 0; colour < ColourNames.Length; colour++)
                        {
                            bool isColour = _fileColour[file] == colour;
                            ui.MenuCheck(
                                isColour,
                                new Msg(Act.FileColour, colour),
                                ColourNames[colour],
                                key: colour + 1);
                        }
                    }
                }
            }
            ui.MenuItem(
                new Msg(Act.FileDuplicate, file),
                "Duplicate",
                DuplicateChord,
                Look.Copy,
                key: 4,
                disabled: _fileCount == _files.Length);
            ui.MenuSeparator(key: 5);
            ui.MenuItem(new Msg(Act.FileDelete, file), "Delete", DeleteChord, Look.Trash, key: 6);
        }
    }

    // Popups: one per side of its button, and a reminder picker whose choice shows on the button.
    private void PopupCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Popups",
            "A popup opens beside what opened it, over everything, and flips or shifts to stay in the window. "
            + "A press outside it or Escape closes it."))
        {
            using (ui.Grid(key: 1, gap: 8, columns: 3).Rows(Track.Px(40), Track.Px(40), Track.Px(40)))
            {
                for (int i = 0; i < Sides.Length; i++)
                {
                    // Each button on the side of the 3 by 3 grid it opens to: top, bottom, left and right middle.
                    (int column, int row) = i switch
                    {
                        0 => (1, 0),
                        1 => (1, 2),
                        2 => (0, 1),
                        _ => (2, 1),
                    };
                    bool open = _sidePopup == i;
                    var toggle = new Msg(open ? Act.SideClose : Act.SideOpen, i);
                    using (ui.Button(toggle, Sides[i], key: i + 1).Cell(column, row).Begin())
                    {
                        if (open)
                        {
                            using (ui.Popup(
                                SidePlacements[i],
                                key: 10,
                                padding: 14,
                                gap: 6,
                                minWidth: 200,
                                onDismiss: new Msg(Act.SideClose)))
                            {
                                ui.Text(Sides[i], key: 1, bold: true);
                                ui.Text(
                                    "Opened on this side of its button.",
                                    key: 2,
                                    wrap: true,
                                    maxWidth: 200,
                                    fontSize: Look.Small,
                                    textColor: theme.MutedText);
                            }
                        }
                    }
                }
            }
            using (ui.Row(key: 2, gap: 12, alignItems: Align.Center))
            {
                string reminder = _reminder < 0 ? "Remind me" : Reminders[_reminder];
                using (ui.Row(
                    key: 1,
                    role: Role.Button,
                    label: reminder,
                    gap: 8,
                    padding: (12, 8),
                    alignItems: Align.Center,
                    radius: Look.ControlRadius,
                    border: (1, theme.FieldBorder),
                    hoverFill: theme.Hover,
                    pressedFill: theme.Pressed,
                    onClick: new Msg(_reminderOpen ? Act.ReminderClose : Act.ReminderOpen)).Expanded(_reminderOpen))
                {
                    ui.Icon(Look.Bolt, key: 1, role: Role.Decoration, size: 16, textColor: theme.AccentText);
                    ui.Text(reminder, key: 2, role: Role.Decoration);
                    if (_reminderOpen)
                    {
                        using (ui.Menu(
                            key: 3,
                            label: "Remind me",
                            minWidth: 220,
                            onDismiss: new Msg(Act.ReminderClose)))
                        {
                            for (int i = 0; i < Reminders.Length; i++)
                                ui.MenuCheck(_reminder == i, new Msg(Act.ReminderPick, i), Reminders[i], key: i + 1);
                        }
                    }
                }
                if (_reminder >= 0)
                    ui.Button(new Msg(Act.ReminderPick, -1), "Clear", key: 2);
            }
        }
    }

    // Tooltips on a row of icon buttons, one of them disabled: its tooltip still shows.
    private void TooltipCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Tooltips",
            "Rest the pointer on a button to see what it does. "
            + "A disabled button still shows its tooltip, to say why."))
        {
            using (ui.Row(
                key: 1,
                role: Role.ToolBar,
                label: "Actions",
                gap: 6,
                padding: 6,
                alignSelf: Align.Start,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Border)))
            {
                ColorF likeColor = _likes > 0 ? theme.Error : theme.MutedText;
                ColorF boostColor = _boosts > 0 ? theme.Warning : theme.MutedText;
                ColorF watchColor = _watching ? theme.Accent : theme.MutedText;
                string watch = _watching ? "Stop watching" : "Watch";
                IconButton(ui, 1, Look.Heart, "Like", likeColor, new Msg(Act.ToolLike));
                IconButton(ui, 2, Look.Bolt, "Boost", boostColor, new Msg(Act.ToolBoost));
                IconButton(ui, 3, Look.Eye, watch, watchColor, new Msg(Act.ToolWatch));
                IconButton(ui, 4, Look.Plus, "Add to a list", theme.MutedText, new Msg(Act.ToolAdd));
                IconButton(ui, 5, Look.Mail, "Share by mail: sign in first", theme.MutedText, new Msg(Act.None))
                    .Disabled();
            }
            Span<char> buffer = stackalloc char[96];
            string watching = _watching ? "Watching." : "Not watching.";
            ReadOnlySpan<char> counts = Format(buffer,
                $"{_likes} likes, {_boosts} boosts, {_adds} added to lists. {watching}");
            ui.Text(counts, key: 2, fontSize: Look.Small, textColor: theme.MutedText);
        }
    }

    private static Element<Command> IconButton(
        Ui<Command> ui, int key, GpuCs.Imaging.VectorPath icon, string tip, ColorF colour, Msg click)
    {
        Theme theme = ui.Theme;
        using (Element<Command> button = ui.Column(
            key: key,
            role: Role.Button,
            label: tip,
            tooltip: tip,
            size: 36,
            center: true,
            radius: 8,
            hoverFill: theme.Hover,
            pressedFill: theme.Pressed,
            onClick: click))
        {
            ui.Icon(icon, key: 1, role: Role.Decoration, size: 18, textColor: colour);
            return button;
        }
    }

    private void ChangeNote(NoteLook next)
    {
        if (next == _note)
            return;
        if (_noteUndo == _noteHistory.Length)
        {
            Array.Copy(_noteHistory, 1, _noteHistory, 0, _noteHistory.Length - 1);
            _noteUndo--;
        }
        _noteHistory[_noteUndo++] = _note;
        _note = next;
    }

    private void UpdateMenus(Msg msg)
    {
        // Picking anything from the note's menus closes them; opening and closing them doesn't.
        if (msg.Action is >= Act.NoteBold and <= Act.NoteCount)
        {
            _menuOpen = -1;
            _subOpen = -1;
        }
        if (msg.Action is >= Act.FileOpen and <= Act.FileDelete)
        {
            _fileMenu = -1;
            _fileSub = -1;
        }
        switch (msg.Action)
        {
            case Act.MenuOpen:
                _menuOpen = msg.Id;
                _subOpen = -1;
                break;
            case Act.MenuClose:
                _menuOpen = -1;
                _subOpen = -1;
                break;
            case Act.SubOpen:
                _subOpen = msg.Id;
                break;
            case Act.SubClose:
                _subOpen = -1;
                break;
            case Act.NoteBold:
                ChangeNote(_note with { Bold = !_note.Bold });
                _lastCommand = _note.Bold ? "Bold on." : "Bold off.";
                break;
            case Act.NoteItalic:
                ChangeNote(_note with { Italic = !_note.Italic });
                _lastCommand = _note.Italic ? "Italic on." : "Italic off.";
                break;
            case Act.NoteSize:
                ChangeNote(_note with { Size = msg.Id });
                _lastCommand = $"Size: {NoteSizes[msg.Id]}.";
                break;
            case Act.NoteAlign:
                ChangeNote(_note with { Align = msg.Id });
                _lastCommand = $"Aligned {NoteAligns[msg.Id].ToLowerInvariant()}.";
                break;
            case Act.NotePaper:
                ChangeNote(_note with { Paper = msg.Id });
                _lastCommand = $"Paper: {Papers[msg.Id]}.";
                break;
            case Act.NoteBlank:
                ChangeNote(_note with { Blank = true });
                _lastCommand = "New note.";
                break;
            case Act.NoteRevert:
                ChangeNote(_note with { Blank = false });
                _lastCommand = "Reverted to the sample.";
                break;
            case Act.NoteUndo:
                if (_noteUndo > 0)
                {
                    _note = _noteHistory[--_noteUndo];
                    _lastCommand = "Undone.";
                }
                break;
            case Act.NoteCount:
                _wordCount = !_wordCount;
                _lastCommand = _wordCount ? "Word count shown." : "Word count hidden.";
                break;

            case Act.FileSelect:
                _fileSelected = msg.Id;
                _fileMenu = -1;
                break;
            case Act.FileMenu:
                _fileMenu = msg.Id;
                _fileSub = -1;
                _fileSelected = msg.Id;
                break;
            case Act.FileMenuClose:
                _fileMenu = -1;
                _fileSub = -1;
                break;
            case Act.FileSubOpen:
                _fileSub = msg.Id;
                break;
            case Act.FileSubClose:
                _fileSub = -1;
                break;
            case Act.FileOpen:
                _fileStatus = $"Opened {_files[msg.Id]}.";
                break;
            case Act.FileStar:
                _fileStar[msg.Id] = !_fileStar[msg.Id];
                _fileStatus = _fileStar[msg.Id] ? $"Starred {_files[msg.Id]}." : $"Unstarred {_files[msg.Id]}.";
                break;
            case Act.FileColour:
                if (_fileSelected >= 0)
                    _fileColour[_fileSelected] = msg.Id;
                _fileMenu = -1;
                _fileSub = -1;
                break;
            case Act.FileDuplicate:
                DuplicateFile(msg.Id);
                break;
            case Act.FileDelete:
                DeleteFile(msg.Id);
                break;
            case Act.FilesReset:
                ResetFiles();
                break;

            case Act.SideOpen:
                _sidePopup = msg.Id;
                break;
            case Act.SideClose:
                _sidePopup = -1;
                break;
            case Act.ReminderOpen:
                _reminderOpen = true;
                break;
            case Act.ReminderClose:
                _reminderOpen = false;
                break;
            case Act.ReminderPick:
                _reminder = msg.Id;
                _reminderOpen = false;
                break;

            case Act.ToolLike:
                _likes++;
                break;
            case Act.ToolBoost:
                _boosts++;
                break;
            case Act.ToolWatch:
                _watching = !_watching;
                break;
            case Act.ToolAdd:
                _adds++;
                break;
        }
    }

    private void DuplicateFile(int file)
    {
        if (_fileCount == _files.Length)
            return;
        string name = _files[file] + " copy";
        for (int number = 2; Array.IndexOf(_files, name, 0, _fileCount) >= 0; number++)
            name = $"{_files[file]} copy {number}";
        for (int j = _fileCount; j > file + 1; j--)
        {
            _files[j] = _files[j - 1];
            _fileColour[j] = _fileColour[j - 1];
            _fileStar[j] = _fileStar[j - 1];
        }
        _files[file + 1] = name;
        _fileColour[file + 1] = _fileColour[file];
        _fileStar[file + 1] = false;
        _fileCount++;
        _fileSelected = file + 1;
        _fileStatus = $"Made {name}.";
    }

    private void DeleteFile(int file)
    {
        _fileStatus = $"Deleted {_files[file]}.";
        for (int j = file; j < _fileCount - 1; j++)
        {
            _files[j] = _files[j + 1];
            _fileColour[j] = _fileColour[j + 1];
            _fileStar[j] = _fileStar[j + 1];
        }
        _fileCount--;
        _files[_fileCount] = null!;
        _fileSelected = -1;
    }
}
