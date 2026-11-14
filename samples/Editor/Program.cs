// Editor: a sample. A small text editor with a menu bar (File, Edit, View with checks and a Theme
// submenu, Help), a segmented view switch (Edit, Preview, Split), a confirm before discarding unsaved work and a
// message box for About.
//
//   (no args)                                interactive
//   --shot <file.png> [light] [2x] [menu|dialog|segments]
//                                            a screenshot: the View menu with its Theme submenu open, the
//                                            discard confirm, or the plain window (segments)
//
// Keys: F10 focuses the menu bar; arrows move along it and through menus; Enter opens and picks; Esc closes.
// Ctrl+N, Ctrl+S, Ctrl+Q and Ctrl+Z / Ctrl+Shift+Z work with the menus closed too.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

if (args.Length > 1 && args[0] == "--shot")
    return EditorShot.Run(args[1], Array.IndexOf(args, "light") > 1, Array.IndexOf(args, "2x") > 1 ? 2 : 1,
        Array.IndexOf(args, "dialog") > 1 ? "dialog" : Array.IndexOf(args, "segments") > 1 ? "segments" : "menu");

return DesktopHost.Run(new EditorApp(), new DesktopOptions { Title = "gpu-cs · Editor", Width = EditorApp.Width, Height = EditorApp.Height });

public enum Act : byte
{
    None, OpenMenu, CloseMenu, OpenSub, CloseSub, New, Save, Quit, Undo, Redo, SelectAll, Wrap, StatusBar, Theme, View,
    About, Discard, CloseDialog,
}

public readonly record struct Msg(Act Action, int Id = 0);

public enum Ask : byte { None, DiscardForNew, DiscardForQuit, About }

public sealed class EditorApp : UiApp<Msg>
{
    public const int Width = 900, Height = 560;

    private static readonly string[] MenuNames = ["File", "Edit", "View", "Help"];
    private static readonly string[] ThemeNames = ["Follow the system", "Light", "Dark"];
    private static readonly Theme[] Themes = [Theme.System, Theme.Light, Theme.Dark];
    private static readonly string[] ViewNames = ["Edit", "Preview", "Split"];

    // The commands with a chord: described once here, for the menu rows and the window's shortcuts.
    private static readonly (Act Action, string Label, KeyChord Chord)[] Commands =
    [
        (Act.New, "New", new KeyChord(Keys.N, KeyModifiers.Ctrl)),
        (Act.Save, "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl)),
        (Act.Quit, "Quit", new KeyChord(Keys.Q, KeyModifiers.Ctrl)),
        (Act.Undo, "Undo", new KeyChord(Keys.Z, KeyModifiers.Ctrl)),
        (Act.Redo, "Redo", new KeyChord(Keys.Z, KeyModifiers.Ctrl | KeyModifiers.Shift)),
        (Act.SelectAll, "Select all", new KeyChord(Keys.A, KeyModifiers.Ctrl)),
    ];

    private readonly TextEditor _text = new(Sample) { Multiline = true };
    private string _saved = Sample;
    private int _menu = -1, _sub = -1, _view, _theme;
    private bool _wrap = true, _status = true;
    private Ask _ask;

    private const string Sample = "Menus, dialogs and segments\n\nPress F10 to reach the menu bar from the keyboard, or click a title. " +
        "While a menu is open, moving across the bar opens the others. Rest on Theme in the View menu to open its submenu.\n\n" +
        "Change this text, then choose New: you are asked before the changes are thrown away.";

    public Ask Asking => _ask;
    public int OpenMenu => _menu;
    public int OpenSub => _sub;

    public void OpenForShot(string what)
    {
        if (what == "menu") { _menu = 2; _sub = 0; }
        else if (what == "dialog") { _text.SetText("Changed."); _ask = Ask.DiscardForNew; }
        Invalidate();
    }

    private bool Dirty => !_text.Text.SequenceEqual(_saved);

    protected override void Render(Ui<Msg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        for (int i = 0; i < Commands.Length; i++) ui.Shortcut(Commands[i].Chord.Key, Commands[i].Chord.Modifiers, new Msg(Commands[i].Action));

        using (ui.MenuBar().Key(1).Begin())
        {
            for (int m = 0; m < MenuNames.Length; m++)
                using (ui.MenuTitle(_menu == m, new Msg(_menu == m ? Act.CloseMenu : Act.OpenMenu, m), MenuNames[m]).Key(m).Begin())
                    if (_menu == m) Menu(ui, m);
        }

        using (ui.Row().Key(2).Padding(12, 8).Gap(12).AlignItems(Align.Center).Begin())
        {
            ui.Text(Dirty ? "Untitled — edited" : "Untitled").Grow(1).TextColor(ui.Theme.MutedText);
            using (ui.Segmented().Key(1).Label("View").Begin())
                for (int v = 0; v < ViewNames.Length; v++)
                    ui.Segment(_view == v, new Msg(Act.View, v), ViewNames[v]).Key(v);
        }

        using (ui.Row().Key(3).Grow(1).Padding(new Edges(12, 0, 12, 12)).Gap(12).Begin())
        {
            if (_view != 1)
                ui.TextField(_text).Key(1).Grow(1).FillHeight().Padding(12).Label("Document");
            if (_view != 0)
                using (ui.Column().Key(2).Grow(1).FillHeight().Padding(12).Radius(ui.Theme.Radius).Fill(ui.Theme.Surface)
                    .Border(1, ui.Theme.Border).Scroll().Begin())
                {
                    Element<Msg> preview = ui.Text(_text.Text).Key(1);
                    if (_wrap) preview.Wrap();
                }
        }

        if (_status)
            using (ui.Row().Key(4).Padding(12, 4).Fill(ui.Theme.Surface).Begin())
                ui.Text($"{_text.Text.Length} characters · {(_wrap ? "wrapping" : "not wrapping")}").FontSize(ui.Theme.FontSize - 2)
                    .TextColor(ui.Theme.MutedText);

        switch (_ask)
        {
            case Ask.DiscardForNew or Ask.DiscardForQuit:
                ui.Confirm("Discard changes?", "The document has changes that aren't saved. They will be lost.",
                    _ask == Ask.DiscardForQuit ? "Quit" : "Discard", new Msg(Act.Discard), new Msg(Act.CloseDialog), ButtonKind.Destructive).Key(5);
                break;
            case Ask.About:
                ui.MessageBox("About Editor", "A gpu-cs sample: a menu bar with submenus, dialogs and a segmented control.",
                    new Msg(Act.CloseDialog)).Key(5);
                break;
        }
    }

    private void Menu(Ui<Msg> ui, int m)
    {
        using (ui.Menu().OnDismiss(new Msg(Act.CloseMenu)).Begin())
        {
            switch (m)
            {
                case 0:
                    Command(ui, 0);
                    Command(ui, 1);
                    ui.MenuSeparator();
                    Command(ui, 2);
                    break;
                case 1:
                    Command(ui, 3).Disabled(!_text.CanUndo);
                    Command(ui, 4).Disabled(!_text.CanRedo);
                    ui.MenuSeparator();
                    Command(ui, 5);
                    break;
                case 2:
                    ui.MenuCheck(_wrap, new Msg(Act.Wrap), "Wrap preview");
                    ui.MenuCheck(_status, new Msg(Act.StatusBar), "Status bar");
                    ui.MenuSeparator();
                    using (ui.SubMenu(_sub == 0, new Msg(_sub == 0 ? Act.CloseSub : Act.OpenSub, 0), "Theme").Begin())
                        if (_sub == 0)
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new Msg(Act.CloseSub)).Begin())
                                for (int t = 0; t < ThemeNames.Length; t++)
                                    ui.MenuCheck(_theme == t, new Msg(Act.Theme, t), ThemeNames[t]).Key(t);
                    break;
                case 3:
                    ui.MenuItem(new Msg(Act.About), "About Editor");
                    break;
            }
        }
    }

    private static Element<Msg> Command(Ui<Msg> ui, int i) =>
        ui.MenuItem(new Msg(Commands[i].Action), Commands[i].Label, Commands[i].Chord).Key(i);

    protected override void Update(UiContext ui, Msg message)
    {
        // Picking anything in a menu closes it.
        if (message.Action is not (Act.OpenMenu or Act.OpenSub or Act.CloseSub)) { _menu = -1; _sub = -1; }
        switch (message.Action)
        {
            case Act.OpenMenu: _menu = message.Id; _sub = -1; break;
            case Act.OpenSub: _sub = message.Id; break;
            case Act.CloseSub: _sub = -1; break;
            case Act.New:
                if (Dirty) _ask = Ask.DiscardForNew;
                else _text.SetText("");
                break;
            case Act.Save: _saved = _text.Text.ToString(); break;
            case Act.Quit:
                if (Dirty) _ask = Ask.DiscardForQuit;
                else ui.Quit();
                break;
            case Act.Undo: _text.Undo(); break;
            case Act.Redo: _text.Redo(); break;
            case Act.SelectAll: _text.SelectAll(); break;
            case Act.Wrap: _wrap = !_wrap; break;
            case Act.StatusBar: _status = !_status; break;
            case Act.Theme: _theme = message.Id; Theme = Themes[_theme]; break;
            case Act.View: _view = message.Id; break;
            case Act.About: _ask = Ask.About; break;
            case Act.Discard:
                Ask was = _ask;
                _ask = Ask.None;
                if (was == Ask.DiscardForQuit) ui.Quit();
                else
                {
                    _text.SetText("");
                    _saved = "";
                }
                break;
            case Act.CloseDialog: _ask = Ask.None; break;
        }
    }
}

/// <summary>--shot: a screenshot of the window with a menu, a dialog or just the segments.</summary>
public static class EditorShot
{
    public static int Run(string path, bool light, float scale, string what)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault() ?? throw new InvalidOperationException("No fonts.");
        var app = new EditorApp { Theme = light ? Theme.Light : Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = EditorApp.Width, Height = EditorApp.Height, Scale = scale, Fonts = fonts });
        host.Advance(0.3);
        app.OpenForShot(what);
        host.Advance(1);
        Png.Save(host.Capture(), path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }
}
