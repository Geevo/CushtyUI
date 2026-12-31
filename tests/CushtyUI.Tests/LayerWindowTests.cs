using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Platform.Wayland;

namespace CushtyUI.Tests;

// A window that is part of the desktop (WindowOptions.Layer): what the platform is asked for, and what the app sees of
// it. What needs a compositor was tried in a headless Sway by hand.
public class LayerWindowTests
{
    // Public for the code TUnit writes from [Arguments].
    public const LayerEdges Along = LayerEdges.Top | LayerEdges.Left | LayerEdges.Right;
    public const LayerEdges Down = LayerEdges.Left | LayerEdges.Top | LayerEdges.Bottom;

    private sealed class EmptyApp : App<SubMsg>
    {
        public AppWindow Own => Window;

        protected override void Render() => Text("panel");

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    // A size of 0 between edges it isn't held to is a protocol error, which ends the app's connection.
    [Test]
    [Arguments(0, 36, Along, SizeToContent.None, true, false)]
    [Arguments(600, 36, Along, SizeToContent.None, false, false)]
    [Arguments(0, 36, LayerEdges.Top, SizeToContent.None, false, false)]
    [Arguments(0, 36, LayerEdges.Top | LayerEdges.Left, SizeToContent.None, false, false)]
    [Arguments(48, 0, Down, SizeToContent.None, false, true)]
    [Arguments(0, 0, Along | Down, SizeToContent.None, true, true)]
    [Arguments(0, 0, Along, SizeToContent.Height, true, false)]
    [Arguments(0, 36, Along, SizeToContent.Width, false, false)]
    [Arguments(0, 0, LayerEdges.None, SizeToContent.None, false, false)]
    public async Task TheScreenGivesTheSizeOnlyBetweenTwoEdgesItIsHeldTo(
        int width, int height, LayerEdges edges, SizeToContent fits, bool across, bool down)
    {
        var options = new WindowOptions
        {
            Width = width,
            Height = height,
            SizeToContent = fits,
            Layer = new LayerOptions { Edges = edges },
        };
        LayerRequest? request = options.LayerRequest;
        await Assert.That(request!.StretchesAcross).IsEqualTo(across);
        await Assert.That(request.StretchesDown).IsEqualTo(down);
    }

    // The main window's default size was filled in first, so a panel with no width opened at 960 px, not edge to edge.
    [Test]
    public async Task TheMainWindowsDefaultSizeLeavesTheScreensSideToIt()
    {
        var panel = new WindowOptions { Height = 36, Layer = new LayerOptions { Edges = Along } };
        WindowOptions main = DesktopHost.MainWindowOf(panel);
        await Assert.That((main.Width, main.Height)).IsEqualTo((0, 36));
        await Assert.That(main.LayerRequest!.StretchesAcross).IsTrue();

        WindowOptions ordinary = DesktopHost.MainWindowOf(new WindowOptions());
        await Assert.That((ordinary.Width, ordinary.Height)).IsEqualTo((960, 640));
    }

    [Test]
    public async Task AnOrdinaryWindowAsksForNoLayer()
    {
        await Assert.That(new WindowOptions().LayerRequest).IsNull();
    }

    // on_demand is an error on a compositor whose layer-shell is older than it.
    [Test]
    [Arguments(LayerKeyboard.Never, 4u, 0u), Arguments(LayerKeyboard.Always, 1u, 1u)]
    [Arguments(LayerKeyboard.WhenClicked, 4u, 2u), Arguments(LayerKeyboard.WhenClicked, 3u, 0u)]
    public async Task TheKeyboardIsAskedForAsTheCompositorsVersionAllows(
        LayerKeyboard keyboard, uint version, uint sent)
    {
        await Assert.That(WaylandWindow.KeyboardOf(keyboard, version)).IsEqualTo(sent);
    }

    // The protocol takes them as CSS does, top first, and not in LayerMargin's order.
    [Test]
    public async Task MarginsAreSentInTheProtocolsOrder()
    {
        var each = new LayerMargin(Left: 1, Top: 2, Right: 3, Bottom: 4);
        await Assert.That(WaylandWindow.MarginsOf(each)).IsEqualTo((2, 3, 4, 1));
        await Assert.That(WaylandWindow.MarginsOf(8)).IsEqualTo((8, 8, 8, 8));
    }

    // The numbers go to the compositor as they are.
    [Test]
    [Arguments(DesktopLayer.Background, 0), Arguments(DesktopLayer.Bottom, 1)]
    [Arguments(DesktopLayer.Top, 2), Arguments(DesktopLayer.Overlay, 3)]
    public async Task ALayerHasTheProtocolsNumber(DesktopLayer layer, int number)
    {
        await Assert.That((int)layer).IsEqualTo(number);
    }

    [Test]
    [Arguments(LayerEdges.Top, 1), Arguments(LayerEdges.Bottom, 2)]
    [Arguments(LayerEdges.Left, 4), Arguments(LayerEdges.Right, 8)]
    public async Task AnEdgeHasTheProtocolsNumber(LayerEdges edge, int number)
    {
        await Assert.That((int)edge).IsEqualTo(number);
    }

    [Test]
    public async Task AWindowIsALayerOnlyWhereTheSystemMadeItOne()
    {
        var app = new EmptyApp();
        var window = new WindowOptions
        {
            Width = 800,
            Height = 36,
            Frame = WindowFrame.Custom,
            Layer = new LayerOptions { Edges = Along },
        };
        using var host = new HeadlessHost(app, new HeadlessOptions { Window = window, Render = false });
        host.Settle();
        await Assert.That(app.Own.IsLayer).IsFalse();
        await Assert.That(app.Own.Frame).IsEqualTo(WindowFrame.Custom); // an ordinary window, as its options say

        host.WindowControls.IsLayer = true;
        await Assert.That(app.Own.IsLayer).IsTrue();
        await Assert.That(app.Own.Frame).IsEqualTo(WindowFrame.None);
    }
}
