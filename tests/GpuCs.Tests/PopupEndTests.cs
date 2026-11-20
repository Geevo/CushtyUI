using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A menu for a button at the end of a bar lines its end up with the button's, as a chat app's permissions menu does
/// over the composer's last control; a popup could only line up with its anchor's start, and ran off to the right.
/// </summary>
internal sealed partial class PopupEndApp : UiApp
{
    private readonly PopupPlacement _placement;

    public PopupEndApp(PopupPlacement placement) => _placement = placement;

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Column(key: 1, fillWidth: true, fillHeight: true, justify: Justify.Center, alignItems: Align.Center))
        {
            using (ui.Row(key: 2, role: Role.Button, label: "Full access", width: 80, height: 24))
            {
                using (ui.Popup(_placement, key: 3, label: "Permissions", width: 240, height: 60))
                    ui.Text("Allow commands and edits without prompts.", key: 4, wrap: true);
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
                            ui.Text("Voice input needs a speech model and a microphone.", key: 7, wrap: true);
                    }
                }
            }
        }
    }
}

public class PopupEndTests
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
}
