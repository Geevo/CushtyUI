using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// The Gallery (samples/Gallery), compiled in: every page opens clean, names its controls, idles and matches its
// golden, and the pages that replaced the Mail and Custom samples do what those samples were tested for.
public class GalleryTests
{
    // Pages that are live by design: prices tick, devices report, people type.
    private static readonly Screen[] Live = [Screen.Stocks, Screen.Rmm, Screen.Chat];

    public static IEnumerable<Screen> AllPages() => Enum.GetValues<Screen>();

    // The Gallery's glow behind the sidebar is a wide blur, and lavapipe's sums come out up to 3 levels from NVIDIA's
    // at a few pixels of it: 2 levels, the default, failed every page on lavapipe by 2 to 7 pixels.
    internal const int Tolerance = 3;

    internal static HeadlessHost Open(GalleryApp app, FontLibrary fonts, float scale = 1,
        int width = GalleryApp.Width, int height = GalleryApp.Height) =>
        new(app, new HeadlessOptions { Width = width, Height = height, Scale = scale, Fonts = fonts });

    private static GalleryApp App(Screen page, bool dark = true) =>
        new(page, dark ? 1 : 0) { LoadDictionaries = false, Pulses = false };

    private static string FocusedName(HeadlessHost host) => host.Focused?.Name ?? "(none)";

    private static Vector2 Centre(SemanticNode node) =>
        new(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);

    // Brings an element into view and finds it again where it now is.
    private static SemanticNode Show(HeadlessHost host, string name, Role role)
    {
        host.ScrollIntoView(host.Find(name, role), 24);
        host.Settle();
        return host.Find(name, role);
    }

    // The star in "Your rating"; the disabled row beside it has stars of the same names.
    private static SemanticNode Star(HeadlessHost host, int stars)
    {
        string name = $"{stars} stars";
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.RadioButton && node.Name == name && node.Is(SemanticState.Focusable))
            {
                return node;
            }
        }

        throw new InvalidOperationException($"no enabled star \"{name}\"");
    }

    // ---- Every page ------------------------------------------------------------------------------------------------

    [Test]
    [MethodDataSource(nameof(AllPages))]
    public async Task EveryPageOpensCleanAndIdles(Screen page)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool dark in (bool[])[false, true])
        {
            using HeadlessHost host = Open(App(page, dark), fonts);
            host.Settle();
            List<ElementProblem> problems = host.Check();
            await Assert.That(string.Join("\n", problems.Select(problem => problem.ToString()))).IsEqualTo("");
            if (Array.IndexOf(Live, page) >= 0)
            {
                continue;
            }

            int frames = host.FramesRendered;
            host.Advance(3);
            await Assert.That(host.FramesRendered - frames).IsEqualTo(0).Because($"{page} drew frames at rest");
        }
    }

    // The circuit behind the page rests, sends one pulse of light along a trace on the render thread, and rests again.
    [Test]
    public async Task ThePulseBehindThePageRendersTwiceAndGoesOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Screen.Text, 1);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RgbaImage before = host.Capture();
        int renders = app.RenderStats.RenderCount;
        bool lit = false;
        for (int step = 0; step < 60; step++)
        {
            host.Advance(0.1);
            lit |= !ImageDiff.Compare(before, host.Capture(), Tolerance).Within;
        }

        await Assert.That(lit).IsTrue();
        await Assert.That(app.RenderStats.RenderCount - renders).IsBetween(2, 4);
    }

    [Test]
    public async Task NoPulseRunsWithReducedMotion()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GalleryApp(Screen.Text, 1) { ReducedMotion = true };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int renders = app.RenderStats.RenderCount;
        host.Advance(20);
        await Assert.That(app.RenderStats.RenderCount - renders).IsEqualTo(0);
    }

    // The fonts the Gallery opens with: the goldens' own is wider, and cuts off what fits in this one.
    private static FontLibrary GalleryOwnFonts()
    {
        string own = Path.Combine(Headless.ProjectDir, "..", "..", "samples", "Gallery", "Fonts");
        string shared = Path.Combine(AppContext.BaseDirectory, "Fonts");
        var fonts = new FontLibrary();
        fonts.Add(Path.Combine(own, "Inter-Regular.ttf"));
        fonts.Add(Path.Combine(own, "Inter-SemiBold.ttf"));
        fonts.Add(Path.Combine(shared, "NotoSans-Italic.ttf"));
        fonts.Add(Path.Combine(shared, "NotoSans-SemiBoldItalic.ttf"));
        fonts.AddMonospace(Path.Combine(shared, "NotoSansMono-Regular.ttf"));
        fonts.DiscoverFallbacks = false;
        return fonts;
    }

    // Many of the pages' breakpoints move with the text, so the sizes a sweep begun at the larger text tries aren't a
    // plain one's. Not a sweep itself: its languages are the process's, and the other tests run beside this one.
    [Test]
    [MethodDataSource(nameof(AllPages))]
    public async Task EveryPageFitsLargerTextAtEverySize(Screen page)
    {
        using FontLibrary fonts = GalleryOwnFonts();
        GalleryApp app = App(page);
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = GalleryApp.Width,
            Height = GalleryApp.Height,
            TextScale = 1.5f,
            Fonts = fonts,
        });
        host.Settle();
        List<(float W, float H)> sizes = HeadlessScript.SweepSizes(host);
        var problems = new List<string>();
        foreach (float scale in (float[])[1, 1.5f, 2])
        {
            host.SetScale(scale);
            foreach ((float width, float height) in sizes)
            {
                host.Resize(width, height);
                host.Settle();
                problems.AddRange(host.Check().Select(problem => $"{width}x{height}@{scale}: {problem}"));
            }
        }

        await Assert.That(string.Join("\n", problems)).IsEqualTo("");
        await Assert.That(app.Tree.DuplicateIds).IsEqualTo(0);
    }

    // A machine short of memory took 12.9 s over one render, and Home's "12918.34 ms" ran out of its tile.
    [Test]
    public async Task HomesNumbersFitAfterASlowRender()
    {
        using FontLibrary fonts = GalleryOwnFonts();
        GalleryApp app = App(Screen.Home);
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = GalleryApp.Width,
            Height = GalleryApp.Height,
            TextScale = 1.5f,
            Fonts = fonts,
        });
        host.Settle();
        var problems = new List<string>();
        foreach ((float width, float height) in HeadlessScript.SweepSizes(host))
        {
            host.Resize(width, height);
            host.Settle();
            foreach (double milliseconds in (double[])[99.99, 218.34, 12_918.34, 754_321])
            {
                app.RenderStats.LastUpdateMs = milliseconds;
                app.RenderStats.LastUpdateAllocatedBytes = 12_345_678;
                host.RenderAgain();
                host.Pump();
                problems.AddRange(host.Check().Select(problem => $"{width}x{height}: {problem}"));
            }
        }

        await Assert.That(string.Join("\n", problems)).IsEqualTo("");
    }

    [Test]
    [MethodDataSource(nameof(AllPages))]
    public async Task EveryPageMatchesItsGolden(Screen page)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool dark in (bool[])[false, true])
        {
            using HeadlessHost host = Open(App(page, dark), fonts);
            host.Settle();
            string theme = dark ? "dark" : "light";
            string golden = $"page-{page.ToString().ToLowerInvariant()}-{theme}@1x";
            ImageDiff diff = Headless.CheckGolden(host, golden, Tolerance);
            bool fringe = page == Screen.Glass
                && diff.SameSize
                && diff.PixelsOverTolerance <= GlassFringePixels
                && diff.MaxDelta <= GlassFringeDelta;
            await Assert.That(diff.ToString()).IsEqualTo(diff.Within || fringe ? diff.ToString() : "match");
        }
    }

    // The Glass page's droplets split colour at their rim, sampling the backdrop a fraction of a pixel apart for each
    // channel, and where a rim crosses the sharp edge of the orange glow lavapipe's filtering comes out up to 9 levels
    // from NVIDIA's at 14 pixels of the dark page, the same on every run; the rest of the page is within 3.
    private const int GlassFringePixels = 24, GlassFringeDelta = 12;

    [Test, NotInParallel("atspi")]
    public async Task EveryControlOnEveryPageIsNamedOverAtSpi()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(App(Screen.Home), new HeadlessOptions
        {
            Width = GalleryApp.Width,
            Height = GalleryApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "gallery", seconds: 240);
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("page Mail:");
        await Assert.That(log).Contains("OK");
    }

    // ---- Search ----------------------------------------------------------------------------------------------------

    // The sidebar's search finds what's inside the pages, those not opened yet too: "slider" lists the Text page's
    // Width slider, and picking it opens Text with the slider scrolled into view and lit. Enter opens the first match.
    [Test]
    public async Task SearchFindsWhatIsInsideThePages()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = App(Screen.Home);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Search pages", Role.TextField);
        host.Type("slider");
        host.Settle();
        Console.WriteLine($"indexed 25 pages in {app.IndexMilliseconds:0.0} ms");
        SemanticNode width = host.Semantics().First(node => node.Name == "Width · slider" && node.Role == Role.Option);
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));

        host.Click(Centre(width).X, Centre(width).Y);
        host.Settle();
        await Assert.That(app.CurrentPage).IsEqualTo(Screen.Text);
        SemanticNode slider = host.Find("Width", Role.Slider);
        await Assert.That(slider.Bounds.Y).IsGreaterThan(0).And.IsLessThan(GalleryApp.Height - slider.Bounds.Height);

        host.Click("Search pages", Role.TextField);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Type("reflow");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.CurrentPage).IsEqualTo(Screen.Text);
    }

    // The keys stay in the search: Down lights each match in turn and Enter takes the lit one. On a page's "N more"
    // Enter shows the rest there, the first of them lit, and the next Down goes on from it, not back to the top.
    [Test]
    public async Task TheArrowsLightTheMatchesWithTheFocusInTheSearch()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = App(Screen.Home);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Search pages", Role.TextField);
        host.Type("button");
        host.Settle();
        SemanticNode more = host.Semantics().First(node => node.Role == Role.Option && node.Name.EndsWith(" more"));
        SemanticNode? lit = Lit(host);
        for (int press = 0; press < 12 && lit?.Name != more.Name; press++)
        {
            host.Key(Keys.Down);
            host.Settle();
            lit = Lit(host);
        }

        await Assert.That(lit?.Name).IsEqualTo(more.Name);
        await Assert.That(host.Focused?.Role).IsEqualTo(Role.TextField);

        host.Key(Keys.Enter);
        host.Settle();
        lit = Lit(host);
        await Assert.That(app.CurrentPage).IsEqualTo(Screen.Home);
        await Assert.That(host.Semantics().Any(node => node.Name == more.Name)).IsFalse();
        await Assert.That(lit!.Bounds.Y).IsEqualTo(more.Bounds.Y).Because($"the first of the rest, lit {lit.Name}");

        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(Lit(host)!.Bounds.Y).IsGreaterThan(more.Bounds.Y);
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));
    }

    private static SemanticNode? Lit(HeadlessHost host) =>
        host.Semantics().FirstOrDefault(node => node.Role == Role.Option && node.Is(SemanticState.Selected));

    // ---- Mail: the composer ----------------------------------------------------------------------------------------

    private static HeadlessHost OpenMail(GalleryApp app, FontLibrary fonts)
    {
        HeadlessHost host = Open(app, fonts);
        host.Settle();
        return host;
    }

    [Test]
    public async Task ToolbarPressesKeepTheCaretInTheBody()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Mail);
        using HeadlessHost host = OpenMail(app, fonts);
        host.Focus("Message", Role.TextField);
        host.Type("plain ");
        host.Click("Bold", Role.Button);
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(host.Find("Bold", Role.Button).Is(SemanticState.Checked)).IsTrue();
        host.Type("bold");
        host.Click("Bold", Role.Button);
        host.Type(" ");
        host.Click("Numbered list", Role.Button);
        host.Type("x");
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(app.Mail.Body.ToHtml()).IsEqualTo("<ol><li>plain <b>bold</b> x</li></ol>");
        await Assert.That(host.Find("Numbered list", Role.Button).Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Find("Bold", Role.Button).Is(SemanticState.Checked)).IsFalse();
    }

    [Test]
    public async Task AToolbarMenuTakesTheKeysQuietlyAndGivesThemBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Mail);
        using HeadlessHost host = OpenMail(app, fonts);
        host.Focus("Message", Role.TextField);
        host.Type("Hello");
        host.Click("Size", Role.Button);
        host.Settle();
        await Assert.That(host.Find("Size", Role.Button).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(host.Focused!.Role).IsEqualTo(Role.CheckMenuItem); // the menu has the keys
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        host.Click("Size", Role.Button);
        host.Settle();
        host.Click("Large", Role.CheckMenuItem);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        host.Type(" there");
        await Assert.That(app.Mail.Body.ToPlainText()).IsEqualTo("Hello there");
    }

    [Test]
    public async Task TheLinkDialogOpensOnItsFieldAndEnterSetsTheLink()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Mail);
        using HeadlessHost host = OpenMail(app, fonts);
        host.Focus("Message", Role.TextField);
        host.Type("see the notes");
        for (int i = 0; i < 9; i++)
        {
            host.Key(Keys.Left, KeyModifiers.Shift);
        }

        host.Click("Link", Role.Button);
        host.Settle();
        await Assert.That(app.Mail.LinkOpen).IsTrue();
        await Assert.That(FocusedName(host)).IsEqualTo("Address");
        host.Key('a', KeyModifiers.Ctrl);
        host.Type("https://cushtyui.test/notes");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Mail.LinkOpen).IsFalse();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(app.Mail.Body.ToHtml())
            .IsEqualTo("<p>see <a href=\"https://cushtyui.test/notes\">the notes</a></p>");

        // Ctrl+K on the link edits it: the dialog shows its address and can remove it.
        host.Key(Keys.Left);
        host.Key('k', KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Mail.LinkOpen).IsTrue();
        await Assert.That(host.Find("Address", Role.TextField).Value).IsEqualTo("https://cushtyui.test/notes");
        host.Click("Remove link", Role.Button);
        host.Settle();
        await Assert.That(app.Mail.Body.ToHtml()).IsEqualTo("<p>see the notes</p>");
    }

    [Test]
    public async Task TheContextMenuCutsAndPastesRichText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Mail);
        using HeadlessHost host = OpenMail(app, fonts);
        host.Focus("Message", Role.TextField);
        host.Type("one ");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type("two");
        for (int i = 0; i < 3; i++)
        {
            host.Key(Keys.Left, KeyModifiers.Shift);
        }

        host.ContextClick("Message", Role.TextField);
        await Assert.That(app.Mail.Body.HasSelection).IsTrue();
        host.Click("Cut", Role.MenuItem);
        host.Settle();
        await Assert.That(app.Mail.Body.ToPlainText()).IsEqualTo("one ");
        await Assert.That(host.TextInput.ClipboardHtml).IsEqualTo("<p><b>two</b></p>");
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        host.Key(Keys.Home);
        // A right press puts the caret where it was pressed, as desktops do: the middle of the body is after the text.
        host.ContextClick("Message", Role.TextField);
        await Assert.That(app.Mail.Body.Caret).IsEqualTo(4);
        host.Click("Paste", Role.MenuItem);
        host.Settle();
        await Assert.That(app.Mail.Body.ToHtml()).IsEqualTo("<p>one <b>two</b></p>");
    }

    [Test]
    public async Task ASelectionStaysHighlightedWhileTheContextMenuIsOpen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Mail);
        using HeadlessHost host = OpenMail(app, fonts);
        // A field: its highlight is the window's one decoration.
        int subject = host.Focus("Subject", Role.TextField).VisualId;
        host.Type("Plans for the launch");
        for (int i = 0; i < 6; i++)
        {
            host.Key(Keys.Left, KeyModifiers.Shift);
        }

        host.Settle();
        await Assert.That(host.Compositor.DecorationCount(subject)).IsEqualTo(1);
        host.ContextClick("Subject", Role.TextField);
        await Assert.That(host.Find("Cut", Role.MenuItem)).IsNotNull();
        await Assert.That(app.Mail.Subject.SelectionEnd - app.Mail.Subject.SelectionStart).IsEqualTo(6);
        await Assert.That(host.Compositor.DecorationCount(subject)).IsEqualTo(1);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Subject");
        await Assert.That(host.Compositor.DecorationCount(subject)).IsEqualTo(1);
        // The rich body: its highlight is rects on each block's text.
        host.Focus("Message", Role.TextField);
        host.Type("one two");
        for (int i = 0; i < 3; i++)
        {
            host.Key(Keys.Left, KeyModifiers.Shift);
        }

        host.Settle();
        int rects = host.Compositor.CountRects(CommandKind.SelectRect);
        await Assert.That(rects).IsGreaterThan(0);
        host.ContextClick("Message", Role.TextField);
        await Assert.That(host.Find("Cut", Role.MenuItem)).IsNotNull();
        await Assert.That(host.Compositor.CountRects(CommandKind.SelectRect)).IsEqualTo(rects);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(host.Compositor.CountRects(CommandKind.SelectRect)).IsEqualTo(rects);
        // Focus moving on to another field takes the highlight away, as before.
        host.Click("Subject", Role.TextField);
        host.Settle();
        await Assert.That(host.Compositor.CountRects(CommandKind.SelectRect)).IsEqualTo(0);
    }

    // Writes the body as someone would: marks with the shortcuts, a list from the toolbar, Enter on an empty item to
    // leave it, Shift+Enter for the line break in the sign-off.
    private static void Compose(HeadlessHost host)
    {
        host.Type("Hi all,\nHere is where the launch stands. ");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type("Pat");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type(", could you check the ");
        host.Key('i', KeyModifiers.Ctrl);
        host.Type("dates");
        host.Key('i', KeyModifiers.Ctrl);
        host.Type(" with your team?\n");
        host.Click("Bulleted list", Role.Button);
        host.PointerMove(1, 1);
        host.Type("Print run booked\nSlides with ");
        host.Key('u', KeyModifiers.Ctrl);
        host.Type("Dee");
        host.Key('u', KeyModifiers.Ctrl);
        host.Type("\nStill to confirm the venue");
        host.Key(Keys.Enter);
        host.Key(Keys.Enter);
        host.Type("Thanks,");
        host.Key(Keys.Enter, KeyModifiers.Shift);
        host.Type("Robin");
    }

    [Test]
    public async Task SendShowsHtmlAndPlainTextAndUndoBringsTheDraftBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Mail);
        using HeadlessHost host = OpenMail(app, fonts);
        // A contact from the suggestions, one outside the company: the banner warns.
        host.Focus("To", Role.TextField);
        host.Type("pat");
        host.Settle();
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join("|", app.Mail.To.Chips)).IsEqualTo("Pat Partner");
        await Assert.That(host.Find("Pat Partner is outside cushtyui.test. Check before sending.", Role.Status))
            .IsNotNull();
        host.Focus("Message", Role.TextField);
        Compose(host);
        string html = app.Mail.Body.ToHtml();
        await Assert.That(html).IsEqualTo(
            "<p>Hi all,</p><p>Here is where the launch stands. <b>Pat</b>, could you check the <i>dates</i> with your "
            + "team?</p><ul><li>Print run booked</li><li>Slides with <u>Dee</u></li>"
            + "<li>Still to confirm the venue</li></ul><p>Thanks,<br>Robin</p>");
        host.Click("Send", Role.Button);
        host.Settle();
        await Assert.That(app.Mail.SentHtml).IsEqualTo(html);
        await Assert.That(host.Find("Message sent", Role.Dialog).Name).IsEqualTo("Message sent");
        await Assert.That(app.Mail.Body.IsEmpty).IsTrue();
        await Assert.That(app.Mail.To.Chips.Count).IsEqualTo(0);
        host.Key(Keys.Escape);
        host.Settle();
        host.Click("Undo", Role.Button);
        host.Settle();
        await Assert.That(app.Mail.Body.ToHtml()).IsEqualTo(html);
        await Assert.That(string.Join("|", app.Mail.To.Chips)).IsEqualTo("Pat Partner");
    }

    // ---- Make your own: controls built from the input hooks --------------------------------------------------------

    [Test]
    public async Task TheCustomPageIsIdleFocusedHoveredAndMidDrag()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(App(Screen.Custom), fonts);
        host.Settle();
        int Idle()
        {
            host.Settle();
            int frames = host.FramesRendered;
            host.Advance(2);
            return host.FramesRendered - frames;
        }

        await Assert.That(Idle()).IsEqualTo(0);
        host.Focus("Bass", Role.Slider);
        host.Key(Keys.Right);
        host.ScrollIntoView(Star(host, 4), 24);
        host.Settle();
        Vector2 star = Centre(Star(host, 4));
        host.PointerMove(star.X, star.Y);
        await Assert.That(Idle()).IsEqualTo(0);
        Vector2 pad = Centre(Show(host, "Mix pad", Role.Group));
        host.PointerDown(pad.X, pad.Y);
        for (int i = 1; i <= 6; i++)
        {
            host.PointerMove(pad.X + i * 5, pad.Y + i * 5);
            host.Settle();
        }

        await Assert.That(Idle()).IsEqualTo(0); // held still mid-drag
        host.PointerUp(pad.X + 30, pad.Y + 30);
        await Assert.That(Idle()).IsEqualTo(0);
    }

    [Test]
    public async Task TheKnobTurnsByDragWheelKeysAndScreenReader()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Custom);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode knob = Show(host, "Bass", Role.Slider);
        await Assert.That(knob.Value).IsEqualTo("62 %");
        Vector2 at = Centre(knob);
        host.PointerDown(at.X, at.Y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Grabbing);
        host.PointerMove(at.X, at.Y - 40); // up 40 px: 20 more
        host.Settle();
        host.PointerUp(at.X, at.Y - 40);
        await Assert.That(host.Find("Bass", Role.Slider).Number).IsEqualTo(82.0);
        await Assert.That(host.Find("Bass", Role.Slider).Is(SemanticState.Focused)).IsTrue();
        host.Wheel(at.X, at.Y, 0, -40); // up two notches
        await Assert.That(host.Find("Bass", Role.Slider).Number).IsEqualTo(84.0);
        host.Key(Keys.Home);
        await Assert.That(host.Find("Bass", Role.Slider).Number).IsEqualTo(0.0);
        var actions = (ISemanticActions)app;
        await Assert.That(actions.SetValue(knob.VisualId, 35)).IsTrue();
        await Assert.That(actions.Step(knob.VisualId, 1)).IsTrue();
        host.Settle();
        knob = host.Find("Bass", Role.Slider);
        await Assert.That(knob.Value).IsEqualTo("36 %");
        await Assert.That(knob.Number).IsEqualTo(36.0);
    }

    [Test]
    public async Task TheStarsAreARadioGroupWithKeysAndHover()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Custom);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode group = Show(host, "Your rating", Role.RadioGroup);
        bool Checked(int stars) => Star(host, stars).Is(SemanticState.Checked);
        await Assert.That(Checked(3)).IsTrue();
        await Assert.That(Checked(4)).IsFalse();
        Vector2 five = Centre(Star(host, 5));
        host.Click(five.X, five.Y);
        host.Settle();
        await Assert.That(Checked(5)).IsTrue();
        host.Focus("Your rating", Role.RadioGroup); // one stop: the stars themselves have TabIndex -1
        host.Key(Keys.Left);
        await Assert.That(Checked(4)).IsTrue();
        host.Key('2');
        await Assert.That(Checked(2)).IsTrue();
        // Not the stars' key: Tab moves on past the disabled stars, to the next card's code button and the pad.
        host.Key(Keys.Tab);
        await Assert.That(FocusedName(host)).IsEqualTo("The code of A pad for two values");
        host.Key(Keys.Tab);
        await Assert.That(FocusedName(host)).IsEqualTo("Mix pad");
        // Hover lights the stars up to the pointer and says so under them, and leaving puts them back.
        group = host.Find("Your rating", Role.RadioGroup);
        float pointerX = group.Bounds.X + RatingState.Inset + 3.5f * (RatingState.StarSize + RatingState.Gap);
        host.PointerMove(pointerX, Centre(group).Y);
        host.Settle();
        await Assert.That(app.Custom.RatingHovered).IsEqualTo(4);
        host.PointerMove(4, 4);
        host.Settle();
        await Assert.That(app.Custom.RatingHovered).IsEqualTo(0);
    }

    [Test]
    public async Task LoadRunsOnThePoolAndPostsItsAnswer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Custom);
        app.Custom.LoadDelay = 300; // long enough that the click returns before the answer, even on a busy machine
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        Show(host, "Load tasks", Role.Button);
        host.Click("Load tasks", Role.Button);
        await Assert.That(host.Find("Loading", Role.ProgressBar).Name).IsEqualTo("Loading");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (host.Semantics().Any(node => node.Name == "Loading") && clock.Elapsed.TotalSeconds < 10)
        {
            Thread.Sleep(1);
            host.Clock.Set(host.Now + 1.0 / 60);
            host.Pump();
        }

        host.Settle();
        await Assert.That(host.Find("Fetched tasks", Role.List)).IsNotNull();
        await Assert.That(host.Semantics().Count(node => node.Role == Role.ListItem)).IsGreaterThan(0);
    }

    [Test]
    public async Task TheEventsTableReadsTheNextPageWhenScrolledNearItsEnd()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Lists);
        app.Lists.EventDelay = 100;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        Show(host, "Events", Role.Table);
        await Assert.That(host.Find("50 of 500 events read")).IsNotNull();

        SemanticNode table = host.Find("Events", Role.Table);
        host.Wheel(Centre(table).X, Centre(table).Y, 0, 10_000);
        host.Settle(); // the loading row may be gone already: TableLoadTests looks at it
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (host.Semantics().Any(node => node.Name == "Loading more rows") && clock.Elapsed.TotalSeconds < 10)
        {
            Thread.Sleep(1);
            host.Clock.Set(host.Now + 1.0 / 60);
            host.Pump();
        }

        host.Settle();
        await Assert.That(host.Find("100 of 500 events read")).IsNotNull();
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersTurnTheKnobAndPickAStar()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(App(Screen.Custom), new HeadlessOptions
        {
            Width = GalleryApp.Width,
            Height = GalleryApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "custom");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task CustomControlsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        GalleryApp app = App(Screen.Custom);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        var actions = (ISemanticActions)app;
        // The knob and the stars both in view, found once: finding reads the whole tree.
        SemanticNode knob = Show(host, "Bass", Role.Slider);
        SemanticNode five = Star(host, 5), two = Star(host, 2);
        Vector2 knobCentre = Centre(knob), s5 = Centre(five), s2 = Centre(two);
        void Round()
        {
            // The knob: a drag, keys and a screen reader's steps and value.
            host.PointerDown(knobCentre.X, knobCentre.Y);
            for (int i = 1; i <= 8; i++)
            {
                host.PointerMove(knobCentre.X + i, knobCentre.Y - i * 4);
                host.Settle();
            }

            host.PointerUp(knobCentre.X + 8, knobCentre.Y - 32);
            host.Key(Keys.Right);
            host.Key(Keys.PageDown);
            actions.Step(knob.VisualId, 1);
            actions.SetValue(knob.VisualId, 40);
            host.Settle();
            // Clicks on the stars.
            host.Click(s5.X, s5.Y);
            host.Click(s2.X, s2.Y);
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

        await Assert.That(host.Find("Bass", Role.Slider).Number).IsEqualTo(40.0);
        await Assert.That(Star(host, 2).Is(SemanticState.Checked)).IsTrue();
        await Allocations.AssertNone(bytes);
    }
    // ---- Code behind -----------------------------------------------------------------------------------------------

    // Each card's button shows the statement that made the card, read from the page's file as it was built, and the
    // page's members it uses; a page header's shows the whole file.
    [Test]
    public async Task EveryCardShowsTheCodeThatMadeIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (Screen page in AllPages())
        {
            using HeadlessHost host = Open(App(page), fonts);
            host.Settle();
        }

        int cards = 0;
        for (int id = 0; id < CodeBehind.SpotCount; id++)
        {
            CodeBehind.Spot spot = CodeBehind.SpotFor(id);
            string code = CodeBehind.CodeOf(spot);
            string[] file = CodeBehind.Lines(spot.File);
            await Assert.That(file.Length).IsGreaterThan(0).Because(spot.File + " is built into the app");
            if (spot.Line == 0)
            {
                await Assert.That(code).IsEqualTo(string.Join('\n', file).TrimEnd() + "\n");
                continue;
            }

            cards++;
            string where = $"{spot.File}:{spot.Line} ({spot.Title})";
            await Assert.That(code.StartsWith("using (Card(", StringComparison.Ordinal)).IsTrue().Because(where);
            await Assert.That(code.Count(character => character == '{'))
                .IsEqualTo(code.Count(character => character == '}'))
                .Because(where);
        }

        await Assert.That(cards).IsGreaterThanOrEqualTo(70);
    }

    [Test]
    public async Task ACardsCodeHasTheMembersItUses()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(App(Screen.Text), fonts);
        host.Settle();
        host.Click("The code of Rich paragraphs", Role.Button);
        host.Settle();
        await Assert.That(host.Find("The code of Rich paragraphs", Role.Dialog).Name).IsNotEmpty();

        host.Click("Copy", Role.Button);
        host.Settle();
        string code = host.TextInput.Clipboard;
        await Assert.That(code).StartsWith("using (Card(");
        await Assert.That(code).Contains(".OnClick(PressLinkCommand)");
        await Assert.That(code).Contains("private void PressLink() => _linkClicks++;");
        await Assert.That(code).Contains("private int _linkClicks;");
        await Assert.That(code).DoesNotContain("public void Render(");

        host.Click("Close", Role.Button);
        host.Settle();
        await Assert.That(host.Semantics().Any(node => node.Role == Role.Dialog)).IsFalse();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }

    // The liquid cluster's box reaches up behind the notifications. Made after them it was on top of them, and a
    // click on a notification's right, or the pointer over it, was the cluster's.
    [Test]
    public async Task AClickOnAGlassNotificationDismissesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(App(Screen.Glass), fonts);
        host.Settle();
        host.Click("Notify", Role.Button);
        host.Settle();
        SemanticNode list = host.Find("Notifications", Role.List);
        SemanticNode note = host.Semantics().First(node => node.Role == Role.Button && Inside(node, list));
        note = Show(host, note.Name, Role.Button);
        const float FromItsRight = 30;
        host.Click(note.Bounds.X + note.Bounds.Width - FromItsRight, Centre(note).Y);
        host.Settle();
        await Assert.That(host.Semantics().Any(node => node.Role == Role.Button && node.Name == note.Name)).IsFalse();
    }

    private static bool Inside(SemanticNode node, SemanticNode box) =>
        node.Bounds.X >= box.Bounds.X && node.Bounds.Y >= box.Bounds.Y
        && node.Bounds.X + node.Bounds.Width <= box.Bounds.X + box.Bounds.Width
        && node.Bounds.Y + node.Bounds.Height <= box.Bounds.Y + box.Bounds.Height;
}
