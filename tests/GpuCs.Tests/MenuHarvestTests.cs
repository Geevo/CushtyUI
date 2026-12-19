using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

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

        List<HarvestedItem> file = harvest.Items(root, [0]);
        await Assert.That(string.Join(",", file.Select(item => item.Name))).IsEqualTo("New,Save,Quit");
        await Assert.That(file[1].Shortcut).IsEqualTo(new KeyChord(Keys.S, KeyModifiers.Ctrl));
        await Assert.That(app.OpenMenu).IsEqualTo(-1);

        List<HarvestedItem> edit = harvest.Items(root, [1]);
        await Assert.That(edit[0].Enabled).IsFalse();
        await Assert.That(edit[1].Enabled).IsTrue();

        List<HarvestedItem> view = harvest.Items(root, [2]);
        await Assert.That(string.Join(",", view.Select(item => item.Name))).IsEqualTo("Wrap,Theme,About");
        await Assert.That(view[0].Checked).IsTrue();
        await Assert.That(view[1].HasMenu).IsTrue();
        await Assert.That(view[2].HasMenu).IsFalse();

        List<HarvestedItem> themes = harvest.Items(root, [2, 1]);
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
}
