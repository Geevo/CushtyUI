using System.Globalization;
using System.Numerics;
using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A page in the app's language: the Gallery's Strings keys and phrases written into the render's text, in French
// once the language is set, in every window, with nothing allocated a frame. The language is the process's, so each
// test runs alone and puts English back.
[NotInParallel]
public class LanguageTests
{
    // The controls show some of them and a window's menus others, and those two know nothing of each other.
    [Test]
    public async Task OwnWordsAreInTheLibraryAllThatShowsThemIsBuiltOn() =>
        await Assert.That(typeof(CushtyWords).Assembly == typeof(AppBase).Assembly).IsTrue();

    [Test]
    public async Task KeysAndPhrasesShowTheLanguageSet()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var app = new TranslatedApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        await Assert.That(host.Find("Settings", Role.Text)).IsNotNull();
        await Assert.That(host.Find("1 new message", Role.Text)).IsNotNull();
        await Assert.That(host.Find("Discard, 3 new messages", Role.Button)).IsNotNull();
        await Assert.That(host.Find("2 new messages · Chat", Role.Text)).IsNotNull();
        await Assert.That(host.Find("4 new messages", Role.Button)).IsNotNull(); // a phrase as a label, twice a render
        await Assert.That(host.Find("5 new messages", Role.Switch)).IsNotNull();
        await Assert.That(host.Find("Sunday 8 March, in 12 days.", Role.Text)).IsNotNull();
        await Assert.That(host.Find("Total 1,234.50", Role.Text)).IsNotNull();

        host.Click("Discard, 3 new messages", Role.Button); // it sets the language: the page renders again in it
        await Assert.That(app.Language).IsEqualTo("fr");
        await Assert.That(host.Find("Réglages", Role.Text)).IsNotNull();
        await Assert.That(host.Find("1 nouveau message", Role.Text)).IsNotNull();
        await Assert.That(host.Find("Annuler, 3 nouveaux messages", Role.Button)).IsNotNull();
        await Assert.That(host.Find("2 nouveaux messages · Chat", Role.Text)).IsNotNull();
        await Assert.That(host.Find("4 nouveaux messages", Role.Button)).IsNotNull();
        await Assert.That(host.Find("5 nouveaux messages", Role.Switch)).IsNotNull();

        // Its dates and numbers as French writes them, in a phrase and in a hole of the page's own.
        await Assert.That(host.Find("Le dimanche 8 mars, dans 12 jours.", Role.Text)).IsNotNull();
        await Assert.That(host.Find("Total 1\u202F234,50", Role.Text)).IsNotNull();
        AppLanguage.Set("en");
    }

    // An English app wrote ¤1,234.50 and the month first for everyone: it's the person's own way now, and in another
    // language that language's, with their money.
    [Test]
    public async Task MoneyAndDatesAreThePersonsOwn()
    {
        var british = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        british.NumberFormat.CurrencySymbol = "£";
        british.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
        var day = new DateOnly(2026, 3, 8);
        AppLanguage.Set("en");
        await Assert.That(day.ToString("d", AppLanguage.Culture)).IsEqualTo("03/08/2026");
        AppLanguage.UsePerson(british, "en");
        try
        {
            await Assert.That(1234.5.ToString("C", AppLanguage.Culture)).IsEqualTo("£1,234.50");
            await Assert.That(day.ToString("d", AppLanguage.Culture)).IsEqualTo("08/03/2026");

            AppLanguage.Set("fr");
            await Assert.That(1234.5.ToString("C", AppLanguage.Culture)).IsEqualTo("1\u202F234,50 £");
            await Assert.That(day.ToString("d", AppLanguage.Culture)).IsEqualTo("08/03/2026");
        }
        finally
        {
            AppLanguage.UsePerson(CultureInfo.InvariantCulture, "iv");
            AppLanguage.Set("en");
        }
    }

    // An app with no German wrote a German's 9 March as 03/09/2026: English only standing in for their language, dates
    // and numbers are still theirs. English they picked keeps its names of months, with the numbers of where they are.
    [Test]
    public async Task ALanguageTheAppDoesntHaveKeepsThePersonsFormats()
    {
        var german = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        german.NumberFormat.NumberDecimalSeparator = ",";
        german.NumberFormat.NumberGroupSeparator = ".";
        german.DateTimeFormat.ShortDatePattern = "dd.MM.yyyy";
        german.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        german.DateTimeFormat.MonthNames =
        [
            "Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November",
            "Dezember", "",
        ];
        german.DateTimeFormat.MonthGenitiveNames = german.DateTimeFormat.MonthNames;
        var day = new DateOnly(2026, 3, 9);
        AppLanguage.UsePerson(german, "de");
        try
        {
            AppLanguage.Set("de-DE");
            await Assert.That(AppLanguage.Shown).IsEqualTo("en");
            await Assert.That(day.ToString("d", AppLanguage.Culture)).IsEqualTo("09.03.2026");
            await Assert.That(day.ToString("d MMMM", AppLanguage.Culture)).IsEqualTo("9 März");
            await Assert.That(1234.5.ToString("N1", AppLanguage.Culture)).IsEqualTo("1.234,5");
            await Assert.That(AppLanguage.Culture.DateTimeFormat.FirstDayOfWeek).IsEqualTo(DayOfWeek.Monday);

            AppLanguage.Set("en");
            await Assert.That(day.ToString("d", AppLanguage.Culture)).IsEqualTo("09.03.2026");
            await Assert.That(day.ToString("d MMMM", AppLanguage.Culture)).IsEqualTo("9 March");
            await Assert.That(1234.5.ToString("N1", AppLanguage.Culture)).IsEqualTo("1.234,5");

            AppLanguage.Set("fr");
            await Assert.That(day.ToString("d MMMM", AppLanguage.Culture)).IsEqualTo("9 mars");
        }
        finally
        {
            AppLanguage.UsePerson(CultureInfo.InvariantCulture, "iv");
            AppLanguage.Set("en");
        }
    }

    // The pseudo language: every key's words longer and bracketed, so check untranslated finds the words that came
    // from no key, and passes those marked as the person's own.
    [Test]
    public async Task CheckUntranslatedFindsWordsFromNoKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp { HasOwnWords = true }, fonts);
        host.Settle();
        var before = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("check untranslated\n"), before, interactive: false);
        await Assert.That(before.ToString()).Contains("lang pseudo first"); // in English the check can't tell

        var output = new StringWriter();
        int code = HeadlessScript.Execute(
            host, new StringReader("lang pseudo\ncheck untranslated\nlang en\n"), output, interactive: false);
        string said = output.ToString();
        await Assert.That(code).IsNotEqualTo(0).Because(said);
        await Assert.That(said).Contains("shows \"Words from no key\"");
        await Assert.That(said).DoesNotContain("A note of the person's own");
        await Assert.That(said).DoesNotContain("Réglages");
        await Assert.That(host.Find("Settings", Role.Text)).IsNotNull();
    }

    // A date in the region's words was reported as words from no key, with two fixes that are both wrong for one, and
    // so was a colour field's value. Words round the date still are, and a day's name written by hand.
    [Test]
    public async Task ADatesWordsNeedNoKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new DatedApp(), fonts);
        host.Settle();
        string said = HeadlessScriptTests.Run(host, "lang pseudo\ncheck untranslated\nlang en");
        await Assert.That(said).Contains("shows \"Due Monday, 9 March\"");
        await Assert.That(said).Contains("shows \"Tuesday\"");
        await Assert.That(said.Split("came from no key").Length - 1).IsEqualTo(2).Because(said);
    }

    // Sweep's pseudo pass finds the words from no key as check untranslated does, each once with the size it was in,
    // and leaves them out where asked.
    [Test]
    public async Task SweepFindsWordsFromNoKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp { HasOwnWords = true }, fonts);
        host.Settle();
        string said = HeadlessScriptTests.Run(host, "sweep 500x400 untranslated");
        await Assert.That(said).Contains("1 problem(s)");
        await Assert.That(said).Contains(" pseudo] ").And.Contains("shows \"Words from no key\"");
        await Assert.That(HeadlessScriptTests.Run(host, "sweep 500x400 -untranslated"))
            .DoesNotContain("Words from no key");
        await Assert.That(AppLanguage.Current).IsEqualTo("en");
    }

    // Another window rendered once more after the first sweep in a process where nothing had asked for a language.
    [Test]
    public async Task ASweepThatTriesNoLanguageChangesNone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Restore(null);
        try
        {
            var other = new TranslatedApp();
            using HeadlessHost otherHost = CommandTests.Open(other, fonts);
            otherHost.Settle();
            int renders = other.RenderStats.RenderCount;
            var swept = new SceneApp(ui => ui.Text("Words from no key"));
            var size = new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts };
            using var host = new HeadlessHost(swept, size);
            HeadlessScriptTests.Run(host, "sweep 500x400 light");
            otherHost.Settle();
            await Assert.That(other.RenderStats.RenderCount).IsEqualTo(renders);
            await Assert.That(AppLanguage.Asked).IsNull();
        }
        finally
        {
            AppLanguage.Set("en");
        }
    }

    // What two languages break names both, not the first alone.
    [Test]
    public async Task SweepNamesEachLanguageAProblemIsIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp { HasNarrowTitle = true }, fonts);
        host.Settle();
        string said = HeadlessScriptTests.Run(host, "textscale 1.5\nsweep 500x400 light text-fit");
        await Assert.That(said).DoesNotContain(" text 1.5x"); // the text is that large already
        await Assert.That(said).Contains("[500x400 light pseudo+light pseudo-rtl]");
    }

    // A page not translated yet has dozens of such words: a few are shown, and what lists the rest.
    [Test]
    public async Task SweepShowsAFewOfManyWordsFromNoKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var app = new TranslatedApp { HasManyOwnWords = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        string said = HeadlessScriptTests.Run(host, "sweep 500x400");
        await Assert.That(said).Contains("shows \"Three\"").And.Contains("3 more words from no key");
        await Assert.That(said).DoesNotContain("shows \"Four\"");
        await Assert.That(HeadlessScriptTests.Run(host, "sweep 500x400 untranslated")).Contains("shows \"Six\"");
    }

    // An app that opened in English goes back to it, shipped or not.
    [Test]
    public async Task LangResetGoesBackToTheLanguageItOpenedIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp(), fonts);
        string said = HeadlessScriptTests.Run(host, "lang pseudo-rtl");
        await Assert.That(said).DoesNotContain("error:");
        await Assert.That(AppLanguage.Current).IsEqualTo("pseudo-rtl");
        said = HeadlessScriptTests.Run(host, "lang reset");
        await Assert.That(said).DoesNotContain("error:");
        await Assert.That(AppLanguage.Current).IsEqualTo("en");
    }

    // A language the app doesn't ship said ok and showed the page in its source language.
    [Test]
    [Arguments("lang de", false)]
    [Arguments("lang he", true)]
    public async Task AScriptSaysTheAppIsNotInALanguage(string command, bool rightToLeft)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp(), fonts);
        string said = HeadlessScriptTests.Run(host, command);

        await Assert.That(said).Contains("error:").And.Contains("the app isn't in").And.Contains("fr");
        await Assert.That(said.Contains("pseudo-rtl shows")).IsEqualTo(rightToLeft);
        await Assert.That(AppLanguage.Current).IsEqualTo("en");
        await Assert.That(HeadlessScriptTests.Run(host, "lang fr-CA\nlang en")).DoesNotContain("error:");
    }

    [Test]
    public async Task EveryWindowRendersInTheNewLanguage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        var app = new TranslatedApp { OpensWindow = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Click("Discard, 3 new messages", Role.Button); // opens a second window, whose button sets French
        HeadlessHost second = host.Activate("Second");
        await Assert.That(second.Find("Save changes", Role.Button)).IsNotNull();
        second.Click("Save changes", Role.Button);
        host.Settle();
        await Assert.That(second.Find("Enregistrer", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Réglages", Role.Text)).IsNotNull(); // the first window, which ran no command
        AppLanguage.Set("en");
    }

    [Test]
    public async Task TheScriptsLangSetsAndSaysTheLanguage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        using HeadlessHost host = CommandTests.Open(new TranslatedApp(), fonts);
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(
            host, new StringReader("lang\nlang fr-CA\nexpect \"Réglages\" text present\nlang\nlang en\n"), output,
            interactive: false);
        string said = output.ToString();
        await Assert.That(code).IsEqualTo(0).Because(said);
        await Assert.That(said).Contains("lang=en; ships en (English), ar (العربية), fr (Français)");
        await Assert.That(said).Contains("lang=fr-CA; ships");
        await Assert.That(host.Find("Settings", Role.Text)).IsNotNull();
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    [Arguments("fr")]
    [Arguments("pseudo")]
    public async Task APageOfPhrasesAllocatesNothing(string language)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set(language);
        var app = new TranslatedApp { CountsUp = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        SemanticNode discard = host.Find(Strings.Discard + ", " + Strings.NewMessages(3).ToString(), Role.Button);
        var centre = new Vector2(
            discard.Bounds.X + (discard.Bounds.Width / 2), discard.Bounds.Y + (discard.Bounds.Height / 2));
        void Round()
        {
            host.Click(centre.X, centre.Y);
            host.Settle();
        }

        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                Round();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        AppLanguage.Set("en");
        await Allocations.AssertNone(bytes);
    }
}

// Dates in the region's words: alone, as a control's name, and among words with no key.
internal sealed partial class DatedApp : App
{
    private readonly DateOnly _day = new(2026, 3, 9);
    private readonly ColorState _colour = new(new ColorF(0.1f, 0.4f, 0.9f));

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        Text(Strings.SettingsTitle);
        Text($"{_day:dddd d MMMM}");
        Text($"{_day:MMMM} · {_day.AddDays(1):ddd}");
        Button("×", NothingCommand, label: $"{_day:D}");
        Text($"Due {_day:dddd, d MMMM}");
        Text("Tuesday");
        ColorField(_colour, NothingCommand, label: Strings.Discard);
    }

    [Command]
    private void Nothing()
    {
    }
}

// Keys and phrases of the Gallery's Strings in each kind of call: a text, a button with a name, a phrase in a
// sentence of the page's. Its button sets French, opens a second window, or counts the messages up.
internal sealed partial class TranslatedApp : App
{
    public bool OpensWindow;
    public bool CountsUp;
    public bool HasOwnWords;
    public bool HasManyOwnWords;
    public bool HasNarrowTitle;
    private int _messages = 1;

    public new string Language => base.Language;

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        Text(Strings.SettingsTitle);
        Text(Strings.NewMessages(_messages));
        Text($"{Strings.NewMessages(2)} · Chat");
        Button(Strings.Discard, DiscardCommand).Label($"{Strings.Discard}, {Strings.NewMessages(3)}");
        Button("×", DiscardCommand, label: Strings.NewMessages(4));
        Switch(OpensWindow, DiscardCommand, label: Strings.NewMessages(5));
        Text(Strings.ArrivingIn(new DateOnly(2026, 3, 8), 12));
        Text($"Total {1234.5m:N2}").Untranslated();
        if (HasNarrowTitle)
        {
            Text(Strings.SettingsTitle).Width(90).Wrap(false);
        }

        if (HasManyOwnWords)
        {
            Text("One");
            Text("Two");
            Text("Three");
            Text("Four");
            Text("Five");
            Text("Six");
        }

        if (HasOwnWords)
        {
            Text("Words from no key");
            Text("A note of the person's own").Untranslated();
        }
    }

    [Command]
    private void Discard()
    {
        if (CountsUp)
        {
            _messages = 3 - _messages; // 1 and 2 in turn: each text shaped once, then steady
        }
        else if (OpensWindow)
        {
            OpenWindow(new SecondWindow(), new WindowOptions { Title = "Second", Width = 300, Height = 200 });
        }
        else
        {
            base.Language = "fr";
        }
    }
}

internal sealed partial class SecondWindow : App
{
    protected override void Render() => Button(Strings.SaveChanges, SaveCommand);

    [Command]
    private void Save() => Language = "fr";
}
