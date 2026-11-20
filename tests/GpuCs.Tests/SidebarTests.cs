using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What porting a chat app's window found missing: letter spacing, a face as a named setting, and a
/// list of threads written as nested bodies.
/// </summary>
public class SidebarTests
{
    private static readonly FakeShaper Shaper = new();

    [Test]
    public async Task LetterSpacingGoesAfterEveryCharacterAsInCss()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcd", new TextStyle { Size = 10 }, 0); // 5 px a character
        await Assert.That(layout.Width).IsEqualTo(20f);

        layout.Layout(Shaper, "abcd", new TextStyle { Size = 10, LetterSpacing = -0.75f }, 0);
        float fourth = layout.Glyphs[3].X;
        await Assert.That(layout.Width).IsEqualTo(17f);
        await Assert.That(fourth).IsEqualTo(12.75f);
    }

    [Test]
    public async Task LetterSpacingWrapsAtTheWidthItMakes()
    {
        var layout = new TextLayout();
        // Four 5 px characters fit 20 px on one line; spaced 1 px apart they're 24 px, so the line breaks.
        layout.Layout(Shaper, "ab c", new TextStyle { Size = 10, Wrap = true }, wrapWidth: 20);
        int unspaced = layout.LineCount;
        layout.Layout(Shaper, "ab c", new TextStyle { Size = 10, Wrap = true, LetterSpacing = 1 }, wrapWidth: 20);
        await Assert.That(unspaced).IsEqualTo(1);
        await Assert.That(layout.LineCount).IsEqualTo(2);
    }

    internal sealed class SpacedApp : UiApp<PickMsg>
    {
        public int Selected;

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 8, alignItems: Align.Start))
            {
                ui.Text("What should we build", key: 2, fontSize: 30);
                ui.Text("What should we build?", key: 3, fontSize: 30, letterSpacing: -0.75f);
                ui.Text("Medium weight", key: 4, label: "Regular face", fontSize: 14);
                ui.Text("Medium weight", key: 5, label: "Bold face", fontSize: 14, font: FontId.Bold);
                using (ui.ListBox(key: 6, label: "Threads"))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        using (ui.ListItem(i == Selected, new PickMsg(i), key: i, height: 40))
                            ui.Text($"Thread {i}");
                    }
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message) => Selected = message.Row;
    }

    [Test]
    public async Task ANamedLetterSpacingAndFontReachTheText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SpacedApp { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts, Render = false });
        host.Settle();

        // 20 characters at -0.75 take 15 px off, more than the question mark the spaced one adds (about 10 px at 30).
        float plain = host.Find("What should we build").Bounds.Width;
        float spaced = host.Find("What should we build?").Bounds.Width;
        await Assert.That(spaced).IsLessThan(plain + 2);

        // The same text in the bold face is wider: the setting reached the text.
        float regular = host.Find("Regular face").Bounds.Width;
        float bold = host.Find("Bold face").Bounds.Width;
        await Assert.That(bold).IsGreaterThan(regular + 2);
    }

    [Test]
    public async Task AListBoxAndItsItemsOpenAsTheyreMade()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SpacedApp { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts, Render = false });
        host.Settle();

        await Assert.That(host.Find("Threads").Role).IsEqualTo(Role.ListBox);
        await Assert.That(host.Find("Thread 1").Role).IsEqualTo(Role.Option);
        await Assert.That(host.Find("Thread 0").Is(SemanticState.Selected)).IsTrue();
        await Assert.That(host.Find("Thread 1").Bounds.Height).IsEqualTo(40f);

        host.Click("Thread 2", Role.Option);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(2);
        await Assert.That(host.Find("Thread 2").Is(SemanticState.Selected)).IsTrue();
    }

    // A title placed over a banner, as a chat app's wordmark sits over its blue wash: white on blue, in a light window.
    internal sealed class BannerApp(ColorF banner) : UiApp<PickMsg>
    {

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, width: 300, height: 80))
            {
                ui.Box(key: 2, fillWidth: true, height: 50, fill: banner);
                ui.Box(key: 3, fillWidth: true, grow: true, fill: ui.Theme.Background);
                using (ui.Row(key: 4, absolute: (0, 0), fillWidth: true, height: 40, padding: (12, 0), alignItems: Align.Center))
                    ui.Text("Northwind Code", textColor: new ColorF(1, 1, 1, 1));
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    [Test]
    public async Task TextPlacedOverABannerIsCheckedAgainstTheBanner()
    {
        // White on the blue is fine; the white window behind the column isn't what the text is drawn on.
        await Assert.That(ContrastProblems(new ColorF(0.11f, 0.30f, 0.85f, 1))).IsEqualTo(0);
        // And on a pale banner it is reported.
        await Assert.That(ContrastProblems(new ColorF(0.85f, 0.88f, 0.95f, 1))).IsEqualTo(1);
    }

    [Test]
    public async Task TextPlacedOverABannerKeepsItsColour()
    {
        // Made readable on the white window behind the column, it was drawn grey on the blue.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BannerApp(new ColorF(0.11f, 0.30f, 0.85f, 1)) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        int text = host.Elements.ElementOfVisual(host.Find("Northwind Code").VisualId);
        ColorF colour = host.Elements.TryInspect(text, out ElementInfo info) ? info.Paint.TextColor : default;
        await Assert.That(colour).IsEqualTo(new ColorF(1, 1, 1, 1));
    }

    private static int ContrastProblems(ColorF banner)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BannerApp(banner) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        return host.Check().Count(problem => problem.Code == "contrast");
    }
}
