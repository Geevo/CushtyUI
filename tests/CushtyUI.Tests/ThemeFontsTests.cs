using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>Fonts a theme chooses, changed while the app runs.</summary>
[NotInParallel("fonts")] // a font change has every text laid out again
public class ThemeFontsTests
{
    private static readonly string FontDir = Path.Combine(AppContext.BaseDirectory, "Fonts");

    // Every face another than the app's own, so a text left in the old one shows.
    private static readonly UiFontFiles Others = new()
    {
        Regular = Font("NotoSansMono-Regular"),
        Bold = Font("NotoSans-Italic"),
        Italic = Font("NotoSans-SemiBold"),
        BoldItalic = Font("NotoSans-Regular"),
        Monospace = Font("NotoSans-SemiBoldItalic"),
    };

    // A file that is there and is no font: the tests' own program.
    private static readonly string NoFont = Environment.ProcessPath!;

    private static string Font(string name) => Path.Combine(FontDir, name + ".ttf");

    private static FontLibrary LibraryOf(UiFontFiles files)
    {
        var fonts = new FontLibrary();
        fonts.Add(files.Regular!);
        fonts.Add(files.Bold!);
        fonts.Add(files.Italic!);
        fonts.Add(files.BoldItalic!);
        fonts.AddMonospace(files.Monospace!);
        fonts.AddFallback(Font("NotoSansHebrew"));
        fonts.AddFallback(Font("NotoEmoji-Regular"), emoji: true);
        fonts.DiscoverFallbacks = false;
        fonts.Hinting = GlyphHinting.Light;
        return fonts;
    }

    private static HeadlessHost Open(LettersApp app, FontLibrary fonts, bool render = true)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 420, Height = 460, Fonts = fonts, Render = render });
        host.Settle();
        return host;
    }

    private static void Use(HeadlessHost host, LettersApp app, UiFontFiles? files)
    {
        app.Next = Theme.Dark with { Fonts = files };
        host.Key(Keys.F2);
        host.Settle();
    }

    private static float WidthOf(HeadlessHost host, string text) => host.Find(text, Role.Text).Bounds.Width;

    // An app wanted its fonts changed as its colours are, while it runs (#16). A page changed to other fonts has to
    // look as one that had them from the start: bold and italic, monospace, a field with its line numbers, an ellipsis,
    // a menu and letters from a fallback font.
    [Test]
    public async Task AThemesFontsLookAsTheAppsOwnWould()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontLibrary others = LibraryOf(Others);
        var changed = new LettersApp();
        var given = new LettersApp();
        using HeadlessHost host = Open(changed, fonts);
        using HeadlessHost expected = Open(given, others);
        RgbaImage before = host.Capture();
        Use(host, changed, Others);
        Use(expected, given, null);
        RgbaImage after = host.Capture();
        await Assert.That(after.Pixels.AsSpan().SequenceEqual(before.Pixels)).IsFalse();
        await Assert.That(after.Pixels.AsSpan().SequenceEqual(expected.Capture().Pixels)).IsTrue();

        Use(host, changed, null);
        await Assert.That(host.Capture().Pixels.AsSpan().SequenceEqual(before.Pixels)).IsTrue();
    }

    [Test]
    public async Task AFaceThatIsMissingOrNoFontStaysTheAppsOwn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LettersApp();
        using HeadlessHost host = Open(app, fonts, render: false);
        float bold = WidthOf(host, "Bold words");
        float plain = WidthOf(host, "Plain words");
        float italic = WidthOf(host, "Italic words");
        Use(host, app, new UiFontFiles
        {
            Regular = Font("NotoSansMono-Regular"),
            Bold = Font("NotThere"),
            Italic = NoFont,
        });
        await Assert.That(WidthOf(host, "Plain words")).IsNotEqualTo(plain);
        await Assert.That(WidthOf(host, "Bold words")).IsEqualTo(bold);
        await Assert.That(WidthOf(host, "Italic words")).IsEqualTo(italic);
    }

    // The windows of a running app shape their text with one shaper, which keeps short texts' shapes: the same words in
    // windows of different fonts have to come out in each one's own, whichever drew them first.
    [Test]
    public async Task WindowsSharingAShaperKeepTheirOwnFonts()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper themed = shaper.WithFonts(Others);
        ITextShaper third = shaper.WithFonts(new UiFontFiles { Regular = Font("NotoSans-SemiBold") });
        float own = Advance(shaper, "iW");
        float other = Advance(themed, "iW");
        float heavier = Advance(third, "iW");
        await Assert.That(other).IsNotEqualTo(own);
        await Assert.That(heavier).IsNotEqualTo(own);
        await Assert.That(heavier).IsNotEqualTo(other);
        await Assert.That(Advance(shaper, "iW")).IsEqualTo(own);
        await Assert.That(Advance(themed, "iW")).IsEqualTo(other);
        await Assert.That(Advance(third, "iW")).IsEqualTo(heavier);
    }

    // A file that opens but is no font would leave the letters to a fallback, or to nothing.
    [Test]
    public async Task AFileThatIsNoFontChangesNoFace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper themed = shaper.WithFonts(new UiFontFiles { Italic = NoFont });
        await Assert.That(ReferenceEquals(themed, shaper)).IsTrue();
    }

    private static float Advance(ITextShaper shaper, string text)
    {
        var glyphs = new ShapedGlyph[8];
        int count = shaper.Shape(text, FontId.Regular, 16, ref glyphs);
        float advance = 0;
        for (int i = 0; i < count; i++)
        {
            advance += glyphs[i].Advance;
        }

        return advance;
    }

    [Test]
    public async Task AWindowsFontsLeaveTheOtherWindowsAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LettersApp();
        using HeadlessHost host = Open(app, fonts, render: false);
        host.Key(Keys.F3);
        HeadlessHost second = host.Activate("Second");
        host.Settle();
        float own = WidthOf(host, "Plain words");
        float ownNumber = WidthOf(host, "Number 0");
        await Assert.That(WidthOf(second, "Plain words")).IsEqualTo(own);

        Use(second, app.Second!, Others);
        float other = WidthOf(second, "Plain words");
        await Assert.That(other).IsNotEqualTo(own);
        await Assert.That(WidthOf(host, "Plain words")).IsEqualTo(own);

        // Text first drawn after the change, in one window and then in the other.
        second.Key(Keys.F4);
        host.Key(Keys.F4);
        host.Settle();
        await Assert.That(WidthOf(second, "Number 1")).IsNotEqualTo(WidthOf(host, "Number 1"));
        await Assert.That(WidthOf(host, "Number 1")).IsEqualTo(ownNumber);
        await Assert.That(WidthOf(second, "Plain words")).IsEqualTo(other);
    }

    [Test]
    public async Task AWindowOpensInItsThemesFonts()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LettersApp();
        using HeadlessHost host = Open(app, fonts, render: false);
        Use(host, app, Others);
        float changed = WidthOf(host, "Plain words");

        var opened = new LettersApp { Starts = Theme.Dark with { Fonts = Others } };
        using HeadlessHost other = Open(opened, fonts, render: false);
        await Assert.That(WidthOf(other, "Plain words")).IsEqualTo(changed);
    }

    // An app's own editor measured its text in the fonts the window had at the start, and drew it in the theme's (#29).
    [Test]
    public async Task AControlMeasuresItsTextInTheFontsItIsDrawnIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MeasuringApp();
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 420, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        float own = WidthOf(host, MeasuringApp.Words);
        await Assert.That(app.Measured[^1]).IsEqualTo(own).Within(1);

        app.Measured.Clear();
        host.Key(Keys.F2);
        host.Settle();
        float changed = WidthOf(host, MeasuringApp.Words);
        await Assert.That(changed).IsGreaterThan(own + 5); // a box is laid out to whole pixels
        await Assert.That(app.Measured[0]).IsEqualTo(changed).Within(1); // the first render in them already
        await Assert.That(app.Measured[^1]).IsEqualTo(changed).Within(1);
    }

    [Test]
    public async Task ChangingBackAndForthOpensNoFileTwice()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LettersApp();
        using HeadlessHost host = Open(app, fonts, render: false);
        Use(host, app, Others);
        int open = fonts.Count;
        for (int i = 0; i < 5; i++)
        {
            Use(host, app, null);
            Use(host, app, Others with { });
        }

        await Assert.That(fonts.Count).IsEqualTo(open);
    }

    // A variable font has its weights in one file: a weight given without a file sets the app's own face in it.
    [Test]
    public async Task AWeightAloneIsTheAppsOwnFileInThatWeight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int[] faces = fonts.FacesOf(new UiFontFiles { BoldWeight = 600 });
        FontLibrary.FontData bold = fonts[faces[FontId.Bold.Value]];
        await Assert.That(bold.Path).IsEqualTo(fonts[FontId.Bold.Value].Path);
        await Assert.That(bold.Weight).IsEqualTo(600);
        await Assert.That(faces[FontId.Regular.Value]).IsEqualTo(FontId.Regular.Value);
    }

    [Test, NotInParallel]
    public async Task TextInAThemesFontsAllocatesNothingWhenSteady()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper themed = shaper.WithFonts(Others);
        var glyphs = new ShapedGlyph[64];
        long allocated = 0;
        using (NoGc.Region())
        {
            for (int i = 0; i < 20; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                themed.Shape("Plain words", FontId.Regular, 14, ref glyphs);
                themed.GetMetrics(FontId.Bold, 14);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        await Allocations.AssertNone(allocated);
    }

    // An app's theme follows the OS until it says otherwise, and draws with one of a pair: fonts set on it went
    // nowhere.
    [Test]
    public async Task AThemeThatFollowsTheSystemGivesItsFontsToBoth()
    {
        Theme[] following = [Theme.System, Theme.Follow(Theme.Light, Theme.Dark)];
        foreach (Theme theme in following)
        {
            Theme with = theme with { Fonts = Others };
            await Assert.That(with.FollowsSystem).IsTrue();
            foreach (SystemTheme system in new[] { SystemTheme.Light, SystemTheme.Dark })
            {
                await Assert.That(with.Resolve(system).Fonts).IsEqualTo(Others);
                await Assert.That(with.Resolve(system).IsDark).IsEqualTo(system == SystemTheme.Dark);
                await Assert.That((with with { Fonts = null }).Resolve(system).Fonts).IsNull();
                await Assert.That(theme.Resolve(system).Fonts).IsNull();
            }
        }
    }
}

/// <summary>Measures its text as it renders, as a control that lays out its own does.</summary>
internal sealed partial class MeasuringApp : App
{
    public const string Words = "Words to measure";

    public readonly List<float> Measured = [];

    protected override void Render()
    {
        var glyphs = new ShapedGlyph[Words.Length];
        int count = Context.Shaper!.Shape(Words, FontId.Regular, Theme.FontSize, ref glyphs);
        float width = 0;
        for (int i = 0; i < count; i++)
        {
            width += glyphs[i].Advance;
        }

        Measured.Add(width);
        using (Content("Measured").ItemsStart().OnKey(Keys.F2, ChangeCommand))
        {
            Text(Words);
        }
    }

    [Command]
    private void Change()
    {
        string mono = Path.Combine(AppContext.BaseDirectory, "Fonts", "NotoSansMono-Regular.ttf");
        Theme = Theme.Dark with { Fonts = new UiFontFiles { Regular = mono } };
    }
}

internal sealed partial class LettersApp : App
{
    private readonly TextEditor _code = new("one\ntwo\nthree");
    private bool _started;
    private int _number;

    public Theme? Starts;
    public Theme Next = Theme.Dark;
    public LettersApp? Second;
    public string Named = "Letters";

    protected override void Render()
    {
        if (!_started)
        {
            _started = true;
            Theme = Starts ?? Theme.Dark;
        }

        using (Content(Named).Pad(16).Gap(8).ItemsStart()
            .OnKey(Keys.F2, ChangeCommand).OnKey(Keys.F3, OpenCommand).OnKey(Keys.F4, CountCommand))
        {
            Text("Plain words");
            Text("Bold words").Bold();
            Text("Italic words").Italic();
            Text("Both words").Bold().Italic();
            Text("Code words").Font(FontId.Monospace);
            Text("שלום ✔ fallback");
            Text($"Number {_number}");
            Text("A line cut off with an ellipsis at its end").Width(150).Ellipsis();
            TextField(_code, label: "Code").Size(300, 80).LineNumbers();
            using (Within(Button("More", CountCommand)))
            {
                using (Menu())
                {
                    MenuItem("A menu item", CountCommand);
                }
            }
        }
    }

    [Command]
    private void Change() => Theme = Next;

    [Command]
    private void Open()
    {
        Second = new LettersApp { Named = "Second" };
        OpenWindow(Second, new WindowOptions { Title = "Second", Width = 420, Height = 460 });
    }

    [Command]
    private void Count() => _number++;
}
