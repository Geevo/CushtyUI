using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What porting a chat app's timeline (screen 2) found missing: Markdown read for showing with its code
/// blocks and tables, code coloured by kind, rich text with a line height and padded inline code, a scroller that
/// opens at its end, a row's time that gives way to its actions on hover, and the check reading a table's rules as
/// rules.
/// </summary>
public class ChatTimelineTests
{
    private static readonly FakeShaper Shaper = new();

    [Test]
    public async Task MarkdownKeepsFencedCodeAndTablesApartFromItsText()
    {
        MarkdownDocument document = MarkdownDocument.Parse(
            "Intro\n\n```ts title=x\nconst a = 1;\n  b();\n```\n\n| Step | Result |\n|:--|--:|\n| Read | 1 file |\n"
            + "| Edit \\| fix | `a|b` |\n\nAfter");
        IReadOnlyList<MarkdownPart> parts = document.Parts;
        await Assert.That(parts.Count).IsEqualTo(4);
        await Assert.That(parts[0].Kind).IsEqualTo(MarkdownPartKind.Rich);
        await Assert.That(parts[1].Kind).IsEqualTo(MarkdownPartKind.Code);
        await Assert.That(parts[1].Language).IsEqualTo("ts");
        await Assert.That(parts[1].Code).IsEqualTo("const a = 1;\n  b();");
        MarkdownTable table = parts[2].Table!;
        await Assert.That(table.ColumnCount).IsEqualTo(2);
        await Assert.That(table.Alignments[0]).IsEqualTo(TextAlign.Start);
        await Assert.That(table.Alignments[1]).IsEqualTo(TextAlign.End);
        await Assert.That(table.Rows.Count).IsEqualTo(2);
        // An escaped pipe and one inside code are the cell's, not a new cell.
        await Assert.That(table.Rows[1][0].Length).IsEqualTo("Edit | fix".Length);
        await Assert.That(parts[3].Kind).IsEqualTo(MarkdownPartKind.Rich);
    }

    [Test]
    public async Task ATableCantStartInTheMiddleOfAParagraph()
    {
        MarkdownDocument document = MarkdownDocument.Parse("Some text\n| a | b |\n|---|---|\n| 1 | 2 |");
        await Assert.That(document.Parts.Count).IsEqualTo(1);
        await Assert.That(document.Parts[0].Kind).IsEqualTo(MarkdownPartKind.Rich);
    }

    [Test]
    public async Task CodeIsSplitIntoRunsByKind()
    {
        const string code = "const total = clamp(12, \"x\"); // ten";
        var runs = new List<(CodeToken Kind, string Text)>();
        for (int at = 0; at < code.Length;)
        {
            (CodeToken kind, int length) = CodeTokenizer.Next(code, at, "ts");
            if (kind != CodeToken.Plain)
                runs.Add((kind, code.Substring(at, length)));
            at += length;
        }
        await Assert.That(runs).Contains((CodeToken.Keyword, "const"));
        await Assert.That(runs).Contains((CodeToken.Function, "clamp"));
        await Assert.That(runs).Contains((CodeToken.Number, "12"));
        await Assert.That(runs).Contains((CodeToken.String, "\"x\""));
        await Assert.That(runs).Contains((CodeToken.Comment, "// ten"));
    }

    [Test]
    public async Task ARunsPaddingGoesBeforeItsFirstCharacterAndAfterItsLast()
    {
        var layout = new TextLayout();
        TextRun[] runs =
        [
            new(3, FontId.Regular, 10),
            new(5, FontId.Regular, 10, PadStart: 4, PadEnd: 4),
            new(8, FontId.Regular, 10),
        ];
        // "ab cd ef", 5 px a character, "cd" padded 4 px each side.
        layout.Layout(Shaper, "ab cd ef", new TextStyle { Size = 10 }, 0, runs);
        await Assert.That(layout.Width).IsEqualTo(48f);
        await Assert.That(layout.Glyphs[3].X).IsEqualTo(19f);
        await Assert.That(layout.Glyphs[5].X).IsEqualTo(33f);
    }

    internal sealed class TimelineApp : UiApp<PickMsg>
    {
        private static readonly RichTextState Tight = RichTextState.FromMarkdown("Tight words");
        private static readonly RichTextState Loose = RichTextState.FromMarkdown("Loose words");
        private const string Spans = "`a` `b` `c` `d` `e` `f` `g` `h` `i` `j` `k` `l`";
        private static readonly RichTextState Bare = RichTextState.FromMarkdown("A " + Spans);
        private static readonly RichTextState Padded = RichTextState.FromMarkdown("B " + Spans);

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 8, alignItems: Align.Start))
            {
                ui.RichText(Tight, key: 2);
                ui.RichText(Loose, new RichTextStyle { LineHeight = 2 }, key: 3);
                using (ui.Column(key: 4, width: 200))
                {
                    ui.RichText(Bare, key: 1);
                    ui.RichText(Padded, new RichTextStyle { InlineCodePadding = (6, 2) }, key: 2);
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    [Test]
    public async Task RichTextTakesALineHeightAndPadsInlineCode()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TimelineApp { Theme = Theme.Dark };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
        host.Settle();

        float tight = host.Find("Tight words").Bounds.Height;
        float loose = host.Find("Loose words").Bounds.Height;
        await Assert.That(loose).IsGreaterThan(tight * 1.3f);

        // The same characters 200 px wide, the second with its code padded 6 px each side: 144 px more, so it wraps.
        float bare = host.Find("A a b c d e f g h i j k l").Bounds.Height;
        float padded = host.Find("B a b c d e f g h i j k l").Bounds.Height;
        await Assert.That(padded).IsGreaterThan(bare * 1.5f);
    }

    internal sealed class LogApp : UiApp<PickMsg>
    {
        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(
                key: 1,
                label: "Log",
                height: 200,
                fillWidth: true,
                scroll: ScrollMode.Vertical,
                stickToEnd: true))
            {
                for (int i = 0; i < 40; i++)
                    ui.Text($"Line {i}", key: i, height: 20);
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    [Test]
    public async Task AScrollerStuckToItsEndOpensThere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new LogApp(),
            new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        RectF last = host.Find("Line 39").Bounds;
        await Assert.That(last.Bottom).IsLessThanOrEqualTo(201f);
        await Assert.That(last.Y).IsGreaterThanOrEqualTo(0f);
    }

    internal sealed class StatusApp : UiApp<PickMsg>
    {
        protected override void Render(Ui<PickMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            using (ui.Row(key: 1, width: 300, height: 40, hoverFill: new ColorF(0.1f, 0.1f, 0.1f, 1)))
            {
                ui.Box().Key(1).Grow();
                ui.Box().Key(2).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).HideOnHover().Role(Role.Image).Label("Age");
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    [Test]
    public async Task ARowsTimeHidesWhileTheRowIsHovered()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StatusApp(),
            new HeadlessOptions { Width = 320, Height = 80, Fonts = fonts });
        host.Settle();
        RectF age = host.Find("Age", Role.Image).Bounds;
        await Assert.That(Red(host, age)).IsTrue();

        host.PointerMove(40, age.Center.Y);
        host.Advance(0.5);
        await Assert.That(Red(host, age)).IsFalse();

        host.PointerMove(310, 70);
        host.Advance(0.5);
        await Assert.That(Red(host, age)).IsTrue();
    }

    private static bool Red(HeadlessHost host, RectF bounds)
    {
        Span<byte> pixel = host.Capture().Pixel((int)bounds.Center.X, (int)bounds.Center.Y);
        return pixel[0] > 128 && pixel[2] < 64;
    }

    internal sealed class TableApp : UiApp<PickMsg>
    {
        public int Renders;

        private static readonly MarkdownTable Table =
            MarkdownDocument.Parse("| Step | Tool |\n|---|---|\n| Read | `read` |\n| Edit | `edit` |").Parts[0].Table!;

        protected override void Render(Ui<PickMsg> ui)
        {
            Renders++;
            using (ui.Column(key: 1, padding: 20, fillWidth: true))
            {
                ui.MarkdownTable(Table, key: 2);
                ui.Button(new PickMsg(0), "Again", key: 3);
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    [Test]
    public async Task ATablesRuledRowsArentBoxesThatNeedPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new TableApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "no-padding")).IsEqualTo(0);
    }

    /// <summary>
    /// Drawing a table again allocates nothing: working out its columns' shares went through its rows with foreach,
    /// boxing an IReadOnlyList's enumerator a column at a time on every render (120 B a render for a 3-column table).
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task DrawingATableAgainAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp { Theme = Theme.Light };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        RectF again = host.Find("Again", Role.Button).Bounds;
        void Round()
        {
            host.Click(again.Center.X, again.Center.Y);
            host.Settle();
        }
        for (int i = 0; i < 50; i++)
            Round();
        int renders = app.Renders;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
            Round();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.Renders - renders).IsGreaterThanOrEqualTo(20);
        await Assert.That(bytes).IsEqualTo(0L);
    }
}
