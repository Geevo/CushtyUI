using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public class DocumentTabTests
{
    private readonly record struct TabMsg(bool Close, int Tab);

    private sealed class EditorTabsApp : App<TabMsg>
    {
        public readonly List<string> Names = ["Program.cs", "Readme.md", "Notes.txt"];
        public int Selected;
        public bool Unsaved = true;

        protected override void Render()
        {
            using (Tabs().Label("Documents"))
            {
                for (int tab = 0; tab < Names.Count; tab++)
                {
                    bool unsaved = Unsaved && tab == 1;
                    Tab(Names[tab], tab == Selected, new TabMsg(false, tab), new TabMsg(true, tab), unsaved)
                        .Id(Names[tab]);
                }
            }
        }

        protected override void Update(UiContext ui, TabMsg message)
        {
            if (message.Close)
            {
                Names.RemoveAt(message.Tab);
                Selected = Math.Min(Selected, Names.Count - 1);
            }
            else
            {
                Selected = message.Tab;
            }
        }
    }

    // The name ran out over the next tab and took the close button with it.
    [Test]
    public async Task ATabNarrowerThanItsNameKeepsItsCloseButtonInside()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string Long = "a file with a name longer than any tab has room for.txt";
        var app = new SceneApp(ui =>
        {
            using (ui.Tabs().Label("Documents"))
            {
                ui.Tab(Long, true, Msg.Toggle, Msg.Remove, false).Id(1).MaxWidth(200);
                ui.Tab("two.txt", false, Msg.Toggle, Msg.Remove, false).Id(2);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Fonts = fonts, Render = false });
        host.Settle();
        RectF tab = host.Find(Long, Role.Tab).Bounds;
        RectF close = host.Find($"Close {Long}", Role.Button).Bounds;
        await Assert.That(tab.Width).IsEqualTo(200);
        await Assert.That(close.Right).IsLessThanOrEqualTo(tab.Right);
        await Assert.That(host.Check()).IsEmpty();
    }

    // Segments made below what's shown, or made again there, scrolled the page down to them.
    [Test]
    public async Task APageStaysWhereItIsAsTabsAreMadeBelowTheFold()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int made = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id("page").Size(300, 200).ScrollY())
            {
                ui.Button("Make it again", Msg.Toggle);
                ui.Box().Height(150 + (made * 50)).KeepSize();
                using (ui.Segmented(id: made, label: "Range"))
                {
                    ui.Segment("Day", true, Msg.Toggle);
                    ui.Segment("Week", false, Msg.Toggle);
                }

                ui.Box().Height(600).KeepSize();
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Fonts = fonts, Render = false });
        host.Settle();
        float top = host.Find("Make it again").Bounds.Y;
        made = 1;
        host.Click("Make it again", Role.Button);
        host.Settle();
        await Assert.That(host.Find("Make it again").Bounds.Y).IsEqualTo(top);
    }

    // A tab chosen past the end of its strip still comes into view, in the strip or in what scrolls it sideways.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ATabChosenOutOfViewIsScrolledTo(bool itself)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int chosen = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Size(300, 200))
            {
                ui.Button("Last", Msg.Toggle);
                using (itself ? ui.Row() : ui.Row().ScrollX())
                {
                    using (itself ? ui.Tabs().Label("Files").ScrollX() : ui.Tabs().Label("Files").KeepSize())
                    {
                        for (int tab = 0; tab < 20; tab++)
                        {
                            ui.Tab(ui.Format($"File {tab}"), tab == chosen, Msg.Toggle).Id(tab);
                        }
                    }
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Fonts = fonts, Render = false });
        host.Settle();
        chosen = 19;
        host.Click("Last", Role.Button);
        host.Settle();
        await Assert.That(host.Find("File 19", Role.Tab).Bounds.Right).IsLessThanOrEqualTo(300);
    }

    // How far a part of the window is from being all one colour: a cross or a dot drawn there, or nothing.
    private static int Ink(HeadlessHost host, RectF bounds)
    {
        var capture = host.Capture();
        Span<byte> corner = capture.Pixel((int)bounds.X, (int)bounds.Y);
        byte background = corner[0];
        int most = 0;
        for (int y = (int)bounds.Y; y < (int)bounds.Bottom; y++)
        {
            for (int x = (int)bounds.X; x < (int)bounds.Right; x++)
            {
                most = Math.Max(most, Math.Abs(capture.Pixel(x, y)[0] - background));
            }
        }

        return most;
    }

    // A document's tab has a close button named for it, shown on the selected tab and on another only under the
    // pointer; it closes the tab, and so does a middle click anywhere on the tab. An unsaved one says so.
    [Test]
    public async Task ADocumentTabClosesByItsButtonOrAMiddleClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new EditorTabsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Check()).IsEmpty();
        await Assert.That(host.Find("Close Notes.txt", Role.Button).Bounds.Width).IsGreaterThan(0);
        await Assert.That(host.Find("Readme.md", Role.Tab).Description).IsEqualTo("unsaved");

        RectF selectedClose = host.Find("Close Program.cs", Role.Button).Bounds;
        RectF otherClose = host.Find("Close Notes.txt", Role.Button).Bounds;
        await Assert.That(Ink(host, selectedClose)).IsGreaterThan(60);
        await Assert.That(Ink(host, otherClose)).IsLessThan(20);
        RectF notes = host.Find("Notes.txt", Role.Tab).Bounds;
        host.PointerMove(notes.X + 4, notes.Center.Y);
        host.Advance(0.5);
        await Assert.That(Ink(host, otherClose)).IsGreaterThan(60);

        host.Click("Close Notes.txt", Role.Button);
        host.Settle();
        await Assert.That(string.Join(",", app.Names)).IsEqualTo("Program.cs,Readme.md");
        host.MiddleClick("Readme.md", Role.Tab);
        host.Settle();
        await Assert.That(string.Join(",", app.Names)).IsEqualTo("Program.cs");
        await Assert.That(app.Selected).IsEqualTo(0);
    }
}
