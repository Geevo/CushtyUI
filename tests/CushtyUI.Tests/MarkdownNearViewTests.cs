using System.Text;
using CushtyUI.Hosting;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// A long Markdown document in a scroller draws the parts near what it shows, the rest standing as space as tall as
// they were laid out: a render of a long reply costs a screenful's worth, and what is shown doesn't move.
public class MarkdownNearViewTests
{
    private const int Paragraphs = 300;

    private static string Long(int paragraphs)
    {
        var text = new StringBuilder();
        for (int i = 0; i < paragraphs; i++)
        {
            text.Append($"Paragraph {i:D3} says the same words as every other one, the same length.\n\n");
        }

        return text.ToString();
    }

    private sealed class ReaderApp(string markdown) : App<PickMsg>
    {
        public MarkdownDocument Document { get; set; } = MarkdownDocument.Parse(markdown);

        protected override void Render()
        {
            using (Column(id: 1).FillWidth().FillHeight().Pad(16).ScrollY())
            {
                Markdown(Document, id: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message) { }
    }

    private static HeadlessHost Host(ReaderApp app, FontLibrary fonts, int height = 480)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = height, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static List<SemanticNode> Drawn(HeadlessHost host) =>
        [.. host.Semantics().Where(node => node.Name?.StartsWith("Paragraph", StringComparison.Ordinal) == true)];

    private static SemanticNode? Shown(HeadlessHost host, int paragraph) =>
        host.Semantics().FirstOrDefault(node =>
            node.Name?.StartsWith($"Paragraph {paragraph:D3}", StringComparison.Ordinal) == true
            && node.Bounds.Bottom > 0
            && node.Bounds.Y < 480);

    [Test]
    public async Task OnlyThePartsNearTheViewAreDrawn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Host(new ReaderApp(Long(Paragraphs)), fonts);
        int drawn = Drawn(host).Count;
        await Assert.That(drawn).IsGreaterThan(10);
        await Assert.That(drawn).IsLessThan(80);
        await Assert.That(Shown(host, 0)).IsNotNull();
        await Assert.That(Drawn(host).Any(node => node.Name.StartsWith("Paragraph 299", StringComparison.Ordinal)))
            .IsFalse();
    }

    // Scrolled to the end, each part is where drawing them all puts it: as far below the one before as the first is
    // above the second.
    [Test]
    public async Task ThePartsAtTheEndAreWhereDrawingThemAllPutsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Host(new ReaderApp(Long(Paragraphs)), fonts);
        float step = Shown(host, 1)!.Bounds.Y - Shown(host, 0)!.Bounds.Y;
        for (int wheel = 0; wheel < 60 && Shown(host, Paragraphs - 1) == null; wheel++)
        {
            host.Wheel(320, 240, 0, 2000);
            host.Settle();
        }

        SemanticNode last = Shown(host, Paragraphs - 1)!;
        SemanticNode before = Shown(host, Paragraphs - 2)!;
        await Assert.That(last.Bounds.Y - before.Bounds.Y).IsEqualTo(step).Within(1.5f);
        await Assert.That(last.Bounds.Bottom).IsLessThanOrEqualTo(480).And.IsGreaterThan(400);
        await Assert.That(Drawn(host).Count).IsLessThan(80);
    }

    // Scrolling by a wheel step moves what is shown by the step, rows coming into view laid out without moving it, and
    // drawing again moves nothing.
    [Test]
    public async Task WhatIsShownMovesOnlyAsItIsScrolled()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReaderApp(Long(Paragraphs));
        using HeadlessHost host = Host(app, fonts);
        for (int wheel = 0; wheel < 40; wheel++)
        {
            host.Wheel(320, 240, 0, 120);
            host.Settle();
            SemanticNode first = Drawn(host).Where(node => node.Bounds.Y >= 0).MinBy(node => node.Bounds.Y)!;
            float y = first.Bounds.Y;
            string name = first.Name!;
            host.Wheel(320, 240, 0, 40);
            host.Settle();
            SemanticNode? moved = host.Semantics().FirstOrDefault(node => node.Name == name);
            if (moved != null && moved.Bounds.Y > 40)
            {
                await Assert.That(moved.Bounds.Y).IsEqualTo(y - 40).Within(0.5f);
            }
        }

        SemanticNode shown = Drawn(host).Where(node => node.Bounds.Y > 100).MinBy(node => node.Bounds.Y)!;
        float at = shown.Bounds.Y;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Semantics().First(node => node.Name == shown.Name).Bounds.Y).IsEqualTo(at).Within(0.5f);
    }

    // A few parts are a long document too when one is a long table or block of code: scrolled past, it isn't drawn,
    // and it is where it was when scrolled back to.
    [Test]
    [Arguments("table")]
    [Arguments("code")]
    public async Task ALongTableOrBlockOfCodeScrolledPastIsNotDrawn(string kind)
    {
        const int Lines = 200;
        const int After = 40; // paragraphs enough to scroll it well past, and fewer parts than are drawn whole
        string first = kind == "table"
            ? "| Name | Count |\n|---|---|\n" + string.Concat(Enumerable.Repeat("| wide | 12 |\n", Lines))
            : "```\n" + string.Concat(Enumerable.Repeat("wide = 12\n", Lines)) + "```\n";
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Host(new ReaderApp($"The start.\n\n{first}\n{Long(After)}"), fonts, height: 300);
        RectF[] shown = Wide(host);
        await Assert.That(shown).IsNotEmpty();

        host.Wheel(320, 240, 0, 100_000);
        host.Settle();
        await Assert.That(Shown(host, After - 1)).IsNotNull();
        await Assert.That(Wide(host)).IsEmpty();

        host.Wheel(320, 240, 0, -100_000);
        host.Settle();
        await Assert.That(Wide(host).SequenceEqual(shown)).IsTrue();

        static RectF[] Wide(HeadlessHost host) =>
            [.. host.Semantics().Where(node => node.Name.Contains("wide", StringComparison.Ordinal))
                .Select(node => node.Bounds)];
    }

    // A chat of long answers, their paragraphs of one line to several, that opens at its end.
    private sealed class ChatApp : App<PickMsg>
    {
        private const int Answers = 12;

        private readonly ListRows _rows = new(estimate: 200);
        private readonly MarkdownDocument[] _answers = new MarkdownDocument[Answers];

        public ChatApp()
        {
            const int Paragraphs = 60;
            var text = new StringBuilder();
            for (int answer = 0; answer < Answers; answer++)
            {
                text.Clear();
                for (int i = 0; i < Paragraphs; i++)
                {
                    text.Append($"Paragraph {answer:D2}-{i:D2}")
                        .Insert(text.Length, " says much the same words", 1 + (i * 7 % 13))
                        .Append("\n\n");
                }

                _answers[answer] = MarkdownDocument.Parse(text.ToString());
            }

            _rows.Add(Answers);
        }

        protected override void Render()
        {
            using (Container<PickMsg> list = Column(id: 1).FillWidth().FillHeight()
                .Virtualize(_rows, new PickMsg(0)).StickToEnd())
            {
                foreach (int row in list.RowsOnScreen)
                {
                    using (Column(id: row).FillWidth())
                    {
                        Markdown(_answers[row]);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message) { }
    }

    // In a list, a long document that comes into view above is laid out for the first time out of sight. The list
    // makes up for its height, and the document moving the list for it as well made what was being read jump.
    [Test]
    public async Task ScrollingBackThroughLongDocumentsMovesThemByWhatIsScrolled()
    {
        const int Turn = 120;
        const int Turns = 100;
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 1280, Height = 800, Fonts = fonts };
        using var host = new HeadlessHost(new ChatApp(), options);
        host.Settle();
        for (int turn = 0; turn < Turns; turn++)
        {
            SemanticNode read = Drawn(host).Where(node => node.Bounds.Y is > 0 and < 500).MinBy(node => node.Bounds.Y)!;
            host.Wheel(640, 400, 0, -Turn);
            host.Settle();
            SemanticNode? moved = Drawn(host).FirstOrDefault(node => node.Name == read.Name);
            await Assert.That(moved).IsNotNull().Because($"turn {turn} lost {read.Name[..15]}");
            await Assert.That(moved!.Bounds.Y - read.Bounds.Y).IsEqualTo(Turn).Within(1).Because($"turn {turn}");
        }
    }

    // A reply streaming in far below what is being read draws none of what comes: it stands as space below.
    [Test]
    public async Task AReplyGrowingBelowTheViewDrawsNoneOfIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string markdown = Long(Paragraphs);
        var app = new ReaderApp(markdown[..(markdown.Length / 2)]);
        using HeadlessHost host = Host(app, fonts);
        int drawn = Drawn(host).Count;
        float top = Shown(host, 3)!.Bounds.Y;
        for (int length = markdown.Length / 2; length < markdown.Length; length += 500)
        {
            app.Document = MarkdownDocument.Parse(markdown[..length], previous: app.Document, streaming: true);
            app.Invalidate();
            host.Settle();
        }

        await Assert.That(Drawn(host).Count).IsEqualTo(drawn);
        await Assert.That(Shown(host, 3)!.Bounds.Y).IsEqualTo(top);
    }

    // A reply streaming in fades nothing out: a part read again is the same element where it stood, so its old text
    // doesn't fade out over its new (a ghost of the words over each piece), whether parsed with the document before
    // it or whole. Only a new block fades in.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AStreamingReplyFadesNothingOut(bool withPrevious)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReaderApp("");
        using HeadlessHost host = Host(app, fonts);
        string reply = "Sessions, messages and parts are read from the fixture.\n\n- the first item of the list\n"
            + "- the second item, a little longer\n- the third\n\nThen a closing paragraph with more words.";
        int retiring = 0;
        for (int length = 10; length <= reply.Length; length += 7)
        {
            app.Document = withPrevious
                ? MarkdownDocument.Parse(reply[..length], previous: app.Document, streaming: true)
                : MarkdownDocument.Parse(reply[..length]);
            app.Invalidate();
            host.Advance(1 / 60.0);
            retiring = Math.Max(retiring, host.Compositor.RetiringVisualCount);
            host.Advance(0.09);
        }

        await Assert.That(retiring).IsEqualTo(0);
    }
}
