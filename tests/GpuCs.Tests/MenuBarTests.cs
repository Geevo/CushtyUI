using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class MenuBarTests
{
    [Test]
    public async Task TheBarReadsAsAMenuBarOfTitlesThatOpenMenus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        string dump = host.Dump();
        await Assert.That(dump).Contains("menubar");
        SemanticNode file = host.Find("File", Role.MenuItem);
        await Assert.That(file.Is(SemanticState.Expandable)).IsTrue();
        await Assert.That(file.Is(SemanticState.Expanded)).IsFalse();

        MenuBarHost.ClickOn(host, file);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(0);
        await Assert.That(host.Find("File", Role.MenuItem).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(MenuBarHost.Has(host, "New", Role.MenuItem)).IsTrue();

        // The chord shows in the row, named as it is typed.
        await Assert.That(host.Dump()).Contains("Ctrl+N");

        // Clicking the open title closes it again.
        MenuBarHost.ClickOn(host, host.Find("File", Role.MenuItem));
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
    }

    [Test]
    public async Task MovingAlongTheBarWithAMenuOpenOpensTheOthers()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        SemanticNode file = host.Find("File", Role.MenuItem), edit = host.Find("Edit", Role.MenuItem),
            view = host.Find("View", Role.MenuItem);

        // With nothing open, resting on a title opens nothing.
        MenuBarHost.MoveOver(host, edit);
        host.Advance(0.5);
        await Assert.That(app.OpenMenu).IsEqualTo(-1);

        MenuBarHost.ClickOn(host, file);
        host.Settle();
        MenuBarHost.MoveOver(host, edit);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(1);
        MenuBarHost.MoveOver(host, view);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(2);

        // A press outside closes it; the press doesn't reach the button under it.
        SemanticNode behind = host.Find("Behind", Role.Button);
        MenuBarHost.ClickOn(host, behind);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Assert.That(app.Behinds).IsEqualTo(0);
    }

    // A right click outside a menu bar's menu (View's, clear of the button) closes it, and on Windows goes on to
    // what's under it, opening that element's context menu in the same click, as Windows' own menus and Chrome do
    // there; elsewhere it only closes it. A left click outside only closes it on both, or a title pressed would open
    // its menu again.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARightClickOutsideAMenuGoesOnToWhatsUnderItOnWindows(bool goesOn)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp { RightClickGoesOnPastMenus = goesOn };
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        SemanticNode behind = host.Find("Behind", Role.Button);
        float x = behind.Bounds.X + behind.Bounds.Width / 2, y = behind.Bounds.Y + behind.Bounds.Height / 2;

        MenuBarHost.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(2);
        host.ContextClick(x, y);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Assert.That(app.BehindMenus).IsEqualTo(goesOn ? 1 : 0);
        await Assert.That(app.Behinds).IsEqualTo(0);

        MenuBarHost.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        MenuBarHost.ClickOn(host, behind);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Assert.That(app.Behinds).IsEqualTo(0);
    }

    [Test]
    public async Task PickingAnItemSendsItsMessageAndAChecksToggles()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        MenuBarHost.ClickOn(host, host.Find("File", Role.MenuItem));
        host.Settle();
        MenuBarHost.ClickOn(host, host.Find("Save", Role.MenuItem));
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(app.OpenMenu).IsEqualTo(-1);

        MenuBarHost.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        SemanticNode wrap = host.Find("Wrap", Role.CheckMenuItem);
        await Assert.That(wrap.Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Dump()).Contains("checked");
        MenuBarHost.ClickOn(host, wrap);
        host.Settle();
        await Assert.That(app.Wrap).IsFalse();

        MenuBarHost.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        await Assert.That(host.Find("Wrap", Role.CheckMenuItem).Is(SemanticState.Checked)).IsFalse();
    }

    [Test]
    public async Task ASubmenuOpensAfterARestAndAPressInItsParentStillPicks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        MenuBarHost.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        SemanticNode theme = host.Find("Theme", Role.MenuItem);
        await Assert.That(theme.Is(SemanticState.Expandable)).IsTrue();

        // Passing over Theme on the way somewhere else opens nothing.
        MenuBarHost.MoveOver(host, theme);
        host.Advance(0.1);
        MenuBarHost.MoveOver(host, host.Find("About", Role.MenuItem));
        host.Advance(0.5);
        await Assert.That(app.Sub).IsEqualTo(-1);

        // Resting on it does.
        MenuBarHost.MoveOver(host, theme);
        host.Advance(0.1);
        await Assert.That(app.Sub).IsEqualTo(-1);
        host.Advance(0.2);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        await Assert.That(host.Find("Theme", Role.MenuItem).Is(SemanticState.Expanded)).IsTrue();

        // Picking in the submenu closes both.
        MenuBarHost.ClickOn(host, host.Find("Dark", Role.CheckMenuItem));
        host.Settle();
        await Assert.That(app.ThemeIndex).IsEqualTo(2);
        await Assert.That(app.OpenMenu).IsEqualTo(-1);

        // With the submenu open, a press on an item of the parent menu picks it.
        MenuBarHost.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        MenuBarHost.MoveOver(host, host.Find("Theme", Role.MenuItem));
        host.Advance(0.4);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        MenuBarHost.ClickOn(host, host.Find("Wrap", Role.CheckMenuItem));
        host.Settle();
        await Assert.That(app.Wrap).IsFalse();
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
    }

    [Test]
    public async Task F10AndTheArrowsWorkTheBarFromTheKeyboard()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("");

        host.Key(Keys.F10);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("File");
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Edit");
        host.Key(Keys.Left);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("View"); // wraps

        // Down opens the menu and focuses its first item.
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(2);
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Wrap");

        // Right on a submenu opens it; Left closes it and goes back to its item.
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Theme");
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(0);
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("System");
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(app.Sub).IsEqualTo(-1);
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Theme");

        // Right on a plain item moves to the next menu along the bar, Left to the one before.
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Wrap");
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(0); // wraps to File
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("New");
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(2);

        // Escape closes the menu and leaves the focus on its title; Escape again leaves the bar.
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("View");

        // Enter on a title opens it too, and Enter on an item picks it.
        host.Key(Keys.Left);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("File");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(0);
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
    }

    [Test]
    public async Task TypingALetterInAMenuMovesToTheItemItStarts()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        host.Key(Keys.F10);
        host.Key(Keys.Right);
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.OpenMenu).IsEqualTo(1);
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Redo"); // Undo is disabled
        host.Key(Keys.R);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Replace");
        host.Key(Keys.R);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Reformat");
        host.Key(Keys.R);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Redo"); // round again
        host.Key(Keys.Q); // nothing starts with Q: stays
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Redo");
        await Assert.That(app.OpenMenu).IsEqualTo(1);
    }

    [Test]
    public async Task AnOpenMenuIsIdle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        MenuBarHost.ClickOn(host, host.Find("View", Role.MenuItem));
        host.Settle();
        MenuBarHost.MoveOver(host, host.Find("Theme", Role.MenuItem));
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
        var app = new BarApp { Theme = dark ? Theme.Dark : Theme.Light, OpenMenu = 2, Sub = 0 };
        using HeadlessHost host = MenuBarHost.Open(app, fonts, scale);
        host.Settle();
        MenuBarHost.MoveOver(host, host.Find("Dark", Role.CheckMenuItem));
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"menubar-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersSeeAMenuBarMenusAndADialog()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new BarApp(), new HeadlessOptions
        {
            Width = BarApp.Width,
            Height = BarApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "menus");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    /// <summary>
    /// Under NativeAOT: across the bar, into a submenu, picking, and through a dialog allocate nothing once warm.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task MenusAndDialogsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        SemanticNode file = host.Find("File", Role.MenuItem), edit = host.Find("Edit", Role.MenuItem),
            view = host.Find("View", Role.MenuItem);
        SemanticNode split = host.Find("Split", Role.RadioButton), editSeg = host.Find("Edit", Role.RadioButton);
        void At(SemanticNode node) =>
            host.PointerMove(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);
        void Press(SemanticNode node) =>
            host.Click(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);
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
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.ThemeIndex).IsEqualTo(1);
        await Assert.That(app.Closes).IsEqualTo(40);
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Allocations.AssertNone(bytes);
    }
}
