using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A language written right to left lays the window out turned round: a row's first child at its right, a start
// padding on the right, Left and Right keys stepping the other way. The language is the process's, so each test runs
// alone and puts English back.
[NotInParallel]
public class RightToLeftTests
{
    // One skipped at its picture, where nothing is drawn, left the tests after it running right to left.
    [Test]
    public async Task ATestThatStopsHalfWayLeavesTheLanguageAsItWas()
    {
        string? before = AppLanguage.Asked;
        await Assert.That(async () => await new SkipUndrawn().ExecuteTest(TestContext.Current!, () =>
        {
            AppLanguage.Set("pseudo-rtl");
            throw new NotSupportedException();
        })).Throws<NotSupportedException>();
        await Assert.That(AppLanguage.Asked).IsEqualTo(before);
        await Assert.That(AppLanguage.IsRightToLeft).IsFalse();
    }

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

    // A panel of text over a map: the map stays left to right, and its panel follows the language, in what it lays
    // out and in what it draws.
    [Test]
    public async Task MirrorTrueInsideMirrorFalseFollowsTheLanguage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("pseudo-rtl");
        using HeadlessHost host = new(
            new PanelOverMapApp(), new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        SemanticNode first = host.Find("First", Role.Button);
        SemanticNode second = host.Find("Second", Role.Button);
        RgbaImage shot = host.Capture();
        AppLanguage.Set("en");

        await Assert.That(first.Bounds.X).IsGreaterThan(second.Bounds.X);
        await Assert.That(shot.Pixel(20, 80)[0] > 200).IsTrue(); // the line from the panel's start is at its right
        await Assert.That(shot.Pixel(380, 80)[0] < 50).IsTrue();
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

    // A message goes the way its own words do in an app of any language: asked for as Auto, it took the app's.
    [Test]
    public async Task TextAskedToGoItsOwnWayDoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new OwnDirectionApp(),
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Language = "ar" });
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(IsAtLeft(host, shot, "The app's")).IsFalse();
        await Assert.That(IsAtLeft(host, shot, "Its own")).IsTrue();
        await Assert.That(IsAtLeft(host, shot, "Its row's")).IsTrue();
        await Assert.That(IsAtLeft(host, shot, "A document's")).IsTrue();
    }

    // Whether what's drawn along a text's box is in the left of it, not the right.
    private static bool IsAtLeft(HeadlessHost host, RgbaImage shot, string text)
    {
        int middle = (int)host.Find(text).Bounds.Center.Y;
        (int left, int right) = (0, 0);
        for (int y = middle - 6; y < middle + 6; y++)
        {
            for (int x = 1; x < shot.Width; x++)
            {
                int change = Math.Abs(shot.Pixel(x, y)[1] - shot.Pixel(x - 1, y)[1]);
                if (x < shot.Width / 2)
                {
                    left += change;
                }
                else
                {
                    right += change;
                }
            }
        }

        return left > right;
    }

    // A colour's code reads the same in any language: #C0392B, not C0392B#.
    [Test]
    public async Task AColoursCodeReadsLeftToRight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ColourCodeApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Language = "ar" });
        host.Settle();

        // Its last character is a letter, not the #: the code's own text, as it is drawn by itself below it.
        RectF field = host.Find("Text colour").Bounds;
        RectF code = host.Find("#C0392B", Role.Text).Bounds;
        RgbaImage shot = host.Capture();
        int best = int.MaxValue;
        for (int right = (int)(field.X + code.Width); right < (int)field.Right; right++)
        {
            best = Math.Min(best, Differing(shot, right, (int)(field.Y + (field.Height / 2)), code));
        }

        await Assert.That(best).IsLessThan(20).Because("the code is drawn somewhere in the field as it is by itself");
    }

    // How many pixels differ between the text placed at code and what ends at right, centred at middle, over the
    // rows of its letters; the fill behind each may differ a little.
    private static int Differing(RgbaImage shot, int right, int middle, RectF code)
    {
        int best = int.MaxValue;
        for (int shift = -2; shift <= 2; shift++)
        {
            int differ = 0;
            for (int row = -5; row <= 5; row++)
            {
                for (int back = 1; back < (int)code.Width; back++)
                {
                    byte one = shot.Pixel(right - back, middle + shift + row)[1];
                    int y = (int)(code.Y + (code.Height / 2)) + row;
                    byte other = shot.Pixel((int)code.Right - back, y)[1];
                    differ += Math.Abs(one - other) > 60 ? 1 : 0;
                }
            }

            best = Math.Min(best, differ);
        }

        return best;
    }

    // A table wider than its window starts at the right, each title over its cells as it scrolls, and the columns
    // pinned at the start and the end are held at the right and the left.
    [Test]
    [Arguments(0, 0)]
    [Arguments(1, 1)]
    public async Task ATableWiderThanItsWindowRunsFromTheRight(int pinnedAtStart, int pinnedAtEnd)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WideTableApp();
        app.Columns.PinnedAtStart = pinnedAtStart;
        app.Columns.PinnedAtEnd = pinnedAtEnd;
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 460, Height = 200, Fonts = fonts, Language = "ar" });
        host.Settle();
        await Assert.That(Placed(host, "Name", Role.ColumnHeader).Right).IsEqualTo(460f).Within(6);
        await AssertTitlesOverCells(host);
        float city = Placed(host, "City", Role.ColumnHeader).X;
        float year = Placed(host, "Year", Role.ColumnHeader).X;
        await Assert.That(pinnedAtEnd == 0 || Math.Abs(year) < 6).IsTrue();

        host.Wheel(230, 120, -100, 0);
        host.Settle();
        await Assert.That(Placed(host, "City", Role.ColumnHeader).X).IsEqualTo(city + 100).Within(1);
        float moved = Placed(host, "Year", Role.ColumnHeader).X - year;
        await Assert.That(moved).IsEqualTo(pinnedAtEnd == 0 ? 100 : 0).Within(1);
        await AssertTitlesOverCells(host);
    }

    // Where it is, what clips it left out.
    private static RectF Placed(HeadlessHost host, string name, Role role) =>
        host.Snapshot.TryGetBounds(host.Find(name, role).VisualId, out RectF bounds) ? bounds : default;

    private static async Task AssertTitlesOverCells(HeadlessHost host)
    {
        foreach (string column in (string[])["Name", "City", "Year"])
        {
            RectF title = Placed(host, column, Role.ColumnHeader);
            RectF cell = Placed(host, $"{column} 1", Role.TableCell);
            await Assert.That(cell.X).IsEqualTo(title.X).Within(5).Because(column);
            await Assert.That(cell.Right).IsEqualTo(title.Right).Within(5).Because(column);
        }
    }

    private static byte Red(RgbaImage picture, int x, int y) => picture.Pixels[((y * picture.Width) + x) * 4];

    // An open row's arrow turned clockwise whichever way it pointed closed, so right to left it pointed up.
    [Test]
    public async Task AnOpenTreeRowsArrowPointsDownRightToLeft()
    {
        try
        {
            using FontLibrary fonts = Headless.BundledFonts();
            AppLanguage.Set("ar");
            using var host = new HeadlessHost(
                new OwnRowsApp(), new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
            host.Settle();
            RectF row = host.Semantics().First(node => node.Role == Role.TreeItem).Bounds;
            RgbaImage picture = host.Capture();

            // The arrow is in the row's first 20 px, from the right: its arms are apart at the top and meet below.
            var arrow = new RectF(row.Right - 20, row.Center.Y - 8, 20, 16);
            List<int> widths = [];
            for (int y = (int)arrow.Y; y < (int)arrow.Bottom; y++)
            {
                byte ground = Red(picture, (int)arrow.X, y);
                List<int> inked = [.. Enumerable.Range((int)arrow.X, 20)
                    .Where(x => Math.Abs(Red(picture, x, y) - ground) > 40)];
                if (inked.Count > 0)
                {
                    widths.Add(inked[^1] - inked[0]);
                }
            }

            await Assert.That(widths.Count).IsGreaterThan(2);
            await Assert.That(widths[0]).IsGreaterThan(widths[^1]);
        }
        finally
        {
            AppLanguage.Set("en");
        }
    }
}

internal sealed partial class WideTableApp : App
{
    public readonly TableState Columns = new(
        new TableColumn("Name", 200), new TableColumn("City", 200), new TableColumn("Year", 200))
    {
        ScrollSideways = true,
    };

    protected override void Render()
    {
        Root.Pad(0);
        using (Container table = Table(Columns, 50, ChangedCommand, id: "table", label: "People"))
        {
            foreach (int row in table.RowsOnScreen)
            {
                using (TableRow(Columns, row))
                {
                    Text($"Name {row}");
                    Text($"City {row}");
                    Text($"Year {row}");
                }
            }
        }
    }

    [Command]
    private void Changed()
    {
    }
}

internal sealed partial class ColourCodeApp : App
{
    private readonly ColorState _colour = new(new ColorF(0xC0 / 255f, 0x39 / 255f, 0x2B / 255f));

    protected override void Render()
    {
        Root.Pad(MirroredApp.Pad).Gap(8).ItemsStart();
        ColorField(_colour, ChangedCommand, label: "Text colour");
        Text("#C0392B").TextDirection(TextDirection.LeftToRight);
    }

    [Command]
    private void Changed()
    {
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

internal sealed class OwnDirectionApp : App
{
    private static readonly MarkdownDocument Document = MarkdownDocument.Parse("A document's");

    protected override void Render()
    {
        Root.Pad(MirroredApp.Pad).Gap(8);
        Text("The app's").FillWidth();
        Text("Its own").FillWidth().TextDirection(TextDirection.Auto);
        using (Column().FillWidth().TextDirection(TextDirection.Auto))
        {
            Text("Its row's").FillWidth();
        }

        Markdown(Document).FillWidth().TextDirection(TextDirection.Auto);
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

internal sealed partial class PanelOverMapApp : App
{
    protected override void Render()
    {
        Root.Fill(ColorF.White);
        using (Column().FillWidth().Mirror(false))
        {
            using (Row().Gap(8).Mirror(true))
            {
                Button("First", NoneCommand);
                Button("Second", NoneCommand);
            }

            using (Column().Absolute(0, 60).Size(400, 40).Mirror(true))
            {
                Line(0, 20, 60, 20, ColorF.Black, 6);
            }
        }
    }

    [Command]
    private void None()
    {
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
        uint arabic = CushtyUI.Text.TextLanguage.App;
        AppLanguage.Set("en");

        await Assert.That(arabic).IsEqualTo(0x41524120u); // 'ARA '
        await Assert.That(CushtyUI.Text.TextLanguage.App).IsEqualTo(0x454E4720u); // 'ENG '
        await Assert.That(CushtyUI.Text.TextLanguage.TagOf("sr-Latn")).IsEqualTo(0x53524220u); // 'SRB '
        await Assert.That(CushtyUI.Text.TextLanguage.TagOf("zh-TW")).IsEqualTo(0x5A485420u); // 'ZHT '
        await Assert.That(CushtyUI.Text.TextLanguage.TagOf("tlh")).IsEqualTo(0u);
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

        await Assert.That(security).IsEqualTo("Réglages de sécurité enregistrés.");
        await Assert.That(preferences).IsEqualTo("Préférences enregistrées.");
        await Assert.That(other).IsEqualTo("Réglages enregistrés.");
        await Assert.That(Strings.SettingsSaved(SettingsPage.Section.Profile).ToString()).IsEqualTo("Profile saved.");
    }

    // French puts a space before a colon or a semicolon, one that doesn't break: the mark never starts a line.
    [Test]
    public async Task FrenchKeepsItsMarksWithTheWordBefore()
    {
        AppLanguage.Set("fr");
        string[] texts =
        [
            Strings.DateIntro.ToString(),
            Strings.PreferencesHint.ToString(),
        ];
        AppLanguage.Set("en");

        await Assert.That(texts[0]).Contains("\u00A0:");
        await Assert.That(texts[1]).Contains("\u00A0;");
        foreach (string text in texts)
        {
            await Assert.That(text).DoesNotContain(" :");
            await Assert.That(text).DoesNotContain(" ;");
        }
    }

    // An arrival today is said as today, not as in 0 days.
    [Test]
    public async Task AnArrivalTodayIsSaidAsToday()
    {
        var day = new DateOnly(2026, 11, 15);
        AppLanguage.Set("fr");
        string french = Strings.ArrivingToday(day).ToString();
        AppLanguage.Set("ar");
        string arabic = Strings.ArrivingToday(day).ToString();
        AppLanguage.Set("en");

        await Assert.That(Strings.ArrivingToday(day).ToString()).IsEqualTo("Sunday 15 November, today.");
        await Assert.That(french).IsEqualTo("Le dimanche 15 novembre, aujourd'hui.");
        await Assert.That(arabic).Contains("اليوم");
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
