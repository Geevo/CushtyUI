using System.Text;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// A long code block in a Markdown document is drawn as pieces, a paragraph each, so that a line streamed in costs its
// own piece. It looks and answers as the one paragraph it was, which CodeBlock(...) still draws.
public partial class MarkdownLongCodeTests
{
    private const int Lines = 200;

    // Code of so many lines: indented, coloured, blank lines on both sides of where a piece ends, a template string
    // that goes on over another end, and one line wider than the window.
    private static string Code(int lines)
    {
        var code = new StringBuilder();
        for (int line = 0; line < lines; line++)
        {
            string text = line switch
            {
                63 or 64 => "",
                20 => $"const wide = \"{new string('w', 90)}\"; // the widest",
                126 => "const page = `line 126",
                127 or 128 => $"  inside {line} if (x) return 1",
                129 => "`; // line 129",
                _ when line % 5 == 0 => $"// line {line} says what the next does",
                _ => $"    if (count > {line}) return line{line}(\"text\", value);",
            };
            code.Append(line == 0 ? "" : "\n").Append(text);
        }

        return code.ToString();
    }

    private static string Fenced(string code) => $"```ts\n{code}\n```\n";

    private sealed class CodeApp(string markdown) : App
    {
        private string _text = markdown;

        public MarkdownDocument Document { get; private set; } =
            MarkdownDocument.Parse(markdown, null, streaming: true);

        public bool Alone { get; init; }
        public bool Wraps { get; init; }
        public bool AtEnd { get; init; }

        protected override void Render()
        {
            var style = new RichTextStyle { WrapCode = Wraps };
            using (Column(id: "reader", role: Role.Group, label: "Reader")
                .FillWidth()
                .FillHeight()
                .Pad(16)
                .ScrollY()
                .StickToEnd(AtEnd)
                .Selectable())
            {
                if (Alone)
                {
                    CodeBlock(Document.Parts[0].Code, "ts", style);
                }
                else
                {
                    Markdown(Document, style);
                }
            }
        }

        public void Arrive(string piece)
        {
            _text += piece;
            Document = MarkdownDocument.Parse(_text, Document, streaming: true);
            Invalidate();
        }
    }

    private sealed class AnswerPage(string markdown) : Page
    {
        private readonly MarkdownDocument _document = MarkdownDocument.Parse(markdown);

        protected override void Render() => Markdown(_document);
    }

    private sealed partial class FindApp(string markdown) : App
    {
        public readonly SearchIndex Words = new();
        public readonly List<SearchHit> Hits = [];
        private readonly AnswerPage _answer = new(markdown);

        protected override void Render()
        {
            Button("Find", FindCommand);
            using (Content("Answer").ScrollY())
            {
                Place(_answer);
            }
        }

        [Command]
        private void Find()
        {
            Index(_answer, Words, group: 1);
            Words.Find("line187", Hits);
            Reveal(Hits[0].Element);
        }
    }

    private static HeadlessHost Open(AppBase app, FontLibrary fonts, float scale = 1)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 500, Height = 400, Scale = scale, Fonts = fonts });
        host.Settle();
        return host;
    }

    // The visual of the piece with these words: a screen reader has one text for all of them.
    private static int PieceWith(HeadlessHost host, string words) => PieceIn(host.Elements, 0, words);

    private static int PieceIn(IElementInspector elements, int element, string words)
    {
        elements.TryInspect(element, out ElementInfo info);
        if (info.Kind == "Paragraph" && info.Text?.Contains(words, StringComparison.Ordinal) == true)
        {
            return element + 1;
        }

        int found = -1;
        for (int child = elements.InspectFirstChild(element); child >= 0 && found < 0;)
        {
            found = PieceIn(elements, child, words);
            child = elements.InspectNextSibling(child);
        }

        return found;
    }

    // Where the whole of the piece is, off screen too.
    private static RectF PlaceOf(HeadlessHost host, string words)
    {
        host.Compositor.TryGetPresented(PieceWith(host, words), host.Now, out RectF bounds, out _);
        return bounds;
    }

    private static SemanticNode TextOf(HeadlessHost host) =>
        host.Semantics().Single(node => node.Role == Role.Text && node.Name.Contains("line 0 "));

    // Every line was described, shaped and sent again for each piece that came: a block of 1,000 lines missed frames.
    [Test]
    public async Task ALineThatComesCostsItsOwnPieceAndNotTheWholeBlock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CodeApp("```ts\n" + Code(Lines));
        using HeadlessHost host = Open(app, fonts);
        int whole = app.Builder.Count;
        app.Arrive("\nconst added = 1;");
        host.Settle();
        int step = app.Builder.Count;
        await Assert.That(whole).IsGreaterThan(1500);
        await Assert.That(step).IsLessThan(whole / 2);
        await Assert.That(PieceWith(host, "const added = 1;")).IsGreaterThan(0);
    }

    // Read as it streams in, a character at a time, the code is in the same pieces and colours as read whole, and
    // they are the ones reading it with no pieces gives.
    [Test]
    public async Task ThePiecesHaveTheTextAndColoursOfTheWhole()
    {
        string code = Code(Lines) + "\n";
        CodeText? streamed = null;
        for (int length = 0; length <= code.Length; length++)
        {
            streamed = CodeText.Read(code[..length], "ts", streamed);
        }

        CodeText whole = CodeText.Read(code, "ts", null);
        await Assert.That(whole.Pieces.Count).IsGreaterThan(2);
        await Assert.That(string.Join("\n", whole.Pieces.Select(piece => piece.Text))).IsEqualTo(code);
        await Assert.That(Colours(streamed!)).IsEqualTo(Colours(whole));
        await Assert.That(Colours(whole)).IsEqualTo(ColoursOf(code));

        static string Colours(CodeText text)
        {
            var colours = new StringBuilder();
            int start = 0;
            foreach (StyledText piece in text.Pieces)
            {
                foreach (StyledRun run in piece.Runs)
                {
                    colours.Append($"{start + run.Start}+{run.Length}:{(CodeToken)run.Look} ");
                }

                start += piece.Text.Length + 1;
            }

            return colours.ToString();
        }

        static string ColoursOf(string code)
        {
            var colours = new StringBuilder();
            for (int at = 0; at < code.Length;)
            {
                (CodeToken kind, int length) = CodeTokenizer.Next(code, at, "ts");
                colours.Append(kind == CodeToken.Plain ? "" : $"{at}+{length}:{kind} ");
                at += length;
            }

            return colours.ToString();
        }
    }

    // Changed before its end, or in another language, the block is read again from there.
    [Test]
    public async Task ACodeBlockChangedInTheMiddleIsReadAgainFromThere()
    {
        string code = Code(Lines);
        MarkdownDocument first = MarkdownDocument.Parse(Fenced(code), null, streaming: true);
        CodeText before = first.Parts[0].CodeText;
        string changed = code.Replace("line 100 ", "line one hundred ", StringComparison.Ordinal);
        MarkdownDocument second = MarkdownDocument.Parse(Fenced(changed), first, streaming: true);
        CodeText after = second.Parts[0].CodeText;
        await Assert.That(ReferenceEquals(after.Pieces[0], before.Pieces[0])).IsTrue();
        await Assert.That(string.Join("\n", after.Pieces.Select(piece => piece.Text))).IsEqualTo(changed);

        string python = Fenced(changed).Replace("```ts", "```py", StringComparison.Ordinal);
        MarkdownDocument third = MarkdownDocument.Parse(python, second, streaming: true);
        await Assert.That(ReferenceEquals(third.Parts[0].CodeText.Pieces[0], after.Pieces[0])).IsFalse();
    }

    // The same pixels as one paragraph, at the top, over each end of a piece and at the foot, short and long, wrapped
    // and not, and at a scale that puts lines between pixels.
    [Test]
    [Arguments(12, false, 1f)]
    [Arguments(Lines, false, 1f)]
    [Arguments(Lines, false, 1.25f)]
    [Arguments(Lines, true, 1f)]
    public Task ItLooksAsOneParagraphDoes(int lines, bool wraps, float scale) =>
        LooksAsOneParagraph(lines, wraps, scale);

    // And in a window that runs right to left, where the code still runs left to right.
    [Test, NotInParallel] // the language is the process's
    public async Task ItLooksAsOneParagraphDoesRightToLeft()
    {
        AppLanguage.Set("pseudo-rtl");
        try
        {
            await LooksAsOneParagraph(Lines, wraps: false, scale: 1);
        }
        finally
        {
            AppLanguage.Set("en");
        }
    }

    private static async Task LooksAsOneParagraph(int lines, bool wraps, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string markdown = Fenced(Code(lines) + "\n");
        using HeadlessHost pieces = Open(new CodeApp(markdown) { Wraps = wraps }, fonts, scale);
        var alone = new CodeApp(markdown) { Wraps = wraps, Alone = true };
        using HeadlessHost whole = Open(alone, fonts, scale);
        for (int screen = 0; screen < 14; screen++)
        {
            RgbaImage drawn = pieces.Capture();
            RgbaImage expected = whole.Capture();
            await Assert.That(drawn.Pixels.AsSpan().SequenceEqual(expected.Pixels)).IsTrue()
                .Because($"screen {screen} differs");
            pieces.Wheel(250, 200, 0, 330);
            whole.Wheel(250, 200, 0, 330);
            pieces.Settle();
            whole.Settle();
        }
    }

    // Selected whole and copied it is the code as it was written, and a drag goes on from one piece into the next.
    [Test]
    public async Task ItIsSelectedAcrossItsPiecesAndCopiedWhole()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string code = Code(Lines);
        var app = new CodeApp(Fenced(code));
        using HeadlessHost host = Open(app, fonts);
        host.Click(250, 200);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Key(Keys.C, KeyModifiers.Ctrl);
        await Assert.That(host.TextInput.Clipboard).IsEqualTo(code);

        float end = PlaceOf(host, "line 0 ").Bottom;
        host.Wheel(250, 200, 0, end - 200);
        host.Settle();
        end = PlaceOf(host, "line 0 ").Bottom;
        host.DragTo(30, end - 50, 400, end + 50);
        host.Key(Keys.C, KeyModifiers.Ctrl);
        await Assert.That(code).Contains(host.TextInput.Clipboard);
        await Assert.That(host.TextInput.Clipboard).Contains("line62(");
        await Assert.That(host.TextInput.Clipboard).Contains("line 65 ");
    }

    // Read from the top as it streams in, nothing on screen moves; read at its end, it stays at the end.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ItStreamsInWithWhatIsReadWhereItWas(bool atEnd)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CodeApp("```ts\n" + Code(50)) { AtEnd = atEnd };
        using HeadlessHost host = Open(app, fonts);
        float top = PlaceOf(host, "line 0 ").Y;
        for (int line = 0; line < Lines; line++)
        {
            app.Arrive($"\nconst added{line} = {line};");
            host.Settle();
            if (atEnd)
            {
                float bottom = PlaceOf(host, $"const added{line} ").Bottom;
                await Assert.That(bottom).IsLessThanOrEqualTo(400).And.IsGreaterThan(360);
            }
            else
            {
                await Assert.That(PlaceOf(host, "line 0 ").Y).IsEqualTo(top);
            }
        }
    }

    // A new piece's first line is there in the frame it comes, as every other line is: it faded in.
    [Test]
    public async Task ALineThatStartsAPieceIsThereAtOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CodeApp("```ts\n" + Code(CodeText.PieceLines));
        using HeadlessHost host = Open(app, fonts);
        host.Wheel(250, 200, 0, 4000);
        host.Settle();
        app.Arrive("\nconst first = 1;");
        host.Advance(1.0 / 60);
        int text = PieceWith(host, "const first = 1;");
        host.Compositor.TryGetOnScreen(text, host.Now, out _, out float opacity);
        await Assert.That(opacity).IsEqualTo(1);
    }

    // Scrolled sideways, all the pieces move together, and stay there as more comes.
    [Test]
    public async Task ItsPiecesScrollSidewaysTogether()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CodeApp("```ts\n" + Code(Lines));
        using HeadlessHost host = Open(app, fonts);
        float first = PlaceOf(host, "line 0 ").X;
        float later = PlaceOf(host, "line 150 ").X;
        host.Wheel(250, 200, 120, 0);
        host.Settle();
        float moved = PlaceOf(host, "line 0 ").X;
        app.Arrive("\nconst added = 1;");
        host.Settle();
        await Assert.That(moved).IsLessThan(first - 50);
        await Assert.That(PlaceOf(host, "line 0 ").X).IsEqualTo(moved);
        await Assert.That(PlaceOf(host, "line 150 ").X - later).IsEqualTo(moved - first).Within(0.01f);
    }

    // A search finds a line far down the block and scrolls to the block.
    [Test]
    public async Task ALineFarDownIsFoundAndScrolledTo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp(Fenced(Code(Lines)));
        using HeadlessHost host = Open(app, fonts);
        float before = PlaceOf(host, "line187(").Y;
        host.Click("Find", Role.Button);
        host.Settle();
        await Assert.That(app.Hits.All(hit => hit.Text.Contains("line187", StringComparison.Ordinal))).IsTrue();
        await Assert.That(PlaceOf(host, "line187(").Y).IsLessThan(before);
    }

    // A triple click anywhere in it selects all of it, and it is copied as the one paragraph it was: a piece was
    // selected alone, and what was pasted had a gap between two.
    [Test]
    [Arguments("line 0 ")]
    [Arguments("line 100 ")]
    [Arguments("line 195 ")]
    public async Task ATripleClickSelectsAllOfItAndItIsCopiedAsOneParagraph(string clicked)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string code = Code(Lines);
        using HeadlessHost host = Open(new CodeApp(Fenced(code)), fonts);
        using HeadlessHost whole = Open(new CodeApp(Fenced(code)) { Alone = true }, fonts);
        host.Wheel(250, 200, 0, PlaceOf(host, clicked).Y - 100);
        host.Settle();
        RectF piece = PlaceOf(host, clicked);
        host.Click(piece.X + 20, Math.Max(piece.Y, 0) + 20, clicks: 3);
        whole.Click(100, 200, clicks: 3);
        host.Key(Keys.C, KeyModifiers.Ctrl);
        whole.Key(Keys.C, KeyModifiers.Ctrl);
        await Assert.That(host.TextInput.Clipboard).IsEqualTo(code);
        await Assert.That(host.TextInput.ClipboardHtml).IsEqualTo(whole.TextInput.ClipboardHtml);
    }

    // A screen reader has it as the one text it was, in the same place, its blank lines and indents where two pieces
    // meet still there, and the page's checks find nothing in it.
    [Test]
    public async Task ItIsReadAsOneTextAndPassesTheChecks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string code = Code(Lines);
        using HeadlessHost host = Open(new CodeApp(Fenced(code)), fonts);
        using HeadlessHost whole = Open(new CodeApp(Fenced(code)) { Alone = true }, fonts);
        SemanticNode text = TextOf(host);
        await Assert.That(text.Name).IsEqualTo(code.Trim());
        await Assert.That(text.Name).IsEqualTo(TextOf(whole).Name);
        await Assert.That(text.Bounds).IsEqualTo(TextOf(whole).Bounds);
        await Assert.That(host.Check()).IsEmpty();
    }
}
