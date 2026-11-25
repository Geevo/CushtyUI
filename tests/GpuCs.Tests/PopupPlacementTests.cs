using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>
/// A menu for a button at the end of a bar lines its end up with the button's, as a menu over a composer's last
/// control does; a popup could only line up with its anchor's start, and ran off to the right.
/// </summary>
internal sealed partial class PopupEndApp(PopupPlacement placement) : UiApp
{
    private readonly PopupPlacement _placement = placement;

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Column(key: 1, fillWidth: true, fillHeight: true, justify: Justify.Center, alignItems: Align.Center))
        {
            using (ui.Row(key: 2, role: Role.Button, label: "Full access", width: 80, height: 24))
            {
                using (ui.Popup(_placement, key: 3, label: "Permissions", width: 240, height: 60))
                {
                    ui.Text("Allow commands and edits without prompts.", key: 4, wrap: true);
                }
            }
        }
    }
}

/// <summary>A menu opening from a button inside a card, running past the card as a menu does.</summary>
internal sealed partial class CardMenuApp : UiApp
{
    protected override void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.Column(key: 1, fillWidth: true, fillHeight: true, justify: Justify.End, padding: 40))
        {
            using (ui.Column(
                key: 2,
                width: 220,
                padding: 12,
                fill: theme.Surface,
                border: (1, theme.Border)))
            {
                using (ui.Row(key: 3, gap: 8))
                {
                    ui.Text("Ask anything", key: 4, grow: true);
                    using (ui.Row(key: 5, role: Role.Button, label: "Dictate", size: 32))
                    {
                        using (ui.Popup(PopupPlacement.AboveEnd, key: 6, role: Role.Dialog, label: "Set up voice input",
                                   width: 300, padding: 14))
                        {
                            ui.Text("Voice input needs a speech model and a microphone.", key: 7, wrap: true);
                        }
                    }
                }
            }
        }
    }
}

public class PopupPlacementTests
{
    // check said the composer's voice popup "spills" past the composer: it measured a popup inside a button inside
    // the card as content of the card.
    [Test]
    public async Task AMenuRunningPastTheCardItOpensFromIsntASpill()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new CardMenuApp(),
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        RectF card = host.Find("Ask anything").Bounds;
        RectF popup = host.Find("Set up voice input").Bounds;
        await Assert.That(popup.Width).IsGreaterThan(card.Width); // it does run past the card
        await Assert.That(string.Join("; ", host.Check().ConvertAll(problem => problem.Code + " " + problem.Message)))
            .IsEqualTo("");
    }

    private static (RectF Anchor, RectF Popup) Placed(PopupPlacement placement)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new PopupEndApp(placement),
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        return (host.Find("Full access").Bounds, host.Find("Permissions").Bounds);
    }

    [Test]
    public async Task AboveEndLinesUpTheEndsOverTheAnchor()
    {
        (RectF anchor, RectF popup) = Placed(PopupPlacement.AboveEnd);
        await Assert.That(popup.Right).IsEqualTo(anchor.Right);
        await Assert.That(popup.Bottom).IsLessThanOrEqualTo(anchor.Y);
    }

    [Test]
    public async Task BelowEndLinesUpTheEndsUnderTheAnchor()
    {
        (RectF anchor, RectF popup) = Placed(PopupPlacement.BelowEnd);
        await Assert.That(popup.Right).IsEqualTo(anchor.Right);
        await Assert.That(popup.Y).IsGreaterThanOrEqualTo(anchor.Bottom);
    }

    [Test]
    public async Task AboveStillLinesUpTheStarts()
    {
        (RectF anchor, RectF popup) = Placed(PopupPlacement.Above);
        await Assert.That(popup.X).IsEqualTo(anchor.X);
    }

    [Test]
    public async Task APopupOpensBelowItsAnchorAtLeastAsWideAndAboveLaterContent()
    {
        var sink = new CompositorSink();
        var tree = new ElementTree<Msg>(sink);
        var ui = new Ui<Msg>();
        ControlFixtures.DescribeMenu(ui);
        tree.Update(ui, 0);

        int popup = ControlFixtures.Child(tree, 1, 2, 3);
        int item = ControlFixtures.Child(tree, 1, 2, 3, 4);
        int later = ControlFixtures.Child(tree, 1, 5);
        await Assert.That(tree.LayoutRect(popup)).IsEqualTo(new RectF(10, 94, 120, 88));
        await Assert.That(tree.LayoutRect(item)).IsEqualTo(new RectF(14, 98, 112, 80));

        // It paints over the content described after it, and is not clipped by the 100 px scroller
        // (which ends at y = 110): its item can be hit at y = 170.
        var snapshot = new PresentationSnapshot();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        sink.Compositor.Tick(0);
        sink.Compositor.WriteSnapshot(snapshot, 0);
        await Assert.That(snapshot.HitTest(50, 100)).IsEqualTo(item);
        await Assert.That(snapshot.HitTest(50, 170)).IsEqualTo(item);

        // It still moves with the container's scrolling, like its anchor.
        int scroller = ControlFixtures.Child(tree, 1);
        sink.Compositor.Apply(CompositorCommand.ScrollTo(scroller, 0, 20, ScrollToMode.Snap, 0));
        sink.Compositor.Tick(0);
        await Assert.That(sink.Compositor.TryGetPresented(popup, 0, out RectF rect, out RectF clip)).IsTrue();
        await Assert.That(rect.Y).IsEqualTo(74f);
        await Assert.That(clip).IsEqualTo(RectF.Infinite);
    }

    [Test]
    public async Task APopupFlipsAboveWhenThereIsNoRoomBelowAndStaysInTheWindow()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        ui.Reset(400, 300);
        ui.Root.Padding(10).AlignItems(Align.End);
        ui.Spacer();
        using (ui.Box().Key(2).Width(60).Height(30).Begin())
        using (ui.Popup().Key(3).Width(200).Begin())
        {
            ui.Box().Height(80);
        }

        tree.Update(ui, 0);

        RectF anchor = tree.LayoutRect(ControlFixtures.Child(tree, 2));
        await Assert.That(anchor).IsEqualTo(new RectF(330, 260, 60, 30));
        // 88 px tall doesn't fit below (2 px left), so above; 200 px wide is shifted left to stay 4 px inside.
        await Assert.That(tree.LayoutRect(ControlFixtures.Child(tree, 2, 3))).IsEqualTo(new RectF(196, 168, 200, 88));
    }
}
