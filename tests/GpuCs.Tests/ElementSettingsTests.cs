using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Two settings that could only be chained: a title bar's gradient (<c>.LinearGradient</c>), and a tab's
/// underline pinned to the tab's bottom and moved out from there (<c>.Pin</c> with an offset, which <c>pin:</c>
/// didn't take). And a setting that may be absent, given as a nullable or a bool, which stays in the chain.
/// </summary>
public class ElementSettingsTests
{
    internal sealed class BarApp : App<int>
    {
        protected override void Render()
        {
            ColorF red = new(1, 0, 0);
            ColorF blue = new(0, 0, 1);
            Box(id: 1).Width(200).Height(40).Gradient(GradientFill.Linear(red, blue, 90));
            using (Column(id: 2, role: Role.Group, label: "Tab").Width(100).Height(30))
            {
                Box(id: 3, role: Role.Group, label: "Underline")
                    .Width(60).Height(2).Pin(Align.Center, Align.End, 4, 1)
                    .Fill(blue);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task AGradientGivenAsASettingRunsFromOneColourToTheOther()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BarApp(),
            new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(Reddest(shot, 5, 20)).IsTrue();
        await Assert.That(Reddest(shot, 195, 20)).IsFalse();
        await Assert.That(Bluest(shot, 195, 20)).IsTrue();
    }

    [Test]
    public async Task APinSettingTakesAnOffset()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BarApp(),
            new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        RectF tab = host.Find("Tab").Bounds;
        RectF line = host.Find("Underline").Bounds;
        await Assert.That(line.X).IsEqualTo(tab.X + 20 + 4);
        await Assert.That(line.Bottom).IsEqualTo(tab.Bottom + 1);
    }

    // A setting worked out in a local may be absent: given, it's set; null, the element is left as it was.
    internal sealed class MaybeApp : App<int>
    {
        public int Clicked;

        protected override void Render()
        {
            Length? side = 50;
            Length? noSide = null;
            int? open = 7;
            int? noOpen = null;
            Box(id: 4, role: Role.Button, label: "Given").Width(side).Height(side).OnClick(open);
            Box(id: 5, role: Role.Button, label: "Absent")
                .Width(80).Height(30).Width(noSide).Height(noSide)
                .OnClick(noOpen);
            using (Row(id: 6, role: Role.Group, label: "Centred").Width(200).Height(60).Center(true))
            {
                Box(id: 7, role: Role.Group, label: "Middle").Width(20).Height(20);
            }

            using (Row(id: 8, role: Role.Group, label: "Not centred").Width(200).Height(60).Center(false))
            {
                Box(id: 9, role: Role.Group, label: "Start").Width(20).Height(20);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            Clicked = message;
        }
    }

    [Test]
    public async Task ASettingThatMayBeAbsentStaysInTheChain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MaybeApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RectF given = host.Find("Given").Bounds;
        RectF absent = host.Find("Absent").Bounds;
        await Assert.That(given.Width).IsEqualTo(50);
        await Assert.That(given.Height).IsEqualTo(50);
        await Assert.That(absent.Width).IsEqualTo(80);
        await Assert.That(absent.Height).IsEqualTo(30);
        host.Click("Absent", Role.Button);
        await Assert.That(app.Clicked).IsEqualTo(0);
        host.Click("Given", Role.Button);
        await Assert.That(app.Clicked).IsEqualTo(7);
        RectF centred = host.Find("Centred").Bounds;
        RectF middle = host.Find("Middle").Bounds;
        RectF row = host.Find("Not centred").Bounds;
        RectF start = host.Find("Start").Bounds;
        await Assert.That(middle.X).IsEqualTo(centred.X + 90);
        await Assert.That(start.X).IsEqualTo(row.X);
    }

    private static bool Reddest(RgbaImage shot, int x, int y)
    {
        Span<byte> pixel = shot.Pixel(x, y);
        return pixel[0] > 200 && pixel[2] < 60;
    }

    private static bool Bluest(RgbaImage shot, int x, int y)
    {
        Span<byte> pixel = shot.Pixel(x, y);
        return pixel[2] > 200 && pixel[0] < 60;
    }

    // A size of the theme's scale worked out from state takes the long form, .TextSize(size), as .AlignItems(align)
    // is .ItemsCenter()'s; an on/off setting takes a bool, .Muted(done).
    internal sealed class ScaleApp : App<int>
    {
        protected override void Render()
        {
            bool compact = true;
            TextSize compactSize = compact ? TextSize.Small : TextSize.Body;
            using (Column().Gap(8))
            {
                Text("Body text", id: 1);
                Text("Small text", id: 2).TextSize(compactSize).Muted(compact);
                Text("Short form", id: 3).Small();
                Text("A title", id: 4).TextSize(TextSize.Title);
                Text("Short title", id: 5).Title();
                Text("Body again", id: 6).Title().TextSize(TextSize.Body);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task TheTypeScaleHasALongForm()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ScaleApp(),
            new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        float body = host.Find("Body text").Bounds.Height;
        await Assert.That(host.Find("Small text").Bounds.Height).IsLessThan(body);
        float shortForm = host.Find("Short form").Bounds.Height;
        await Assert.That(host.Find("Small text").Bounds.Height).IsEqualTo(shortForm).Within(1);
        await Assert.That(host.Find("A title").Bounds.Height).IsGreaterThan(body);
        float shortTitle = host.Find("Short title").Bounds.Height;
        await Assert.That(host.Find("A title").Bounds.Height).IsEqualTo(shortTitle).Within(1);
        await Assert.That(host.Find("Body again").Bounds.Height).IsEqualTo(body).Within(1);
    }
}
