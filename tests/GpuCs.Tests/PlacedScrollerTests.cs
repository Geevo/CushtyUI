using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A scroller placed out of the flow: a panel over a canvas.</summary>
public class PlacedScrollerTests
{
    // It was only as tall as its padding, its rows out of sight. It is its rows' height up to its parent's room.
    [Test]
    [Arguments(Align.Start, 0f, 3, 84f)]
    [Arguments(Align.Start, 0f, 20, 200f)]
    [Arguments(Align.Start, 30f, 20, 170f)]
    [Arguments(Align.End, -30f, 20, 170f)]
    [Arguments(Align.Center, 0f, 20, 200f)]
    public async Task APinnedPanelIsItsContentsHeightUpToItsRoom(Align side, float down, int rows, float height)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column(id: 1).Width(300).Height(200))
            using (ui.Column(id: 2, label: "Panel", role: Role.Group)
                .Pin(Align.End, side, 0, down).Width(100).Pad(12).ScrollY())
            {
                for (int row = 0; row < rows; row++)
                {
                    ui.Box(id: row).Height(20).KeepSize();
                }
            }
        });
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Find("Panel", Role.Group).Bounds.Height).IsEqualTo(height);
    }
}
