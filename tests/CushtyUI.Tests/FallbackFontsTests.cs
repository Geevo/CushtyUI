using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// The fonts looked in for the characters a text's own font lacks, listed for the app or a theme (#16).
/// </summary>
[NotInParallel("fonts")] // a font change has every text laid out again
public class FallbackFontsTests
{
    private const string Cyrillic = "Я"; // in Sans and Mono, not in Hebrew
    private const string Emoji = "😀";

    private static readonly string Hebrew = Font("NotoSansHebrew");
    private static readonly string Sans = Font("NotoSans-Regular");
    private static readonly string Mono = Font("NotoSansMono-Regular");

    // Every text in a font of Hebrew letters alone, so that others come from a fallback.
    private static readonly UiFontFiles HebrewOnly = new() { Regular = Hebrew, Monospace = Hebrew };

    private static string Font(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fonts", name + ".ttf");

    private static FontLibrary Library(UiFontFiles? own = null)
    {
        var fonts = new FontLibrary { DiscoverFallbacks = false };
        for (int i = 0; i < 4; i++)
        {
            fonts.Add(Hebrew, oblique: i > 1, weight: i % 2 == 0 ? 0 : 700);
        }

        fonts.AddMonospace(Hebrew);
        fonts.UseFallbacks(own);
        return fonts;
    }

    // The file a character is drawn from.
    private static string FileOf(FontLibrary fonts, ITextShaper shaper, string text, FontId font)
    {
        var glyphs = new ShapedGlyph[8];
        shaper.Shape(text, font, 16, ref glyphs);
        return fonts[GlyphIds.Font(glyphs[0].Glyph, font).Value].Path;
    }

    private static float WeightOf(FontLibrary fonts, ITextShaper shaper, string text, FontId font)
    {
        var glyphs = new ShapedGlyph[8];
        shaper.Shape(text, font, 16, ref glyphs);
        return fonts[GlyphIds.Font(glyphs[0].Glyph, font).Value].Weight;
    }

    [Test]
    public async Task TheFirstFontListedThatHasACharacterDrawsIt()
    {
        using FontLibrary fonts = Library();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper sansFirst = shaper.WithFonts(HebrewOnly with { Fallbacks = [Hebrew, Sans, Mono] });
        ITextShaper monoFirst = shaper.WithFonts(HebrewOnly with { Fallbacks = [Mono, Sans] });
        await Assert.That(FileOf(fonts, sansFirst, Cyrillic, FontId.Regular)).IsEqualTo(Sans);
        await Assert.That(FileOf(fonts, monoFirst, Cyrillic, FontId.Regular)).IsEqualTo(Mono);
        // Kept from before, for a window of either list.
        await Assert.That(FileOf(fonts, sansFirst, Cyrillic, FontId.Regular)).IsEqualTo(Sans);
        await Assert.That(shaper.CanRender('Я', FontId.Regular)).IsFalse(); // the app itself lists none
    }

    [Test]
    public async Task MonospaceTextHasAListOfItsOwn()
    {
        using FontLibrary fonts = Library();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper both = shaper.WithFonts(new UiFontFiles { Fallbacks = [Sans], MonospaceFallbacks = [Mono] });
        await Assert.That(FileOf(fonts, both, Cyrillic, FontId.Regular)).IsEqualTo(Sans);
        await Assert.That(FileOf(fonts, both, Cyrillic, FontId.Monospace)).IsEqualTo(Mono);

        ITextShaper one = shaper.WithFonts(new UiFontFiles { Fallbacks = [Sans] });
        await Assert.That(FileOf(fonts, one, Cyrillic, FontId.Monospace)).IsEqualTo(Sans);
    }

    // A terminal's font, added by the app or asked for by name, fell back as text does, and an added bold one to the
    // regular of the fonts listed (#29).
    [Test]
    public async Task AFontOfTheAppsOwnFallsBackAsTheUisOfItsKind()
    {
        string emoji = Font("NotoEmoji-Regular");
        using FontLibrary fonts = Library(new UiFontFiles { Fallbacks = [Sans], MonospaceFallbacks = [emoji] });
        FontId mono = fonts.Add(Mono);
        FontId bold = fonts.Add(Hebrew, weight: 650);
        FontId leaning = fonts.Add(Hebrew, oblique: true, weight: 500);
        using FontShaper shaper = fonts.CreateShaper();
        FontId named = ((ITextShaper)shaper).FindFont(Mono)!.Value;

        await Assert.That(FileOf(fonts, shaper, Emoji, mono)).IsEqualTo(emoji);
        await Assert.That(FileOf(fonts, shaper, Emoji, named)).IsEqualTo(emoji);
        await Assert.That(FileOf(fonts, shaper, Cyrillic, leaning)).IsEqualTo(Font("NotoSans-Italic"));
        await Assert.That(FileOf(fonts, shaper, Cyrillic, bold)).IsEqualTo(Sans);
        await Assert.That(WeightOf(fonts, shaper, Cyrillic, bold)).IsEqualTo(700); // the family's bold
    }

    [Test]
    public async Task AFamilyFallenBackToGivesItsOwnItalic()
    {
        using FontLibrary fonts = Library();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper themed = shaper.WithFonts(new UiFontFiles { Fallbacks = [Sans] });
        await Assert.That(FileOf(fonts, themed, Cyrillic, FontId.Italic)).IsEqualTo(Font("NotoSans-Italic"));
        // A family asked for on an element falls back as the UI's text does.
        FontId named = themed.FindFont(Hebrew)!.Value;
        await Assert.That(FileOf(fonts, themed, Cyrillic, named)).IsEqualTo(Sans);
        var namedItalic = new FontId(named.Value + FontId.Italic.Value);
        await Assert.That(FileOf(fonts, themed, Cyrillic, namedItalic)).IsEqualTo(Font("NotoSans-Italic"));
    }

    [Test]
    public async Task AThemesListTakesThePlaceOfTheAppsOwn()
    {
        using FontLibrary fonts = Library(new UiFontFiles { Fallbacks = [Sans] });
        using FontShaper shaper = fonts.CreateShaper();
        await Assert.That(FileOf(fonts, shaper, Cyrillic, FontId.Regular)).IsEqualTo(Sans);
        ITextShaper other = shaper.WithFonts(new UiFontFiles { Fallbacks = [Mono] });
        await Assert.That(FileOf(fonts, other, Cyrillic, FontId.Regular)).IsEqualTo(Mono);
        ITextShaper none = shaper.WithFonts(new UiFontFiles { Fallbacks = [] });
        await Assert.That(FileOf(fonts, none, Cyrillic, FontId.Regular)).IsEqualTo(Hebrew); // the missing glyph
        await Assert.That(ReferenceEquals(shaper.WithFonts(new UiFontFiles()), shaper)).IsTrue();
        await Assert.That(FileOf(fonts, shaper, Cyrillic, FontId.Regular)).IsEqualTo(Sans);
    }

    [Test]
    public async Task AFontThatIsNotThereIsPassedOver()
    {
        using FontLibrary fonts = Library();
        using FontShaper shaper = fonts.CreateShaper();
        string noFont = Environment.ProcessPath!;
        ITextShaper themed = shaper.WithFonts(
            new UiFontFiles { Fallbacks = [Font("NotThere"), noFont, "No Such Family 16", Mono] });
        await Assert.That(FileOf(fonts, themed, Cyrillic, FontId.Regular)).IsEqualTo(Mono);
    }

    // An emoji font listed draws emoji, wherever it is in the list, and leaves letters and digits to the text fonts.
    [Test]
    public async Task AnEmojiFontListedDrawsTheEmoji()
    {
        using FontLibrary fonts = Library();
        using FontShaper shaper = fonts.CreateShaper();
        string emoji = Font("NotoEmoji-Regular");
        ITextShaper themed = shaper.WithFonts(new UiFontFiles { Fallbacks = [emoji, Sans] });
        await Assert.That(FileOf(fonts, themed, Emoji, FontId.Regular)).IsEqualTo(emoji);
        await Assert.That(FileOf(fonts, themed, "7", FontId.Regular)).IsEqualTo(Sans);
    }

    // A long text is shaped on several threads, each with a shaper of its own.
    [Test]
    public async Task AShaperForAnotherThreadKeepsTheList()
    {
        using FontLibrary fonts = Library();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper themed = shaper.WithFonts(new UiFontFiles { Fallbacks = [Mono] });
        ITextShaper other = themed.ForAnotherThread()!;
        await Assert.That(FileOf(fonts, other, Cyrillic, FontId.Regular)).IsEqualTo(Mono);
        ((IDisposable)other).Dispose();
    }

    // It said it was added and changed nothing.
    [Test]
    public async Task AFontTheAppHasAlreadyCanBeAFallbackToo()
    {
        using FontLibrary fonts = Library();
        fonts.Add(Mono);
        await Assert.That(fonts.AddFallback(Mono)).IsTrue();
        using FontShaper shaper = fonts.CreateShaper();
        await Assert.That(FileOf(fonts, shaper, Cyrillic, FontId.Regular)).IsEqualTo(Mono);
    }

    // The UI's own monospace, say: in a window whose theme has another, its glyphs are still that file's.
    [Test]
    public async Task AFaceOfTheUisCanBeAFallbackToo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        await Assert.That(fonts.AddFallback(fonts[FontId.Monospace.Value].Path)).IsTrue();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper themed = shaper.WithFonts(HebrewOnly);
        var glyphs = new ShapedGlyph[8];
        themed.Shape(Cyrillic, FontId.Regular, 16, ref glyphs);
        FontId font = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        await Assert.That(font.Value).IsGreaterThan(FontId.MonospaceBoldItalic.Value);
        await Assert.That(fonts[font.Value].Path).IsEqualTo(Mono);
    }

    [Test]
    public async Task TextOnShowTakesAListChangedWhileTheAppRuns()
    {
        using FontLibrary fonts = Library();
        var app = new CyrillicApp { Starts = Listing(Sans) };
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        float sans = host.Find(CyrillicApp.Words, Role.Text).Bounds.Width;
        app.Next = Listing(Mono);
        host.Key(Keys.F2);
        host.Settle();
        await Assert.That(host.Find(CyrillicApp.Words, Role.Text).Bounds.Width).IsNotEqualTo(sans);
        int open = fonts.Count;
        app.Next = Listing(Sans);
        host.Key(Keys.F2);
        host.Settle();
        await Assert.That(host.Find(CyrillicApp.Words, Role.Text).Bounds.Width).IsEqualTo(sans);
        await Assert.That(fonts.Count).IsEqualTo(open);

        static Theme Listing(string file) => Theme.Dark with { Fonts = new UiFontFiles { Fallbacks = [file] } };
    }

    // Every text is laid out again for other fonts, so the same ones made again have to be known for the same.
    [Test]
    public async Task ListsOfTheSameFontsAreEqual()
    {
        var fonts = new UiFontFiles { Regular = Sans, Fallbacks = [Sans, Mono] };
        var again = new UiFontFiles { Regular = Sans, Fallbacks = [Sans, Mono] };
        await Assert.That(fonts).IsEqualTo(again);
        await Assert.That(fonts.GetHashCode()).IsEqualTo(again.GetHashCode());
        await Assert.That(fonts).IsNotEqualTo(again with { Fallbacks = [Mono, Sans] });
        await Assert.That(fonts).IsNotEqualTo(again with { Fallbacks = [Sans] });
        await Assert.That(again with { Fallbacks = [] }).IsNotEqualTo(again with { Fallbacks = null });
    }

    [Test, NotInParallel]
    public async Task TextFromAListedFontAllocatesNothingWhenSteady()
    {
        using FontLibrary fonts = Library();
        using FontShaper shaper = fonts.CreateShaper();
        ITextShaper themed = shaper.WithFonts(new UiFontFiles { Fallbacks = [Sans, Mono] });
        const string Words = "Слова, которых нет в шрифте самого текста"; // longer than what is kept shaped
        var glyphs = new ShapedGlyph[64];
        long allocated = 0;
        using (NoGc.Region())
        {
            for (int i = 0; i < 20; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                themed.Shape(Words, FontId.Regular, 14, ref glyphs);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        await Allocations.AssertNone(allocated);
    }
}

internal sealed partial class CyrillicApp : App
{
    public const string Words = "Привет";

    private bool _started;

    public Theme Starts = Theme.Dark;
    public Theme Next = Theme.Dark;

    protected override void Render()
    {
        if (!_started)
        {
            _started = true;
            Theme = Starts;
        }

        using (Content("Words").Pad(16).ItemsStart().OnKey(Keys.F2, ChangeCommand))
        {
            Text(Words);
        }
    }

    [Command]
    private void Change() => Theme = Next;
}
