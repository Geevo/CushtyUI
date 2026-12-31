using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// A window's menu bar read from its semantic tree, as the Mac's menu bar shows it: the titles, each menu's items read
// by opening it and closing it again, and an item chosen by opening to it. Runs anywhere: it is the tree's.
public class MenuHarvestTests
{
    private static (MenuHarvest Harvest, int Root) Harvest(HeadlessHost host)
    {
        var tree = (ISemanticTree)host.WindowActions;
        int root = tree.GetSemantics().First(node => node.Parent < 0).VisualId;
        return (new MenuHarvest(tree, host.WindowActions), root);
    }

    [Test]
    public async Task AMenuIsReadByOpeningItAndClosingItAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = BarApp.Width, Height = BarApp.Height, Fonts = fonts, Render = false });
        host.Settle();
        (MenuHarvest harvest, int root) = Harvest(host);

        await Assert.That(string.Join(",", harvest.Titles(root))).IsEqualTo("File,Edit,View");

        List<SystemMenuItem> file = harvest.Items(root, [0]);
        await Assert.That(string.Join(",", file.Select(item => item.Name))).IsEqualTo("New,Save,Quit");
        await Assert.That(file[1].Shortcut).IsEqualTo(new KeyChord(Keys.S, KeyModifiers.Ctrl));
        await Assert.That(app.OpenMenu).IsEqualTo(-1);

        List<SystemMenuItem> edit = harvest.Items(root, [1]);
        await Assert.That(edit[0].Enabled).IsFalse();
        await Assert.That(edit[1].Enabled).IsTrue();

        List<SystemMenuItem> view = harvest.Items(root, [2]);
        await Assert.That(string.Join(",", view.Select(item => item.Name))).IsEqualTo("Wrap,Theme,About");
        await Assert.That(view[0].Checked).IsTrue();
        await Assert.That(view[1].HasMenu).IsTrue();
        await Assert.That(view[2].HasMenu).IsFalse();

        List<SystemMenuItem> themes = harvest.Items(root, [2, 1]);
        await Assert.That(string.Join(",", themes.Select(item => item.Name))).IsEqualTo("System,Light,Dark");
        await Assert.That(themes[0].Checked).IsTrue();
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Assert.That(app.Sub).IsEqualTo(-1);
    }

    [Test]
    public async Task AnItemIsChosenByOpeningToIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = BarApp.Width, Height = BarApp.Height, Fonts = fonts, Render = false });
        host.Settle();
        (MenuHarvest harvest, int root) = Harvest(host);

        await Assert.That(harvest.Choose(root, [0], 1, "Save")).IsTrue();
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(harvest.Choose(root, [2, 1], 2, "Dark")).IsTrue();
        await Assert.That(app.ThemeIndex).IsEqualTo(2);
        await Assert.That(harvest.Choose(root, [2], 0, "Wrap")).IsTrue();
        await Assert.That(app.Wrap).IsFalse();

        // An item no longer where it was isn't chosen.
        await Assert.That(harvest.Choose(root, [0], 1, "Quit")).IsFalse();
        await Assert.That(app.Quits).IsEqualTo(0);
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Assert.That(app.Sub).IsEqualTo(-1);
    }

    // The titles are read again only when what the bar says changes: a menu opened, a check moved or a theme chosen
    // leaves the number as it was, and reading it allocates nothing.
    [Test, NotInParallel] // allocation counters
    public async Task TheBarsSignatureChangesOnlyWithItsTitles()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = BarApp.Width, Height = BarApp.Height, Fonts = fonts, Render = false });
        host.Settle();
        ISemanticTree tree = app.SemanticTree!;
        long closed = tree.MenuBarSignature;
        await Assert.That(closed).IsNotEqualTo(0L);

        (MenuHarvest harvest, int root) = Harvest(host);
        await Assert.That(harvest.Choose(root, [2, 1], 2, "Dark")).IsTrue();
        app.OpenMenu = 2;
        app.Invalidate();
        host.Settle();
        await Assert.That(tree.MenuBarSignature).IsEqualTo(closed);

        long read = 0;
        for (int warm = 0; warm < 3; warm++)
        {
            read ^= tree.MenuBarSignature;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int time = 0; time < 100; time++)
        {
            read ^= tree.MenuBarSignature;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0L);

        var noBar = new SettingsApp();
        using var settings = new HeadlessHost(noBar,
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });
        settings.Settle();
        await Assert.That(noBar.SemanticTree!.MenuBarSignature).IsEqualTo(0L);
    }

    // Where the system shows the bar (a Mac's menu bar), the window gives it no room and draws nothing of it, and its
    // menus are read as before. The setting is the process's, so the test runs alone and puts it back.
    [Test, NotInParallel]
    public async Task ABarTheSystemShowsTakesNoRoomAndIsStillRead()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        UiContext.SystemMenuBar = true;
        try
        {
            var app = new BarApp();
            using var host = new HeadlessHost(app,
                new HeadlessOptions { Width = BarApp.Width, Height = BarApp.Height, Fonts = fonts });
            host.Settle();
            SemanticNode bar = ((ISemanticTree)host.WindowActions).GetSemantics()
                .First(node => node.Role == Role.MenuBar);
            await Assert.That(bar.Bounds.Width * bar.Bounds.Height).IsEqualTo(0f);
            await Assert.That(host.Find("File", Role.MenuItem).Is(SemanticState.Visible)).IsFalse();
            await Assert.That(host.Find("Behind", Role.Button).Bounds.Y).IsLessThan(20f);

            (MenuHarvest harvest, int root) = Harvest(host);
            await Assert.That(string.Join(",", harvest.Titles(root))).IsEqualTo("File,Edit,View");
            List<SystemMenuItem> file = harvest.Items(root, [0]);
            await Assert.That(string.Join(",", file.Select(item => item.Name))).IsEqualTo("New,Save,Quit");
            await Assert.That(harvest.Choose(root, [0], 1, "Save")).IsTrue();
            await Assert.That(app.Saves).IsEqualTo(1);
        }
        finally
        {
            UiContext.SystemMenuBar = false;
        }
    }
}
