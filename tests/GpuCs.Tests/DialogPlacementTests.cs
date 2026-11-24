using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What porting a chat app's command palette (screen 5) found missing: a dialog placed a set distance
/// from the window's top, where the palette stays as its results come and go rather than jumping about the middle, and
/// a scrim of the app's own colour that blurs what's under it, as the palette's backdrop does.
/// </summary>
public class DialogPlacementTests
{
    public readonly record struct PaletteMsg(int Value);

    internal sealed class PaletteApp : UiApp<PaletteMsg>
    {
        public float Top;
        public float CardHeight = 150;
        public ColorF? ScrimFill;
        public float ScrimBlur;

        protected override void Render(Ui<PaletteMsg> ui)
        {
            // Under the dialog: black on the left half, white on the right.
            using (ui.Row(key: 1, fillWidth: true, fillHeight: true))
            {
                ui.Box(key: 1, grow: true, fillHeight: true, fill: new ColorF(0, 0, 0));
                ui.Box(key: 2, grow: true, fillHeight: true, fill: new ColorF(1, 1, 1));
            }
            Element<PaletteMsg> dialog = ui.Dialog(key: 2, label: "Palette", width: 360, height: CardHeight, padding: 0);
            if (Top > 0)
                dialog.DialogTop(Top);
            if (ScrimFill is { } fill)
                dialog.Scrim(fill, ScrimBlur);
            using (dialog)
                ui.Text("Search", key: 1);
        }

        protected override void Update(UiContext ui, PaletteMsg message)
        {
        }
    }

    private static RectF Card(PaletteApp app, int width, int height)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = width, Height = height, Fonts = fonts, Render = false,
        });
        host.Settle();
        return host.Find("Palette", Role.Dialog).Bounds;
    }

    [Test]
    public async Task ADialogGivenATopStaysThereAsItsHeightChanges()
    {
        RectF middle = Card(new PaletteApp(), 800, 880);
        await Assert.That(middle.Y).IsEqualTo(365f);

        RectF placed = Card(new PaletteApp { Top = 88 }, 800, 880);
        RectF taller = Card(new PaletteApp { Top = 88, CardHeight = 400 }, 800, 880);
        await Assert.That(placed.Y).IsEqualTo(88f);
        await Assert.That(taller.Y).IsEqualTo(88f);
        await Assert.That(placed.X).IsEqualTo(220f);

        // In a window too short for it the card moves up, keeping the dialog margin under it.
        RectF squeezed = Card(new PaletteApp { Top = 88 }, 800, 200);
        await Assert.That(squeezed.Y).IsEqualTo(26f);
    }

    [Test]
    public async Task AScrimTakesItsOwnColourAndBlursWhatsUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp { Top = 300, CardHeight = 60, ScrimFill = new ColorF(0, 0, 1, 0.5f), ScrimBlur = 4 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        RgbaImage shot = host.Capture();

        // Away from the edge, the black half under half-strength blue: blue, no red.
        (int leftRed, int leftBlue) = (shot.Pixel(40, 40)[0], shot.Pixel(40, 40)[2]);
        await Assert.That(leftBlue).IsGreaterThan(100);
        await Assert.That(leftRed).IsLessThan(20);

        // Two px either side of the black-white edge, blurred: the two sides near each other, not black and white.
        int before = shot.Pixel(198, 40)[0];
        int after = shot.Pixel(201, 40)[0];
        await Assert.That(Math.Abs(after - before)).IsLessThan(60);
        await Assert.That(before).IsGreaterThan(20);
    }

    internal sealed class BehindApp : UiApp<PaletteMsg>
    {
        protected override void Render(Ui<PaletteMsg> ui)
        {
            // Two small buttons side by side, crowding each other: under a dialog, they can't be clicked.
            using (ui.Row(key: 1, padding: 20, gap: 2))
            {
                ui.Button(new PaletteMsg(1), "A").Key(1).Size(16, 16).Padding(0);
                ui.Button(new PaletteMsg(2), "B").Key(2).Size(16, 16).Padding(0);
            }
            using (ui.Dialog(key: 2, label: "Palette", onDismiss: new PaletteMsg(0)).DialogTop(100))
                ui.Button(new PaletteMsg(3), "Close").Key(1);
        }

        protected override void Update(UiContext ui, PaletteMsg message)
        {
        }
    }

    [Test]
    public async Task ControlsBehindADialogArentTargetsToCheck()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BehindApp(),
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "small-target")).IsEqualTo(0);
    }

    internal sealed class ListUnderApp : UiApp<PaletteMsg>
    {
        protected override void Render(Ui<PaletteMsg> ui)
        {
            // A list with a bar, 300 px wide in a 400 px window, and a dialog over all of it but the window's edges.
            using (ui.Column(key: 1, width: 300, height: 300, scroll: ScrollMode.Vertical, scrollbars: true))
            {
                ui.Box(key: 1, fillWidth: true, height: 3000, fill: new ColorF(0, 0, 0));
            }

            using (ui.Dialog(key: 2, label: "Code", width: 360, height: 380, padding: 0).DialogTop(10))
            {
                ui.Text("Over the list", key: 1);
            }
        }

        protected override void Update(UiContext ui, PaletteMsg message)
        {
        }
    }

    [Test]
    public async Task AListsScrollbarDoesntShowThroughADialogOverIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ListUnderApp(),
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        RectF card = host.Find("Code", Role.Dialog).Bounds;
        await Assert.That(card.X).IsLessThan(250f);
        await Assert.That(card.Y).IsLessThan(15f);
        RgbaImage shot = host.Capture();

        // The list's bar is at its right edge, x 285 to 300, from its top: under the card, all of that is the card's
        // own fill, as it is further left.
        int differing = 0;
        for (int y = 20; y < 40; y++)
        {
            ReadOnlySpan<byte> plain = shot.Pixel(250, y);
            for (int x = 285; x < 300; x++)
            {
                ReadOnlySpan<byte> pixel = shot.Pixel(x, y);
                if (Math.Abs(pixel[0] - plain[0]) + Math.Abs(pixel[1] - plain[1]) + Math.Abs(pixel[2] - plain[2]) > 6)
                {
                    differing++;
                }
            }
        }

        await Assert.That(differing).IsEqualTo(0);
    }
}
