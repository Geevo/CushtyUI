// Menus and popups: a menu bar that formats a note, a command palette that runs the same commands, context menus on
// files, popups on each side of their button, and tooltips. Everything in them does what it says.

using GpuCs;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class MenusPage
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
    private static readonly KeyChord PaletteChord = new(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift);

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

    // The note's commands, made once: the palette keeps the list and finds in it as you type.
    private readonly PaletteState _palette = new();
    private readonly PaletteCommand<Command>[] _paletteCommands;

    public MenusPage()
    {
        ResetFiles();
        var commands = new List<PaletteCommand<Command>>
        {
            new("Bold", ToggleBoldCommand, "Format", BoldChord, Look.Bold),
            new("Italic", ToggleItalicCommand, "Format", ItalicChord, Look.Italic),
            new("New note", NewNoteCommand, "File", NewChord, Look.Plus, "blank empty"),
            new("Revert to the sample", RevertCommand, "File", Keywords: "reset original"),
            new("Undo", UndoCommand, "Edit", UndoChord, Keywords: "back"),
            new("Show or hide the word count", ToggleWordCountCommand, "View", CountChord, Keywords: "words"),
        };
        for (int size = 0; size < NoteSizes.Length; size++)
        {
            commands.Add(new($"Text size: {NoteSizes[size]}", PickSizeCommand(size), "Format", Keywords: "font"));
        }

        for (int align = 0; align < NoteAligns.Length; align++)
        {
            commands.Add(new($"Align {NoteAligns[align].ToLowerInvariant()}", PickAlignCommand(align), "Format"));
        }

        for (int paper = 0; paper < Papers.Length; paper++)
        {
            commands.Add(new($"Paper: {Papers[paper]}", PickPaperCommand(paper), "View", Keywords: "background"));
        }

        _paletteCommands = [.. commands];
    }

    [Command]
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

    public void Render(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Menus and popups",
            "A menu bar with submenus and shortcuts, a command palette, context menus, popups that open beside what "
            + "opened them, and tooltips. Open them with the mouse or the keyboard: Down opens a menu, the arrows "
            + "move, Escape closes.");
        ui.Shortcut(BoldChord.Key, BoldChord.Modifiers, ToggleBoldCommand);
        ui.Shortcut(ItalicChord.Key, ItalicChord.Modifiers, ToggleItalicCommand);
        ui.Shortcut(NewChord.Key, NewChord.Modifiers, NewNoteCommand);
        ui.Shortcut(UndoChord.Key, UndoChord.Modifiers, UndoCommand);
        ui.Shortcut(CountChord.Key, CountChord.Modifiers, ToggleWordCountCommand);
        ui.Shortcut(PaletteChord.Key, PaletteChord.Modifiers, OpenPaletteCommand);
        if (_fileSelected >= 0 && _fileMenu < 0)
        {
            ui.Shortcut(OpenChord.Key, OpenChord.Modifiers, OpenFileCommand(_fileSelected));
            ui.Shortcut(StarChord.Key, StarChord.Modifiers, ToggleStarCommand(_fileSelected));
            if (_fileCount < _files.Length)
            {
                ui.Shortcut(DuplicateChord.Key, DuplicateChord.Modifiers, DuplicateFileCommand(_fileSelected));
            }

            ui.Shortcut(DeleteChord.Key, DeleteChord.Modifiers, DeleteFileCommand(_fileSelected));
        }

        MenuBarCard(ui, 2);
        PaletteCard(ui, 5);
        ContextCard(ui, 3);
        using (ui.Grid(key: 4).Gap(16).Columns(2))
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
            using (ui.Column(key: 1).FillWidth().Radius(Look.ControlRadius).Border(1, theme.Border).Clip())
            {
                using (ui.Row(key: 1)
                    .FillWidth().Padding(6, 4)
                    .Fill(StageFill(theme)).Border(new Edges(0, 0, 0, 1), theme.Border))
                using (ui.MenuBar(key: 1, label: "Note").Padding(0).Fill(ColorF.Transparent))
                {
                    for (int menu = 0; menu < MenuNames.Length; menu++)
                    {
                        bool open = _menuOpen == menu;
                        Command toggle = open ? CloseMenuCommand : OpenMenuCommand(menu);
                        using (ui.MenuTitle(open, toggle, MenuNames[menu], key: menu + 1))
                        {
                            if (open)
                            {
                                NoteMenu(ui, menu);
                            }
                        }
                    }
                }

                Note(ui, 2);
            }

            using (ui.Row(key: 2).Gap(8).AlignItems(Align.Center).WrapItems())
            {
                bool picked = _lastCommand.Length > 0;
                ui.Box(key: 1, role: Role.Decoration).Size(8).Fill(picked ? theme.Success : theme.Track).Radius(4);
                ui.Text(picked ? _lastCommand : "Nothing picked yet.", key: 2)
                    .FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }
    }

    private void NoteMenu(Ui<Command> ui, int menu)
    {
        using (ui.Menu().OnDismiss(CloseMenuCommand))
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
        ui.MenuItem(NewNoteCommand, "New note", NewChord, Look.Plus, key: 1);
        ui.MenuItem(RevertCommand, "Revert to the sample", icon: Look.Revert, key: 2).Disabled(!_note.Blank);
        ui.MenuSeparator(key: 3);
        ui.MenuItem(UndoCommand, "Undo the last change", UndoChord, Look.Undo, key: 4).Disabled(_noteUndo == 0);
    }

    private void FormatMenuItems(Ui<Command> ui)
    {
        ui.MenuCheck(_note.Bold, ToggleBoldCommand, "Bold", BoldChord, Look.Bold, key: 1);
        ui.MenuCheck(_note.Italic, ToggleItalicCommand, "Italic", ItalicChord, Look.Italic, key: 2);
        ui.MenuSeparator(key: 3);
        using (NoteSubMenu(ui, 0, "Size", Look.TextSize).Key(4))
        {
            if (_subOpen == 0)
            {
                using (ui.Menu(PopupPlacement.Right).OnDismiss(CloseSubMenuCommand))
                {
                    for (int i = 0; i < NoteSizes.Length; i++)
                    {
                        ui.MenuCheck(_note.Size == i, PickSizeCommand(i), NoteSizes[i], key: i + 1);
                    }
                }
            }
        }

        using (NoteSubMenu(ui, 1, "Align", Look.Align).Key(5))
        {
            if (_subOpen == 1)
            {
                using (ui.Menu(PopupPlacement.Right).OnDismiss(CloseSubMenuCommand))
                {
                    for (int i = 0; i < NoteAligns.Length; i++)
                    {
                        ui.MenuCheck(_note.Align == i, PickAlignCommand(i), NoteAligns[i], key: i + 1);
                    }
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
                using (ui.Menu(PopupPlacement.Right).OnDismiss(CloseSubMenuCommand))
                {
                    for (int i = 0; i < Papers.Length; i++)
                    {
                        ui.MenuCheck(_note.Paper == i, PickPaperCommand(i), Papers[i], key: i + 1);
                    }
                }
            }
        }

        ui.MenuCheck(_wordCount, ToggleWordCountCommand, "Word count", CountChord, Look.Hash, key: 2);
    }

    // A submenu's item in the note's menus, opening or closing submenu number `sub`.
    private Element<Command> NoteSubMenu(Ui<Command> ui, int sub, string text, GpuCs.Imaging.VectorPath icon)
    {
        bool open = _subOpen == sub;
        Command toggle = open ? CloseSubMenuCommand : OpenSubMenuCommand(sub);
        return ui.SubMenu(open, toggle, text, icon);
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
        using (ui.Column(key: key).MinHeight(190).FillWidth().Padding(new Edges(28, 22, 28, 16)).Gap(10).Fill(paper))
        {
            if (_note.Blank)
            {
                ui.Text("An empty note. Revert brings the sample back.", key: 1)
                    .FillWidth()
                    .FontSize(size).TextColor(muted).TextAlign(align).Italic();
            }
            else
            {
                ui.Text(NoteTitle, key: 2).FillWidth().FontSize(size + 6).Bold().TextColor(ink).TextAlign(align);
                ui.Text(NoteText, key: 3)
                    .FillWidth()
                    .FontSize(size).TextColor(ink).Wrap().LineHeight(1.5f).TextAlign(align)
                    .Bold(_note.Bold).Italic(_note.Italic);
            }

            ui.Spacer(key: 4);
            if (_wordCount)
            {
                ui.Text(_note.Blank ? "0 words" : NoteWords, key: 5)
                    .FillWidth()
                    .FontSize(Look.Caption).TextColor(muted).TextAlign(TextAlign.End);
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
            {
                count++;
            }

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
            using (ui.Row(key: 1, role: Role.Group, label: "Folders")
                .Gap(12)
                .Animate(theme.Spring).WrapItems(balance: true))
            {
                for (int i = 0; i < _fileCount; i++)
                {
                    FileTile(ui, i);
                }
            }

            using (ui.Row(key: 2).Gap(12).AlignItems(Align.Center))
            {
                ui.Button(ResetFilesCommand, "Put them back", key: 1);
                ui.Text(_fileStatus.Length == 0 ? "Right-click a folder." : _fileStatus, key: 2)
                    .FontSize(Look.Small).TextColor(theme.MutedText);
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
        using (ui.Column(key: _files[file], role: Role.Button, label: _files[file])
            .Width(150).Padding(14).Gap(10)
            .Fill(fill).HoverFill(hoverFill).Radius(12).Border(1, border)
            .OnClick(SelectFileCommand(file)).OnContextMenu(OpenFileMenuCommand(file)))
        {
            using (ui.Row(key: 1).FillWidth().AlignItems(Align.Center))
            {
                ui.Icon(Look.Folder, key: 1, role: Role.Decoration).Size(28).TextColor(tint);
                ui.Spacer(key: 2);
                if (_fileStar[file])
                {
                    ui.Icon(Look.Star, key: 3, role: Role.Decoration).Size(16).TextColor(theme.AccentText);
                }
            }

            ui.Text(_files[file], key: 2, role: Role.Decoration).FillWidth().FontSize(Look.Small).Bold().Ellipsis();
            if (_fileMenu == file)
            {
                FileMenu(ui, file);
            }
        }
    }

    // A menu at the point the context menu was asked for, so the arrows, letters and the submenu work as in any
    // menu.
    private void FileMenu(Ui<Command> ui, int file)
    {
        using (ui.Menu(key: 3, label: _files[file])
            .OnDismiss(CloseFileMenuCommand).At(ui.ContextPoint.X, ui.ContextPoint.Y))
        {
            ui.MenuItem(OpenFileCommand(file), "Open", OpenChord, Look.Open, key: 1);
            ui.MenuCheck(_fileStar[file], ToggleStarCommand(file), "Starred", StarChord, Look.Star, key: 2);
            bool colourOpen = _fileSub == 0;
            Command colourToggle = colourOpen ? CloseFileSubMenuCommand : OpenFileSubMenuCommand(0);
            using (ui.SubMenu(colourOpen, colourToggle, "Colour", Look.Palette, key: 3))
            {
                if (colourOpen)
                {
                    using (ui.Menu(PopupPlacement.Right).OnDismiss(CloseFileSubMenuCommand))
                    {
                        for (int colour = 0; colour < ColourNames.Length; colour++)
                        {
                            bool isColour = _fileColour[file] == colour;
                            ui.MenuCheck(
                                isColour,
                                PickColourCommand(colour),
                                ColourNames[colour],
                                key: colour + 1);
                        }
                    }
                }
            }

            ui.MenuItem(DuplicateFileCommand(file), "Duplicate", DuplicateChord, Look.Copy, key: 4)
                .Disabled(_fileCount == _files.Length);
            ui.MenuSeparator(key: 5);
            ui.MenuItem(DeleteFileCommand(file), "Delete", DeleteChord, Look.Trash, key: 6);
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
            using (ui.Grid(key: 1).Gap(8).Columns(3).Rows(Track.Px(40), Track.Px(40), Track.Px(40)))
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
                    Command toggle = open ? CloseSideCommand : OpenSideCommand(i);
                    using (ui.Button(toggle, Sides[i], key: i + 1).Cell(column, row).Begin())
                    {
                        if (open)
                        {
                            using (ui.Popup(SidePlacements[i], key: 10)
                                .MinWidth(200).Padding(14).Gap(6)
                                .OnDismiss(CloseSideCommand))
                            {
                                ui.Text(Sides[i], key: 1).Bold();
                                ui.Text("Opened on this side of its button.", key: 2)
                                    .MaxWidth(200)
                                    .FontSize(Look.Small).TextColor(theme.MutedText).Wrap();
                            }
                        }
                    }
                }
            }

            using (ui.Row(key: 2).Gap(12).AlignItems(Align.Center))
            {
                string reminder = _reminder < 0 ? "Remind me" : Reminders[_reminder];
                Command toggleReminders = _reminderOpen ? CloseRemindersCommand : OpenRemindersCommand;
                using (ui.Row(key: 1, role: Role.Button, label: reminder)
                    .Padding(12, 8).Gap(8).AlignItems(Align.Center)
                    .HoverFill(theme.Hover).PressedFill(theme.Pressed).Radius(Look.ControlRadius)
                    .Border(1, theme.FieldBorder)
                    .OnClick(toggleReminders).Expanded(_reminderOpen))
                {
                    ui.Icon(Look.Bolt, key: 1, role: Role.Decoration).Size(16).TextColor(theme.AccentText);
                    ui.Text(reminder, key: 2, role: Role.Decoration);
                    if (_reminderOpen)
                    {
                        using (ui.Menu(key: 3, label: "Remind me").MinWidth(220).OnDismiss(CloseRemindersCommand))
                        {
                            for (int i = 0; i < Reminders.Length; i++)
                            {
                                ui.MenuCheck(_reminder == i, PickReminderCommand(i), Reminders[i], key: i + 1);
                            }
                        }
                    }
                }

                if (_reminder >= 0)
                {
                    ui.Button(PickReminderCommand(-1), "Clear", key: 2);
                }
            }
        }
    }

    // A command palette over the note's commands: what's typed finds them, best first, and taking one runs it on the
    // note above.
    private void PaletteCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Command palette",
            "Every command in one search, as an editor's Ctrl+Shift+P. Type a few letters of a name, Up and Down to "
            + "move, Enter to run it on the note above. With nothing typed, the ones run lately come first."))
        {
            using (ui.Row(key: 1).Gap(12).AlignItems(Align.Center))
            {
                ui.Button(OpenPaletteCommand, Look.Search, "Run a command", key: 1);
                Span<char> keys = stackalloc char[32];
                ui.Text(keys[..PaletteChord.Format(keys)], key: 2).FontSize(Look.Small).TextColor(theme.MutedText);
            }

            string last = _palette.LastTaken ?? "Nothing run from the palette yet.";
            ui.Text(last, key: 2).FontSize(Look.Small).TextColor(theme.MutedText);
            ui.CommandPalette(_palette, _paletteCommands, ClosePaletteCommand, "Search the note's commands", key: 3);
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
            using (ui.Row(key: 1, role: Role.ToolBar, label: "Actions")
                .Padding(6).Gap(6).AlignSelf(Align.Start)
                .Fill(StageFill(theme)).Radius(Look.ControlRadius).Border(1, theme.Border))
            {
                ColorF likeColor = _likes > 0 ? theme.Error : theme.MutedText;
                ColorF boostColor = _boosts > 0 ? theme.Warning : theme.MutedText;
                ColorF watchColor = _watching ? theme.Accent : theme.MutedText;
                string watch = _watching ? "Stop watching" : "Watch";
                IconButton(ui, 1, Look.Heart, "Like", likeColor, LikeCommand);
                IconButton(ui, 2, Look.Bolt, "Boost", boostColor, BoostCommand);
                IconButton(ui, 3, Look.Eye, watch, watchColor, ToggleWatchCommand);
                IconButton(ui, 4, Look.Plus, "Add to a list", theme.MutedText, AddToListCommand);
                IconButton(ui, 5, Look.Mail, "Share by mail: sign in first", theme.MutedText, default)
                    .Disabled();
            }

            Span<char> buffer = stackalloc char[96];
            string watching = _watching ? "Watching." : "Not watching.";
            ReadOnlySpan<char> counts = Format(buffer,
                $"{_likes} likes, {_boosts} boosts, {_adds} added to lists. {watching}");
            ui.Text(counts, key: 2).FontSize(Look.Small).TextColor(theme.MutedText);
        }
    }

    private void ChangeNote(NoteLook next)
    {
        if (next == _note)
        {
            return;
        }

        if (_noteUndo == _noteHistory.Length)
        {
            Array.Copy(_noteHistory, 1, _noteHistory, 0, _noteHistory.Length - 1);
            _noteUndo--;
        }

        _noteHistory[_noteUndo++] = _note;
        _note = next;
    }

    // Picking anything from the note's menus closes them; opening and closing them doesn't.
    private void CloseNoteMenus()
    {
        _menuOpen = -1;
        _subOpen = -1;
    }

    [Command]
    private void OpenMenu(int menu)
    {
        _menuOpen = menu;
        _subOpen = -1;
    }

    [Command]
    private void CloseMenu() => CloseNoteMenus();

    [Command]
    private void OpenSubMenu(int sub) => _subOpen = sub;

    [Command]
    private void CloseSubMenu() => _subOpen = -1;

    [Command]
    private void ToggleBold()
    {
        CloseNoteMenus();
        ChangeNote(_note with { Bold = !_note.Bold });
        _lastCommand = _note.Bold ? "Bold on." : "Bold off.";
    }

    [Command]
    private void ToggleItalic()
    {
        CloseNoteMenus();
        ChangeNote(_note with { Italic = !_note.Italic });
        _lastCommand = _note.Italic ? "Italic on." : "Italic off.";
    }

    [Command]
    private void PickSize(int size)
    {
        CloseNoteMenus();
        ChangeNote(_note with { Size = size });
        _lastCommand = $"Size: {NoteSizes[size]}.";
    }

    [Command]
    private void PickAlign(int align)
    {
        CloseNoteMenus();
        ChangeNote(_note with { Align = align });
        _lastCommand = $"Aligned {NoteAligns[align].ToLowerInvariant()}.";
    }

    [Command]
    private void PickPaper(int paper)
    {
        CloseNoteMenus();
        ChangeNote(_note with { Paper = paper });
        _lastCommand = $"Paper: {Papers[paper]}.";
    }

    [Command]
    private void NewNote()
    {
        CloseNoteMenus();
        ChangeNote(_note with { Blank = true });
        _lastCommand = "New note.";
    }

    [Command]
    private void Revert()
    {
        CloseNoteMenus();
        ChangeNote(_note with { Blank = false });
        _lastCommand = "Reverted to the sample.";
    }

    [Command]
    private void Undo()
    {
        CloseNoteMenus();
        if (_noteUndo > 0)
        {
            _note = _noteHistory[--_noteUndo];
            _lastCommand = "Undone.";
        }
    }

    [Command]
    private void ToggleWordCount()
    {
        CloseNoteMenus();
        _wordCount = !_wordCount;
        _lastCommand = _wordCount ? "Word count shown." : "Word count hidden.";
    }

    [Command]
    private void SelectFile(int file)
    {
        _fileSelected = file;
        _fileMenu = -1;
    }

    [Command]
    private void OpenFileMenu(int file)
    {
        _fileMenu = file;
        _fileSub = -1;
        _fileSelected = file;
    }

    // Picking anything from a folder's menu closes it, as a press outside it does.
    [Command]
    private void CloseFileMenu()
    {
        _fileMenu = -1;
        _fileSub = -1;
    }

    [Command]
    private void OpenFileSubMenu(int sub) => _fileSub = sub;

    [Command]
    private void CloseFileSubMenu() => _fileSub = -1;

    [Command]
    private void OpenFile(int file)
    {
        CloseFileMenu();
        _fileStatus = $"Opened {_files[file]}.";
    }

    [Command]
    private void ToggleStar(int file)
    {
        CloseFileMenu();
        _fileStar[file] = !_fileStar[file];
        _fileStatus = _fileStar[file] ? $"Starred {_files[file]}." : $"Unstarred {_files[file]}.";
    }

    [Command]
    private void PickColour(int colour)
    {
        CloseFileMenu();
        if (_fileSelected >= 0)
        {
            _fileColour[_fileSelected] = colour;
        }
    }

    [Command]
    private void OpenSide(int side) => _sidePopup = side;

    [Command]
    private void CloseSide() => _sidePopup = -1;

    [Command]
    private void OpenReminders() => _reminderOpen = true;

    [Command]
    private void CloseReminders() => _reminderOpen = false;

    // -1 clears the reminder.
    [Command]
    private void PickReminder(int reminder)
    {
        _reminder = reminder;
        _reminderOpen = false;
    }

    [Command]
    private void OpenPalette() => _palette.Open();

    [Command]
    private void ClosePalette() => _palette.Close();

    [Command]
    private void Like() => _likes++;

    [Command]
    private void Boost() => _boosts++;

    [Command]
    private void ToggleWatch() => _watching = !_watching;

    [Command]
    private void AddToList() => _adds++;

    [Command]
    private void DuplicateFile(int file)
    {
        CloseFileMenu();
        if (_fileCount == _files.Length)
        {
            return;
        }

        string name = _files[file] + " copy";
        for (int number = 2; Array.IndexOf(_files, name, 0, _fileCount) >= 0; number++)
        {
            name = $"{_files[file]} copy {number}";
        }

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

    [Command]
    private void DeleteFile(int file)
    {
        CloseFileMenu();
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
