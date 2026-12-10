using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Avatars of each look in colours that don't read as they are, and a sidebar of three folders, one with a count.
internal sealed partial class AvatarAndSidebarApp : ComponentApp
{
    private static readonly string[] Folders = ["Inbox", "Starred", "Archive"];
    private static readonly VectorPath Square = VectorPath.Parse("M4 4h16v16H4z");
    public int Folder;
    public bool Rail;

    protected override void Render()
    {
        Root.Pad(16).Gap(12);
        using (Row().Gap(8).ItemsCenter())
        {
            Avatar("Ada Lovelace", ColorF.FromRgb(0xFACC15), size: 40);
            Avatar("Maya", ColorF.FromRgb(0x6366F1));
            Avatar(" grace  hopper ", ColorF.FromRgb(0xFACC15), look: AvatarLook.Soft);
            Avatar("", ColorF.FromRgb(0x14A894), label: "No name");
        }

        using (Tabs(Rail ? TabLook.Rail : TabLook.Sidebar, label: "Folders").Width(Rail ? 64 : 200))
        {
            for (int folder = 0; folder < Folders.Length; folder++)
            {
                string name = Folders[folder];
                int count = folder == 0 ? 2577 : 0;
                Tab(name, folder == Folder, PickCommand(folder), Square, count, id: name)
                    .Tooltip(Rail ? name : null);
            }
        }
    }

    [Command]
    private void Pick(int folder) => Folder = folder;
}

public class AvatarAndSidebarTests
{
    // An avatar is an image named for its person, its initials worked out from the name and readable on any colour.
    // A sidebar's tab has its count after its label; on a rail it is its icon alone, still named, and Down moves on.
    [Test]
    public async Task AnAvatarReadsOnAnyColourAndASidebarTabCarriesItsCount()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AvatarAndSidebarApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));

        SemanticNode ada = host.Find("Ada Lovelace", Role.Image);
        await Assert.That(ada.Bounds.Width).IsEqualTo(40);
        await Assert.That(host.Find("Maya", Role.Image).Bounds.Width).IsEqualTo(32);
        await Assert.That(host.Find("grace  hopper", Role.Image).Bounds.Width).IsEqualTo(32);
        string tree = host.ElementDump(parts: true);
        foreach (string initials in (string[])["\"AL\"", "\"MA\"", "\"GH\""])
        {
            await Assert.That(tree).Contains(initials);
        }

        await Assert.That(host.Find("Inbox", Role.Tab).Is(SemanticState.Selected)).IsTrue();
        await Assert.That(tree).Contains("\"2,577\"");
        host.Click("Starred", Role.Tab);
        host.Settle();
        await Assert.That(app.Folder).IsEqualTo(1);
        await Assert.That(host.Find("Starred", Role.Tab).Is(SemanticState.Selected)).IsTrue();
        await Assert.That(host.Find("Inbox", Role.Tab).Is(SemanticState.Selected)).IsFalse();

        app.Rail = true;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));
        await Assert.That(host.ElementDump(parts: true)).DoesNotContain("\"2,577\"");
        await Assert.That(host.ElementDump()).Contains("Tab 'Archive' [16,140 64x34] clickable  :34  +1 part")
            .Because("a rail's tab is its icon alone, its label its name");
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.Folder).IsEqualTo(2).Because("a rail is a tab list, Down selecting the next");
    }
}
