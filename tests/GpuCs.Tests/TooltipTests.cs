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
        int button = ControlFixtures.Child(app.T, 2);
        RectF b = app.T.LayoutRect(button);
        double now = host.Clock.Now;
        host.Send(app, PlatformEventKind.PointerMove, b.X + 5, b.Y + 5);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(now + app.TooltipDelay).Within(1e-9);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);

        host.Clock.Advance(app.TooltipDelay);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);
        int bubble = app.T.ChildAt(ElementTree<Msg>.RootVisualId, 3);
        RectF r = app.T.LayoutRect(bubble);
        await Assert.That(r.X).IsEqualTo(b.X);
        await Assert.That(r.Y).IsEqualTo(b.Bottom + ElementTree<Msg>.PopupGap);
        await Assert.That(app.T.GetTextLayout(app.T.ChildAt(bubble, 0))).IsNotNull();
        host.Frame();

        // Off the element: hidden at once. Back on it soon after: shown again almost immediately.
        host.Send(app, PlatformEventKind.PointerMove, 390, 290);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.T.ChildAt(ElementTree<Msg>.RootVisualId, 3)).IsEqualTo(-1);
        host.Frame();
        now = host.Clock.Now;
        host.Send(app, PlatformEventKind.PointerMove, b.X + 6, b.Y + 6);
        await Assert.That(app.NextTimer(host.Ui)).IsLessThan(now + 0.1);

        // A press hides it and it stays hidden while the pointer stays on the element.
        host.Clock.Advance(0.1);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
        host.Frame();
        host.Send(app, PlatformEventKind.PointerDown, b.X + 6, b.Y + 6);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);
    }

    [Test]
    public async Task TheTooltipOfTheButtonThatOpenedAMenuDoesNotShowOverTheMenu()
    {
        var (host, app) = ControlFixtures.Start();
        int button = ControlFixtures.Child(app.T, 2);
        RectF b = app.T.LayoutRect(button);
        host.Send(app, PlatformEventKind.PointerMove, b.X + 5, b.Y + 5);
        host.Send(app, PlatformEventKind.PointerDown, b.X + 5, b.Y + 5);
        host.Send(app, PlatformEventKind.PointerUp, b.X + 5, b.Y + 5);
        host.Frame();
        await Assert.That(app.Open).IsTrue();

        // The pointer rests on the button, and moves a little on it: no tooltip while its menu is open.
        host.Send(app, PlatformEventKind.PointerMove, b.X + 7, b.Y + 6);
        host.Clock.Advance(1);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);

        // Once the menu closes, it comes back.
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        await Assert.That(app.Open).IsFalse();
        host.Frame();
        host.Send(app, PlatformEventKind.PointerMove, b.X + 8, b.Y + 6);
        host.Clock.Advance(app.TooltipDelay);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
    }
}
