using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public enum BAct : byte
{
    None, OpenMenu, CloseMenu, OpenSub, CloseSub, New, Save, Quit, Wrap, Theme, About, View, Confirm, Discard, Close, Behind, Note,
}

public readonly record struct BMsg(BAct Act, int Arg = 0);

/// <summary>
/// The controls together: a menu bar (File, Edit, View with checks and a Theme submenu), a segmented
/// control, a button behind any dialog, and a message box or a confirm.
/// </summary>
internal sealed class BarApp : UiApp<BMsg>
{
    public const int Width = 640, Height = 400;
    public static readonly string[] Titles = ["File", "Edit", "View"];
    public static readonly string[] ThemeNames = ["System", "Light", "Dark"];
    public static readonly string[] Views = ["Edit", "Preview", "Split"];

    public int Menu = -1, Sub = -1, View, ThemeIndex, News, Saves, Quits, Discards, Closes, Behinds;
    public bool Wrap = true;
    public BAct Asking; // About, Confirm (primary) or Discard (destructive)
    public BMsg Last;
    public readonly GpuCs.Text.TextEditor Note = new("") { Multiline = true };

    public void Ask(BAct what)
    {
        Asking = what;
        Invalidate();
    }

    protected override void Render(Ui<BMsg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        ui.Shortcut(Keys.S, KeyModifiers.Ctrl, new BMsg(BAct.Save));
        using (ui.MenuBar().Key(1).Begin())
            for (int m = 0; m < Titles.Length; m++)
                using (ui.MenuTitle(Menu == m, new BMsg(Menu == m ? BAct.CloseMenu : BAct.OpenMenu, m), Titles[m]).Key(m).Begin())
                    if (Menu == m) MenuOf(ui, m);

        using (ui.Row().Key(2).Padding(12).Gap(12).AlignItems(Align.Center).Begin())
        {
            ui.Button(new BMsg(BAct.Behind), "Behind").Key(1);
            using (ui.Segmented().Key(2).Label("View").Begin())
                for (int v = 0; v < Views.Length; v++)
                    ui.Segment(View == v, new BMsg(BAct.View, v), Views[v]).Key(v);
            ui.Button(new BMsg(BAct.Behind, 1), "After").Key(3);
        }

        switch (Asking)
        {
            case BAct.About:
                ui.MessageBox("About", "A test of dialogs.", new BMsg(BAct.Close)).Key(3);
                break;
            case BAct.Confirm:
                ui.Confirm("Save changes?", "The document has changes.", "Save", new BMsg(BAct.Save), new BMsg(BAct.Close)).Key(3);
                break;
            case BAct.Note:
                using (ui.Dialog().Key(3).OnDismiss(new BMsg(BAct.Close)).Label("Note").Begin())
                {
                    ui.DialogTitle("Note");
                    ui.TextField(Note).Key(1).Height(80).Label("Text");
                    using (ui.Row().Key(2).Gap(8).Begin())
                    {
                        ui.Button(new BMsg(BAct.Save), "Add", ButtonKind.Primary).Key(1).Default();
                        ui.Button(new BMsg(BAct.Close), "Cancel").Key(2);
                    }
                }
                break;
            case BAct.Discard:
                ui.Confirm("Discard changes?", "They will be lost.", "Discard", new BMsg(BAct.Discard), new BMsg(BAct.Close),
                    ButtonKind.Destructive).Key(3);
                break;
        }
    }

    private void MenuOf(Ui<BMsg> ui, int m)
    {
        using (ui.Menu().OnDismiss(new BMsg(BAct.CloseMenu)).Begin())
        {
            switch (m)
            {
                case 0:
                    ui.MenuItem(new BMsg(BAct.New), "New", new KeyChord(Keys.N, KeyModifiers.Ctrl)).Key(1);
                    ui.MenuItem(new BMsg(BAct.Save), "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl)).Key(2);
                    ui.MenuSeparator();
                    ui.MenuItem(new BMsg(BAct.Quit), "Quit").Key(3);
                    break;
                case 1:
                    ui.MenuItem(new BMsg(BAct.None), "Undo").Key(1).Disabled();
                    ui.MenuItem(new BMsg(BAct.None, 1), "Redo").Key(2);
                    ui.MenuItem(new BMsg(BAct.None, 2), "Replace").Key(3);
                    ui.MenuItem(new BMsg(BAct.None, 3), "Reformat").Key(4);
                    break;
                case 2:
                    ui.MenuCheck(Wrap, new BMsg(BAct.Wrap), "Wrap").Key(1);
                    using (ui.SubMenu(Sub == 0, new BMsg(Sub == 0 ? BAct.CloseSub : BAct.OpenSub, 0), "Theme").Key(2).Begin())
                        if (Sub == 0)
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new BMsg(BAct.CloseSub)).Begin())
                                for (int t = 0; t < ThemeNames.Length; t++)
                                    ui.MenuCheck(ThemeIndex == t, new BMsg(BAct.Theme, t), ThemeNames[t]).Key(t);
                    ui.MenuItem(new BMsg(BAct.About), "About").Key(3);
                    break;
            }
        }
    }

    protected override void Update(UiContext ui, BMsg m)
    {
        Last = m;
        if (m.Act is not (BAct.OpenMenu or BAct.OpenSub or BAct.CloseSub)) { Menu = -1; Sub = -1; }
        switch (m.Act)
        {
            case BAct.OpenMenu: Menu = m.Arg; Sub = -1; break;
            case BAct.OpenSub: Sub = m.Arg; break;
            case BAct.CloseSub: Sub = -1; break;
            case BAct.New: News++; break;
            case BAct.Save: Saves++; Asking = BAct.None; break;
            case BAct.Quit: Quits++; break;
            case BAct.Wrap: Wrap = !Wrap; break;
            case BAct.Theme: ThemeIndex = m.Arg; break;
            case BAct.About: Asking = BAct.About; break;
            case BAct.View: View = m.Arg; break;
            case BAct.Discard: Discards++; Asking = BAct.None; break;
            case BAct.Close: Closes++; Asking = BAct.None; break;
            case BAct.Behind: Behinds++; break;
        }
    }
}

internal static class M20
{
    public static HeadlessHost Open(BarApp app, FontLibrary fonts, float scale = 1) =>
        new(app, new HeadlessOptions { Width = BarApp.Width, Height = BarApp.Height, Scale = scale, Fonts = fonts });

    public static void ClickOn(HeadlessHost host, SemanticNode n) =>
        host.Click(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);

    public static void MoveOver(HeadlessHost host, SemanticNode n) =>
        host.PointerMove(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);

    public static string Focused(HeadlessHost host)
    {
        foreach (SemanticNode n in host.Semantics())
            if (n.Is(SemanticState.Focused)) return n.Name;
        return "";
    }

    public static bool Has(HeadlessHost host, string name, Role role)
    {
        foreach (SemanticNode n in host.Semantics())
            if (n.Role == role && n.Name == name) return true;
        return false;
    }
}

public class MenuBarTests
{
    [Test]
    public async Task TheBarReadsAsAMenuBarOfTitlesThatOpenMenus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        string dump = host.Dump();
        await Assert.That(dump).Contains("menubar");
        SemanticNode file = host.Find("File", Role.MenuItem);
        await Assert.That(file.Is(SemanticState.Expandable)).IsTrue();
        await Assert.That(file.Is(SemanticState.Expanded)).IsFalse();

        M20.ClickOn(host, file);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(0);
        await Assert.That(host.Find("File", Role.MenuItem).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(M20.Has(host, "New", Role.MenuItem)).IsTrue();

        // The chord shows in the row, named as it is typed.
        await Assert.That(host.Dump()).Contains("Ctrl+N");

        // Clicking the open title closes it again.
        M20.ClickOn(host, host.Find("File", Role.MenuItem));
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(-1);
    }

    [Test]
    public async Task MovingAlongTheBarWithAMenuOpenOpensTheOthers()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        SemanticNode file = host.Find("File", Role.MenuItem), edit = host.Find("Edit", Role.MenuItem), view = host.Find("View", Role.MenuItem);

        // With nothing open, resting on a title opens nothing.
        M20.MoveOver(host, edit);
        host.Advance(0.5);
        await Assert.That(app.Menu).IsEqualTo(-1);

        M20.ClickOn(host, file);
        host.Settle();
        M20.MoveOver(host, edit);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(1);
        M20.MoveOver(host, view);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(2);

        // A press outside closes it; the press doesn't reach the button under it.
        SemanticNode behind = host.Find("Behind", Role.Button);
        M20.ClickOn(host, behind);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(-1);
        await Assert.That(app.Behinds).IsEqualTo(0);
    }

    [Test]
    public async Task PickingAnItemSendsItsMessageAndAChecksToggles()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        M20.ClickOn(host, host.Find("File", Role.MenuItem));
        host.Settle();
        M20.ClickOn(host, host.Find("Save", Role.MenuItem));
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(app.Menu).IsEqualTo(-1);

        M20.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        SemanticNode wrap = host.Find("Wrap", Role.CheckMenuItem);
        await Assert.That(wrap.Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Dump()).Contains("checked");
        M20.ClickOn(host, wrap);
        host.Settle();
        await Assert.That(app.Wrap).IsFalse();

        M20.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        await Assert.That(host.Find("Wrap", Role.CheckMenuItem).Is(SemanticState.Checked)).IsFalse();
    }

    [Test]
    public async Task ASubmenuOpensAfterARestAndAPressInItsParentStillPicks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        M20.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        SemanticNode theme = host.Find("Theme", Role.MenuItem);
        await Assert.That(theme.Is(SemanticState.Expandable)).IsTrue();

        // Passing over Theme on the way somewhere else opens nothing.
        M20.MoveOver(host, theme);
        host.Advance(0.1);
        M20.MoveOver(host, host.Find("About", Role.MenuItem));
        host.Advance(0.5);
        await Assert.That(app.Sub).IsEqualTo(-1);

        // Resting on it does.
        M20.MoveOver(host, theme);
        host.Advance(0.1);
        await Assert.That(app.Sub).IsEqualTo(-1);
        host.Advance(0.2);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        await Assert.That(host.Find("Theme", Role.MenuItem).Is(SemanticState.Expanded)).IsTrue();

        // Picking in the submenu closes both.
        M20.ClickOn(host, host.Find("Dark", Role.CheckMenuItem));
        host.Settle();
        await Assert.That(app.ThemeIndex).IsEqualTo(2);
        await Assert.That(app.Menu).IsEqualTo(-1);

        // With the submenu open, a press on an item of the parent menu picks it.
        M20.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        M20.MoveOver(host, host.Find("Theme", Role.MenuItem));
        host.Advance(0.4);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        M20.ClickOn(host, host.Find("Wrap", Role.CheckMenuItem));
        host.Settle();
        await Assert.That(app.Wrap).IsFalse();
        await Assert.That(app.Menu).IsEqualTo(-1);
    }

    [Test]
    public async Task F10AndTheArrowsWorkTheBarFromTheKeyboard()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("");

        host.Key(Keys.F10);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("File");
        await Assert.That(app.Menu).IsEqualTo(-1);
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Edit");
        host.Key(Keys.Left);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("View"); // wraps

        // Down opens the menu and focuses its first item.
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(2);
        await Assert.That(M20.Focused(host)).IsEqualTo("Wrap");

        // Right on a submenu opens it; Left closes it and goes back to its item.
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Theme");
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        await Assert.That(M20.Focused(host)).IsEqualTo("System");
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(-1);
        await Assert.That(M20.Focused(host)).IsEqualTo("Theme");

        // Right on a plain item moves to the next menu along the bar, Left to the one before.
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Wrap");
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(0); // wraps to File
        await Assert.That(M20.Focused(host)).IsEqualTo("New");
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(2);

        // Escape closes the menu and leaves the focus on its title; Escape again leaves the bar.
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(-1);
        await Assert.That(M20.Focused(host)).IsEqualTo("View");

        // Enter on a title opens it too, and Enter on an item picks it.
        host.Key(Keys.Left);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("File");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(0);
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(app.Menu).IsEqualTo(-1);
    }

    [Test]
    public async Task TypingALetterInAMenuMovesToTheItemItStarts()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        host.Key(Keys.F10);
        host.Key(Keys.Right);
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.Menu).IsEqualTo(1);
        await Assert.That(M20.Focused(host)).IsEqualTo("Redo"); // Undo is disabled
        host.Key(Keys.R);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Replace");
        host.Key(Keys.R);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Reformat");
        host.Key(Keys.R);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Redo"); // round again
        host.Key(Keys.Q); // nothing starts with Q: stays
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Redo");
        await Assert.That(app.Menu).IsEqualTo(1);
    }

    [Test]
    public async Task WindowShortcutsStillWorkWithTheMenusClosed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        host.Key(Keys.S, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(1);
    }

    [Test]
    public async Task AnOpenMenuIsIdle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        M20.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        M20.MoveOver(host, host.Find("Theme", Role.MenuItem));
        host.Advance(0.4);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        int frames = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task AMenuWithASubmenuMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp { Theme = dark ? Theme.Dark : Theme.Light, Menu = 2, Sub = 0 };
        using HeadlessHost host = M20.Open(app, fonts, scale);
        host.Settle();
        M20.MoveOver(host, host.Find("Dark", Role.CheckMenuItem));
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"menubar-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersSeeAMenuBarMenusAndADialog()
    {
        if (!OperatingSystem.IsLinux()) Skip.Test("AT-SPI is Linux only");
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new BarApp(), new HeadlessOptions
        {
            Width = BarApp.Width, Height = BarApp.Height, Fonts = fonts, Render = false, Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "menus");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    /// <summary>Under NativeAOT: across the bar, into a submenu, picking, and through a dialog allocate nothing once warm.</summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task MenusAndDialogsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        SemanticNode file = host.Find("File", Role.MenuItem), edit = host.Find("Edit", Role.MenuItem), view = host.Find("View", Role.MenuItem);
        SemanticNode split = host.Find("Split", Role.RadioButton), editSeg = host.Find("Edit", Role.RadioButton);
        void At(SemanticNode n) => host.PointerMove(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);
        void Press(SemanticNode n) => host.Click(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);
        void Round()
        {
            Press(file);
            host.Settle();
            At(edit);
            host.Settle();
            At(view);
            host.Settle();
            host.Key(Keys.Down);
            host.Key(Keys.Down);
            host.Key(Keys.Right);   // Theme's submenu
            host.Settle();
            host.Key(Keys.Down);
            host.Key(Keys.Enter);   // Light
            host.Settle();
            host.Key(Keys.F10);
            host.Key(Keys.Right);
            host.Key(Keys.Down);    // Edit's menu
            host.Key(Keys.R);
            host.Key(Keys.Escape);
            host.Key(Keys.Escape);
            host.Settle();
            app.Ask(BAct.Discard);
            host.Settle();
            host.Key(Keys.Tab);
            host.Key(Keys.Tab);
            host.Key(Keys.Escape);
            host.Settle();
            Press(split);
            host.Settle();
            host.Key(Keys.Home);
            host.Settle();
            Press(editSeg);
            host.Settle();
        }
        // Each open dialog and menu brings new nodes, so pools take some rounds to reach their size: about 10 KB in
        // rounds 6 to 20, then nothing (checked over 60 more).
        for (int i = 0; i < 20; i++) Round();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) Round();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.ThemeIndex).IsEqualTo(1);
        await Assert.That(app.Closes).IsEqualTo(40);
        await Assert.That(app.Menu).IsEqualTo(-1);
        await Allocations.AssertNone(bytes);
    }
}
