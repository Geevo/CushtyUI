using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>Motion while dragging: a drop target grows on a spring under a card.</summary>
public class DragMotionTests
{
    private static RectF Presented(HeadlessHost host, SemanticNode node)
    {
        host.Compositor.TryGetBounds(node.VisualId, host.Now, out RectF bounds);
        return bounds;
    }

    [Test]
    public async Task ABucketGrowsOnASpringAsACardIsDraggedOverIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Screen.Board);
        using HeadlessHost host = GalleryTests.Open(app, fonts);
        host.Settle();
        SemanticNode card = host.Find("Sketch the launch page", Role.Button), done = host.Find("Done", Role.Group);
        float before = done.Bounds.Height;
        float x0 = card.Bounds.X + card.Bounds.Width / 2, y0 = card.Bounds.Y + 20;
        float x1 = done.Bounds.X + done.Bounds.Width / 2, y1 = done.Bounds.Y + 60;
        host.DragTo(x0, y0, x1, y1, steps: 8, release: false);
        // The gap opened in Done: the bucket's border grows to hold it over a spring, not in one frame.
        host.Advance(1 / 60.0);
        float mid = Presented(host, done).Height;
        host.Settle();
        float after = Presented(host, done).Height;
        host.PointerUp(x1, y1);
        await Assert.That(after).IsGreaterThan(before + 40);
        await Assert.That(mid).IsLessThan(after - 5);
    }
}
