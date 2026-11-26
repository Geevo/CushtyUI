using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// ui.WindowTitle(text) renames the window from its render, the folder in view, as the system and a screen reader name
// it; a render without it gives the window back its own title. And a mouse's side buttons, and a keyboard's Back and
// Forward keys, are one shortcut a page can take.
public class WindowTitleTests
{
    private sealed class FolderApp : UiApp<SubMsg>
    {
        public string? Folder = "Documents";
        public int Back;
        public int Forward;
        public readonly TextEditor Search = new();

        protected override void Render(Ui<SubMsg> ui)
        {
            if (Folder != null)
            {
                ui.WindowTitle(Folder);
            }

            ui.Shortcut(Keys.BrowserBack, KeyModifiers.None, new SubMsg(1));
            ui.Shortcut(Keys.BrowserForward, KeyModifiers.None, new SubMsg(2));
            ui.TextField(Search, key: 1, label: "Search");
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Back++;
            }
            else
            {
                Forward++;
            }
        }
    }

    private static HeadlessHost Host(FolderApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Title = "Files" });

    [Test]
    public async Task ARenderNamesTheWindowAndAScreenReaderHearsIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FolderApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        await Assert.That(host.Title).IsEqualTo("Documents");
        await Assert.That(host.WindowSemantics()[0].Name).IsEqualTo("Documents");

        app.Folder = "Pictures";
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Title).IsEqualTo("Pictures");
        await Assert.That(host.WindowSemantics()[0].Name).IsEqualTo("Pictures");

        // Rendering again with the same title doesn't rename the window again.
        app.Invalidate();
        host.Settle();
        await Assert.That(string.Join(", ", host.WindowControls.Titles)).IsEqualTo("Documents, Pictures");

        app.Folder = null;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Title).IsEqualTo("Files");
        await Assert.That(host.WindowControls.Titles[^1]).IsEqualTo("Files");
    }

    [Test]
    public async Task ASideButtonIsTheKeyOfTheSameName()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FolderApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        foreach (PointerButton button in new[] { PointerButton.Back, PointerButton.Back, PointerButton.Forward })
        {
            host.Post(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = button, X = 300, Y = 150 });
            host.Post(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = button, X = 300, Y = 150 });
            host.Settle();
        }

        await Assert.That(app.Back).IsEqualTo(2);
        await Assert.That(app.Forward).IsEqualTo(1);

        // A text field with the focus keeps plain keys, but leaves Back and Forward to the page.
        host.Click("Search");
        host.Settle();
        host.Key(Keys.BrowserForward);
        host.Settle();
        await Assert.That(app.Forward).IsEqualTo(2);
        await Assert.That(Keys.Name(Keys.BrowserBack)).IsEqualTo("BrowserBack");
    }
}
