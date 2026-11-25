using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Tooltips: when they show, where, and not over a menu their button opened.</summary>
public class TooltipTests
{
    [Test]
    public async Task ATooltipShowsAfterTheDelayBelowItsElementAndHidesWhenThePointerLeaves()
    {
        var (host, app) = ControlFixtures.Start();
        int button = ControlFixtures.Child(app.AppTree, 2);
        RectF buttonBounds = app.AppTree.LayoutRect(button);
        double now = host.Clock.Now;
        host.Send(app, PlatformEventKind.PointerMove, buttonBounds.X + 5, buttonBounds.Y + 5);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(now + app.TooltipDelay).Within(1e-9);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);

        host.Clock.Advance(app.TooltipDelay);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);
        int bubble = app.AppTree.ChildAt(ElementTree<Msg>.RootVisualId, 3);
        RectF bubbleBounds = app.AppTree.LayoutRect(bubble);
        await Assert.That(bubbleBounds.X).IsEqualTo(buttonBounds.X);
        await Assert.That(bubbleBounds.Y).IsEqualTo(buttonBounds.Bottom + ElementTree<Msg>.PopupGap);
        await Assert.That(app.AppTree.GetTextLayout(app.AppTree.ChildAt(bubble, 0))).IsNotNull();
        host.Frame();

        // Off the element: hidden at once. Back on it soon after: shown again almost immediately.
        host.Send(app, PlatformEventKind.PointerMove, 390, 290);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.AppTree.ChildAt(ElementTree<Msg>.RootVisualId, 3)).IsEqualTo(-1);
        host.Frame();
        now = host.Clock.Now;
        host.Send(app, PlatformEventKind.PointerMove, buttonBounds.X + 6, buttonBounds.Y + 6);
        await Assert.That(app.NextTimer(host.Ui)).IsLessThan(now + 0.1);

        // A press hides it and it stays hidden while the pointer stays on the element.
        host.Clock.Advance(0.1);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
        host.Frame();
        host.Send(app, PlatformEventKind.PointerDown, buttonBounds.X + 6, buttonBounds.Y + 6);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);
    }

    [Test]
    public async Task TheTooltipOfTheButtonThatOpenedAMenuDoesNotShowOverTheMenu()
    {
        var (host, app) = ControlFixtures.Start();
        int button = ControlFixtures.Child(app.AppTree, 2);
        RectF buttonBounds = app.AppTree.LayoutRect(button);
        host.Send(app, PlatformEventKind.PointerMove, buttonBounds.X + 5, buttonBounds.Y + 5);
        host.Send(app, PlatformEventKind.PointerDown, buttonBounds.X + 5, buttonBounds.Y + 5);
        host.Send(app, PlatformEventKind.PointerUp, buttonBounds.X + 5, buttonBounds.Y + 5);
        host.Frame();
        await Assert.That(app.Open).IsTrue();

        // The pointer rests on the button, and moves a little on it: no tooltip while its menu is open.
        host.Send(app, PlatformEventKind.PointerMove, buttonBounds.X + 7, buttonBounds.Y + 6);
        host.Clock.Advance(1);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);

        // Once the menu closes, it comes back.
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        await Assert.That(app.Open).IsFalse();
        host.Frame();
        host.Send(app, PlatformEventKind.PointerMove, buttonBounds.X + 8, buttonBounds.Y + 6);
        host.Clock.Advance(app.TooltipDelay);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
    }
}
