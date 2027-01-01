using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>Text in the element tree: measuring, re-rendering without sending glyphs again, animated size and colour,
/// and the glyph atlas.</summary>
public class TextTreeTests
{
    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make(GlyphCache? cache = null)
    {
        var sink = new RecordingSink(cache);
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        return (new ElementTree<Msg>(sink) { Shaper = new FakeShaper() }, new Ui<Msg>(), sink);
    }

    [Test]
    public async Task TextMeasuresToItsShapedSizePlusPadding()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        ui.Text("hello").FontSize(10).Pad(4);
        tree.Update(ui, 0);
        RectF bounds = tree.LayoutRect(tree.ChildAt(ElementTree<Msg>.RootVisualId, 0));
        await Assert.That(bounds.Width).IsEqualTo(25f + 8);  // 5 chars × 5 px + padding
        await Assert.That(bounds.Height).IsEqualTo(10f + 8); // one 10 px line + padding
    }

    private static void RenderLabels(Ui<Msg> ui, int count, int changing)
    {
        ui.Reset(400, 300);
        for (int i = 0; i < 20; i++)
        {
            ui.Text("static label").Id(i);
        }

        ui.Text($"{count} items, {changing:D3} changed").Id(100);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task UnchangedLabelsReRenderWithoutAllocatingOrSending()
    {
        var (tree, ui, sink) = Make();
        RenderLabels(ui, 5, 1);
        tree.Update(ui, 0);
        RenderLabels(ui, 5, 1);
        tree.Update(ui, 1); // warm

        sink.Reset();
        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            RenderLabels(ui, 5, 1);
            tree.Update(ui, 2 + i);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Allocations.AssertNone(allocated);
        await Assert.That(sink.Commands).IsEqualTo(0);
    }

    [Test]
    public async Task ChangedLabelResendsOnlyItsOwnGlyphs()
    {
        var (tree, ui, sink) = Make();
        RenderLabels(ui, 5, 1);
        tree.Update(ui, 0);
        sink.Reset();
        RenderLabels(ui, 6, 1);
        tree.Update(ui, 1);
        await Assert.That(sink.TextRuns).IsEqualTo(1);
        await Assert.That(sink.Glyphs).IsEqualTo("6 items, 001 changed".Length);
    }

    // Broken narrower, a paragraph's lines above the first to lose a word are where they were: only the rest is sent.
    [Test]
    [Arguments(50f, "dddd eeee f")] // the last line loses its last word
    [Arguments(100f, "aaaa bbbb longerword dddd eeee f")] // the first takes another
    [Arguments(62f, "")] // none changes
    public async Task AParagraphBrokenAgainSendsTheLinesFromTheFirstThatChanged(float width, string sent)
    {
        static void Render(Ui<Msg> ui, float width)
        {
            ui.Reset(400, 300);
            using (ui.Column().Width(width))
            {
                ui.Text("aaaa bbbb longerword dddd eeee f").Id("text").FontSize(10).Wrap();
            }
        }

        static string Placed(ElementTree<Msg> tree, RecordingSink sink)
        {
            int text = tree.ChildAt(tree.ChildAt(ElementTree<Msg>.RootVisualId, 0), 0);
            int count = sink.Compositor.GetTextRun(text).Count;
            var glyphs = Enumerable.Range(0, count).Select(glyph => sink.Compositor.GetGlyphAt(text, glyph));
            return string.Join(' ', glyphs);
        }

        var (tree, ui, sink) = Make();
        Render(ui, 60); // each letter is 5 wide: "aaaa bbbb", "longerword" and "dddd eeee f"
        tree.Update(ui, 0);
        sink.Reset();
        Render(ui, width);
        tree.Update(ui, 1);
        await Assert.That(sink.Glyphs).IsEqualTo(sent.Length);

        var (made, madeUi, madeSink) = Make();
        Render(madeUi, width);
        made.Update(madeUi, 0);
        await Assert.That(Placed(tree, sink)).IsEqualTo(Placed(made, madeSink));
    }

    [Test]
    public async Task TextColourAnimatesOnAnimatedElements()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ColorF colour = ColorF.White;
        var app = new SceneApp(ui =>
        {
            ui.Text("MMMM").Id(1).FontSize(40).TextColor(colour).Animate(SpringSpec.Snappy);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        int white = GreenOfTheText(host);
        colour = new ColorF(1, 0, 0);
        app.Rerender();
        host.Advance(0.03);
        int mid = GreenOfTheText(host);
        host.Settle();
        int red = GreenOfTheText(host);

        // White to red takes the green out: drawn part way through, the text is pink.
        string seen = $"green {white}, then {mid}, then {red}";
        await Assert.That(white).IsGreaterThan(200).Because(seen);
        await Assert.That(red).IsLessThan(40).Because(seen);
        await Assert.That(mid).IsLessThan(white - 20).And.IsGreaterThan(red + 20).Because(seen);
    }

    // The most green in the text's pixels that are red enough to be ink, not the dark background.
    private static int GreenOfTheText(HeadlessHost host)
    {
        RectF text = host.Find("MMMM", Role.Text).Bounds;
        RgbaImage image = host.Capture();
        int green = 0;
        for (int y = (int)text.Y; y < (int)text.Bottom; y++)
        {
            for (int x = (int)text.X; x < (int)text.Right; x++)
            {
                Span<byte> pixel = image.Pixel(x, y);
                if (pixel[0] > 200)
                {
                    green = Math.Max(green, pixel[1]);
                }
            }
        }

        return green;
    }

    [Test]
    public async Task AnimatedFontSizeRasterizesBucketsThenSettlesSharp()
    {
        // An app growing a paragraph from 12 to 48 px over 0.5 s, one size per 240 Hz frame.
        var raster = new FakeRasterizer();
        var cache = new GlyphCache(raster, 256, 1024);
        var (tree, ui, sink) = Make(cache);
        const string Sentence = "the quick brown fox jumps over the lazy dog";
        var scene = new SceneT();
        double time = 0;
        for (int frame = 0; frame <= 120; frame++)
        {
            time = frame / 240.0;
            ui.Reset(400, 300);
            ui.Text(Sentence).FontSize(12 + 36 * frame / 120f);
            tree.Update(ui, time);
            sink.Compositor.BuildScene(scene, time);
        }

        Console.WriteLine($"[font-size animation] rasterizations {raster.Calls}, resets {cache.Resets}, "
            + $"glyphs cached {cache.GlyphCount}");
        await Assert.That(cache.Resets).IsEqualTo(0);
        await Assert.That(raster.Calls).IsLessThan(700);

        // Still moving: drawn from a bucket, scaled and unsnapped.
        int scaled = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph && quad.GlyphScale != 0)
            {
                scaled++;
            }
        }

        await Assert.That(scaled).IsGreaterThan(0);

        // Once it stops, one more frame comes due and draws every glyph at its exact size.
        double due = sink.Compositor.NextDeadline(time);
        await Assert.That(due).IsLessThanOrEqualTo(time + Compositor.FontSizeSettle + 1e-9);
        sink.Compositor.CheckTimers(due);
        await Assert.That(sink.Compositor.NeedsRedraw).IsTrue();
        sink.Compositor.BuildScene(scene, due);
        int unsharp = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph && quad.GlyphScale != 0)
            {
                unsharp++;
            }
        }

        await Assert.That(unsharp).IsEqualTo(0);
        await Assert.That(sink.Compositor.NextDeadline(due)).IsEqualTo(double.PositiveInfinity);
    }

    [Test]
    public async Task AOneOffFontSizeChangeDrawsSharpAtOnce()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 256, 1024);
        var (tree, ui, sink) = Make(cache);
        var scene = new SceneT();
        ui.Reset(400, 300);
        ui.Text("abc").FontSize(14);
        tree.Update(ui, 0);
        sink.Compositor.BuildScene(scene, 0);
        ui.Reset(400, 300);
        ui.Text("abc").FontSize(18);
        tree.Update(ui, 5);
        sink.Compositor.BuildScene(scene, 5);
        int unsharp = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph && quad.GlyphScale != 0)
            {
                unsharp++;
            }
        }

        await Assert.That(unsharp).IsEqualTo(0);
        await Assert.That(sink.Compositor.NextDeadline(5)).IsEqualTo(double.PositiveInfinity);
    }

    private static readonly string[] Tokens = ["int ", "count ", "= ", "0;", "\n", "return ", "count", ";\n"];

    private static void HighlightedPage(Ui<Msg> ui, int spans)
    {
        ui.Reset(400, 300);
        using (ui.Paragraph().Id(1).Wrap())
        {
            for (int span = 0; span < spans; span++)
            {
                ui.Span(Tokens[span % Tokens.Length]);
            }
        }
    }

    // The 7-Zip port's preview of a highlighted 64 KB source file, a paragraph of a span a token, took 10 s to lay
    // out: each span's rectangles looked at every glyph of the paragraph. Eight times the spans took 31 times as long
    // with FakeShaper, 1,392 ms, and now take 10 to 13 times, 64 to 87 ms, warmed and in turn.
    [Test]
    [NotInParallel] // timing
    public async Task AParagraphsLayoutGrowsWithItsSpansNotTheirSquare()
    {
        LayoutMilliseconds(spans: 2000); // warm: the first runs on the JIT's quick code
        double few = double.MaxValue;
        double many = double.MaxValue;
        for (int round = 0; round < 3; round++)
        {
            // In turn, so a stall from the suite's other windows lands on both alike.
            few = Math.Min(few, LayoutMilliseconds(spans: 2000));
            many = Math.Min(many, LayoutMilliseconds(spans: 16000));
        }

        await Assert.That(many / few).IsLessThan(20);
    }

    private static double LayoutMilliseconds(int spans)
    {
        var (tree, ui, _) = Make();
        HighlightedPage(ui, spans);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        tree.Update(ui, 0);
        return System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static string ParagraphText(ElementTree<Msg> tree)
    {
        int paragraph = tree.ChildAt(ElementTree<Msg>.RootVisualId, 0);
        return tree.GetTextLayout(paragraph)!.Text.ToString();
    }

    // "alpha" in the first look, " beta " the paragraph's own, "gamma" in the second.
    private static readonly StyledText Greeting = new("alpha beta gamma", [new(0, 5, 0), new(11, 5, 1)]);

    // The descriptions a render made: the root and the paragraph, and its spans where it was given them.
    private static int StyledPage(Ui<Msg> ui, StyledText text, ColorF first, float fontSize = 14)
    {
        ui.Reset(400, 300);
        ReadOnlySpan<SpanLook> looks = [new(first), new(ui.Theme.Accent, Bold: true)];
        ui.Paragraph(text, looks, id: 1).FontSize(fontSize);
        ui.FlushStyledSpans();
        return ui.Count;
    }

    // A styled paragraph made its spans inside the call, from its settings then, so a font, size or colour chained
    // after it reached the paragraph and none of its spans: an app port's preview drew in the proportional font.
    [Test]
    public async Task AStyledParagraphsSpansTakeTheSettingsChainedAfterIt()
    {
        var (_, ui, _) = Make();
        ColorF red = new(0.8f, 0.1f, 0.1f, 1);
        ColorF grey = new(0.5f, 0.5f, 0.5f, 1);
        ui.Reset(400, 300);
        ReadOnlySpan<SpanLook> looks = [new(red), new(Bold: true)];
        ui.Paragraph(Greeting, looks, id: 1)
            .Font(FontId.Monospace)
            .FontSize(20)
            .LineHeight(1.45f)
            .TextColor(grey);
        ui.Text("After", id: 2);
        var fonts = new List<FontId>();
        var sizes = new List<float>();
        var colors = new List<ColorF?>();
        for (int index = 0; index < ui.Count; index++)
        {
            if (ui.Spans[ui.Items[index].Span].IsSpan)
            {
                ref ElementDesc<Msg> desc = ref ui.Items[index];
                fonts.Add(desc.Text.Font);
                sizes.Add(desc.Text.Size);
                colors.Add(desc.Paint.TextColor);
            }
        }

        FontId mono = FontId.Monospace;
        await Assert.That(string.Join(" ", fonts)).IsEqualTo(string.Join(" ", mono, mono, mono.WithBold()));
        await Assert.That(string.Join(" ", sizes)).IsEqualTo("20 20 20");
        await Assert.That(colors[0]).IsEqualTo(red);
        await Assert.That(colors[1]).IsEqualTo(grey);
        await Assert.That(colors[2]).IsEqualTo(grey);
    }

    // The spans were made, characters and all, as the next element was added: by then that element had started its
    // own text, so the label after the paragraph read "Afteralpha beta gamma", and the first span took its line; with
    // the characters written in the call, the paragraph's length ran to the arena's end and took the label's text.
    [Test]
    public async Task TheElementAfterAStyledParagraphKeepsItsTextAndLine()
    {
        var (_, ui, _) = Make();
        ui.Reset(400, 300);
        ReadOnlySpan<SpanLook> looks = [new(Bold: true), new(Bold: true)];
        int count = 3;
        ui.Paragraph(Greeting, looks, id: 1).Font(FontId.Monospace);
        ui.Text("After", id: 2);
        ui.Paragraph(Greeting, looks, id: 3).Font(FontId.Monospace);
        ui.Text($"{count} more", id: 4);
        ui.FlushStyledSpans();
        var spans = new List<string>();
        var labels = new List<string>();
        var paragraphs = new List<string>();
        var spanFiles = new List<string?>();
        var labelLines = new List<int>();
        for (int index = 0; index < ui.Count; index++)
        {
            ref ElementDesc<Msg> desc = ref ui.Items[index];
            if (!desc.HasText)
            {
                continue;
            }

            string text = new(ui.Chars.AsSpan(desc.TextStart, desc.TextLength));
            if (ui.Spans[desc.Span].IsParagraph)
            {
                paragraphs.Add(text);
            }
            else if (ui.Spans[desc.Span].IsSpan)
            {
                spans.Add(text);
                spanFiles.Add(desc.SourceFile);
            }
            else
            {
                labels.Add(text);
                labelLines.Add(desc.SourceFile == null ? 0 : desc.SourceLine);
            }
        }

        await Assert.That(string.Join("|", labels)).IsEqualTo("After|3 more");
        await Assert.That(string.Join("|", paragraphs)).IsEqualTo("alpha beta gamma|alpha beta gamma");
        await Assert.That(string.Join("|", spans)).IsEqualTo("alpha| beta |gamma|alpha| beta |gamma");
        await Assert.That(labelLines.All(line => line > 0)).IsTrue();
        await Assert.That(spanFiles.All(file => file == null)).IsTrue();
    }

    // A run is a span with its look and the text between runs a span of the paragraph's own look, in order.
    [Test]
    public async Task AStyledTextsRunsAreSpansWithTheirLooks()
    {
        var (tree, ui, _) = Make();
        ColorF first = new(0.8f, 0.1f, 0.1f, 1);
        StyledPage(ui, Greeting, first);
        string[] texts = new string[3];
        ColorF?[] colors = new ColorF?[3];
        bool[] bolds = new bool[3];
        int span = 0;
        for (int index = 0; index < ui.Count; index++)
        {
            if (ui.Spans[ui.Items[index].Span].IsSpan)
            {
                ref ElementDesc<Msg> desc = ref ui.Items[index];
                texts[span] = new string(ui.Chars, desc.TextStart, desc.TextLength);
                colors[span] = desc.Paint.TextColor;
                bolds[span] = desc.Text.Font == desc.Text.Font.WithBold();
                span++;
            }
        }

        tree.Update(ui, 0);
        await Assert.That(span).IsEqualTo(3);
        await Assert.That(string.Join("|", texts)).IsEqualTo("alpha| beta |gamma");
        await Assert.That(colors[0]).IsEqualTo(first);
        await Assert.That(colors[2]).IsEqualTo(ui.Theme.Accent);
        await Assert.That(string.Join(" ", bolds)).IsEqualTo("False False True");
        await Assert.That(ParagraphText(tree)).IsEqualTo("alpha beta gamma");
    }

    // Given the same StyledText and looks as last render, the paragraph keeps its spans and the render makes none; a
    // new text, even one alike, a look changed or a new theme makes them again.
    [Test]
    public async Task AParagraphOfTheSameStyledTextKeepsItsSpans()
    {
        var (tree, ui, _) = Make();
        ColorF red = new(0.8f, 0.1f, 0.1f, 1);
        ColorF blue = new(0.1f, 0.1f, 0.8f, 1);
        int taken = StyledPage(ui, Greeting, red);
        tree.Update(ui, 0);
        int same = StyledPage(ui, Greeting, red);
        tree.Update(ui, 1);
        string kept = ParagraphText(tree);
        var alike = new StyledText(Greeting.Text, Greeting.Runs);
        int newText = StyledPage(ui, alike, red);
        tree.Update(ui, 2);
        int newLook = StyledPage(ui, alike, blue);
        tree.Update(ui, 3);
        ui.Theme = ui.Theme == Theme.Light ? Theme.Dark : Theme.Light;
        int newTheme = StyledPage(ui, alike, blue);
        tree.Update(ui, 4);
        var other = new StyledText("delta epsilon", [new(0, 5, 1)]);
        int otherText = StyledPage(ui, other, blue);
        tree.Update(ui, 5);
        await Assert.That(same).IsEqualTo(taken - 3);
        await Assert.That(kept).IsEqualTo("alpha beta gamma");
        await Assert.That(newText).IsEqualTo(taken);
        await Assert.That(newLook).IsEqualTo(taken);
        await Assert.That(newTheme).IsEqualTo(taken);
        await Assert.That(otherText).IsEqualTo(taken - 1);
        await Assert.That(ParagraphText(tree)).IsEqualTo("delta epsilon");
    }

    // Where the paragraph can't keep its spans after all, its font size changed with the same text, it keeps what it
    // has for that update and asks for a render, which gives them.
    [Test]
    public async Task AParagraphRestyledTakesItsSpansAgainAtTheNextRender()
    {
        var (tree, ui, _) = Make();
        ColorF red = new(0.8f, 0.1f, 0.1f, 1);
        int taken = StyledPage(ui, Greeting, red);
        tree.Update(ui, 0);
        bool firstAsked = tree.TakeRenderRequest();
        int restyled = StyledPage(ui, Greeting, red, fontSize: 20);
        tree.Update(ui, 1);
        string restyledText = ParagraphText(tree);
        bool restyledAsked = tree.TakeRenderRequest();
        int asked = StyledPage(ui, Greeting, red, fontSize: 20);
        tree.Update(ui, 2);
        await Assert.That(firstAsked).IsFalse();
        await Assert.That(restyled).IsEqualTo(taken - 3);
        await Assert.That(restyledText).IsEqualTo("alpha beta gamma");
        await Assert.That(restyledAsked).IsTrue();
        await Assert.That(asked).IsEqualTo(taken);
        await Assert.That(ParagraphText(tree)).IsEqualTo("alpha beta gamma");
    }

    // Two paragraphs of one text: one resized, the other not. The other's version told the page every paragraph of it
    // kept its spans, so the resized one was left out again each render and asked for another, without end.
    [Test]
    public async Task OneOfTwoParagraphsOfATextResizedTakesItsSpansAgain()
    {
        var (tree, ui, _) = Make();
        ColorF red = new(0.8f, 0.1f, 0.1f, 1);
        void Page(float second)
        {
            ui.Reset(400, 300);
            ReadOnlySpan<SpanLook> looks = [new(red), new(ui.Theme.Accent, Bold: true)];
            ui.Paragraph(Greeting, looks, id: 1).FontSize(14);
            ui.Paragraph(Greeting, looks, id: 2).FontSize(second);
            ui.FlushStyledSpans();
        }

        Page(14);
        tree.Update(ui, 0);
        tree.TakeRenderRequest();
        Page(24);
        tree.Update(ui, 1);
        int asks = 0;
        for (int render = 0; render < 5 && tree.TakeRenderRequest(); render++)
        {
            asks++;
            Page(24);
            tree.Update(ui, 2 + render);
        }

        int second = tree.ChildAt(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(asks).IsEqualTo(1);
        await Assert.That(tree.GetTextLayout(second)!.Style.Size).IsEqualTo(24f);
    }

    // The spans take the paragraph's colour and decoration where their look gives none: a paragraph whose colour or
    // underline changed, with the same text and looks, kept spans of the old colour and asked for no render.
    [Test]
    public async Task AParagraphRecolouredTakesItsSpansAgain()
    {
        var (tree, ui, _) = Make();
        ColorF red = new(0.8f, 0.1f, 0.1f, 1);
        ColorF grey = new(0.5f, 0.5f, 0.5f, 1);
        ColorF green = new(0.1f, 0.6f, 0.1f, 1);
        ReadOnlySpan<SpanLook> looks = [new(red), new(Bold: true)];
        ui.Reset(400, 300);
        ui.Paragraph(Greeting, looks, id: 1).TextColor(grey);
        ui.FlushStyledSpans();
        tree.Update(ui, 0);
        tree.TakeRenderRequest();
        ui.Reset(400, 300);
        ui.Paragraph(Greeting, looks, id: 1).TextColor(green);
        ui.FlushStyledSpans();
        tree.Update(ui, 1);
        bool recolouredAsked = tree.TakeRenderRequest();
        // The render it asked for gives the spans, which are kept again from the next.
        ui.Reset(400, 300);
        ui.Paragraph(Greeting, looks, id: 1).TextColor(green);
        ui.FlushStyledSpans();
        tree.Update(ui, 2);
        bool givenAsked = tree.TakeRenderRequest();
        ui.Reset(400, 300);
        ui.Paragraph(Greeting, looks, id: 1).TextColor(green);
        ui.FlushStyledSpans();
        tree.Update(ui, 3);
        bool keptAsked = tree.TakeRenderRequest();
        ui.Reset(400, 300);
        ui.Paragraph(Greeting, looks, id: 1).TextColor(green).Underline();
        ui.FlushStyledSpans();
        tree.Update(ui, 4);
        bool underlinedAsked = tree.TakeRenderRequest();
        await Assert.That(recolouredAsked).IsTrue();
        await Assert.That(givenAsked).IsFalse();
        await Assert.That(keptAsked).IsFalse();
        await Assert.That(underlinedAsked).IsTrue();
    }

    // The 7-Zip port's preview of a 250 KB file, about 25,000 spans, cost about 49 ms of the tree's time every render,
    // a tooltip's included, though none of its spans changed. Here a render of 16,000 runs, the page's call and the
    // tree's update, takes about 5 ms made anew each time and well under 1 ms kept.
    [Test]
    [NotInParallel] // timing
    public async Task KeptSpansCostARenderNothing()
    {
        BestRerenderMilliseconds(keep: false); // warm: the first runs on the JIT's quick code
        double taken = double.MaxValue;
        double kept = double.MaxValue;
        for (int round = 0; round < 3; round++)
        {
            // In turn, so a stall from the suite's other windows lands on both alike.
            taken = Math.Min(taken, BestRerenderMilliseconds(keep: false));
            kept = Math.Min(kept, BestRerenderMilliseconds(keep: true));
        }

        await Assert.That(kept).IsLessThan(taken / 5);
    }

    private static readonly StyledText Tokenised = TokenisedText(runs: 16000);

    private static StyledText TokenisedText(int runs)
    {
        var text = new System.Text.StringBuilder();
        var spans = new StyledRun[runs];
        for (int run = 0; run < runs; run++)
        {
            string token = Tokens[run % Tokens.Length];
            spans[run] = new StyledRun(text.Length, token.Length, run % 3);
            text.Append(token);
        }

        return new StyledText(text.ToString(), spans);
    }

    // A new StyledText alike each render where not kept, as a page that remade it each time would.
    private static double BestRerenderMilliseconds(bool keep)
    {
        var (tree, ui, _) = Make();
        double best = double.MaxValue;
        for (int frame = 0; frame < 4; frame++)
        {
            StyledText text = keep ? Tokenised : new StyledText(Tokenised.Text, Tokenised.Runs);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            ui.Reset(400, 300);
            ReadOnlySpan<SpanLook> looks = [new(ui.Theme.Text), new(ui.Theme.Accent, Bold: true), new(Italic: true)];
            ui.Paragraph(text, looks, id: 1).Wrap();
            tree.Update(ui, frame);
            if (frame > 0)
            {
                best = Math.Min(best, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }

        return best;
    }

    private static readonly string Journal = string.Concat(
        Enumerable.Range(0, 1200).Select(day => $"Day {day}: walked the garden path and counted the stones.\n"));

    private static void JournalPage(Ui<Msg> ui)
    {
        ui.Root.Pad(8);
        using (ui.Column().Id(1).Width(294).Height(400).Scroll())
        {
            using (ui.Paragraph().Id(2).Wrap())
            {
                ui.Span(Journal);
            }
        }
    }

    private static readonly string[] JournalDays =
        [.. Enumerable.Range(0, 1200).Select(day => $"Day {day}: walked the garden path and counted the stones.\n")];

    // A line a span, coloured each, as highlighted code is: each span is a visual of its own.
    private static void SpannedJournalPage(Ui<Msg> ui)
    {
        ui.Root.Pad(8);
        using (ui.Column().Id(1).Width(294).Height(400).Scroll())
        {
            using (ui.Paragraph().Id(2).Wrap())
            {
                for (int day = 0; day < JournalDays.Length; day++)
                {
                    ColorF color = day % 2 == 0 ? Scenes.Accent : Scenes.Panel;
                    ui.Span(JournalDays[day], id: day).TextColor(color);
                }
            }
        }
    }

    // The 7-Zip port's preview of a 250 KB highlighted file, 48,917 visuals, took about 8 ms a frame, a row's hover
    // fading in elsewhere too: a span had its paragraph's bounds, so every span was in its clip and went through the
    // emitting of its glyphs and boxes. A span is drawn where its pieces are, and those out of sight are culled.
    [Test]
    public async Task ASpanOutOfSightIsCulledWhereItsPiecesAre()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new SceneApp(SpannedJournalPage), new HeadlessOptions { Width = 400, Height = 440, Fonts = fonts });
        host.Settle();
        int culledAtTop = host.Compositor.LastCulledCount;
        int glyphsAtTop = host.Compositor.LastGlyphCount;
        for (int step = 0; step < 40; step++)
        {
            host.Wheel(100, 200, 0, 400);
        }

        host.Settle();
        await Assert.That(culledAtTop).IsGreaterThan(1100);
        await Assert.That(host.Compositor.LastCulledCount).IsGreaterThan(1100);
        await Assert.That(glyphsAtTop).IsBetween(300, 3000);
        await Assert.That(host.Compositor.LastGlyphCount).IsBetween(300, 3000);
    }

    // A text preview of 256 KB took about 57 ms a frame, a hover elsewhere too: each of its glyphs became a quad,
    // clipped away above and below the scroller. Only the lines in the clip are drawn, scrolled to the middle too.
    [Test]
    public async Task ALongParagraphDrawsOnlyTheLinesInItsClip()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new SceneApp(JournalPage), new HeadlessOptions { Width = 400, Height = 440, Fonts = fonts });
        host.Settle();
        int top = host.Compositor.LastGlyphCount;
        RgbaImage before = host.Capture();
        for (int step = 0; step < 40; step++)
        {
            host.Wheel(100, 200, 0, 400);
        }

        host.Settle();
        int middle = host.Compositor.LastGlyphCount;
        RgbaImage after = host.Capture();
        await Assert.That(ImageDiff.Compare(before, after, tolerance: 2).PixelsOverTolerance).IsGreaterThan(1000);
        await Assert.That(top).IsBetween(300, 3000);
        await Assert.That(middle).IsBetween(300, 3000);
    }

    [Test]
    public async Task CompositorEmitsGlyphQuadsFromTheAtlas()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128);
        var (tree, ui, sink) = Make(cache);
        ui.Reset(400, 300);
        ui.Text("ab ab").FontSize(20);
        tree.Update(ui, 0);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        await Assert.That(sink.Compositor.LastGlyphCount).IsEqualTo(4); // the space has no bitmap
        int glyphQuads = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph)
            {
                glyphQuads++;
            }
        }

        await Assert.That(glyphQuads).IsEqualTo(4);
        await Assert.That(cache.GlyphCount).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task AGlyphLargerThanTheAtlasIsDrawnFromASmallerRasterWithoutClearing()
    {
        var rasterizer = new FakeRasterizer();
        var cache = new GlyphCache(rasterizer, 64, 128);
        GlyphEntry small = cache.Get(FontId.Regular, 'a', 20, 0);
        // 400 px: 160×280 texels, more than a 128² page can ever hold. Drawn from a raster of at most 32 px a side
        // (a quarter of the page), 8.75 times smaller, which comes back to 280 px.
        GlyphEntry huge = cache.Get(FontId.Regular, 'b', 400, 0);
        await Assert.That(huge.Height).IsLessThanOrEqualTo((ushort)32);
        await Assert.That(huge.Width).IsGreaterThan((ushort)0);
        await Assert.That(huge.Scale).IsGreaterThan(8f).And.IsLessThan(9.5f);
        await Assert.That(MathF.Abs((huge.Height * huge.Scale) - 280)).IsLessThan(huge.Scale);
        await Assert.That(cache.Oversized).IsEqualTo(1);
        await Assert.That(cache.Resets).IsEqualTo(0);
        await Assert.That(cache.Get(FontId.Regular, 'a', 20, 0)).IsEqualTo(small); // still cached, atlas intact
        int calls = rasterizer.Calls;
        await Assert.That(cache.Get(FontId.Regular, 'b', 400, 0)).IsEqualTo(huge);
        await Assert.That(rasterizer.Calls).IsEqualTo(calls); // cached: not rasterized twice a frame
        await Assert.That(small.Scale).IsEqualTo(1f);
    }

    [Test]
    public async Task APathLargerThanTheAtlasIsDrawnFromASmallerRaster()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128);
        CushtyUI.Imaging.VectorPath square = CushtyUI.Imaging.VectorPath.Parse("M4 4H20V20H4Z");
        // 16 view-box units at 20 px a unit: 320 px, past the page's 128.
        GlyphEntry entry = cache.GetPath(square.Id, 20);
        await Assert.That(entry.Width).IsGreaterThan((ushort)0).And.IsLessThanOrEqualTo((ushort)32);
        await Assert.That(MathF.Abs((entry.Width * entry.Scale) - 320)).IsLessThan(2 * entry.Scale);
        await Assert.That(cache.Resets).IsEqualTo(0);
    }

    // A big path comes out the size asked for, not rounded to a 64th of its scale: a 900-unit diagram drawn at 0.6
    // is 540 px wide, give or take its pixel of antialiasing a side (534 when the scale was rounded to 38/64).
    [Test]
    public async Task ABigPathIsRasterizedAtTheSizeAskedFor()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 1024);
        var bar = CushtyUI.Imaging.VectorPath.Parse("M0 0H900V10H0Z", new RectF(0, 0, 900, 900));
        GlyphEntry entry = cache.GetPath(bar.Id, 0.6f, 900);
        await Assert.That((int)entry.Width).IsBetween(539, 542);
        await Assert.That(entry.Scale).IsEqualTo(1f);
    }

    [Test]
    public async Task AGlyphLargerThanTheAtlasIsDrawnAtItsOwnSizeResampled()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128);
        var (tree, ui, sink) = Make(cache);
        ui.Reset(800, 600);
        ui.Text("b").FontSize(400);
        tree.Update(ui, 0);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        QuadPrimitive glyph = default;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph)
            {
                glyph = quad;
            }
        }

        // 160×280 px on screen from a 32 px raster, resampled rather than drawn a texel to a pixel.
        await Assert.That(MathF.Abs(glyph.Bounds.W - 280)).IsLessThan(10f);
        await Assert.That(MathF.Abs(glyph.Bounds.Z - 160)).IsLessThan(10f);
        await Assert.That(glyph.CornerRadii.W).IsLessThanOrEqualTo(32f);
        await Assert.That(glyph.GlyphScale).IsNotEqualTo(0f);
    }

    [Test]
    public async Task OnlyTheUsedRowsOfAnAtlasPageHoldGlyphs()
    {
        // A recreated texture (growth, clear, device loss) is uploaded only down to UsedHeight; nothing
        // below it may be non-zero.
        var cache = new GlyphCache(new FakeRasterizer(), 64, 256);
        await Assert.That(cache.Gray.UsedHeight).IsEqualTo(0);
        cache.Get(FontId.Regular, 'a', 20, 0); // 8×14 texels plus padding
        await Assert.That(cache.Gray.UsedHeight).IsEqualTo(15);
        int version = cache.Gray.Version;
        for (uint glyph = 'a'; glyph < 'a' + 60; glyph++)
        {
            cache.Get(FontId.Regular, glyph, 20 + glyph % 7, (int)(glyph % 4));
        }

        await Assert.That(cache.Gray.Version).IsNotEqualTo(version); // it grew
        await Assert.That(cache.Resets).IsEqualTo(0);
        AtlasPage page = cache.Gray;
        int lastInk = -1;
        for (int y = 0; y < page.Size; y++)
        {
            for (int x = 0; x < page.Size; x++)
            {
                if (page.Pixels[y * page.Size + x] != 0)
                {
                    lastInk = y;
                }
            }
        }

        await Assert.That(lastInk).IsLessThan(page.UsedHeight);
        await Assert.That(page.UsedHeight).IsLessThan(page.Size); // the upload is smaller than the page
    }

    [Test]
    public async Task ColourGlyphsGoToTheColourPageAndColourQuads()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128, 32, 64);
        await Assert.That(cache.Color).IsNull(); // no colour page until a colour glyph is seen
        GlyphEntry gray = cache.Get(FontId.Regular, 'a', 20, 0);
        GlyphEntry color = cache.Get(FontId.Regular, FakeRasterizer.FirstColorGlyph + 1, 20, 0);
        await Assert.That(gray.Color).IsFalse();
        await Assert.That(color.Color).IsTrue();
        await Assert.That(cache.Color).IsNotNull();
        await Assert.That(cache.Color!.BytesPerPixel).IsEqualTo(4);
        await Assert.That(cache.Color.Pixels.Length).IsEqualTo(32 * 32 * 4);
        await Assert.That(cache.Color.TryTakeDirty(out _, out _, out int width, out int height)).IsTrue();
        await Assert.That((width, height)).IsEqualTo((color.Width, color.Height));
        // Both glyphs start at the origin of their own page.
        await Assert.That((gray.X, gray.Y, color.X, color.Y)).IsEqualTo(((ushort)0, (ushort)0, (ushort)0, (ushort)0));

        // Text with an emoji: a coverage quad, and colour quads for the emoji (FakeShaper gives a glyph a code unit).
        var (tree, ui, sink) = Make(cache);
        ui.Reset(400, 300);
        ui.Text("a\U0001F600").FontSize(20);
        tree.Update(ui, 0);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        int glyphQuads = 0, colorQuads = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph)
            {
                glyphQuads++;
            }

            if (quad.Kind == QuadPrimitive.KindColorGlyph)
            {
                colorQuads++;
            }
        }

        await Assert.That((glyphQuads, colorQuads)).IsEqualTo((1, 2));
    }

    [Test]
    public async Task AFullColourPageClearsBothPages()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128, 32, 64);
        cache.Get(FontId.Regular, 'a', 20, 0);
        int grayVersion = cache.Gray.Version;
        for (uint glyph = 0; glyph < 200; glyph++)
        {
            cache.Get(FontId.Regular, FakeRasterizer.FirstColorGlyph + glyph, 24, 0);
        }

        await Assert.That(cache.Color!.Size).IsEqualTo(64);
        await Assert.That(cache.Resets).IsGreaterThan(0);
        await Assert.That(cache.Gray.Version).IsGreaterThan(grayVersion); // cleared with it: entries point into both
        await Assert.That(cache.Gray.Size).IsEqualTo(64);
    }

    [Test]
    public async Task GlyphAtlasIsBounded()
    {
        var raster = new FakeRasterizer();
        var cache = new GlyphCache(raster, 64, 128);
        for (uint glyph = 0; glyph < 2000; glyph++)
        {
            cache.Get(FontId.Regular, glyph + 1000, 24, 0);
        }

        await Assert.That(cache.Size).IsEqualTo(128);
        await Assert.That(cache.Pixels.Length).IsEqualTo(128 * 128);
        await Assert.That(cache.Resets).IsGreaterThan(0);
    }

    // Each member row's "Remove {name}" button: Label took only a string, so a name per row was a string per row per
    // render. Label(span) takes ui.Format's text and keeps the string it made while the name stays the same.
    [Test]
    public async Task ALabelFormattedPerRowKeepsItsStringAcrossRenders()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string[] names = ["Maya", "Theo", "Priya"];
        int renders = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(16).Gap(8))
            {
                ui.Button("Refresh", Msg.Toggle).Id(1);
                ui.Text($"{renders++} renders").Id(2);
                for (int i = 0; i < names.Length; i++)
                {
                    ui.Button("Remove", Msg.None, ButtonKind.Link).Id(10 + i).Label(ui.Format($"Remove {names[i]}"));
                }
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 240, Fonts = fonts, Render = false });
        host.Settle();
        SemanticNode theo = host.Find("Remove Theo", Role.Button);
        await Assert.That(host.Elements.TryInspect(theo.VisualId - 1, out ElementInfo before)).IsTrue();

        host.Click("Refresh");
        host.Settle();
        await Assert.That(renders).IsGreaterThan(1);
        int theoAgain = host.Find("Remove Theo", Role.Button).VisualId;
        await Assert.That(host.Elements.TryInspect(theoAgain - 1, out ElementInfo after)).IsTrue();
        await Assert.That(after.Label).IsEqualTo("Remove Theo");
        // The same string, not an equal one: what proves nothing was made, under the JIT too, where allocations
        // aren't counted.
        await Assert.That(ReferenceEquals(before.Label, after.Label)).IsTrue();
    }
}
