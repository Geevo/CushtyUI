using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A drawer of two links beside a page with a field, its button in a bar above, as an app's sidebar is.
internal sealed partial class DrawerApp : App
{
    public readonly DrawerState Places = new(width: 200, overlayBelow: 600);
    private readonly TextEditor _note = new();

    protected override void Render()
    {
        using (Row().FillWidth().Height(40).ItemsCenter().PadX(8))
        {
            DrawerButton(Places, ToggleCommand);
        }

        using (Drawer(Places, ToggleCommand))
        {
            using (Column(label: "Places").Pad(8).Gap(4))
            {
                Button("Home", ToggleCommand);
                Button("Away", ToggleCommand);
            }

            using (Content("Page").Pad(16))
            {
                TextField(_note, "Note", label: "Note").FillWidth();
            }
        }
    }

    [Command]
    private void Toggle() => Places.Toggle();
}

public class DrawerTests
{
    private static bool Shown(HeadlessHost host, string name) =>
        host.Semantics().Any(node => node.Name == name);

    // Wide, the drawer is beside the page: its button reads expanded, and closing it gives the page its room and takes
    // the drawer out of reach, on a spring; Ctrl+B opens it again, the page narrowing back.
    [Test]
    public async Task BesideThePageItClosesOnASpringAndTheButtonSaysSo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DrawerApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));
        SemanticNode button = host.Find("Sidebar", Role.Button);
        await Assert.That(button.Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(button.Shortcut).IsEqualTo(new KeyChord(Keys.B, KeyModifiers.Ctrl));
        await Assert.That(host.Find("Page").Bounds.X).IsEqualTo(200);

        host.Click("Sidebar", Role.Button);
        host.Advance(0.05);
        float midway = host.Find("Page").Bounds.X;
        await Assert.That(midway).IsGreaterThan(0).And.IsLessThan(200).Because("the page widens on a spring");
        host.Settle();
        await Assert.That(host.Find("Page").Bounds.X).IsEqualTo(0);
        await Assert.That(host.Find("Page").Bounds.Width).IsEqualTo(800);
        await Assert.That(Shown(host, "Home")).IsFalse().Because("a closed drawer is out of reach");
        await Assert.That(host.Find("Sidebar", Role.Button).Is(SemanticState.Expanded)).IsFalse();
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));

        host.Key(Keys.B, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Places.Open).IsTrue();
        await Assert.That(host.Find("Page").Bounds.X).IsEqualTo(200);
        await Assert.That(Shown(host, "Home")).IsTrue();
    }

    // Narrow, it starts closed and opens over the page, which keeps its room and is out of reach meanwhile; the shade
    // and Escape close it. The wide window's choice comes back as the window widens.
    [Test]
    public async Task NarrowItOpensOverThePageAndTheShadeOrEscapeClosesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DrawerApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Places.Overlay).IsTrue();
        await Assert.That(app.Places.Open).IsFalse();
        await Assert.That(Shown(host, "Home")).IsFalse();
        await Assert.That(host.Find("Page").Bounds.Width).IsEqualTo(500);
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));

        host.Click("Sidebar", Role.Button);
        host.Settle();
        await Assert.That(Shown(host, "Home")).IsTrue();
        await Assert.That(host.Find("Home", Role.Button).Bounds.X).IsLessThan(200);
        await Assert.That(Shown(host, "Note")).IsFalse().Because("the page is out of reach under the drawer");
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));

        host.Click(400, 200); // the shade
        host.Settle();
        await Assert.That(app.Places.Open).IsFalse();
        await Assert.That(Shown(host, "Note")).IsTrue();
        await Assert.That(host.Find("Page").Bounds.Width).IsEqualTo(500).Because("over the page, the page kept it all");

        host.Click("Sidebar", Role.Button);
        host.Settle();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Places.Open).IsFalse();

        host.Click("Sidebar", Role.Button);
        host.Settle();
        host.Resize(800, 400);
        host.Settle();
        await Assert.That(app.Places.Overlay).IsFalse();
        await Assert.That(app.Places.Open).IsTrue().Because("wide, the drawer is as it was left there");
        await Assert.That(host.Find("Page").Bounds.X).IsEqualTo(200);
        host.Resize(500, 400);
        host.Settle();
        await Assert.That(app.Places.Open).IsFalse().Because("narrowed, it starts closed");
    }

    // A panel's view with a dialog after its column: the dialog was taken for the page, and the page for the panel.
    [Test]
    public async Task ADialogAPanelOpensLeavesThePageItsRoom()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new DrawerDialogApp(), new HeadlessOptions { Width = 700, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Find("Sure?").Name).IsEqualTo("Sure?");
        await Assert.That(host.Find("Page").Bounds.Width).IsEqualTo(700);
        await Assert.That(host.Check().Any(problem => problem.Code == "lacks-child")).IsFalse();
    }

    [Test]
    public async Task CheckSaysADrawerLacksItsPage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new DrawerAloneApp(), new HeadlessOptions { Width = 700, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        ElementProblem[] problems = [.. host.Check()];
        Console.WriteLine(string.Join('\n', problems.Select(problem => problem.ToString())));
        ElementProblem lacks = problems.Single(problem => problem.Code == "lacks-child");
        await Assert.That(lacks.ToString()).Contains("lacks a page");
        await Assert.That(lacks.SourceFile).EndsWith("DrawerTests.cs");
    }
}

// The page after the drawer rather than in it: what is easily written first.
internal sealed partial class DrawerAloneApp : App
{
    private readonly DrawerState _places = new(width: 200);

    protected override void Render()
    {
        using (Row().Grow())
        {
            using (Drawer(_places, ToggleCommand))
            {
                using (Column(label: "Places").Pad(8))
                {
                    Text("Home");
                }
            }

            using (Content("Page"))
            {
                Text("The page");
            }
        }
    }

    [Command]
    private void Toggle() => _places.Toggle();
}

internal sealed partial class DrawerDialogApp : App
{
    private readonly DrawerState _places = new(width: 200, overlayBelow: 800);

    protected override void Render()
    {
        using (Drawer(_places, ToggleCommand))
        {
            using (Column(label: "Places").Pad(8))
            {
                Text("Home");
            }

            using (Dialog(label: "Sure?"))
            {
                Text("Really?");
            }

            using (Content("Page"))
            {
                Text("The page");
            }
        }
    }

    [Command]
    private void Toggle() => _places.Toggle();
}
