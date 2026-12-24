using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>Popups: dismissed by Escape or a press outside, fading in and out, and the elements under them.</summary>
public class PopupTests
{
    [Test]
    public async Task APressOutsideTheTopPopupOrEscapeDismissesIt()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        ControlFixtures.DescribeMenu(ui);
        tree.Update(ui, 0);

        await Assert.That(tree.TopPopupVisualId).IsEqualTo(ControlFixtures.Child(tree, 1, 2, 3));
        await Assert.That(tree.TryDismissOutside(ControlFixtures.Child(tree, 1, 2, 3, 4), out _)).IsFalse();
        await Assert.That(tree.TryDismissOutside(ControlFixtures.Child(tree, 1, 5), out Msg message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Remove);
        await Assert.That(tree.TryDismissOutside(-1, out _)).IsTrue();
        await Assert.That(tree.TryDismissTop(out message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Remove);

        ControlFixtures.DescribeMenu(ui, open: false);
        tree.Update(ui, 0);
        await Assert.That(tree.TopPopupVisualId).IsEqualTo(-1);
        await Assert.That(tree.TryDismissOutside(ControlFixtures.Child(tree, 1, 5), out _)).IsFalse();
    }

    [Test]
    public async Task APressOutsideAnOpenPopupClosesItWithoutClickingWhatIsUnderIt()
    {
        var (host, app) = ControlFixtures.Start();
        RectF button = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2));
        RectF below = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 5));
        host.Send(app, PlatformEventKind.PointerDown, button.X + 5, button.Y + 5);
        host.Send(app, PlatformEventKind.PointerUp, button.X + 5, button.Y + 5);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        await Assert.That(app.AppTree.TopPopupVisualId).IsEqualTo(ControlFixtures.Child(app.AppTree, 2, 3));

        // The popup covers the top of the next box; a press on the box's uncovered right end closes it.
        float x = below.Right - 10, y = below.Y + 20;
        await Assert.That(host.Snapshot.HitTest(x, y)).IsEqualTo(ControlFixtures.Child(app.AppTree, 5));
        host.Send(app, PlatformEventKind.PointerDown, x, y);
        host.Send(app, PlatformEventKind.PointerUp, x, y);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.Received[(int)Msg.Remove]).IsEqualTo(1);
        await Assert.That(app.Received[(int)Msg.Toggle]).IsEqualTo(0);

        // Escape closes it too.
        host.Frame();
        host.Send(app, PlatformEventKind.PointerDown, button.X + 5, button.Y + 5);
        host.Send(app, PlatformEventKind.PointerUp, button.X + 5, button.Y + 5);
        await Assert.That(app.Open).IsTrue();
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        await Assert.That(app.Open).IsFalse();
    }

    [Test]
    public async Task APopupFadesInWhenItOpensAndOutWhenItClosesWithoutBlockingClicks()
    {
        var host = new ControlFixtures.Host();
        var app = new ControlFixtures.KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        RectF item = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2, 3, 0));

        // It starts transparent but takes clicks from its first frame.
        await Assert.That(host.Snapshot.HitTest(item.X + 4, item.Y + 4))
            .IsEqualTo(ControlFixtures.Child(app.AppTree, 2, 3, 0));
        host.Frame();
        await Assert.That(LowestOpacity(host)).IsGreaterThan(0f).And.IsLessThan(0.5f);
        for (int i = 0; i < 120 && host.Compositor.IsAnimating; i++)
        {
            host.Frame();
        }

        await Assert.That(host.Compositor.IsAnimating).IsFalse();
        await Assert.That(LowestOpacity(host)).IsEqualTo(1f);

        // Escape closes it: the tree forgets it at once, the compositor keeps painting it while it fades.
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        host.Frame();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(6); // the popup and its 5 items
        host.Frame(); // the fade starts from fully opaque at the moment it closed
        float fading = LowestOpacity(host);
        await Assert.That(fading).IsGreaterThan(0f).And.IsLessThan(1f);
        // Clicks go through a closing popup to what is under it.
        await Assert.That(host.Snapshot.HitTest(item.X + 4, item.Y + 4))
            .IsNotEqualTo(ControlFixtures.Child(app.AppTree, 2, 3, 0));

        // Reopening straight away reuses the ids while the old one is still fading.
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        for (int i = 0; i < 120 && host.Compositor.IsAnimating; i++)
        {
            host.Frame();
        }

        await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        int popup = ControlFixtures.Child(app.AppTree, 2, 3);
        await Assert.That(host.Compositor.TryGetPresented(popup, host.Clock.Now, out _, out _)).IsTrue();
        await Assert.That(LowestOpacity(host)).IsEqualTo(1f);
    }

    /// <summary>Lowest opacity drawn: everything but a fading popup is opaque in this app.</summary>
    private static float LowestOpacity(ControlFixtures.Host host)
    {
        float min = 1;
        foreach (ref readonly var quad in host.Scene.Quads)
        {
            min = MathF.Min(min, quad.Opacity);
        }

        return min;
    }

    // The error has no Key(), nor the buttons under it: shown above them, it takes none of their places, as it did
    // when an element without a key was known by its position, the error becoming the Check button's element and
    // each button the next one's.
    [Test]
    public async Task AnElementShownAboveOthersLeavesThemTheirElements()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CommandApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        int check = host.Find("Check", Role.Button).VisualId;
        int save = host.Find("Save", Role.Button).VisualId;
        host.Click("Check", Role.Button);
        host.Settle();
        await Assert.That(app.Error).IsTrue();
        await Assert.That(host.Find("Check", Role.Button).VisualId).IsEqualTo(check);
        await Assert.That(host.Find("Save", Role.Button).VisualId).IsEqualTo(save);
    }
}
