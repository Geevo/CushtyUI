using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A long text in the rich editor describes the paragraphs near what it shows, the rest standing as space. The caret, a
// search's matches and misspellings are in the document, not in what's described: moved to one far off, the view goes
// there, and scrolled away from one it stays.
public class LongRichTextTests
{
    private const int Paragraphs = 2000;

    private static RichTextState Long() =>
        new(string.Join('\n', Enumerable.Range(0, Paragraphs).Select(Paragraph)));

    private static string Paragraph(int number) =>
        number % 7 == 3
            ? $"Paragraph {number:D4} is one that goes on for long enough to take a second line or more of the editor, "
                + "as some of them do in any text that a person wrote."
            : $"Paragraph {number:D4} is short.";

    private static HeadlessHost Open(RichApp app, FontLibrary fonts)
    {
        HeadlessHost host = RichEditorTests.Open(app, fonts);
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Settle();
        return host;
    }

    // Where the caret is drawn in the window, or null where it isn't, or is out of the editor.
    private static float? CaretY(HeadlessHost host)
    {
        if (!host.Compositor.TryGetCaret(out int visual, out Vector3 caret)
            || !host.Snapshot.TryGetScreenBounds(visual, out RectF text))
        {
            return null;
        }

        RectF editor = host.Find("Message", Role.TextField).Bounds;
        float y = text.Y + caret.Y;
        return y >= editor.Y - 1 && y + caret.Z <= editor.Bottom + 1 ? y : null;
    }

    [Test]
    public async Task OnlyTheParagraphsNearTheViewAreDescribed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new RichApp(Long()), fonts);
        await Assert.That(host.Compositor.VisualCount).IsGreaterThan(20).And.IsLessThan(600);
    }

    [Test]
    public async Task TheCaretGoesToAnyPlaceInTheTextAndIsShownThere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(Long());
        using HeadlessHost host = Open(app, fonts);
        await Assert.That(CaretY(host)).IsNotNull();

        host.Key(Keys.End, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Body.Caret).IsEqualTo(app.Body.Length);
        await Assert.That(CaretY(host)).IsNotNull();
        host.Type(" Typed at the end.");
        host.Settle();
        await Assert.That(app.Body.BlockText(Paragraphs - 1).ToString()).EndsWith("Typed at the end.");
        await Assert.That(CaretY(host)).IsNotNull();

        host.Key(Keys.Home, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Body.Caret).IsEqualTo(0);
        await Assert.That(CaretY(host)).IsNotNull();

        app.Body.MoveTo(app.Body.BlockStart(1200) + 4);
        app.Invalidate();
        host.Settle();
        await Assert.That(CaretY(host)).IsNotNull();
    }

    [Test]
    public async Task TheArrowsAndPagesGoThroughTheTextWithTheCaretInView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(Long());
        using HeadlessHost host = Open(app, fonts);
        var lost = new List<string>();
        for (int step = 0; step < 120; step++)
        {
            int before = app.Body.Caret;
            host.Key(step % 10 == 9 ? Keys.PageDown : Keys.Down);
            host.Settle();
            if (app.Body.Caret <= before || CaretY(host) == null)
            {
                lost.Add($"step {step}: {before} to {app.Body.Caret}, caret at {CaretY(host)}");
            }
        }

        for (int step = 0; step < 60; step++)
        {
            int before = app.Body.Caret;
            host.Key(step % 10 == 9 ? Keys.PageUp : Keys.Up);
            host.Settle();
            if (app.Body.Caret >= before || CaretY(host) == null)
            {
                lost.Add($"back {step}: {before} to {app.Body.Caret}, caret at {CaretY(host)}");
            }
        }

        await Assert.That(string.Join('\n', lost)).IsEqualTo("");
        await Assert.That(app.Body.BlockOf(app.Body.Caret)).IsGreaterThan(30).And.IsLessThan(Paragraphs / 2);
    }

    // Reading on by the wheel leaves the caret where it is, out of view, and brings it back as it was; typing goes
    // back to it.
    [Test]
    public async Task ScrolledAwayFromTheCaretTheViewStaysUntilSomethingIsTyped()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(Long());
        using HeadlessHost host = Open(app, fonts);
        SemanticNode editor = host.Find("Message", Role.TextField);
        float x = editor.Bounds.X + (editor.Bounds.Width / 2), y = editor.Bounds.Y + (editor.Bounds.Height / 2);
        float start = CaretY(host)!.Value;
        for (int wheel = 0; wheel < 20; wheel++)
        {
            host.Wheel(x, y, 0, 300);
            host.Settle();
        }

        await Assert.That(CaretY(host)).IsNull();
        app.Invalidate();
        host.Settle();
        await Assert.That(CaretY(host)).IsNull();

        // Up to just below the caret: it's described again, and the view stays there.
        for (int wheel = 0; wheel < 19; wheel++)
        {
            host.Wheel(x, y, 0, -300);
            host.Settle();
        }

        await Assert.That(CaretY(host)).IsNull();
        host.Wheel(x, y, 0, -300);
        host.Settle();
        await Assert.That(CaretY(host)).IsNotNull();
        await Assert.That(CaretY(host)!.Value).IsEqualTo(start).Within(1f);

        for (int wheel = 0; wheel < 20; wheel++)
        {
            host.Wheel(x, y, 0, 300);
            host.Settle();
        }

        host.Type("Back ");
        host.Settle();
        await Assert.That(app.Body.BlockText(0).ToString()).StartsWith("Back Paragraph 0000");
        await Assert.That(CaretY(host)).IsNotNull();
    }

    // Come to the middle at once, most paragraphs above were never laid out and stand at a guess. As each is, on the
    // way up, the view is moved by what the guess was out by, so the text goes by as far as the wheel turned.
    [Test]
    public async Task ReadingUpThroughTextNotLaidOutBeforeItGoesByAsFarAsTheWheelTurned()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = OpenToRead(Long(), fonts);
        host.Wheel(200, 200, 0, 60_000);
        host.Settle();
        int compared = 0;
        var jumps = new List<string>();
        for (int wheel = 0; wheel < 150; wheel++)
        {
            Dictionary<string, float> before = ParagraphsIn(host);
            host.Wheel(200, 200, 0, -60);
            host.Settle();
            foreach ((string name, float y) in ParagraphsIn(host))
            {
                if (!before.TryGetValue(name, out float was))
                {
                    continue;
                }

                compared++;
                if (MathF.Abs(y - was - 60) > 1)
                {
                    jumps.Add($"wheel {wheel}: {name} went {y - was}");
                }
            }
        }

        await Assert.That(string.Join('\n', jumps)).IsEqualTo("");
        await Assert.That(compared).IsGreaterThan(500);
    }

    // At another width each paragraph is laid out again, and the one at the top stays there.
    [Test]
    public async Task AtAnotherWidthTheTextBeingReadStays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = OpenToRead(Long(), fonts);
        for (int wheel = 0; wheel < 60; wheel++)
        {
            host.Wheel(200, 200, 0, 400);
            host.Settle();
        }

        int first = FirstIn(host);
        await Assert.That(first).IsGreaterThan(100);
        host.Resize(300, 420);
        host.Settle();
        await Assert.That(FirstIn(host)).IsEqualTo(first).Within(1);
        host.Resize(900, 420);
        host.Settle();
        await Assert.That(FirstIn(host)).IsEqualTo(first).Within(1);
    }

    private static HeadlessHost OpenToRead(RichTextState body, FontLibrary fonts)
    {
        var options = new HeadlessOptions { Width = 560, Height = 420, Fonts = fonts };
        var host = new HeadlessHost(new ReaderApp(body), options);
        host.Settle();
        return host;
    }

    // The number of the first paragraph wholly in view.
    private static int FirstIn(HeadlessHost host) =>
        int.Parse(ParagraphsIn(host).MinBy(paragraph => paragraph.Value).Key.AsSpan(10, 4));

    // The paragraphs wholly in view, with where each is in the window.
    private static Dictionary<string, float> ParagraphsIn(HeadlessHost host) =>
        host.Semantics()
            .Where(node => node.Name.StartsWith("Paragraph ", StringComparison.Ordinal)
                && node.Bounds.Y > 1
                && node.Bounds.Bottom < 419)
            .ToDictionary(node => node.Name, node => node.Bounds.Y);

    [Test]
    public async Task AMatchFarOffIsScrolledToAndMarked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(Long());
        using HeadlessHost host = Open(app, fonts);
        app.Body.Find("Paragraph 1500");
        app.Body.FindNext();
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Body.BlockOf(app.Body.SelectionStart)).IsEqualTo(1500);
        await Assert.That(CaretY(host)).IsNotNull();
    }

    [Test]
    public async Task AllOfItIsSelectedAndDeletedThoughLittleIsDescribed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(Long());
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Settle();
        host.Key(Keys.Backspace);
        host.Settle();
        await Assert.That(app.Body.IsEmpty).IsTrue();
        host.Key(Keys.Z, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Body.BlockCount).IsEqualTo(Paragraphs);
        await Assert.That(host.Compositor.VisualCount).IsLessThan(600);
    }

    // Paragraphs described as they scroll into view have their words marked as those before them.
    [Test]
    public async Task WordsSpelledWrongAreMarkedInWhatScrollsIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var body = new RichTextState(string.Join('\n', Enumerable.Repeat("our synergy here", Paragraphs)));
        var app = new SpellApp(new HouseStyle(), body);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 560, Height = 420, Fonts = fonts });
        host.Settle();
        RectF editor = host.Find("Message", Role.TextField).Bounds;
        for (int wheel = 0; wheel < 30; wheel++)
        {
            host.Wheel(editor.X + 100, editor.Y + 100, 0, 400);
            host.Settle();
            await Assert.That(host.Compositor.VisualCount).IsLessThan(600);
            await Assert.That(host.Compositor.CountRects(CommandKind.SpellRect)).IsGreaterThan(20);
        }
    }

    private sealed class ReaderApp(RichTextState body) : ComponentApp<PickMsg>
    {
        protected override void Render()
        {
            using (Column(id: 1).FillWidth().FillHeight().ScrollY())
            {
                RichText(body, id: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message) { }
    }

    // Read-only, a list is a row of its own, so its items stay in it; scrolled through, every paragraph is shown.
    [Test]
    public async Task AReadOnlyTextIsDescribedNearTheViewToo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string html = string.Concat(Enumerable.Range(0, 300).Select(
            number => $"<p>Paragraph {number:D4}</p><ul><li>one</li><li>two</li></ul>"));
        using HeadlessHost host = OpenToRead(RichTextState.FromHtml(html), fonts);
        var seen = new HashSet<string>();
        for (int wheel = 0; wheel < 400 && !seen.Contains("Paragraph 0299"); wheel++)
        {
            List<SemanticNode> shown = [.. host.Semantics()];
            await Assert.That(shown.Count).IsLessThan(600);
            seen.UnionWith(shown.Where(node => node.Name.StartsWith("Paragraph")).Select(node => node.Name));
            host.Wheel(200, 200, 0, 200);
            host.Settle();
        }

        await Assert.That(seen.Count).IsEqualTo(300);
        await Assert.That(host.Semantics().Count(node => node.Role == Role.List)).IsGreaterThan(3);
    }
}
