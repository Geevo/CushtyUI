using System.Numerics;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class MiddleScrollTests
{
    private static float ScrolledY(HeadlessHost host)
    {
        host.Snapshot.TryGetScrollOffset(host.Find("Items").VisualId, out Vector2 offset);
        return offset.Y;
    }

    // A middle click over a list scrolls it with the pointer, as on Windows: below where it was pressed it scrolls
    // down, faster the farther, near that point it stops, above it scrolls back up, the cursor shows the way it goes
    // and a mark shows where it was pressed; a click ends it, and goes no further than that.
    [Test]
    public async Task AMiddleClickScrollsTowardsThePointerUntilAClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int clicked = 0;
        var app = new SceneApp(
            ui =>
            {
                ui.Root.Pad(16);
                using (ui.Column().Size(300, 300).ScrollY().Label("Items"))
                {
                    for (int row = 0; row < 100; row++)
                    {
                        ui.Button($"Row {row}", Msg.Toggle).Id(row);
                    }
                }
            },
            message => clicked++);
        app.MiddleClickScrolls = true;
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        RectF list = host.Find("Items").Bounds;
        Vector2 origin = new(list.X + 150, list.Y + 150);

        host.MiddleClick(origin.X, origin.Y);
        await Assert.That(app.Tree.MiddleScroll.Active).IsTrue();
        await Assert.That(app.Tree.MiddleScroll.Axes).IsEqualTo(ScrollMode.Vertical);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.ResizeVertical);
        await Assert.That(clicked).IsEqualTo(0);

        host.PointerMove(origin.X, origin.Y + 60);
        host.Advance(0.5);
        float slow = ScrolledY(host);
        await Assert.That(slow).IsGreaterThan(50f);
        host.PointerMove(origin.X, origin.Y + 120);
        host.Advance(0.5);
        float fast = ScrolledY(host) - slow;
        await Assert.That(fast).IsGreaterThan(slow * 1.5f);

        // Within the dead zone it rests where it got to.
        host.PointerMove(origin.X + 4, origin.Y + 6);
        host.Advance(0.5);
        float resting = ScrolledY(host);
        host.Advance(0.5);
        await Assert.That(ScrolledY(host)).IsEqualTo(resting);

        host.PointerMove(origin.X, origin.Y - 100);
        host.Advance(0.5);
        await Assert.That(ScrolledY(host)).IsLessThan(resting);

        host.Click(origin.X, origin.Y);
        host.Settle();
        await Assert.That(app.Tree.MiddleScroll.Active).IsFalse();
        await Assert.That(clicked).IsEqualTo(0);
        await Assert.That(host.TextInput.Cursor).IsNotEqualTo(PointerCursor.ResizeVertical);
        float ended = ScrolledY(host);
        host.PointerMove(origin.X, origin.Y + 120);
        host.Advance(0.5);
        await Assert.That(ScrolledY(host)).IsEqualTo(ended);
        await Assert.That(host.Check()).IsEmpty();
    }

    // Off (as away from Windows), a middle click over a list does nothing.
    [Test]
    public async Task OffAMiddleClickDoesNotScroll()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Size(300, 300).ScrollY().Label("Items"))
            {
                for (int row = 0; row < 100; row++)
                {
                    ui.Text($"Row {row}").Id(row).Height(32);
                }
            }
        });
        app.MiddleClickScrolls = false;
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        host.MiddleClick(150, 150);
        await Assert.That(app.Tree.MiddleScroll.Active).IsFalse();
    }
}
