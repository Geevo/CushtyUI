using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class PaletteTests
{
    // An editor's commands, a button that opens the palette with Ctrl+Shift+P, and a line saying what last ran.
    internal sealed class PaletteApp : ComponentApp<int>
    {
        public const int OpenMessage = -1, CloseMessage = -2;
        public static readonly string[] Names =
            ["Open file", "Save", "Save all", "Toggle word wrap", "Toggle terminal", "Reopen closed tab", "Go to line",
                "Release notes"];

        public readonly PaletteState Palette = new();
        public readonly List<int> Ran = [];
        public int Closes;
        public PaletteStyle Style;
        public bool AsAPage; // in a page that springs, with no id, as the Gallery's Menus page has it

        private readonly PaletteCommand<int>[] _commands =
        [
            new(Names[0], 0, "File", new KeyChord(Keys.O, KeyModifiers.Ctrl)),
            new(Names[1], 1, "File", new KeyChord(Keys.S, KeyModifiers.Ctrl)),
            new(Names[2], 2, "File"),
            new(Names[3], 3, "View", Keywords: "soft lines"),
            new(Names[4], 4, "View"),
            new(Names[5], 5, "View"),
            new(Names[6], 6, "Go"),
            new(Names[7], 7, Detail: "5m ago"),
        ];

        protected override void Render()
        {
            Root.Pad(20).Gap(8).Fill(Colors.Background);
            if (AsAPage)
            {
                Root.Animate(Colors.Spring);
            }

            Button("Commands", OpenMessage, id: 1).Shortcut(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift);
            if (AsAPage)
            {
                CommandPalette(Palette, _commands, CloseMessage, style: Style);
            }
            else
            {
                CommandPalette(Palette, _commands, CloseMessage, style: Style, id: 2);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            switch (message)
            {
                case OpenMessage:
                    Palette.Open();
                    break;
                case CloseMessage:
                    Closes++;
                    Palette.Close();
                    break;
                default:
                    Ran.Add(message);
                    break;
            }
        }
    }

    private static HeadlessHost Open(FontLibrary fonts, PaletteApp app) =>
        new(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });

    private static string Shown(PaletteApp app)
    {
        var names = new string[app.Palette.Matches.Length];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = PaletteApp.Names[app.Palette.Matches[i]];
        }

        return string.Join(" | ", names);
    }

    // The text with each letter the query didn't match as a dot.
    private static string Marked(string text, string query)
    {
        Span<bool> matched = stackalloc bool[text.Length];
        PaletteState.Score(text, query, matched);
        Span<char> marked = stackalloc char[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            marked[i] = matched[i] ? text[i] : '.';
        }

        return new string(marked);
    }

    [Test]
    public async Task TheWholeQueryAtAWordsStartRanksFirstThenAnywhereThenItsLettersSpread()
    {
        await Assert.That(PaletteState.Score("Reopen closed tab", "open"))
            .IsLessThan(PaletteState.Score("Open file", "open"));
        await Assert.That(PaletteState.Score("Toggle terminal", "tt"))
            .IsLessThan(PaletteState.Score("Reopen closed tab", "open"));
        await Assert.That(PaletteState.Score("Toggle terminal", "tt")).IsGreaterThan(0);
        await Assert.That(PaletteState.Score("Toggle terminal", "zz")).IsLessThan(0);

        // Its letters at the starts of words where they can be: T of Toggle and T of terminal, not the g's.
        await Assert.That(Marked("Toggle terminal", "tt")).IsEqualTo("T......t.......");
    }

    [Test]
    public async Task ItsScrimFadesInOverTheWholeWindow()
    {
        // The palette leaves a box where it is while shut, made on the line its scrim is: opened, the scrim took that
        // box's node and, in a page that springs, grew out of it across the window rather than fading in over it.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp { AsAPage = true };
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        RgbaImage shut = host.Capture();
        host.Key(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Advance(2.0 / 60);
        RgbaImage opening = host.Capture();
        int[] corners = [Darkened(shut, opening, 4, 4), Darkened(shut, opening, 795, 4),
            Darkened(shut, opening, 4, 595), Darkened(shut, opening, 795, 595)];
        await Assert.That(corners.Max()).IsGreaterThan(0);
        await Assert.That(corners.Max() - corners.Min()).IsLessThanOrEqualTo(1);
    }

    private static int Darkened(RgbaImage before, RgbaImage after, int x, int y) =>
        before.Pixel(x, y)[0] - after.Pixel(x, y)[0];

    [Test]
    public async Task TypingFindsTheCommandsBestFirstAndEnterRunsTheOne()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        host.Key(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Settle();
        await Assert.That(app.Palette.IsOpen).IsTrue();
        await Assert.That(host.Find("Search commands", Role.ComboBox).Bounds.Width).IsGreaterThan(400f);

        host.Type("tog");
        host.Settle();
        await Assert.That(Shown(app)).IsEqualTo("Toggle word wrap | Toggle terminal");
        await Assert.That(app.Palette.Active).IsEqualTo(0);

        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join(",", app.Ran)).IsEqualTo("4");
        await Assert.That(app.Palette.IsOpen).IsFalse();
        await Assert.That(app.Palette.LastTaken).IsEqualTo("Toggle terminal");
    }

    // A row's detail (a session's "5m ago" in a chat app's session search) is drawn at its end, after its name and
    // group, and isn't searched.
    [Test]
    public async Task ARowsDetailIsDrawnAtItsEndAndNotSearched()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        host.Key(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Type("go to");
        host.Settle();
        await Assert.That(host.Find("Go to line", Role.Option).Description).IsEqualTo("Go");
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Type("notes");
        host.Settle();
        await Assert.That(host.Find("Release notes", Role.Option).Description).IsEqualTo("5m ago");
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Type("ago");
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(0);
    }

    // A chat app's palette is 680 wide about 110 from the top, a 28 px search row over a hairline, 32 px rows with a
    // neutral lit one and keycaps; gpu-cs's fixed all of that. A PaletteStyle sets each, and a theme's KeyCaps draws
    // a cap a key where the palette drew one "Ctrl+O".
    [Test]
    public async Task APaletteStyleSetsItsLookAndKeyCapsDrawACapAKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var lit = new ColorF(0.5f, 0.5f, 0.5f, 0.2f);
        var app = new PaletteApp
        {
            Theme = Theme.Dark with { KeyCaps = true },
            Style = new PaletteStyle
            {
                Width = 680,
                Top = 110,
                RowHeight = 32,
                FieldHeight = 28,
                FieldFill = ColorF.Transparent,
                FieldRule = new ColorF(1, 1, 1, 0.1f),
                LitFill = lit,
            },
        };
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        host.Key(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Settle();
        RectF dialog = host.Find("Commands", Role.Dialog).Bounds;
        await Assert.That(dialog.Width).IsEqualTo(680f);
        await Assert.That(dialog.Y).IsEqualTo(110f).Within(0.5f);
        await Assert.That(host.Find("Search commands", Role.ComboBox).Bounds.Height).IsEqualTo(28f);
        await Assert.That(host.Find("Open file", Role.Option).Bounds.Height).IsEqualTo(32f);
        string tree = host.ElementDump(parts: true);
        await Assert.That(tree).Contains("Text \"Ctrl\"");
        await Assert.That(tree).Contains("Text \"O\"");
        await Assert.That(tree).DoesNotContain("Ctrl+O");
    }

    [Test]
    public async Task OtherWordsAndTheGroupFindACommandAfterItsName()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        app.Post(PaletteApp.OpenMessage);
        host.Settle();
        host.Type("soft");
        host.Settle();
        await Assert.That(Shown(app)).IsEqualTo("Toggle word wrap");

        host.Key(Keys.Backspace, KeyModifiers.Ctrl);
        host.Type("view");
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(3);

        host.Key(Keys.Backspace, KeyModifiers.Ctrl);
        host.Type("qqq");
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(0);
        await Assert.That(host.Find("No commands match").Bounds.Height).IsGreaterThan(0f);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Ran.Count).IsEqualTo(0);
        await Assert.That(app.Palette.IsOpen).IsTrue();
    }

    [Test]
    public async Task EscapeSendsTheCloseMessageAndAClickRunsARow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        host.Click("Commands", Role.Button);
        host.Settle();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(1);
        await Assert.That(app.Palette.IsOpen).IsFalse();

        host.Click("Commands", Role.Button);
        host.Settle();
        host.Click("Go to line", Role.Option);
        host.Settle();
        await Assert.That(string.Join(",", app.Ran)).IsEqualTo("6");
        await Assert.That(app.Palette.IsOpen).IsFalse();
    }

    // A chat app's palette closes on a press anywhere outside it; gpu-cs's dialog took every press on its scrim and
    // did nothing with it, so the port drew its own palette as a popup. A dialog with DismissOnScrim sends its
    // OnDismiss for a press outside, the palette's among them; a wheel there and a press inside leave it open.
    [Test]
    public async Task APressOutsideThePaletteClosesItAndGoesNoFurther()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        RectF opener = host.Find("Commands", Role.Button).Bounds;
        host.Click("Commands", Role.Button);
        host.Settle();
        host.Click("Search commands", Role.ComboBox);
        host.Wheel(790, 590, 0, -3);
        host.Settle();
        await Assert.That(app.Palette.IsOpen).IsTrue();

        host.Click(opener.X + 5, opener.Y + 5);
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(1);
        await Assert.That(app.Palette.IsOpen).IsFalse();
    }

    [Test]
    public async Task WithNothingTypedTheCommandsTakenLatelyComeFirst()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        foreach (string query in (string[])["line", "wrap"])
        {
            app.Post(PaletteApp.OpenMessage);
            host.Settle();
            host.Type(query);
            host.Key(Keys.Enter);
            host.Settle();
        }

        app.Post(PaletteApp.OpenMessage);
        host.Settle();
        await Assert.That(Shown(app)).IsEqualTo(
            "Toggle word wrap | Go to line | Open file | Save | Save all | Toggle terminal | Reopen closed tab"
            + " | Release notes");
        await Assert.That(host.Find("Go to line", Role.Option).Description).IsEqualTo("recently used");
        await Assert.That(host.Find("Open file", Role.Option).Description).IsEqualTo("File");
    }

    [Test, NotInParallel] // allocation counters
    public async Task AnOpenPaletteChecksCleanAndAllocatesNothingAsItIsTypedIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        app.Post(PaletteApp.OpenMessage);
        host.Settle();
        host.Type("to");
        host.Settle();
        await Assert.That(host.Check()).IsEmpty();

        // Down and Up move the active row, a render each: the same query, so nothing found again.
        host.Key(Keys.Down);
        host.Settle();
        long before = host.AppRenderAllocatedBytes;
        host.Key(Keys.Up);
        host.Settle();
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(host.AppRenderAllocatedBytes - before).IsEqualTo(0L);
    }

    // Typing new queries, a letter a render, finds and marks different commands each time. The first passes fill the
    // caches (text layouts of the marked names, the tree's pools); once they're warm, typing allocates nothing in the
    // whole frame, not only in Render. The published Gallery took about ten passes of these to settle.
    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task TypingNewQueriesInAWarmPaletteAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        app.Post(PaletteApp.OpenMessage);
        host.Settle();
        // A letter each, made here: a string made while measuring would count.
        string[][] queries = [["s", "a", "v"], ["t", "o", "g"], ["o", "p"], ["l", "i", "n"]];
        void Pass()
        {
            foreach (string[] query in queries)
            {
                foreach (string letter in query)
                {
                    host.Type(letter);
                    host.Settle();
                }

                for (int i = 0; i < query.Length; i++)
                {
                    host.Key(Keys.Backspace);
                    host.Settle();
                }
            }
        }

        for (int i = 0; i < 30; i++)
        {
            Pass();
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Pass();
            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(app.Palette.IsOpen).IsTrue();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(PaletteApp.Names.Length);
        await Allocations.AssertNone(bytes);
    }

    // The app's own list, which it changes in place.
    private sealed class ShrinkingPaletteApp : ComponentApp<int>
    {
        public readonly PaletteState Palette = new();
        public readonly List<PaletteCommand<int>> Commands = [new("Open file", 0), new("Save", 1), new("Save all", 2)];
        public readonly List<int> Ran = [];
        public ElementTree<int> AppTree => Tree;

        protected override void Render()
        {
            Root.Pad(20).Fill(Colors.Background);
            CommandPalette(Palette, Commands, -1, id: 1);
        }

        protected override void Update(UiContext ui, int message)
        {
            if (message >= 0)
            {
                Ran.Add(message);
            }
        }
    }

    // The matches were kept while the list was the same one and the query the same, and a command taken out of the
    // list kept its place in them: the next render showed a row past the list's end and threw.
    [Test]
    public async Task ACommandTakenOutOfTheListGoesFromThePalette()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShrinkingPaletteApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(3);

        app.Commands.RemoveAt(2);
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(2);
        await Assert.That(Semantics.FindAll(host.Semantics(), "Save all", Role.Option)).IsEmpty();
    }

    // The matches were kept while the list was the same one, as long, and the query the same: a command put in
    // another's place took its place in them, found or not, and Enter ran it.
    [Test]
    public async Task ACommandPutInAnothersPlaceIsFoundByItsOwnName()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShrinkingPaletteApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        host.Type("open");
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(1);

        app.Commands[0] = new PaletteCommand<int>("Rename file", 7);
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(0);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Ran.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ChangingIconsKeepsOpenPaletteLabelsAligned()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShrinkingPaletteApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        float LabelLeft(string name)
        {
            int row = host.Find(name, Role.Option).VisualId;
            int label = app.AppTree.FindChild(row, 2);
            return host.Snapshot.TryGetBounds(label, out RectF bounds)
                ? bounds.X
                : throw new InvalidOperationException($"No bounds for the label of '{name}'.");
        }

        float originalLeft = LabelLeft("Save");

        app.Commands[0] = app.Commands[0] with { Icon = GpuCs.UI.Icons.Search };
        app.Invalidate();
        host.Settle();

        float iconLabelLeft = LabelLeft("Open file");
        await Assert.That(iconLabelLeft).IsGreaterThan(originalLeft);
        await Assert.That(LabelLeft("Save")).IsEqualTo(iconLabelLeft).Within(0.01f);

        app.Commands[0] = app.Commands[0] with { Icon = null };
        app.Invalidate();
        host.Settle();

        await Assert.That(LabelLeft("Save")).IsEqualTo(originalLeft).Within(0.01f);
    }

    // The commands taken lately were kept by name and found again as the first of that name: Open from Workspace,
    // taken, came back as Open from Files, both shown as recently used, and Enter ran the one from Files.
    [Test]
    public async Task ACommandTakenIsKnownFromAnotherOfTheSameName()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShrinkingPaletteApp();
        app.Commands.Clear();
        app.Commands.Add(new PaletteCommand<int>("Open", 10, Group: "Files"));
        app.Commands.Add(new PaletteCommand<int>("Open", 11, Group: "Workspace"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join(",", app.Ran)).IsEqualTo("11");

        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        int recent = 0;
        foreach (SemanticNode option in Semantics.FindAll(host.Semantics(), "Open", Role.Option))
        {
            if (option.Description == "recently used")
            {
                recent++;
            }
        }

        await Assert.That(recent).IsEqualTo(1);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join(",", app.Ran)).IsEqualTo("11,11");
    }

    // A palette on a page that scrolls, as the Gallery's: made inside the page's scrolling column.
    private sealed class PagePaletteApp : ComponentApp<int>
    {
        public readonly PaletteState Palette = new();
        public readonly List<PaletteCommand<int>> Commands = [];
        public bool ShowPopup;

        public PagePaletteApp()
        {
            for (int i = 0; i < 30; i++)
            {
                Commands.Add(new PaletteCommand<int>($"Command {i}", i));
            }
        }

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Column(id: 1).FillWidth().Height(600).Scroll().Label("Page"))
            {
                Text("Top of the page").Id(2).Height(40).Shrink(false);
                Box(id: 3).Height(3000).FillWidth().Shrink(false);
                CommandPalette(Palette, Commands, -1, id: 4);
                if (ShowPopup)
                {
                    using (Column(id: 5).Size(100, 30).Absolute(20, 60))
                    {
                        using (Popup(id: 1).Pad(12).OnDismiss(-1))
                        {
                            Text("In a popup").Id(1);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // The wheel went from what was under it to each pane round it that scrolls, out of the palette and on to the
    // page that made it: the page scrolled under the palette, and the palette and its scrim, laid out in the page,
    // went with it, off the window.
    [Test]
    public async Task TheWheelOverAnOpenPaletteDoesntScrollThePageUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagePaletteApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        host.Settle();
        float top = host.Find("Top of the page").Bounds.Y;
        host.Wheel(400, 300, 0, 100);
        host.Settle();
        await Assert.That(host.Find("Top of the page").Bounds.Y).IsEqualTo(top - 100);
        top -= 100;

        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        RectF search = host.Find("Search commands", Role.ComboBox).Bounds;
        // Past the end of the list, and then back past its start.
        host.Wheel(search.X + 40, search.Y + (search.Height / 2), 0, 2000);
        host.Settle();
        await Assert.That(host.Find("Top of the page").Bounds.Y).IsEqualTo(top);
        RectF option = host.Find("Command 29", Role.Option).Bounds;
        host.Wheel(option.X + 40, option.Y + (option.Height / 2), 0, -4000);
        host.Settle();
        await Assert.That(host.Find("Search commands", Role.ComboBox).Bounds.Y).IsEqualTo(search.Y);
        await Assert.That(host.Find("Top of the page").Bounds.Y).IsEqualTo(top);
    }

    // A popup that doesn't scroll itself sent the wheel on to the page that made it, which took the popup with it.
    [Test]
    public async Task TheWheelOverAPopupThatDoesntScrollDoesntScrollThePageUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagePaletteApp { ShowPopup = true };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        host.Settle();
        RectF text = host.Find("In a popup").Bounds;
        float top = host.Find("Top of the page").Bounds.Y;
        host.Wheel(text.X + 10, text.Y + (text.Height / 2), 0, 300);
        host.Settle();
        await Assert.That(host.Find("Top of the page").Bounds.Y).IsEqualTo(top);
        await Assert.That(host.Find("In a popup").Bounds.Y).IsEqualTo(text.Y);
    }

    // Typing made the best match active, as Enter takes, and left the list where it was scrolled: at the bottom of
    // sixty, the forty that matched showed the last ten, and Enter ran the first, out of sight.
    [Test]
    public async Task TypingInAScrolledPaletteShowsTheMatchEnterTakes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShrinkingPaletteApp();
        app.Commands.Clear();
        for (int i = 0; i < 60; i++)
        {
            string name = i < 20 ? $"Write {i}" : $"Read {i}";
            app.Commands.Add(new PaletteCommand<int>(name, i));
        }

        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        RectF list = host.Find("Commands", Role.ListBox).Bounds;
        host.Wheel(list.X + 40, list.Y + 40, 0, 5000);
        host.Settle();
        host.Type("read");
        host.Settle();
        await Assert.That(app.Palette.Matches.Length).IsEqualTo(40);

        RectF active = host.Find("Read 20", Role.Option).Bounds;
        await Assert.That(active.Y).IsGreaterThanOrEqualTo(list.Y);
        await Assert.That(active.Bottom).IsLessThanOrEqualTo(list.Bottom);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join(",", app.Ran)).IsEqualTo("20");
    }

    // A palette listing files rather than commands.
    private sealed class FilePickerApp : ComponentApp<int>
    {
        private static readonly PaletteWords Words = new()
        {
            Name = "Files",
            Search = "Search files",
            NoMatches = "No files match",
            Recent = "opened lately",
        };

        public readonly PaletteState Palette = new();
        public readonly List<PaletteCommand<int>> Files = [new("Program.cs", 0), new("README.md", 1)];

        protected override void Render()
        {
            Root.Pad(20).Fill(Colors.Background);
            CommandPalette(Palette, Files, -1, "Go to file", words: Words, id: 1);
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // A palette of files says files where it said commands: the dialog's and the list's names, the search field's,
    // what it shows when nothing matches and beside the one taken lately.
    [Test]
    public async Task APaletteOfFilesCallsThemFiles()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilePickerApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Find("Files", Role.Dialog).Name).IsEqualTo("Files");
        await Assert.That(host.Find("Files", Role.ListBox).Name).IsEqualTo("Files");
        await Assert.That(host.Find("Search files", Role.ComboBox).Name).IsEqualTo("Search files");
        await Assert.That(host.Check()).IsEmpty();

        host.Key(Keys.Enter);
        host.Settle();
        app.Palette.Open();
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Find("Program.cs", Role.Option).Description).IsEqualTo("opened lately");

        host.Type("zzz");
        host.Settle();
        await Assert.That(host.Find("No files match").Name).IsEqualTo("No files match");
        await Assert.That(Semantics.FindAll(host.Semantics(), "Commands")).IsEmpty();
    }
}
