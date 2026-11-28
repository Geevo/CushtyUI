using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text.FreeType;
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
        await Assert.That(bubbleBounds.X).IsEqualTo(buttonBounds.X + 5); // starts at the pointer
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

    // A file manager's row is wide and its tooltip was under the row's left edge, far from the pointer resting at
    // its right: it starts at the pointer now, as a browser's title does.
    [Test]
    public async Task ATooltipShowsUnderThePointerOnAWideElement()
    {
        var (host, app) = ControlFixtures.Start();
        int button = ControlFixtures.Child(app.AppTree, 2);
        RectF buttonBounds = app.AppTree.LayoutRect(button);
        float pointerX = buttonBounds.X + (buttonBounds.Width / 2);
        host.Send(app, PlatformEventKind.PointerMove, pointerX, buttonBounds.Y + 5);
        host.Clock.Advance(app.TooltipDelay);
        app.OnTimer(host.Ui);
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(button);
        int bubble = app.AppTree.ChildAt(ElementTree<Msg>.RootVisualId, 3);
        RectF bubbleBounds = app.AppTree.LayoutRect(bubble);
        await Assert.That(bubbleBounds.Width).IsLessThan(buttonBounds.Width);
        await Assert.That(bubbleBounds.X).IsEqualTo(pointerX).Within(0.5f);
        await Assert.That(bubbleBounds.Y).IsEqualTo(buttonBounds.Bottom + ElementTree<Msg>.PopupGap);
    }

    // On a tall element the bubble goes just below the pointer, not under the element's bottom edge, and
    // starts at it.
    [Test]
    public async Task ATooltipShowsJustBelowThePointerOnATallElement()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TallCardApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        RectF card = host.Find("Order 1042").Bounds;
        float pointerX = card.X + 40;
        float pointerY = card.Y + 20;
        host.PointerMove(pointerX, pointerY);
        host.Advance(1);
        RectF bubble = host.Find("Placed on Monday", Role.Tooltip).Bounds;
        await Assert.That(bubble.Y).IsEqualTo(pointerY + ElementTree<Msg>.PointerReach + ElementTree<Msg>.PopupGap)
            .Within(0.5f);
        await Assert.That(bubble.Y).IsLessThan(card.Bottom);
        await Assert.That(bubble.X).IsEqualTo(pointerX).Within(0.5f);
    }

    private sealed class TallCardApp : UiApp<Msg>
    {
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(20);
            ui.Box().Key(1).Width(400).Height(240).Label("Order 1042").Tooltip("Placed on Monday");
        }

        protected override void Update(UiContext ui, Msg message)
        {
        }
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

    // A button whose tooltip says what it will do, which a message changes while the pointer rests on it.
    private sealed class ChangingTipApp : UiApp<int>
    {
        public string? Tip = "Mute";

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Padding(20).AlignItems(Align.Start).Fill(ui.Theme.Background);
            ui.Button(1, "Sound", key: 1).Tooltip(Tip);
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // The bubble was made from the text taken when it opened, and kept while its element stayed the same: a tooltip
    // the app changed under a resting pointer went on saying the old thing until the pointer left.
    [Test]
    public async Task AnOpenTooltipShowsItsNewTextWhenTheAppChangesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChangingTipApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RectF button = host.Find("Sound", Role.Button).Bounds;
        host.PointerMove(button.X + 5, button.Y + 5);
        host.Advance(1);
        await Assert.That(host.Dump()).Contains("Mute");

        app.Tip = "Unmute";
        app.Invalidate();
        host.Settle();
        string shown = host.Dump();
        await Assert.That(shown).Contains("Unmute");
        await Assert.That(shown.Replace("Unmute", "", StringComparison.Ordinal)).DoesNotContain("Mute");

        app.Tip = null;
        app.Invalidate();
        host.Settle();
        await Assert.That(app.RenderStats.TooltipShownFor).IsEqualTo(-1);
    }
}
