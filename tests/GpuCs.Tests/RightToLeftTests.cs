using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A language written right to left lays the window out turned round: a row's first child at its right, a start
// padding on the right, Left and Right keys stepping the other way. The language is the process's, so each test runs
// alone and puts English back.
[NotInParallel]
public class RightToLeftTests
{
    [Test]
    public async Task ARowRunsFromTheRight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("pseudo-rtl");
        using HeadlessHost host = CommandTests.Open(new MirroredApp(), fonts);
        host.Settle();
        SemanticNode first = host.Find("First", Role.Button);
        SemanticNode second = host.Find("Second", Role.Button);
        SemanticNode kept = host.Find("Kept first", Role.Button);
        SemanticNode keptSecond = host.Find("Kept second", Role.Button);
        SemanticNode padded = host.Find("Padded", Role.Button);
        AppLanguage.Set("en");

        await Assert.That(first.Bounds.X).IsGreaterThan(second.Bounds.X);
        await Assert.That(first.Bounds.Right).IsEqualTo(400 - MirroredApp.Pad); // the root's padding at its end
        await Assert.That(kept.Bounds.X).IsLessThan(keptSecond.Bounds.X); // Mirror(false): left to right
        await Assert.That(padded.Bounds.Right).IsEqualTo(400 - MirroredApp.Pad - MirroredApp.Start);
    }

    // The border was drawn on the old side until the element's look next changed.
    [Test]
    public async Task ABorderOnTheStartGoesOverWhenTheLanguageTurnsTheWindowRound()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var app = new SceneApp(ui =>
            ui.Box().Id(1).Absolute(100, 20).Size(200, 60).Fill(ColorF.White).BorderStart(10, ColorF.Black));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts });
        host.Settle();
        float english = host.Capture().Pixel(105, 50)[0];
        AppLanguage.Set("pseudo-rtl");
        app.Rerender();
        host.Settle();
        float left = host.Capture().Pixel(105, 50)[0];
        float right = host.Capture().Pixel(295, 50)[0];
        AppLanguage.Set("en");

        await Assert.That(english).IsEqualTo(0);
        await Assert.That(left).IsEqualTo(255);
        await Assert.That(right).IsEqualTo(0);
    }

    [Test]
    public async Task InEnglishTheSameRowRunsFromTheLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new MirroredApp(), fonts);
        host.Settle();

        await Assert.That(host.Find("First", Role.Button).Bounds.X).IsEqualTo(MirroredApp.Pad);
        await Assert.That(host.Find("Padded", Role.Button).Bounds.X).IsEqualTo(MirroredApp.Pad + MirroredApp.Start);
    }

    [Test]
    public async Task LeftMovesASliderUpRightToLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("pseudo-rtl");
        var app = new QuietFieldApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Focus("Volume", Role.Slider);
        host.Key(Keys.Left);
        host.Settle();
        float afterLeft = app.Volume.Value;
        host.Key(Keys.Right);
        host.Key(Keys.Right);
        host.Settle();
        float afterRight = app.Volume.Value;
        AppLanguage.Set("en");

        await Assert.That(afterLeft).IsEqualTo(41);
        await Assert.That(afterRight).IsEqualTo(39);
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task ATurnedRoundPageAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("ar");
        var app = new TranslatedApp { CountsUp = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        SemanticNode discard = host.Find(Strings.Discard + ", " + Strings.NewMessages(3).ToString(), Role.Button);
        float x = discard.Bounds.X + (discard.Bounds.Width / 2);
        float y = discard.Bounds.Y + (discard.Bounds.Height / 2);
        for (int i = 0; i < 10; i++)
        {
            host.Click(x, y);
            host.Settle();
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                host.Click(x, y);
                host.Settle();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        AppLanguage.Set("en");
        await Allocations.AssertNone(bytes);
    }

    // They scroll sideways when they don't fit, which a scroller's content otherwise does left to right.
    [Test]
    [Arguments(400)]
    [Arguments(150)]
    public async Task TabsRunFromTheRight(int width)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new MirroredTabsApp(),
            new HeadlessOptions { Width = width, Height = 200, Fonts = fonts, Language = "pseudo-rtl" });
        host.Settle();
        float right = width - MirroredApp.Pad;
        SemanticNode first = host.Find("First", Role.Tab);
        await Assert.That(first.Bounds.Right).IsEqualTo(right).Within(1);
        await Assert.That(first.Bounds.X).IsGreaterThanOrEqualTo(host.Find("Second", Role.Tab).Bounds.Right);

        // Narrower or wider, it still starts at the first.
        host.Resize(width - 20, 200);
        host.Settle();
        await Assert.That(host.Find("First", Role.Tab).Bounds.Right).IsEqualTo(right - 20).Within(1);
    }

    // An address reads left to right in any language, in a field or a badge: what TextDirection is for.
    [Test]
    public async Task ABadgesTextDirectionReachesItsText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BadgeDirectionApp(),
            new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts, Language = "ar" });
        host.Settle();
        List<SemanticNode> badges = host.FindAll("200 OK");
        var shot = host.Capture();
        int differ = 0;
        for (int y = 0; y < (int)badges[0].Bounds.Height; y++)
        {
            for (int x = 0; x < (int)badges[0].Bounds.Width; x++)
            {
                byte one = shot.Pixel((int)badges[0].Bounds.X + x, (int)badges[0].Bounds.Y + y)[1];
                byte other = shot.Pixel((int)badges[1].Bounds.X + x, (int)badges[1].Bounds.Y + y)[1];
                differ += Math.Abs(one - other) > 40 ? 1 : 0;
            }
        }

        await Assert.That(badges[1].Bounds.X).IsEqualTo(badges[0].Bounds.X);
        await Assert.That(differ).IsGreaterThan(20).Because("Arabic turns the first round and not the second");
    }

}

// Two rows of buttons, one turned round with the language and one kept left to right, and a button after a padding
// at its start.
internal sealed partial class MirroredTabsApp : App
{
    protected override void Render()
    {
        Root.Pad(MirroredApp.Pad);
        using (Tabs().Label("Pages"))
        {
            Tab("First", true, NoneCommand);
            Tab("Second", false, NoneCommand);
            Tab("Third", false, NoneCommand);
        }
    }

    [Command]
    private void None()
    {
    }
}

internal sealed class BadgeDirectionApp : App
{
    protected override void Render()
    {
        Root.Pad(MirroredApp.Pad).Gap(8).ItemsStart();
        Badge("200 OK");
        Badge("200 OK").TextDirection(TextDirection.LeftToRight);
    }
}

internal sealed partial class MirroredApp : App
{
    public const float Pad = 16;
    public const float Start = 40;

    protected override void Render()
    {
        Root.Pad(Pad).Gap(8).ItemsStart();
        using (Row().Gap(8))
        {
            Button("First", NoneCommand);
            Button("Second", NoneCommand);
        }

        using (Row().Gap(8).Mirror(false))
        {
            Button("Kept first", NoneCommand);
            Button("Kept second", NoneCommand);
        }

        using (Row().PadStart(Start))
        {
            Button("Padded", NoneCommand);
        }
    }

    [Command]
    private void None()
    {
    }
}

// An element in a language of its own: an Arabic quote in an English page runs right to left, what is in it too, and
// a screen reader is told its language; the app's language is what text is shaped in otherwise.
[NotInParallel]
public class ElementLanguageTests
{
    [Test]
    public async Task AQuoteInArabicRunsRightToLeftInAnEnglishPage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new QuoteApp(), fonts);
        host.Settle();
        SemanticNode first = host.Find("First", Role.Button);
        SemanticNode second = host.Find("Second", Role.Button);
        SemanticNode english = host.Find("English", Role.Button);

        await Assert.That(first.Bounds.X).IsGreaterThan(second.Bounds.X);
        await Assert.That(first.Language).IsEqualTo("ar"); // what is in it is in its language
        await Assert.That(english.Language).IsNull();
        await Assert.That(english.Bounds.X).IsEqualTo(QuoteApp.Pad);
    }

    [Test]
    public async Task TextIsShapedInTheAppsLanguage()
    {
        AppLanguage.Set("ar");
        uint arabic = GpuCs.Text.TextLanguage.App;
        AppLanguage.Set("en");

        await Assert.That(arabic).IsEqualTo(0x41524120u); // 'ARA '
        await Assert.That(GpuCs.Text.TextLanguage.App).IsEqualTo(0x454E4720u); // 'ENG '
        await Assert.That(GpuCs.Text.TextLanguage.TagOf("sr-Latn")).IsEqualTo(0x53524220u); // 'SRB '
        await Assert.That(GpuCs.Text.TextLanguage.TagOf("zh-TW")).IsEqualTo(0x5A485420u); // 'ZHT '
        await Assert.That(GpuCs.Text.TextLanguage.TagOf("tlh")).IsEqualTo(0u);
    }

    // A select key of the Gallery's: a line for each section, French agreeing its words with each.
    [Test]
    public async Task ASelectKeyTakesTheLineForTheMember()
    {
        AppLanguage.Set("fr");
        string security = Strings.SettingsSaved(SettingsPage.Section.Security).ToString();
        string preferences = Strings.SettingsSaved(SettingsPage.Section.Preferences).ToString();
        string other = Strings.SettingsSaved((SettingsPage.Section)9).ToString();
        AppLanguage.Set("en");

        await Assert.That(security).IsEqualTo("Sécurité enregistrée.");
        await Assert.That(preferences).IsEqualTo("Préférences enregistrées.");
        await Assert.That(other).IsEqualTo("Réglages enregistrés.");
        await Assert.That(Strings.SettingsSaved(SettingsPage.Section.Profile).ToString()).IsEqualTo("Profile saved.");
    }

    // For a translator: each language shipped, how many keys it has and the ones it lacks.
    [Test]
    public async Task TheReportSaysWhatEachLanguageLacks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp(), fonts);
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("lang report\n"), output, interactive: false);
        string said = output.ToString();

        await Assert.That(said).Contains("en (English), the source: ");
        await Assert.That(said).Contains("fr (Français): ");
        await Assert.That(said).Contains("ar (العربية): ");
        await Assert.That(said).Contains("all translated");
    }
}

// A row of buttons in Arabic in an English page, and one in English after it.
internal sealed partial class QuoteApp : App
{
    public const float Pad = 16;

    protected override void Render()
    {
        Root.Pad(Pad).Gap(8).ItemsStart();
        using (Row().Gap(8).Language("ar"))
        {
            Button("First", NoneCommand);
            Button("Second", NoneCommand);
        }

        Button("English", NoneCommand);
    }

    [Command]
    private void None()
    {
    }
}
