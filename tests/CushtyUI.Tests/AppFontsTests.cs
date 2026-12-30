using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>The fonts of every window, changed from one place while the app runs (#29).</summary>
[NotInParallel] // they are every window's, another test's too
public class AppFontsTests
{
    private const string Words = "Plain words", Code = "Code words";

    private static readonly UiFontFiles Mono = new() { Regular = Font("NotoSansMono-Regular") };
    private static readonly UiFontFiles SemiBold = new() { Regular = Font("NotoSans-SemiBold") };

    private static string Font(string name) => Path.Combine(AppContext.BaseDirectory, "Fonts", name + ".ttf");

    private static HeadlessHost Open(FontsApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 420, Height = 240, Fonts = fonts, Render = false });
        host.Settle();
        return host;
    }

    private static float WidthOf(HeadlessHost host, string text) => host.Find(text, Role.Text).Bounds.Width;

    [After(Test)]
    public void PutBack() => AppFonts.Set(null);

    [Test]
    public async Task EveryWindowTakesThemThoseOpenedLaterToo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FontsApp { Next = Mono };
        using HeadlessHost host = Open(app, fonts);
        float own = WidthOf(host, Words);
        host.Click("Open Second", Role.Button);
        HeadlessHost second = host.Activate("Second");
        await Assert.That(WidthOf(second, Words)).IsEqualTo(own);

        // Set in the window opened last, which the first is rendered before.
        second.Click("Change", Role.Button);
        float changed = WidthOf(second, Words);
        await Assert.That(changed).IsNotEqualTo(own);
        await Assert.That(WidthOf(host, Words)).IsEqualTo(changed);

        host.Activate("First");
        host.Click("Open Third", Role.Button);
        HeadlessHost third = host.Activate("Third");
        await Assert.That(WidthOf(third, Words)).IsEqualTo(changed);

        third.Click("Change back", Role.Button);
        await Assert.That(WidthOf(host, Words)).IsEqualTo(own);
        await Assert.That(WidthOf(second, Words)).IsEqualTo(own);
        await Assert.That(WidthOf(third, Words)).IsEqualTo(own);
    }

    [Test]
    public async Task AWindowKeepsItsThemesFontsAndTakesWhatTheyLeaveOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost started = Open(new FontsApp(), fonts);
        float ownCode = WidthOf(started, Code);
        var app = new FontsApp
        {
            Theme = Theme.Dark with { Fonts = SemiBold },
            Next = Mono with { Monospace = Font("NotoSans-Regular") },
        };
        using HeadlessHost host = Open(app, fonts);
        float themes = WidthOf(host, Words);
        await Assert.That(WidthOf(host, Code)).IsEqualTo(ownCode);

        host.Click("Change", Role.Button);
        await Assert.That(WidthOf(host, Words)).IsEqualTo(themes);
        await Assert.That(WidthOf(host, Code)).IsNotEqualTo(ownCode);
    }

    [Test]
    public async Task TheirFallbacksComeBeforeTheStartsAndAfterAThemes()
    {
        string hebrew = Font("NotoSansHebrew"), sans = Font("NotoSans-Regular"), mono = Font("NotoSansMono-Regular");
        using var fonts = new FontLibrary { DiscoverFallbacks = false };
        fonts.Add(hebrew);
        fonts.UseFallbacks(new UiFontFiles { Fallbacks = [hebrew] });
        using FontShaper shaper = fonts.CreateShaper();
        var app = new UiFontFiles { Fallbacks = [mono] };
        var theme = new UiFontFiles { Fallbacks = [sans] };
        await Assert.That(FileOf(fonts, shaper.WithFonts(theme: null, app))).IsEqualTo(mono);
        await Assert.That(FileOf(fonts, shaper.WithFonts(new UiFontFiles(), app))).IsEqualTo(mono);
        await Assert.That(FileOf(fonts, shaper.WithFonts(theme, app))).IsEqualTo(sans);
    }

    // The file a Cyrillic letter, which Hebrew hasn't, is drawn from.
    private static string FileOf(FontLibrary fonts, ITextShaper shaper)
    {
        var glyphs = new ShapedGlyph[8];
        shaper.Shape("Я", FontId.Regular, 16, ref glyphs);
        return fonts[GlyphIds.Font(glyphs[0].Glyph, FontId.Regular).Value].Path;
    }
}

internal sealed partial class FontsApp : App
{
    public string Named = "First";
    public UiFontFiles? Next;

    protected override void Render()
    {
        using (Content(Named).Pad(16).Gap(8).ItemsStart())
        {
            Text("Plain words");
            Text("Code words").Font(FontId.Monospace);
            Button("Change", ChangeCommand);
            Button("Change back", ChangeBackCommand);
            Button("Open Second", OpenCommand("Second"));
            Button("Open Third", OpenCommand("Third"));
        }
    }

    [Command]
    private void Change() => AppFonts.Set(Next);

    [Command]
    private void ChangeBack() => AppFonts.Set(null);

    [Command]
    private void Open(string name) =>
        OpenWindow(new FontsApp { Named = name, Next = Next }, new WindowOptions { Title = name });
}
