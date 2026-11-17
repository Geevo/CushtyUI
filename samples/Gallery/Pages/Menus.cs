// Menus and popups: a menu bar that formats a note, context menus on files, popups on each side of their button, and
// tooltips. Everything in them does what it says.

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
    private const string NoteText = "A torch, two spare batteries and the long rope. Water for a day, the map in its case, and something warm for the evening, when the wind comes off the hill.";
    private static readonly KeyChord BoldChord = new(Keys.B, KeyModifiers.Ctrl), ItalicChord = new(Keys.I, KeyModifiers.Ctrl),
        NewChord = new(Keys.N, KeyModifiers.Ctrl | KeyModifiers.Alt), UndoChord = new(Keys.Z, KeyModifiers.Ctrl),
        CountChord = new(Keys.W, KeyModifiers.Ctrl | KeyModifiers.Shift);
    // The folders' shortcuts: in the menu while it is open, and on the selected folder while it is closed.
    private static readonly KeyChord OpenChord = new(Keys.O, KeyModifiers.Ctrl), StarChord = new(Keys.S, KeyModifiers.Ctrl | KeyModifiers.Shift),
        DuplicateChord = new(Keys.D, KeyModifiers.Ctrl), DeleteChord = new(Keys.Delete);

    private static readonly string[] Sides = ["Above", "Below", "Left", "Right"];
    private static readonly PopupPlacement[] SidePlacements = [PopupPlacement.Above, PopupPlacement.Below, PopupPlacement.Left, PopupPlacement.Right];
    private static readonly string[] Reminders = ["In 20 minutes", "In an hour", "This evening", "Tomorrow morning", "Next week"];
    private static readonly string[] ColourNames = ["No colour", "Violet", "Blue", "Teal", "Green", "Amber", "Rose"];

    // The note's look: what the Format and View menus change, and Undo puts back.
    private record struct NoteLook(bool Bold, bool Italic, int Size, int Align, int Paper, bool Blank);

    private NoteLook _note = new(false, false, 1, 0, 0, false);
    private readonly NoteLook[] _noteHistory = new NoteLook[32];
    private int _noteUndo;
    private bool _wordCount = true;
    private int _menuOpen = -1, _subOpen = -1;
    private string _lastCommand = "";

    private readonly string[] _files = new string[24];
    private readonly int[] _fileColour = new int[24];
    private readonly bool[] _fileStar = new bool[24];
    private int _fileCount, _fileMenu = -1, _fileSub = -1, _fileSelected = -1;
    private string _fileStatus = "";

    private int _sidePopup = -1, _reminder = -1;
    private bool _reminderOpen;
    private int _likes, _boosts, _adds;
    private bool _watching;

    private void InitMenus() => ResetFiles();

    private void ResetFiles()
    {
        ReadOnlySpan<string> names = ["Holiday photos", "Taxes 2026", "Recipes", "Band practice", "Garden plans", "Old drafts"];
        _fileCount = names.Length;
        for (int i = 0; i < names.Length; i++)
        {
            _files[i] = names[i];
            _fileColour[i] = i is 1 ? 5 : i is 3 ? 2 : 0;
            _fileStar[i] = i == 0;
        }
        _fileSelected = -1;
        _fileStatus = "";
    }

    private void MenusPage(Ui<Msg> ui)
    {
        Header(ui, "COMPONENTS", "Menus and popups",
            "A menu bar with submenus and shortcuts, context menus, popups that open beside what opened them, and tooltips. Open them with the mouse or the keyboard: Down opens a menu, the arrows move, Escape closes.");
        ui.Shortcut(BoldChord.Key, BoldChord.Modifiers, new Msg(Act.NoteBold));
        ui.Shortcut(ItalicChord.Key, ItalicChord.Modifiers, new Msg(Act.NoteItalic));
        ui.Shortcut(NewChord.Key, NewChord.Modifiers, new Msg(Act.NoteBlank));
        ui.Shortcut(UndoChord.Key, UndoChord.Modifiers, new Msg(Act.NoteUndo));
        ui.Shortcut(CountChord.Key, CountChord.Modifiers, new Msg(Act.NoteCount));
        if (_fileSelected >= 0 && _fileMenu < 0)
        {
            ui.Shortcut(OpenChord.Key, OpenChord.Modifiers, new Msg(Act.FileOpen, _fileSelected));
            ui.Shortcut(StarChord.Key, StarChord.Modifiers, new Msg(Act.FileStar, _fileSelected));
            if (_fileCount < _files.Length) ui.Shortcut(DuplicateChord.Key, DuplicateChord.Modifiers, new Msg(Act.FileDuplicate, _fileSelected));
            ui.Shortcut(DeleteChord.Key, DeleteChord.Modifiers, new Msg(Act.FileDelete, _fileSelected));
        }
        MenuBarCard(ui, 2);
        ContextCard(ui, 3);
        using (ui.Grid().Key(4).Columns(2).Gap(16).Begin())
        {
            PopupCard(ui, 1);
            TooltipCard(ui, 2);
        }
    }

    // A note in a small window with its own menu bar. The menus change how the note looks.
    private void MenuBarCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Menu bar", "Titles that open menus of items with icons, check marks, submenus and shortcuts. The shortcuts work with the menus shut, too."))
        {
            using (ui.Column().Key(1).FillWidth().Radius(Look.ControlRadius).Border(1, t.Border).Clip().Begin())
            {
                using (ui.Row().Key(1).FillWidth().Padding(6, 4).Fill(StageFill(t)).Border(new Edges(0, 0, 0, 1), t.Border).Begin())
                using (ui.MenuBar().Key(1).Fill(ColorF.Transparent).Padding(0).Label("Note").Begin())
                    for (int m = 0; m < MenuNames.Length; m++)
                        using (ui.MenuTitle(_menuOpen == m, new Msg(_menuOpen == m ? Act.MenuClose : Act.MenuOpen, m), MenuNames[m]).Key(m + 1).Begin())
                            if (_menuOpen == m) NoteMenu(ui, m);
                Note(ui, 2);
            }
            using (ui.Row().Key(2).Gap(8).AlignItems(Align.Center).WrapItems().Begin())
            {
                ui.Box().Key(1).Size(8, 8).Radius(4).Fill(_lastCommand.Length == 0 ? t.Track : t.Success).Role(Role.Decoration);
                ui.Text(_lastCommand.Length == 0 ? "Nothing picked yet." : _lastCommand).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }
    }

    private void NoteMenu(Ui<Msg> ui, int m)
    {
        using (ui.Menu().OnDismiss(new Msg(Act.MenuClose)).Begin())
            switch (m)
            {
                case 0:
                    ui.MenuItem(new Msg(Act.NoteBlank), "New note", NewChord, Look.Plus).Key(1);
                    ui.MenuItem(new Msg(Act.NoteRevert), "Revert to the sample", icon: Look.Revert).Key(2).Disabled(!_note.Blank);
                    ui.MenuSeparator().Key(3);
                    ui.MenuItem(new Msg(Act.NoteUndo), "Undo the last change", UndoChord, Look.Undo).Key(4).Disabled(_noteUndo == 0);
                    break;
                case 1:
                    ui.MenuCheck(_note.Bold, new Msg(Act.NoteBold), "Bold", BoldChord, Look.Bold).Key(1);
                    ui.MenuCheck(_note.Italic, new Msg(Act.NoteItalic), "Italic", ItalicChord, Look.Italic).Key(2);
                    ui.MenuSeparator().Key(3);
                    using (ui.SubMenu(_subOpen == 0, new Msg(_subOpen == 0 ? Act.SubClose : Act.SubOpen, 0), "Size", Look.TextSize).Key(4).Begin())
                        if (_subOpen == 0)
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new Msg(Act.SubClose)).Begin())
                                for (int i = 0; i < NoteSizes.Length; i++)
                                    ui.MenuCheck(_note.Size == i, new Msg(Act.NoteSize, i), NoteSizes[i]).Key(i + 1);
                    using (ui.SubMenu(_subOpen == 1, new Msg(_subOpen == 1 ? Act.SubClose : Act.SubOpen, 1), "Align", Look.Align).Key(5).Begin())
                        if (_subOpen == 1)
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new Msg(Act.SubClose)).Begin())
                                for (int i = 0; i < NoteAligns.Length; i++)
                                    ui.MenuCheck(_note.Align == i, new Msg(Act.NoteAlign, i), NoteAligns[i]).Key(i + 1);
                    break;
                case 2:
                    using (ui.SubMenu(_subOpen == 2, new Msg(_subOpen == 2 ? Act.SubClose : Act.SubOpen, 2), "Paper", Look.Doc).Key(1).Begin())
                        if (_subOpen == 2)
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new Msg(Act.SubClose)).Begin())
                                for (int i = 0; i < Papers.Length; i++)
                                    ui.MenuCheck(_note.Paper == i, new Msg(Act.NotePaper, i), Papers[i]).Key(i + 1);
                    ui.MenuCheck(_wordCount, new Msg(Act.NoteCount), "Word count", CountChord, Look.Hash).Key(2);
                    break;
            }
    }

    private void Note(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        (ColorF paper, ColorF ink, ColorF muted) = _note.Paper switch
        {
            1 => (ColorF.FromRgb(0xF4ECD8), ColorF.FromRgb(0x4A3B28), ColorF.FromRgb(0x8C7656)),
            2 => (ColorF.FromRgb(0x10131A), ColorF.FromRgb(0xD8DCE6), ColorF.FromRgb(0x7C8396)),
            _ => (t.Surface, t.Text, t.MutedText),
        };
        TextAlign align = (TextAlign)_note.Align;
        using (ui.Column().Key(key).FillWidth().MinHeight(190).Padding(new Edges(28, 22, 28, 16)).Gap(10).Fill(paper).Begin())
        {
            if (_note.Blank)
                ui.Text("An empty note. Revert brings the sample back.").Key(1).FillWidth().TextAlign(align).TextColor(muted)
                    .FontSize(NoteSizePx[_note.Size]).Italic();
            else
            {
                ui.Text(NoteTitle).Key(2).FillWidth().TextAlign(align).TextColor(ink).FontSize(NoteSizePx[_note.Size] + 6).Bold();
                Element<Msg> body = ui.Text(NoteText).Key(3).FillWidth().TextAlign(align).TextColor(ink)
                    .FontSize(NoteSizePx[_note.Size]).Wrap().LineHeight(1.5f);
                if (_note.Bold) body.Bold();
                if (_note.Italic) body.Italic();
            }
            ui.Spacer().Key(4);
            if (_wordCount)
                ui.Text(_note.Blank ? "0 words" : NoteWords).Key(5).FillWidth().TextAlign(TextAlign.End).FontSize(Look.Caption).TextColor(muted);
        }
    }

    private static readonly string NoteWords = $"{CountWords(NoteTitle) + CountWords(NoteText)} words";

    private static int CountWords(string s)
    {
        int n = 0;
        bool inWord = false;
        foreach (char c in s)
        {
            bool w = !char.IsWhiteSpace(c);
            if (w && !inWord) n++;
            inWord = w;
        }
        return n;
    }

    // Files as tiles: right-click one (or focus it and press the Menu key or Shift+F10) for its menu.
    private void ContextCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Context menus", "Right-click a folder, or focus one and press Shift+F10 or the Menu key. Star it, colour it, duplicate it or delete it, from the menu or with its shortcut on the selected folder."))
        {
            using (ui.Row().Key(1).Gap(12).WrapItems(balance: true).Animate(t.Spring).Role(Role.Group).Label("Folders").Begin())
                for (int i = 0; i < _fileCount; i++) FileTile(ui, i);
            using (ui.Row().Key(2).Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Button(new Msg(Act.FilesReset), "Put them back").Key(1);
                ui.Text(_fileStatus.Length == 0 ? "Right-click a folder." : _fileStatus).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }
    }

    private void FileTile(Ui<Msg> ui, int i)
    {
        Theme t = ui.Theme;
        bool selected = _fileSelected == i;
        ColorF tint = _fileColour[i] == 0 ? t.MutedText : Look.Accents[_fileColour[i] - 1];
        // Keyed by name, so a duplicate or a delete moves the others rather than renaming them.
        using (ui.Column().Key(_files[i]).Width(150).Padding(14).Gap(10).Radius(12)
            .Fill(selected ? t.Accent.WithAlpha(t.IsDark ? 0.18f : 0.10f) : StageFill(t))
            .Border(1, selected ? t.Accent.WithAlpha(0.6f) : t.Border).HoverFill(selected ? t.Accent.WithAlpha(t.IsDark ? 0.22f : 0.14f) : t.Hover)
            .OnClick(new Msg(Act.FileSelect, i)).OnContextMenu(new Msg(Act.FileMenu, i))
            .Role(Role.Button).Label(_files[i]).Begin())
        {
            using (ui.Row().Key(1).FillWidth().AlignItems(Align.Center).Begin())
            {
                ui.Icon(Look.Folder).Key(1).Size(28, 28).TextColor(tint).Role(Role.Decoration);
                ui.Spacer().Key(2);
                if (_fileStar[i]) ui.Icon(Look.Star).Key(3).Size(16, 16).TextColor(t.AccentText).Role(Role.Decoration);
            }
            ui.Text(_files[i]).Key(2).FontSize(Look.Small).Bold().Ellipsis().FillWidth().Role(Role.Decoration);
            if (_fileMenu == i)
                // A menu at the point the context menu was asked for, so the arrows, letters and the submenu work as in
                // any menu.
                using (ui.Menu().At(ui.ContextPoint.X, ui.ContextPoint.Y).Key(3).OnDismiss(new Msg(Act.FileMenuClose)).Label(_files[i]).Begin())
                {
                    ui.MenuItem(new Msg(Act.FileOpen, i), "Open", OpenChord, Look.Open).Key(1);
                    ui.MenuCheck(_fileStar[i], new Msg(Act.FileStar, i), "Starred", StarChord, Look.Star).Key(2);
                    using (ui.SubMenu(_fileSub == 0, new Msg(_fileSub == 0 ? Act.FileSubClose : Act.FileSubOpen, 0), "Colour", Look.Palette).Key(3).Begin())
                        if (_fileSub == 0)
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new Msg(Act.FileSubClose)).Begin())
                                for (int c = 0; c < ColourNames.Length; c++)
                                    ui.MenuCheck(_fileColour[i] == c, new Msg(Act.FileColour, c), ColourNames[c]).Key(c + 1);
                    ui.MenuItem(new Msg(Act.FileDuplicate, i), "Duplicate", DuplicateChord, Look.Copy).Key(4).Disabled(_fileCount == _files.Length);
                    ui.MenuSeparator().Key(5);
                    ui.MenuItem(new Msg(Act.FileDelete, i), "Delete", DeleteChord, Look.Trash).Key(6);
                }
        }
    }

    // Popups: one per side of its button, and a reminder picker whose choice shows on the button.
    private void PopupCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Popups", "A popup opens beside what opened it, over everything, and flips or shifts to stay in the window. A press outside it or Escape closes it."))
        {
            using (ui.Grid().Key(1).Columns(3).Rows(Track.Px(40), Track.Px(40), Track.Px(40)).Gap(8).Begin())
                for (int i = 0; i < Sides.Length; i++)
                {
                    (int c, int r) = i switch { 0 => (1, 0), 1 => (1, 2), 2 => (0, 1), _ => (2, 1) };
                    using (ui.Button(new Msg(_sidePopup == i ? Act.SideClose : Act.SideOpen, i), Sides[i]).Key(i + 1).Cell(c, r).Begin())
                        if (_sidePopup == i)
                            using (ui.Popup(SidePlacements[i]).Key(10).OnDismiss(new Msg(Act.SideClose)).Padding(14).Gap(6).MinWidth(200).Begin())
                            {
                                ui.Text(Sides[i]).Key(1).Bold();
                                ui.Text("Opened on this side of its button.").Key(2).FontSize(Look.Small).TextColor(t.MutedText).Wrap().MaxWidth(200);
                            }
                }
            using (ui.Row().Key(2).Gap(12).AlignItems(Align.Center).Begin())
            {
                using (ui.Row().Key(1).Gap(8).Padding(12, 8).Radius(Look.ControlRadius).AlignItems(Align.Center).Border(1, t.FieldBorder)
                    .HoverFill(t.Hover).PressedFill(t.Pressed).OnClick(new Msg(_reminderOpen ? Act.ReminderClose : Act.ReminderOpen))
                    .Role(Role.Button).Label(_reminder < 0 ? "Remind me" : Reminders[_reminder]).Expanded(_reminderOpen).Begin())
                {
                    ui.Icon(Look.Bolt).Key(1).Size(16, 16).TextColor(t.AccentText).Role(Role.Decoration);
                    ui.Text(_reminder < 0 ? "Remind me" : Reminders[_reminder]).Key(2).Role(Role.Decoration);
                    if (_reminderOpen)
                        using (ui.Menu().Key(3).OnDismiss(new Msg(Act.ReminderClose)).MinWidth(220).Label("Remind me").Begin())
                            for (int i = 0; i < Reminders.Length; i++)
                                ui.MenuCheck(_reminder == i, new Msg(Act.ReminderPick, i), Reminders[i]).Key(i + 1);
                }
                if (_reminder >= 0) ui.Button(new Msg(Act.ReminderPick, -1), "Clear").Key(2);
            }
        }
    }

    // Tooltips on a row of icon buttons, one of them disabled: its tooltip still shows.
    private void TooltipCard(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        using (Card(ui, key, "Tooltips", "Rest the pointer on a button to see what it does. A disabled button still shows its tooltip, to say why."))
        {
            using (ui.Row().Key(1).Gap(6).Padding(6).Radius(Look.ControlRadius).Fill(StageFill(t)).Border(1, t.Border).AlignSelf(Align.Start)
                .Role(Role.ToolBar).Label("Actions").Begin())
            {
                IconButton(ui, 1, Look.Heart, "Like", _likes > 0 ? t.Error : t.MutedText, new Msg(Act.ToolLike));
                IconButton(ui, 2, Look.Bolt, "Boost", _boosts > 0 ? t.Warning : t.MutedText, new Msg(Act.ToolBoost));
                IconButton(ui, 3, Look.Eye, _watching ? "Stop watching" : "Watch", _watching ? t.Accent : t.MutedText, new Msg(Act.ToolWatch));
                IconButton(ui, 4, Look.Plus, "Add to a list", t.MutedText, new Msg(Act.ToolAdd));
                IconButton(ui, 5, Look.Mail, "Share by mail: sign in first", t.MutedText, new Msg(Act.None)).Disabled();
            }
            Span<char> buf = stackalloc char[96];
            ui.Text(Format(buf, $"{_likes} likes, {_boosts} boosts, {_adds} added to lists. {(_watching ? "Watching." : "Not watching.")}"))
                .Key(2).FontSize(Look.Small).TextColor(t.MutedText);
        }
    }

    private static Element<Msg> IconButton(Ui<Msg> ui, int key, GpuCs.Imaging.VectorPath icon, string tip, ColorF colour, Msg click)
    {
        Theme t = ui.Theme;
        Element<Msg> b = ui.Box().Key(key).Size(36, 36).Radius(8).Center().HoverFill(t.Hover).PressedFill(t.Pressed)
            .OnClick(click).Role(Role.Button).Label(tip).Tooltip(tip);
        using (b.Begin())
            ui.Icon(icon).Key(1).Size(18, 18).TextColor(colour).Role(Role.Decoration);
        return b;
    }

    private void ChangeNote(NoteLook next)
    {
        if (next == _note) return;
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
        if (msg.Action is >= Act.NoteBold and <= Act.NoteCount) { _menuOpen = -1; _subOpen = -1; }
        if (msg.Action is >= Act.FileOpen and <= Act.FileDelete) { _fileMenu = -1; _fileSub = -1; }
        switch (msg.Action)
        {
            case Act.MenuOpen: _menuOpen = msg.Id; _subOpen = -1; break;
            case Act.MenuClose: _menuOpen = -1; _subOpen = -1; break;
            case Act.SubOpen: _subOpen = msg.Id; break;
            case Act.SubClose: _subOpen = -1; break;
            case Act.NoteBold: ChangeNote(_note with { Bold = !_note.Bold }); _lastCommand = _note.Bold ? "Bold on." : "Bold off."; break;
            case Act.NoteItalic: ChangeNote(_note with { Italic = !_note.Italic }); _lastCommand = _note.Italic ? "Italic on." : "Italic off."; break;
            case Act.NoteSize: ChangeNote(_note with { Size = msg.Id }); _lastCommand = $"Size: {NoteSizes[msg.Id]}."; break;
            case Act.NoteAlign: ChangeNote(_note with { Align = msg.Id }); _lastCommand = $"Aligned {NoteAligns[msg.Id].ToLowerInvariant()}."; break;
            case Act.NotePaper: ChangeNote(_note with { Paper = msg.Id }); _lastCommand = $"Paper: {Papers[msg.Id]}."; break;
            case Act.NoteBlank: ChangeNote(_note with { Blank = true }); _lastCommand = "New note."; break;
            case Act.NoteRevert: ChangeNote(_note with { Blank = false }); _lastCommand = "Reverted to the sample."; break;
            case Act.NoteUndo:
                if (_noteUndo > 0) { _note = _noteHistory[--_noteUndo]; _lastCommand = "Undone."; }
                break;
            case Act.NoteCount: _wordCount = !_wordCount; _lastCommand = _wordCount ? "Word count shown." : "Word count hidden."; break;

            case Act.FileSelect: _fileSelected = msg.Id; _fileMenu = -1; break;
            case Act.FileMenu: _fileMenu = msg.Id; _fileSub = -1; _fileSelected = msg.Id; break;
            case Act.FileMenuClose: _fileMenu = -1; _fileSub = -1; break;
            case Act.FileSubOpen: _fileSub = msg.Id; break;
            case Act.FileSubClose: _fileSub = -1; break;
            case Act.FileOpen: _fileStatus = $"Opened {_files[msg.Id]}."; break;
            case Act.FileStar:
                _fileStar[msg.Id] = !_fileStar[msg.Id];
                _fileStatus = _fileStar[msg.Id] ? $"Starred {_files[msg.Id]}." : $"Unstarred {_files[msg.Id]}.";
                break;
            case Act.FileColour:
                if (_fileSelected >= 0) _fileColour[_fileSelected] = msg.Id;
                _fileMenu = -1; _fileSub = -1;
                break;
            case Act.FileDuplicate: DuplicateFile(msg.Id); break;
            case Act.FileDelete: DeleteFile(msg.Id); break;
            case Act.FilesReset: ResetFiles(); break;

            case Act.SideOpen: _sidePopup = msg.Id; break;
            case Act.SideClose: _sidePopup = -1; break;
            case Act.ReminderOpen: _reminderOpen = true; break;
            case Act.ReminderClose: _reminderOpen = false; break;
            case Act.ReminderPick: _reminder = msg.Id; _reminderOpen = false; break;

            case Act.ToolLike: _likes++; break;
            case Act.ToolBoost: _boosts++; break;
            case Act.ToolWatch: _watching = !_watching; break;
            case Act.ToolAdd: _adds++; break;
        }
    }

    private void DuplicateFile(int i)
    {
        if (_fileCount == _files.Length) return;
        string name = _files[i] + " copy";
        for (int n = 2; Array.IndexOf(_files, name, 0, _fileCount) >= 0; n++) name = $"{_files[i]} copy {n}";
        for (int j = _fileCount; j > i + 1; j--)
        {
            _files[j] = _files[j - 1];
            _fileColour[j] = _fileColour[j - 1];
            _fileStar[j] = _fileStar[j - 1];
        }
        _files[i + 1] = name;
        _fileColour[i + 1] = _fileColour[i];
        _fileStar[i + 1] = false;
        _fileCount++;
        _fileSelected = i + 1;
        _fileStatus = $"Made {name}.";
    }

    private void DeleteFile(int i)
    {
        _fileStatus = $"Deleted {_files[i]}.";
        for (int j = i; j < _fileCount - 1; j++)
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
