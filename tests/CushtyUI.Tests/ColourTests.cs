using System.Globalization;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>
/// Colour maths and colours chosen for contrast: Oklab mixes, Readable, icons and text over a banner.
/// </summary>
public class ColourTests
{
    // ---- Colours ---------------------------------------------------------------------------------------------------

    // Luminance comes from a table, as a contrast is asked of every label on every render: it stays within about a
    // float's step of WCAG's formula over every channel value, and on each side of where the formula changes.
    [Test]
    public async Task LuminanceKeepsToTheFormula()
    {
        double worst = 0;
        for (int step = 0; step <= 100_000; step++)
        {
            float channel = step / 100_000f;
            double exact = channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            worst = Math.Max(worst, Math.Abs(new ColorF(channel, channel, channel, 1).Luminance - exact));
        }

        await Assert.That(worst).IsLessThan(2e-7);
        await Assert.That(ColorF.White.Luminance).IsEqualTo(1f);
        await Assert.That(ColorF.Black.Luminance).IsEqualTo(0f);
        await Assert.That((double)ColorF.White.Contrast(ColorF.Black)).IsEqualTo(21).Within(1e-4);
    }

    [Test]
    public async Task HexMixAndOklab()
    {
        ColorF orange = ColorF.Hex("#ff8000");
        await Assert.That(orange.R).IsEqualTo(1f);
        await Assert.That((double)orange.G).IsEqualTo(128 / 255.0).Within(1e-4);
        await Assert.That(orange.A).IsEqualTo(1f);
        await Assert.That((double)ColorF.Hex("00ff0088").A).IsEqualTo(136 / 255.0).Within(1e-4);
        await Assert.That(ColorF.TryParseHex("#zzz", out _)).IsFalse();
        ColorF grey = ColorF.Black.Mix(ColorF.White, 0.25f);
        await Assert.That(grey.R).IsEqualTo(0.25f);
        await Assert.That(orange.WithAlpha(0.5f).A).IsEqualTo(0.5f);
        (float lightness, float greenRed, float blueYellow, float alpha) = orange.ToOklab();
        ColorF back = ColorF.FromOklab(lightness, greenRed, blueYellow, alpha);
        await Assert.That((double)back.R).IsEqualTo(orange.R).Within(1e-3);
        await Assert.That((double)back.G).IsEqualTo(orange.G).Within(1e-3);
        await Assert.That((double)back.B).IsEqualTo(orange.B).Within(1e-3);
        await Assert.That((double)ColorF.White.ToOklab().L).IsEqualTo(1.0).Within(1e-3);
    }

    [Test]
    public async Task ReadableOnKeepsTheHueAndReachesTheContrast()
    {
        var accent = new ColorF(0.42f, 0.36f, 0.95f, 1); // a violet that's 4.2:1 on a near-black
        var dark = new ColorF(0.07f, 0.07f, 0.09f, 1);
        var light = new ColorF(0.97f, 0.97f, 0.98f, 1);
        await Assert.That(ColorF.White.Contrast(ColorF.Black)).IsEqualTo(21f).Within(0.01f);
        await Assert.That(dark.Contrast(light)).IsEqualTo(light.Contrast(dark));

        ColorF onDark = accent.ReadableOn(dark), onLight = accent.ReadableOn(light);
        await Assert.That(onDark.Contrast(dark)).IsGreaterThanOrEqualTo(4.5f);
        await Assert.That(onLight.Contrast(light)).IsGreaterThanOrEqualTo(4.5f);
        // Only as far as it needs: lighter on the dark, darker on the light, and still violet.
        await Assert.That(onDark.Contrast(dark)).IsLessThan(4.7f);
        await Assert.That(onDark.Luminance).IsGreaterThan(accent.Luminance);
        await Assert.That(onLight.Luminance).IsLessThan(accent.Luminance);
        await Assert.That(onDark.B).IsGreaterThan(onDark.G);
        await Assert.That(onLight.B).IsGreaterThan(onLight.G);
        // A colour that already reads is left as it is; 3:1 asks for less.
        await Assert.That(ColorF.White.ReadableOn(dark)).IsEqualTo(ColorF.White);
        await Assert.That(accent.ReadableOn(dark, 3)).IsEqualTo(accent);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task AskingEveryRenderAllocatesNothing()
    {
        // Pages ask for the same few colours every render: the answers are kept, and asking again allocates nothing.
        Theme theme = Theme.Dark;
        ColorF tint = theme.Accent.WithAlpha(0.14f);
        // warm: the table, and the search
        float sum = theme.AccentText.R + theme.Readable(theme.MutedText, tint).R + theme.ErrorFill.R;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            sum += theme.AccentText.R + theme.Readable(theme.MutedText, tint).R + theme.ErrorFill.R
                + theme.Accent.ReadableOn(theme.Background).G;
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(bytes).IsEqualTo(0L);
        await Assert.That(sum).IsGreaterThan(0f);
    }

    [Test]
    public async Task TextPlacedOverABannerKeepsItsColour()
    {
        // Made readable on the white window behind the column, it was drawn grey on the blue.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BannerApp(new ColorF(0.11f, 0.30f, 0.85f, 1)) { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        int text = host.Elements.ElementOfVisual(host.Find("Northwind Code").VisualId);
        ColorF colour = host.Elements.TryInspect(text, out ElementInfo info) ? info.Paint.TextColor : default;
        await Assert.That(colour).IsEqualTo(new ColorF(1, 1, 1, 1));
    }

    [Test]
    public async Task AnIconWithNoColourSetDrawsInTheTextColourAndAFaintOneIsFound()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ColorF? set = null;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(20).Gap(8).Fill(ui.Theme.Background);
            ui.Icon(CushtyUI.Icons.Menu).Id(1).Size(24, 24).Label("Drag to reorder");
            Element<Msg> faint = ui.Icon(CushtyUI.Icons.Close).Id(2).Size(24, 24).Label("Close");
            if (set is { } colour)
            {
                faint.TextColor(colour);
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 120, Fonts = fonts });
        host.Settle();
        RectF handle = host.Find("Drag to reorder").Bounds;
        var img = host.Capture();
        int dark = 0;
        for (int y = (int)handle.Y; y < (int)handle.Bottom; y++)
        {
            for (int x = (int)handle.X; x < (int)handle.Right; x++)
            {
                if (img.Pixel(x, y)[0] < 100)
                {
                    dark++;
                }
            }
        }

        await Assert.That(dark).IsGreaterThan(20); // drawn, in the light theme's dark text
        await Assert.That(host.Check().Count).IsEqualTo(0);

        set = ColorF.Transparent;
        app.Rerender();
        host.Settle();
        await Assert.That(host.Check()
                .Exists(problem => problem.Code == "contrast" && problem.Message.Contains("draws nothing")))
            .IsTrue();
        set = new ColorF(0.9f, 0.9f, 0.9f, 1);
        app.Rerender();
        host.Settle();
        await Assert.That(host.Check()
                .Exists(problem => problem.Code == "contrast" && problem.Message.Contains("for an icon")))
            .IsTrue();
    }

    [Test]
    public async Task TextPlacedOverABannerIsCheckedAgainstTheBanner()
    {
        // White on the blue is fine; the white window behind the column isn't what the text is drawn on.
        await Assert.That(ContrastProblems(new ColorF(0.11f, 0.30f, 0.85f, 1))).IsEqualTo(0);
        // And on a pale banner it is reported.
        await Assert.That(ContrastProblems(new ColorF(0.85f, 0.88f, 0.95f, 1))).IsEqualTo(1);
    }

    private static int ContrastProblems(ColorF banner)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BannerApp(banner) { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        return host.Check().Count(problem => problem.Code == "contrast");
    }

    // A title placed over a banner, as a wordmark sits over a coloured wash: white on blue, in a light window.
    internal sealed class BannerApp(ColorF banner) : App<PickMsg>
    {
        protected override void Render()
        {
            using (Column(id: 1).Width(300).Height(80))
            {
                Box(id: 2).Height(50).FillWidth().Fill(banner);
                Box(id: 3).FillWidth().Grow().Fill(Colors.Background);
                using (Row(id: 4).Height(40).FillWidth().PadX(12).AlignItems(Align.Center).Absolute(0, 0))
                {
                    Text("Northwind Code").TextColor(new ColorF(1, 1, 1, 1));
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    // A label that clearly reads is let through on a quick look: never one whose contrast isn't enough, near the line
    // either, and a colour that reads comes back as it was.
    [Test]
    [Arguments(3f)]
    [Arguments(4.5f)]
    public async Task TheQuickLookNeverPassesWhatDoesNotRead(float minContrast)
    {
        var random = new Random(7);
        int reads = 0, moved = 0, wrong = 0;
        for (int pair = 0; pair < 200_000; pair++)
        {
            ColorF text = Any(random), under = Any(random);
            bool enough = text.Contrast(under) >= minContrast;
            bool kept = text.ReadableOn(under, minContrast) == text;
            wrong += enough == kept ? 0 : 1;
            reads += enough ? 1 : 0;
            moved += kept ? 0 : 1;
        }

        await Assert.That(wrong).IsEqualTo(0);
        await Assert.That(reads).IsGreaterThan(10_000);
        await Assert.That(moved).IsGreaterThan(10_000);

        static ColorF Any(Random random) => new(random.NextSingle(), random.NextSingle(), random.NextSingle());
    }
}
