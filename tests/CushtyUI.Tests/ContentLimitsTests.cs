using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>
/// Markdown and HTML come from content an app is given: a chat's reply, a pasted page, a file. Reading it takes
/// time and memory in proportion to its length, whatever it holds; each test here is an input that took far more
/// before, found by fuzzing the readers.
/// </summary>
public class ContentLimitsTests
{
    // 300 columns and 1,000 rows of "|": 6 KB of Markdown that made 300,000 cell states, each with undo buffers
    // of its own, and 660 MB; at 1,000 columns the process ran out of memory.
    [Test, NotInParallel] // allocation counters
    public async Task AWideTableOfEmptyRowsTakesLittleMemory()
    {
        const int Columns = 300;
        var source = new System.Text.StringBuilder();
        source.Append('|');
        for (int column = 0; column < Columns; column++)
        {
            source.Append("h|");
        }

        source.Append("\n|");
        for (int column = 0; column < Columns; column++)
        {
            source.Append("-|");
        }

        source.Append('\n');
        for (int row = 0; row < 1000; row++)
        {
            source.Append("|\n");
        }

        string markdown = source.ToString();

        long before = GC.GetAllocatedBytesForCurrentThread();
        MarkdownDocument document = MarkdownDocument.Parse(markdown);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsLessThan(64L * 1024 * 1024);
        MarkdownTable table = document.Parts[0].Table!;
        await Assert.That(table.ColumnCount).IsEqualTo(Columns);
        await Assert.That(table.Rows.Count).IsEqualTo(1000);
    }

    // Past 50,000 cells with text a table ends, and what's left of it is read as text.
    [Test]
    public async Task ATableEndsPastItsCellBudget()
    {
        const int Columns = 100;
        var source = new System.Text.StringBuilder();
        source.Append('|');
        for (int column = 0; column < Columns; column++)
        {
            source.Append("h|");
        }

        source.Append("\n|");
        for (int column = 0; column < Columns; column++)
        {
            source.Append("-|");
        }

        source.Append('\n');
        string full = string.Concat(Enumerable.Repeat("|x", Columns)) + "|\n";
        for (int row = 0; row < 1000; row++)
        {
            source.Append(full);
        }

        MarkdownDocument document = MarkdownDocument.Parse(source.ToString());

        int cells = 0;
        foreach (MarkdownPart part in document.Parts)
        {
            if (part.Kind == MarkdownPartKind.Table)
            {
                cells += (part.Table!.Rows.Count + 1) * part.Table.ColumnCount;
            }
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
    private static readonly (string Name, Func<int, string> Markdown)[] SlowShapes =
    [
        ("links left open, 8.4 s", size => Repeat("[a](", size)),
        ("emphasis runs, 5.1 s", size => new string('*', 2 * size) + "x" + new string('*', 2 * size)),
        ("nested emphasis, 10.1 s", size => Repeat("*a ", size) + Repeat("a* ", size)),
        ("emphasis of two kinds, 7.6 s", size => Repeat("*a ", size * 3 / 2) + Repeat("a_ ", size * 3 / 2)),
        ("backtick runs, 5.1 s",
            size => string.Concat(Enumerable.Range(1, Backticks(size)).Select(run => new string('`', run) + "a"))),
        ("titles left open, 10.9 s", size => Repeat("[](a (", 2 * size)),
        ("nested images, 1.7 s", size => Repeat("![", size) + Repeat("](x)", size)),
        ("brackets before links, 2.7 s", size => Repeat("[", size) + Repeat("[a](u)", size)),
        ("distinct links, 3.0 s", size => string.Concat(Enumerable.Range(0, size).Select(link => $"[a](u{link}) "))),
        ("angles, 7.2 s", size => new string('<', 10 * size) + ">"),
        ("angles with text, 4.4 s", size => Repeat("<x ", 5 * size) + ">"),
        ("bare address parentheses, 6.7 s", size => "http://a.b" + new string(')', 10 * size)),
        ("bare addresses in one run, 6.2 s", size => Repeat("(http://a", size)),
        ("references left open", size => Repeat("[a][", size) + "\n\n[a]: u"),
        ("scripts left open", size => Repeat("<script>", size)),
    ];

    [Test]
    public async Task MarkdownReadsInProportionToItsLength()
    {
        RichTextState.FromMarkdown("*a* [b](c) `d` <e> http://f.g");
        foreach ((string name, Func<int, string> markdown) in SlowShapes)
        {
            (bool linear, string seen) = Linear(markdown, text => RichTextState.FromMarkdown(text));
            await Assert.That(linear).IsTrue().Because($"{name}: {seen}");
        }
    }

    // End tags and implied ends looked for their element down the whole stack of open ones.
    [Test]
    public async Task HtmlReadsInProportionToItsLength()
    {
        (string Name, Func<int, string> Html)[] shapes =
        [
            ("end tags of elements not open, 3.7 s", size => Repeat("<b>", size) + Repeat("</x>", size)),
            ("paragraphs a division stops, 3.2 s", size => "<p><div>" + Repeat("<b>", size) + Repeat("<p></p>", size)),
        ];
        RichTextState.FromHtml("<p><b>a</b></p>");
        foreach ((string name, Func<int, string> html) in shapes)
        {
            (bool linear, string seen) = Linear(html, text => RichTextState.FromHtml(text));
            await Assert.That(linear).IsTrue().Because($"{name}: {seen}");
        }
    }

    // A shape at full size (n = 40,000) and a quarter of it, each read the fastest of five times. A reader in
    // proportion to the length takes as long a character at either; one that walks the rest of the line for each
    // part takes four times as long a character at full size. Under 400 ms at full size is fast whatever the shape:
    // the quadratic readers took 1.7 s to 10.9 s, while the full suite's load has had a linear one take 123 ms, its
    // clock's noise and a collection a large part of that. Load can slow one size more than the other, so a miss is
    // measured again: a quadratic reader misses every time.
    private static (bool Linear, string Seen) Linear(Func<int, string> shape, Action<string> read)
    {
        const int Full = 40_000;
        const int Attempts = 3;
        string small = shape(Full / 4);
        string large = shape(Full);
        bool linear = false;
        string seen = "";
        for (int attempt = 0; attempt < Attempts && !linear; attempt++)
        {
            double smallMs = Fastest(small, read);
            double largeMs = Fastest(large, read);
            double perCharacterGrowth = largeMs / large.Length / (smallMs / small.Length);
            seen = $"{small.Length:N0} characters in {smallMs:0.0} ms, {large.Length:N0} in {largeMs:0.0} ms";
            linear = largeMs < 400 || perCharacterGrowth < 2.5;
        }

        return (linear, seen);
    }

    private static double Fastest(string text, Action<string> read)
    {
        double fastest = double.MaxValue;
        for (int run = 0; run < 5; run++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            read(text);
            fastest = Math.Min(fastest, watch.Elapsed.TotalMilliseconds);
        }

        return fastest;
    }

    // Backtick runs of 1 to count: the text grows with the square of the count, so a quarter the length is half.
    private static int Backticks(int size) => (int)(3000 * Math.Sqrt(size / 40_000.0));
}
