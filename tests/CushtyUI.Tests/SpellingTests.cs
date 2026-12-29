using System.Text;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public readonly record struct SpellMsg(int Kind);

// A spellchecked field and rich editor in a window.
internal sealed class SpellApp : App<SpellMsg>
{
    public const int Width = 560, Height = 360;
    public readonly TextEditor Editor = new();
    public readonly RichTextState Body;
    public bool On = true;
    public Action? Do; // run in Update, as an app's menu would

    public SpellApp(ISpellChecker checker, RichTextState? body = null)
    {
        Spelling = checker;
        Body = body ?? new RichTextState();
    }

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24);
        using (Column().Id(1).Gap(12).FillWidth().FillHeight())
        {
            TextField(Editor, "Subject").Id(1).Width(400).Spellcheck(On);
            RichTextEditor(Body, new SpellMsg(1), new SpellMsg(2),
                    new RichTextStyle { Code = new FontId(4) }, "Message")
                .Id(2).FillWidth().Grow().Spellcheck(On);
        }
    }

    protected override void Update(UiContext ctx, SpellMsg msg)
    {
        if (msg.Kind == 3)
        {
            On = !On;
        }

        if (msg.Kind == 4)
        {
            Do?.Invoke();
        }
    }
}

public class SpellingTests
{
    [Test]
    [NotInParallel]
    public async Task LoadingManyStemsKeepsTheWordsAndFlagsInTables()
    {
        const int Count = 20000;
        using var aff = new MemoryStream("SET UTF-8\n"u8.ToArray());
        var lines = new StringBuilder("20000\n");
        for (int i = 0; i < Count; i++)
        {
            lines.Append("example").Append(i).Append("/SDU\n");
        }

        using var dic = new MemoryStream(Encoding.UTF8.GetBytes(lines.ToString()));
        HunspellDictionary dictionary;
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            dictionary = HunspellDictionary.Load(aff, dic);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(dictionary.StemCount).IsEqualTo(Count);
        await Assert.That(dictionary.ContainsStem("example19999")).IsTrue();
        await Assert.That(allocated).IsLessThan(4L * 1024 * 1024);
    }

    [Test]
    [Arguments("FLAG num", "123", "77,,oops,123,1")]
    [Arguments("FLAG long", "AB", "YZABCDX")]
    [Arguments("FLAG UTF-8", "Ð", "ÞÐØ")]
    [Arguments("AF 2\nAF Z\nAF SZ", "S", "2")]
    public async Task StemFlagsSurviveConversionAndUnescaping(string mode, string suffix, string flags)
    {
        string aff = $"SET UTF-8\n{mode}\nICONV 1\nICONV 0 o\nSFX {suffix} Y 1\nSFX {suffix} 0 s .\n";
        var dictionary = Dictionary(aff, $"3\nc0at/{flags}\na\\/b/{flags}\nplain\n");
        await Assert.That(dictionary.Check("coats")).IsTrue();
        await Assert.That(dictionary.Check("a/bs")).IsTrue();
        await Assert.That(dictionary.Check("plains")).IsFalse();
    }

    // Prefixes, suffixes, a forbidden form, KEEPCASE, COMPOUNDFLAG, REP. Every answer below is libhunspell 1.7's.
    private const string FeatureAff = """
        SET UTF-8
        TRY esianrtolcdugmphbyfvkwzESIANRTOLCDUGMPHBYFVKWZ'
        WORDCHARS '
        FORBIDDENWORD !
        KEEPCASE K
        COMPOUNDFLAG C
        COMPOUNDMIN 3
        REP 2
        REP f ph
        REP ph f
        SFX S Y 2
        SFX S 0 s [^y]
        SFX S y ies y
        SFX D Y 1
        SFX D 0 ed .
        PFX U Y 1
        PFX U 0 un .
        """;

    private const string FeatureDic = """
        14
        hello/S
        city/S
        happy/U
        phone/S
        walk/DS
        Paris
        NASA
        foot/C
        ball/C
        hellos/!
        gpu/K
        don't
        the
        launch/S
        """;

    // The words of the Gallery mail page's composer and of the tests below, and no others.
    internal const string ProseDic = """
        40
        hi
        all
        here
        is
        where
        the
        launch
        stands
        print
        run
        booked
        and
        venue
        still
        to
        confirm
        thanks
        Robin
        from
        office
        plans
        for
        there
        cat
        big
        hello
        world
        a
        sat
        on
        mat
        note
        list
        item
        code
        quote
        with
        some
        words
        in
        """;

    internal static HunspellDictionary Dictionary(string aff, string dic) =>
        HunspellDictionary.Load(new MemoryStream(Encoding.UTF8.GetBytes(aff)),
            new MemoryStream(Encoding.UTF8.GetBytes(dic)));

    internal static SpellChecker Prose()
    {
        var checker = new SpellChecker("en_US");
        checker.Use(Dictionary(
            "SET UTF-8\nTRY esianrtolcdugmphbyfvkwzESIANRTOLCDUGMPHBYFVKWZ'\nWORDCHARS '\n", ProseDic));
        return checker;
    }

    internal static HeadlessHost Open(SpellApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = SpellApp.Width, Height = SpellApp.Height, Fonts = fonts });

    private static int Squiggles(HeadlessHost host) => host.Compositor.CountRects(CommandKind.SpellRect);

    [Test]
    public async Task TheReaderAgreesWithHunspellOnAffixesCaseAndCompounds()
    {
        HunspellDictionary dictionary = Dictionary(FeatureAff, FeatureDic);
        string expected = "hello:1 Hello:1 HELLO:1 hellos:0 city:1 cities:1 citys:0 happy:1 unhappy:1 Unhappy:1 "
            + "phone:1 fone:0 phones:1 walked:1 walks:1 walkeds:0 Paris:1 paris:0 PARIS:1 NASA:1 nasa:0 Nasa:0 "
            + "football:1 footballs:0 ballfoot:1 foot:1 gpu:1 Gpu:0 GPU:0 don't:1 Don't:1 dont:0 the:1 teh:0 Teh:0 "
            + "lanch:0 launches:0";
        var actual = new StringBuilder();
        foreach (string pair in expected.Split(' '))
        {
            string word = pair[..pair.LastIndexOf(':')];
            actual.Append(actual.Length > 0 ? " " : "").Append(word).Append(':').Append(dictionary.Check(word) ? 1 : 0);
        }

        await Assert.That(actual.ToString()).IsEqualTo(expected);
    }

    [Test]
    public async Task SuggestionsAreHunspells()
    {
        HunspellDictionary dictionary = Dictionary(FeatureAff, FeatureDic);
        string Of(string word) => string.Join(",", dictionary.Suggest(word, 15));
        await Assert.That(Of("fone")).IsEqualTo("phone"); // REP: a typical misspelling, offered alone
        await Assert.That(Of("citys")).IsEqualTo("city");
        await Assert.That(Of("paris")).IsEqualTo("Paris");
        await Assert.That(Of("nasa")).IsEqualTo("NASA");
        await Assert.That(Of("Teh")).IsEqualTo("The");
        await Assert.That(Of("lanch")).IsEqualTo("launch");
        await Assert.That(Of("walkeds")).IsEqualTo("walked,walks");
        await Assert.That(Of("dont")).IsEqualTo("don't");
    }

    [Test]
    [Arguments("en_US")]
    [Arguments("en_GB")]
    public async Task TheDesktopsDictionariesAgreeWithHunspell(string language)
    {
        string? path = SpellChecker.Find(language);
        if (path == null || !Path.GetFileName(path).StartsWith(language, StringComparison.Ordinal))
        {
            Skip.Test($"no {language} dictionary installed");
        }

        HunspellDictionary dictionary = HunspellDictionary.Load(path + ".aff", path + ".dic");
        bool us = language == "en_US";
        // What libhunspell says with any English dictionary of that language; words where dictionaries differ
        // (iPhone, e-mail, happinesses) are left out, and so is the order of the suggestions after the first.
        string expected = "the:1 The:1 THE:1 recieve:0 receive:1 colour:" + (us ? 0 : 1) + " color:" + (us ? 1 : 0)
            + " Paris:1 paris:0 PARIS:1 don't:1 dont:0 unhappiness:1 reorganization:1 runnning:0"
            + " walked:1 walkd:0 NASA:1 nasa:0 it's:1 its':0 Teh:0 wher:0 venu:0"
            + " ofice:0 lauch:0 definately:0 accommodate:1 seperate:0 occurrence:1 Wednesday:1 wednesday:0 I'm:1 im:0";
        var actual = new StringBuilder();
        foreach (string pair in expected.Split(' '))
        {
            string word = pair[..pair.LastIndexOf(':')];
            actual.Append(actual.Length > 0 ? " " : "").Append(word).Append(':').Append(dictionary.Check(word) ? 1 : 0);
        }

        await Assert.That(actual.ToString()).IsEqualTo(expected);
        string First(string word) => dictionary.Suggest(word, 15).FirstOrDefault() ?? "";
        await Assert.That(First("recieve")).IsEqualTo("receive");
        await Assert.That(First("seperate")).IsEqualTo("separate");
        await Assert.That(First("definately")).IsEqualTo("definitely");
        await Assert.That(First("lauch")).IsEqualTo("launch");
        await Assert.That(First("ofice")).IsEqualTo("office");
    }

    // Windows keeps its dictionaries in its spelling service, not as Hunspell files, so a chat app's composer
    // underlined nothing there. A language with no file is checked by the service, a check allocating nothing.
    [Test, NotInParallel] // allocation counters
    public async Task OnWindowsALanguageWithNoDictionaryFileIsCheckedByTheSystem()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var checker = new SpellChecker("en_US");
        checker.Load();
        await Assert.That(checker.Dictionaries.Count).IsEqualTo(0);
        await Assert.That(checker.Check("receive")).IsTrue();
        await Assert.That(checker.Check("recieve")).IsFalse();
        await Assert.That(checker.Suggest("recieve")).Contains("receive");
        checker.Learn("cushtyui");
        await Assert.That(checker.Check("cushtyui")).IsTrue();

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool right = checker.Check("receive") && !checker.Check("recieve");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(right).IsTrue();
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task SeveralLanguagesAcceptEitherAndTakeTurnsSuggesting()
    {
        var checker = new SpellChecker("en_US", "en_GB");
        checker.Use(Dictionary("SET UTF-8\nTRY olcru\n", "2\ncolor\nflavor\n"),
            Dictionary("SET UTF-8\nTRY olcru\n", "2\ncolour\nflavour\n"));
        await Assert.That(checker.Check("color")).IsTrue();
        await Assert.That(checker.Check("colour")).IsTrue();
        await Assert.That(checker.Check("colr")).IsFalse();
        await Assert.That(string.Join(",", checker.Suggest("colr"))).IsEqualTo("color,colour");
    }

    [Test]
    public async Task MarksWaitForTheWordBeingTypedAndSkipWhatIsNotProse()
    {
        SpellChecker checker = Prose();
        var marks = new SpellMarks();
        marks.Update("", 0, typed: true, checker);
        marks.Update("helo", 4, typed: true, checker);
        await Assert.That(marks.Count).IsEqualTo(0); // still being typed
        marks.Update("helo ", 5, typed: true, checker);
        await Assert.That(marks.Count).IsEqualTo(1);
        await Assert.That((marks.StartOf(0), marks.EndOf(0))).IsEqualTo((0, 4));

        string text = "see helo@cushtyui.test and www.teh.org, file_naem, abc123, getTeh, C:\\teh, /usr/teh and 'teh'";
        marks = new SpellMarks();
        marks.Update(text, -1, typed: false, checker);
        while (marks.Pending)
        {
            marks.Slice(-1, typed: false);
        }

        // "see" and the quoted "teh"; the addresses, names and paths are left alone.
        await Assert.That(marks.Count).IsEqualTo(2);
        await Assert.That(text[marks.StartOf(0)..marks.EndOf(0)]).IsEqualTo("see");
        await Assert.That(text[marks.StartOf(1)..marks.EndOf(1)]).IsEqualTo("teh");
    }

    [Test]
    public async Task EditsShiftTheMarksAndCheckOnlyTheWordsTheyTouch()
    {
        SpellChecker checker = Prose();
        var marks = new SpellMarks();
        marks.Update("teh cat sat on teh mat", -1, typed: false, checker);
        await Assert.That(marks.Count).IsEqualTo(2);
        marks.Update("a big teh cat sat on teh mat", -1, typed: false, checker);
        await Assert.That((marks.StartOf(0), marks.StartOf(1))).IsEqualTo((6, 21));
        marks.Update("a big the cat sat on teh mat", -1, typed: false, checker);
        await Assert.That(marks.Count).IsEqualTo(1);
        await Assert.That(marks.StartOf(0)).IsEqualTo(21);

        // a word learned or ignored is checked again everywhere
        checker.Ignore("teh");
        marks.Update("a big the cat sat on teh mat", -1, typed: false, checker);
        while (marks.Pending)
        {
            marks.Slice(-1, typed: false);
        }

        await Assert.That(marks.Count).IsEqualTo(0);
        checker.Learn("cushtyui");
        await Assert.That(checker.Check("cushtyui")).IsTrue();
        await Assert.That(checker.Check("Cushtyui")).IsTrue(); // at the start of a sentence
        await Assert.That(checker.Check("CUSHTYUI")).IsTrue(); // as Hunspell takes HELLO for hello
    }

    [Test]
    public async Task AFieldSquigglesItsWordsOnceTheCaretLeavesThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SpellApp(Prose());
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Subject", Role.TextField);
        host.Type("helo there teh");
        host.Settle();
        await Assert.That(Squiggles(host)).IsEqualTo(1); // "teh" is still being typed
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(Squiggles(host)).IsEqualTo(2);

        // assistive technology reads them as invalid:spelling runs
        IReadOnlyList<TextAttributeRun>? runs = host.Find("Subject", Role.TextField).TextRuns;
        await Assert.That(runs).IsNotNull();
        await Assert.That(string.Join(" ", runs!.Select(run => $"{run.Start}-{run.End}:{run.Misspelled}")))
            .IsEqualTo("0-4:True 11-14:True");

        // a suggestion replaces the word, and one undo brings it back
        Misspelling misspelling = app.Editor.SpellingAt(1)!.Value;
        await Assert.That(misspelling.Word).IsEqualTo("helo");
        await Assert.That(misspelling.Suggestions).Contains("hello");
        app.Do = () => app.Editor.ReplaceSpelling(misspelling, "hello");
        app.Post(new SpellMsg(4));
        host.Settle();
        await Assert.That(app.Editor.Text.ToString()).IsEqualTo("hello there teh");
        await Assert.That(Squiggles(host)).IsEqualTo(1);
        app.Do = () => app.Editor.Undo();
        app.Post(new SpellMsg(4));
        host.Settle();
        await Assert.That(app.Editor.Text.ToString()).IsEqualTo("helo there teh");
        await Assert.That(Squiggles(host)).IsEqualTo(2);

        // turned off, the squiggles go
        app.Post(new SpellMsg(3));
        host.Settle();
        await Assert.That(Squiggles(host)).IsEqualTo(0);
        await Assert.That(host.Find("Subject", Role.TextField).TextRuns).IsNull();
    }

    [Test]
    public async Task TheRichEditorLeavesCodeAloneAndChecksEveryBlock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var body = RichTextState.FromHtml("<p>helo <code>teh</code> wrold</p><ul><li>a note itme</li></ul>"
            + "<pre>teh helo</pre><blockquote><p>a qoute</p></blockquote>");
        var app = new SpellApp(Prose(), body);
        using HeadlessHost host = Open(app, fonts);
        host.Settle(3);
        await Assert.That(body.SpellMarks!.Count).IsEqualTo(4); // helo, wrold, itme, qoute
        await Assert.That(Squiggles(host)).IsEqualTo(4);

        int at = body.ToPlainText().IndexOf("itme", StringComparison.Ordinal);
        Misspelling misspelling = body.SpellingAt(at)!.Value;
        await Assert.That(misspelling.Word).IsEqualTo("itme");
        app.Do = () => body.ReplaceSpelling(misspelling, "item");
        app.Post(new SpellMsg(4));
        host.Settle();
        await Assert.That(body.ToHtml()).Contains("<li>a note item</li>");
        await Assert.That(Squiggles(host)).IsEqualTo(3);
        app.Do = () => body.Undo();
        app.Post(new SpellMsg(4));
        host.Settle();
        await Assert.That(body.ToHtml()).Contains("<li>a note itme</li>");
        await Assert.That(Squiggles(host)).IsEqualTo(4);

        IReadOnlyList<TextAttributeRun> runs = host.Find("Message", Role.TextField).TextRuns!;
        // the code mark and the misspellings in one set of runs: "teh" in code is code, not misspelled
        await Assert.That(runs.Count(run => run.Misspelled)).IsEqualTo(4);
        await Assert.That(runs.Any(run => run.Misspelled && (run.Marks & RichMark.Code) != 0)).IsFalse();
    }

    [Test, NotInParallel] // allocation counters, and the no-GC region is process-wide
    public async Task TypingInACheckedLongMessageAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var html = new StringBuilder();
        for (int i = 0; html.Length < 12000; i++)
        {
            html.Append(i % 3 == 0
                ? "<ul><li>a list itme with some wrods</li></ul>"
                : "<p>some words with a typo in teh middle and <b>mroe</b> here</p>");
        }

        var body = RichTextState.FromHtml(html.ToString());
        var app = new SpellApp(Prose(), body);
        using HeadlessHost host = Open(app, fonts);
        host.Settle(3);
        host.Focus("Message", Role.TextField);
        host.Settle();
        int length = body.Length;
        await Assert.That(body.SpellMarks!.Count).IsGreaterThan(400);
        void Round()
        {
            host.Key(Keys.Home, KeyModifiers.Ctrl);
            for (int i = 0; i < 20; i++)
            {
                host.Key(Keys.Down);
            }

            host.Settle();
            host.Type("helo thre a ");          // two new misspellings, checked as the caret leaves them
            host.Settle();
            for (int i = 0; i < 12; i++)
            {
                host.Key(Keys.Backspace);
            }

            host.Settle();
            for (int i = 0; i < 5; i++)
            {
                host.Key(Keys.Right);
            }

            for (int i = 0; i < 5; i++)
            {
                host.Key(Keys.Left);
            }

            host.Settle();
        }

        for (int i = 0; i < 100; i++)
        {
            Round(); // past the undo history filling to its cap (500 steps)
        }

        await Assert.That(body.Length).IsEqualTo(length);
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

        await Assert.That(body.Length).IsEqualTo(length);
        await Allocations.AssertNone(bytes);
    }

    [Test, NotInParallel] // allocation counters, and the no-GC region is process-wide
    public async Task TypingInACheckedLongMultiLineFieldAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var text = new StringBuilder();
        while (text.Length < 10000)
        {
            text.Append("some words with a typo in teh middle and mroe here\n");
        }

        var app = new SpellApp(Prose());
        app.Editor.Multiline = true;
        app.Editor.SetText(text.ToString());
        using HeadlessHost host = Open(app, fonts);
        host.Settle(3);
        host.Focus("Subject", Role.TextField);
        host.Settle();
        int length = app.Editor.Text.Length;
        await Assert.That(app.Editor.SpellMarks!.Count).IsGreaterThan(300);
        void Round()
        {
            host.Key(Keys.Home, KeyModifiers.Ctrl);
            host.Key(Keys.End);
            host.Settle();
            host.Type(" helo thre a");
            host.Settle();
            for (int i = 0; i < 12; i++)
            {
                host.Key(Keys.Backspace);
            }

            host.Settle();
            for (int i = 0; i < 5; i++)
            {
                host.Key(Keys.Left);
            }

            for (int i = 0; i < 5; i++)
            {
                host.Key(Keys.Right);
            }

            host.Settle();
        }

        for (int i = 0; i < 100; i++)
        {
            Round(); // past the undo history filling to its cap (500 steps)
        }

        await Assert.That(app.Editor.Text.Length).IsEqualTo(length);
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

        await Assert.That(app.Editor.Text.Length).IsEqualTo(length);
        await Allocations.AssertNone(bytes);
    }

    [Test, NotInParallel("atspi")]
    public async Task AScreenReaderHearsAMisspelledWordOverAtSpi()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SpellApp(Prose());
        app.Editor.SetText("teh cat sat");
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = SpellApp.Width,
            Height = SpellApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        host.Settle(3);
        await Assert.That(app.Editor.SpellMarks!.Count).IsEqualTo(1);
        var (code, log) = AccessibilityTests.RunAtSpi(host, "spelling");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(app.Editor.Text.ToString()).IsEqualTo("the cat sat");
        await Assert.That(app.Editor.SpellMarks!.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task MailsSpellingMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Screen.Mail, dark ? 1 : 0) { Checker = Prose() };
        app.Mail.To.Chips.Add("Ann Archer");
        app.Mail.To.Chips.Add("Bob Baker");
        using HeadlessHost host = GalleryTests.Open(app, fonts, scale);
        host.Settle();
        host.TypeInto("Subject", "Plans for the lauch");
        host.Focus("Message", Role.TextField);
        ComposeTypos(host);
        host.Focus("Subject", Role.TextField);
        host.Key(Keys.End);
        host.Key(Keys.Left);
        host.Key(Keys.F10, KeyModifiers.Shift); // the menu: suggestions, Add to dictionary, Ignore
        host.PointerMove(1, 1);
        host.Settle(2);
        await Assert.That(host.Find("launch", Role.MenuItem)).IsNotNull();
        await Assert.That(Squiggles(host)).IsEqualTo(6); // lauch, wher, Teh, venu, teh, ofice

        ImageDiff diff = Headless.CheckGolden(host, $"spelling-{(dark ? "dark" : "light")}@{scale:0}x",
            GalleryTests.Tolerance);
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");

        // Add to dictionary takes the squiggle away
        host.Click("Add “lauch” to dictionary", Role.MenuItem);
        host.Settle(2);
        await Assert.That(Squiggles(host)).IsEqualTo(5);
    }

    // A body with typos in it, the last word still being typed (so not marked yet).
    private static void ComposeTypos(HeadlessHost host)
    {
        host.Type("Hi all,\nHere is wher the launch stands. Teh print run is booked and the ");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type("venu");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type(" is still to confirm.\nThanks,");
        host.Key(Keys.Enter, KeyModifiers.Shift);
        host.Type("Robin, from teh ofice");
    }
}
