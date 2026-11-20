using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A sidebar the user widens by dragging its edge and puts back with a double click, as a chat app's does: the edge takes
/// its drag and its double click as named settings, as it takes a click, where they could only be chained on.
/// </summary>
internal sealed partial class SidebarEdgeApp : UiApp
{
    private const float DefaultWidth = 256;
    private readonly PointerDrag _edge = new();
    private float _widthAtPress;

    public float Width { get; private set; } = DefaultWidth;

    [Command]
    private void EdgeMoved()
    {
        if (_edge.Phase == DragPhase.Down)
            _widthAtPress = Width;
        Width = Math.Clamp(_widthAtPress + _edge.Travel.X, 208, 500);
    }

    [Command]
    private void EdgeReset() => Width = DefaultWidth;

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Row(key: 1, fillWidth: true, fillHeight: true))
        {
            ui.Column(key: 2, label: "Sidebar", width: Width, fillHeight: true).Dispose();
            ui.Box(key: 4, grow: true);
            // Last, so it is over both sides of the edge, with a line down its middle while the pointer is on it.
            using (ui.Row(
                key: 3,
                role: Role.Separator,
                label: "Resize the sidebar",
                onDrag: (_edge, EdgeMovedCommand),
                onDoubleClick: EdgeResetCommand,
                absolute: (Width - 8, 0),
                width: 16,
                fillHeight: true,
                justify: Justify.Center))
            {
                ui.Box(key: 5, width: 4, fillHeight: true, fill: new ColorF(1, 0, 0, 1), showOnHover: true);
            }
        }
    }
}

public class DragSettingTests
{
    [Test]
    public async Task AnEdgeTakesItsDragAndDoubleClickAsSettings()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SidebarEdgeApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 900, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        host.DragTo(256, 200, 345, 200);
        host.Settle();
        await Assert.That(app.Width).IsEqualTo(345f);
        await Assert.That(host.Find("Sidebar").Bounds.Width).IsEqualTo(345f);

        RectF edge = host.Find("Resize the sidebar").Bounds;
        float x = edge.X + edge.Width / 2;
        host.Click(x, 200);
        host.Click(x, 200, clicks: 2);
        host.Settle();
        await Assert.That(app.Width).IsEqualTo(256f);
    }

    [Test]
    public async Task AnEdgeTakingADragShowsItsLineWhileThePointerIsOnIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SidebarEdgeApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 900, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(Red(host, 256, 200)).IsFalse();

        host.PointerMove(256, 200);
        host.Advance(0.5);
        await Assert.That(Red(host, 256, 200)).IsTrue();

        host.PointerMove(600, 200);
        host.Advance(0.5);
        await Assert.That(Red(host, 256, 200)).IsFalse();
    }

    private static bool Red(HeadlessHost host, int x, int y)
    {
        Span<byte> pixel = host.Capture().Pixel(x, y);
        return pixel[0] > 128 && pixel[2] < 64;
    }
}
