using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class PaletteTests
{
    // An editor's commands, a button that opens the palette with Ctrl+Shift+P, and a line saying what last ran.
    internal sealed class PaletteApp : UiApp<int>
    {
        public const int OpenMessage = -1, CloseMessage = -2;
        public static readonly string[] Names =
            ["Open file", "Save", "Save all", "Toggle word wrap", "Toggle terminal", "Reopen closed tab", "Go to line"];

        public readonly PaletteState Palette = new();
        public readonly List<int> Ran = [];
        public int Closes;

        private readonly PaletteCommand<int>[] _commands =
        [
            new(Names[0], 0, "File", new KeyChord(Keys.O, KeyModifiers.Ctrl)),
            new(Names[1], 1, "File", new KeyChord(Keys.S, KeyModifiers.Ctrl)),
            new(Names[2], 2, "File"),
            new(Names[3], 3, "View", Keywords: "soft lines"),
            new(Names[4], 4, "View"),
            new(Names[5], 5, "View"),
            new(Names[6], 6, "Go"),
        ];

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Padding(20).Gap(8).Fill(ui.Theme.Background);
            ui.Button(OpenMessage, "Commands", key: 1).Shortcut(Keys.P, KeyModifiers.Ctrl | KeyModifiers.Shift);
            ui.CommandPalette(Palette, _commands, CloseMessage, key: 2);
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
            "Toggle word wrap | Go to line | Open file | Save | Save all | Toggle terminal | Reopen closed tab");
        await Assert.That(host.Find("Go to line", Role.Option).Description).IsEqualTo("recently used");
        await Assert.That(host.Find("Open file", Role.Option).Description).IsEqualTo("File");
    }

    [Test]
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

    // The app's own list, which it changes in place.
    private sealed class ShrinkingPaletteApp : UiApp<int>
    {
        public readonly PaletteState Palette = new();
        public readonly List<PaletteCommand<int>> Commands = [new("Open file", 0), new("Save", 1), new("Save all", 2)];
        public readonly List<int> Ran = [];

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Padding(20).Fill(ui.Theme.Background);
            ui.CommandPalette(Palette, Commands, -1, key: 1);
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
}
