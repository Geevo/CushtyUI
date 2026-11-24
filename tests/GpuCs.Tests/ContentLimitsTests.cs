using GpuCs.Text;

namespace GpuCs.Tests;

/// <summary>
/// Markdown and HTML come from content an app is given: a chat's reply, a pasted page, a file. Reading it takes
/// time and memory in proportion to its length, whatever it holds; each test here is an input that took far more
/// before, found by fuzzing the readers.
/// </summary>
public class ContentLimitsTests
{
    // 300 columns and 1,000 rows of "|": 6 KB of Markdown that made 300,000 cell states, each with undo buffers
    // of its own, and 660 MB; at 1,000 columns the process ran out of memory.
    [Test]
    public async Task AWideTableOfEmptyRowsTakesLittleMemory()
    {
        const int columns = 300;
        var source = new System.Text.StringBuilder();
        source.Append('|');
        for (int c = 0; c < columns; c++)
            source.Append("h|");
        source.Append("\n|");
        for (int c = 0; c < columns; c++)
            source.Append("-|");
        source.Append('\n');
        for (int r = 0; r < 1000; r++)
            source.Append("|\n");
        string markdown = source.ToString();

        long before = GC.GetAllocatedBytesForCurrentThread();
        MarkdownDocument document = MarkdownDocument.Parse(markdown);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsLessThan(64L * 1024 * 1024);
        MarkdownTable table = document.Parts[0].Table!;
        await Assert.That(table.ColumnCount).IsEqualTo(columns);
        await Assert.That(table.Rows.Count).IsEqualTo(1000);
    }

    // Past 50,000 cells with text a table ends, and what's left of it is read as text.
    [Test]
    public async Task ATableEndsPastItsCellBudget()
    {
        const int columns = 100;
        var source = new System.Text.StringBuilder();
        source.Append('|');
        for (int c = 0; c < columns; c++)
            source.Append("h|");
        source.Append("\n|");
        for (int c = 0; c < columns; c++)
            source.Append("-|");
        source.Append('\n');
        string full = string.Concat(Enumerable.Repeat("|x", columns)) + "|\n";
        for (int r = 0; r < 1000; r++)
            source.Append(full);

        MarkdownDocument document = MarkdownDocument.Parse(source.ToString());

        int cells = 0;
        foreach (MarkdownPart part in document.Parts)
        {
            if (part.Kind == MarkdownPartKind.Table)
                cells += (part.Table!.Rows.Count + 1) * part.Table.ColumnCount;
        }
        await Assert.That(cells).IsLessThanOrEqualTo(50_000);
        await Assert.That(document.Parts[^1].Kind).IsEqualTo(MarkdownPartKind.Rich);
    }

    // "&#10;" decoded to the newline that separates blocks, and the reader, not knowing, went on with the block:
    // "x **a&#10;b** y" came out two blocks, the second a list item with no id.
    [Test]
    public async Task ANewlineEntityIsASpace()
    {
        RichTextState state = RichTextState.FromMarkdown("x **a&#10;b** y");

        await Assert.That(state.BlockCount).IsEqualTo(1);
        await Assert.That(state.Block(0).Kind).IsEqualTo(RichBlockKind.Paragraph);
        await Assert.That(state.ToMarkdown()).IsEqualTo("x **a b** y");
    }

    private static string Repeat(string part, int count) => string.Concat(Enumerable.Repeat(part, count));

    // Shapes that made a reader walk the rest of the line for each part of it, with what they took before: each
    // reads in tens of milliseconds now.
    private static readonly (string Name, string Markdown)[] SlowShapes =
    [
        ("links left open, 8.4 s", Repeat("[a](", 40_000)),
        ("emphasis runs, 5.1 s", new string('*', 80_000) + "x" + new string('*', 80_000)),
        ("nested emphasis, 10.1 s", Repeat("*a ", 40_000) + Repeat("a* ", 40_000)),
        ("emphasis of two kinds, 7.6 s", Repeat("*a ", 60_000) + Repeat("a_ ", 60_000)),
        ("backtick runs, 5.1 s", string.Concat(Enumerable.Range(1, 3000).Select(n => new string('`', n) + "a"))),
        ("titles left open, 10.9 s", Repeat("[](a (", 80_000)),
        ("nested images, 1.7 s", Repeat("![", 40_000) + Repeat("](x)", 40_000)),
        ("brackets before links, 2.7 s", Repeat("[", 40_000) + Repeat("[a](u)", 40_000)),
        ("distinct links, 3.0 s", string.Concat(Enumerable.Range(0, 40_000).Select(n => $"[a](u{n}) "))),
        ("angles, 7.2 s", new string('<', 400_000) + ">"),
        ("angles with text, 4.4 s", Repeat("<x ", 200_000) + ">"),
        ("bare address parentheses, 6.7 s", "http://a.b" + new string(')', 400_000)),
        ("bare addresses in one run, 6.2 s", Repeat("(http://a", 40_000)),
    ];

    [Test]
    public async Task MarkdownReadsInProportionToItsLength()
    {
        RichTextState.FromMarkdown("*a* [b](c) `d` <e> http://f.g");
        foreach ((string name, string markdown) in SlowShapes)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            RichTextState.FromMarkdown(markdown);
            await Assert.That(watch.ElapsedMilliseconds).IsLessThan(1500).Because(name);
        }
    }

    // End tags and implied ends looked for their element down the whole stack of open ones.
    [Test]
    public async Task HtmlReadsInProportionToItsLength()
    {
        (string Name, string Html)[] shapes =
        [
            ("end tags of elements not open, 3.7 s", Repeat("<b>", 40_000) + Repeat("</x>", 40_000)),
            ("paragraphs a division stops, 3.2 s", "<p><div>" + Repeat("<b>", 40_000) + Repeat("<p></p>", 40_000)),
        ];
        RichTextState.FromHtml("<p><b>a</b></p>");
        foreach ((string name, string html) in shapes)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            RichTextState.FromHtml(html);
            await Assert.That(watch.ElapsedMilliseconds).IsLessThan(1500).Because(name);
        }
    }
}
