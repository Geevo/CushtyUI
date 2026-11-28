using System.Runtime.CompilerServices;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// What only looking at a page showed before: items from a loop with no keys, a tile alone on a wrapped line, a grid
// child that doesn't fill its cell, text against a card's edge and text running past it. Each is found at its line,
// and the page written well reports none. Then the script's sweep, diff and alloc, balanced wrapping, and a key on a
// control that hands back its body.
[NotInParallel]
public class LayoutChecksTests
{
    internal sealed class PageApp(bool broken) : UiApp<SubMsg>
    {
        public readonly Dictionary<string, int> Lines = [];
        public bool Allocate;
        private static readonly string[] Names = ["Ada", "Grace", "Edsger"];

        // Notes the line after the call, where the element with the problem named by code is made.
        private int NextLine(string code, [CallerLineNumber] int line = 0)
        {
            if (broken)
            {
                Lines[code] = line + 1;
            }

            return line + 1;
        }

        protected override void Render(Ui<SubMsg> ui)
        {
            Theme theme = ui.Theme;
            ui.Root.Padding(10).Gap(10);
            if (Allocate)
            {
                ui.Text(DateTime.Now.Ticks.ToString()).Key(99); // a string made each render
            }

            using (ui.Row().Key(1).Gap(8).Begin())
            {
                for (int i = 0; i < Names.Length; i++)
                {
                    NextLine("unkeyed");
                    Element<SubMsg> label = ui.Text(Names[i]);
                    if (!broken)
                    {
                        label.Key(Names[i]);
                    }
                }
            }

            using (ui.Row().Key(2).Width(300).Gap(10).WrapItems(balance: !broken).Begin())
            {
                for (int i = 0; i < 4; i++)
                {
                    NextLine("lone-item");
                    ui.Box().Key(i + 1).Size(80, 50);
                }
            }

            using (ui.Grid().Key(3).Width(300).Columns(2).Gap(10).Begin())
            {
                ui.Box().Key(1).FillWidth().Height(20);
                NextLine("cell-fill");
                Element<SubMsg> box = ui.Box().Key(2).Height(20);
                if (broken)
                {
                    box.Width(60);
                }
                else
                {
                    box.FillWidth();
                }
            }

            NextLine("no-padding");
            using (ui.Column().Key(4)
                .Width(200).Fill(theme.Surface).Border(1, theme.Border)
                .Padding(broken ? 0 : 12).MinHeight(60).Begin())
            {
                ui.Text("Card title").Key(1);
            }

            // In a row, which takes its children's width: the text fits its own box, the box runs past the card.
            using (ui.Column().Key(5).Width(160).Fill(theme.Surface).Border(1, theme.Border).Padding(12).Begin())
            using (ui.Row().Key(1).Begin())
            {
                NextLine("spills");
                Element<SubMsg> caption = ui.Text("A caption far longer than its card is wide").Key(1);
                if (!broken)
                {
                    caption.Wrap();
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    internal static HeadlessHost Host(PageApp app, FontLibrary fonts, bool render = false)
    {
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 600,
            Height = 500,
            MinWidth = 400,
            MinHeight = 400,
            Fonts = fonts,
            Render = render,
        });
        host.Settle();
        return host;
    }

    [Test]
    public async Task EachLayoutProblemIsFoundWithItsLine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageApp(broken: true);
        using HeadlessHost host = Host(app, fonts);
        List<ElementProblem> problems = host.Check();
        foreach (ElementProblem problem in problems)
        {
            Console.WriteLine(problem);
        }

        foreach ((string code, int line) in app.Lines)
        {
            ElementProblem? problem = problems.Find(candidate => candidate.Code == code);
            await Assert.That(problem).IsNotNull().Because(code);
            await Assert.That(problem!.SourceLine).IsEqualTo(line).Because(code);
        }

        await Assert.That(problems.Count).IsEqualTo(app.Lines.Count);
    }

    [Test]
    public async Task ThePageWrittenWellHasNone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Host(new PageApp(broken: false), fonts);
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }

    // Expander and Table hand back their body: a key on it keys the whole control, so a section removed from the
    // middle doesn't hand its open state to the next.
    [Test]
    public async Task AKeyOnAControlsBodyKeysTheControl()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Begin())
            {
                foreach (int section in state.Open ? (int[])[2, 3] : [1, 2, 3])
                {
                    using (ui.Expander(section == 2, Msg.Inner, $"Section {section}").Key(section).Begin())
                    {
                        ui.Text($"Body {section}").Key(1);
                    }
                }
            }
        });
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        int column = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int second = app.Tree.FindChild(column, 2);
        await Assert.That(second).IsGreaterThan(0);
        state.Open = true;
        app.Rerender();
        host.Settle();
        await Assert.That(app.Tree.FindChild(column, 2)).IsEqualTo(second);
    }

    // An invoice table: the header's Status column 64 px, the rows' 48, so Amount sat 16 px off its values.
    // check passed it; only a screenshot showed it.
    [Test]
    [Arguments(64f, 1)]
    [Arguments(48f, 0)]
    public async Task AHeaderWhoseColumnsMissTheRowsIsFound(float headerStatus, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(20).Begin())
            {
                using (ui.Row().Key(1).Gap(16).Begin())
                {
                    ui.Text("Date").Key(1).Share();
                    ui.Text("Amount").Key(2).Share();
                    ui.Text("Status").Key(3).Width(headerStatus);
                }

                for (int i = 0; i < 4; i++)
                {
                    using (ui.Row().Key(10 + i).Gap(16).Begin())
                    {
                        ui.Text("3 Nov").Key(1).Share();
                        ui.Text("$12.00").Key(2).Share();
                        ui.Text("Paid").Key(3).Width(48);
                    }
                }
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        List<string> problems =
        [
            .. host.Check()
                .Where(problem => problem.Code == "columns")
                .Select(problem => problem.ToString()),
        ];
        Console.WriteLine(string.Join("\n", problems));
        await Assert.That(problems.Count).IsEqualTo(expected);
        if (expected > 0)
        {
            await Assert.That(problems[0]).Contains("Text \"Amount\"");
        }
    }

    [Test]
    public async Task ATablesRuledRowsArentBoxesThatNeedPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new MarkdownTests.TableApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "no-padding")).IsEqualTo(0);
    }

    [Test]
    public async Task ADiffsFilledLinesArentCardsThatNeedPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new LinesApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "no-padding")).IsEqualTo(0);
    }

    // A notice in a column of at most 440 px, centred in a page that scrolls down, as wide as the one long path in it
    // that has no place to break: it runs out of both sides of the window, and nothing scrolls sideways to it.
    internal sealed class NoticeApp : UiApp<int>
    {
        public const string Path = @"D:\Backups\2026\November\Projects\HarbourLights\Exports\FinalFinal\"
            + "PhotographsForTheCatalogue_2026_11_24.tar.zst";

        public int ColumnLine;

        protected override void Render(Ui<int> ui)
        {
            using (ui.Column(
                key: 1,
                grow: true,
                fillWidth: true,
                center: true,
                padding: 24,
                scroll: ScrollMode.Vertical))
            {
                ColumnLine = LineAfter();
                using (ui.Column(key: 1, maxWidth: 440, gap: 8, alignItems: Align.Center))
                {
                    ui.Text("Open an archive", key: 1, role: Role.Heading, fontSize: 20, bold: true);
                    using (ui.Row(
                        key: 2,
                        role: Role.Alert,
                        label: "The archive could not be opened",
                        gap: 10,
                        padding: (12, 10),
                        border: (1, ui.Theme.Error)))
                    {
                        using (ui.Column(key: 1, gap: 2))
                        {
                            ui.Text("The archive could not be opened", key: 1, bold: true);
                            ui.Text(Path, key: 2, textColor: ui.Theme.MutedText);
                        }
                    }
                }
            }
        }

        private static int LineAfter([CallerLineNumber] int line = 0) => line + 1;

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task ARowWiderThanAColumnThatScrollsDownIsCutOff()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticeApp { Theme = Theme.Light };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems.Count).IsEqualTo(1).Because(string.Join("\n", problems));
        await Assert.That(problems[0].Code).IsEqualTo("cut-off");
        await Assert.That(problems[0].SourceLine).IsEqualTo(app.ColumnLine);
        await Assert.That(problems[0].ToString()).Contains("by 110 px");
    }

    // A reader scrolls by line itself: its rows are moved up by how far into the top line the view is, and an
    // unwrapped line runs past the view's right edge. Clipped, check called both cut off; said to scroll itself,
    // nothing is, and keys and the wheel its handlers leave don't move the rows natively.
    internal sealed class ReaderApp : UiApp<Msg>
    {
        public static readonly string[] Lines =
        [
            .. Enumerable.Range(1, 8).Select(line => $"Line {line} " + new string('w', 60)),
        ];

        public bool ScrollsItself { get; init; }

        protected override void Render(Ui<Msg> ui)
        {
            ScrollMode axes = ScrollsItself ? ScrollMode.Both : ScrollMode.None;
            using (ui.Column(key: 1, label: "Reader", width: 300, height: 100, clip: true, scrollsItself: axes)
                .Focusable())
            {
                using (ui.Column(key: 1).Translate(0, -7))
                {
                    for (int line = 0; line < Lines.Length; line++)
                    {
                        ui.Text(Lines[line], key: line, height: 20, shrink: false);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, Msg message)
        {
        }
    }

    [Test]
    public async Task ABoxThatScrollsItselfIsntCutOffOrScrolledNatively()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var clipped = new HeadlessHost(
            new ReaderApp(),
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        clipped.Settle();
        int cut = clipped.Check().Count(problem => problem.Code == "cut-off");
        await Assert.That(cut).IsGreaterThan(0).Because("a box that only clips cuts its rows off");

        using var host = new HeadlessHost(
            new ReaderApp { ScrollsItself = true },
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems.Where(problem => problem.Code == "cut-off")).IsEmpty()
            .Because(string.Join("\n", problems));

        RectF before = host.Find(ReaderApp.Lines[1], Role.Text).Bounds;
        host.Focus("Reader");
        host.Key(Keys.End, KeyModifiers.Ctrl);
        host.Key(Keys.PageDown);
        host.Wheel(100, 50, 0, 120);
        host.Settle();
        await Assert.That(host.Find(ReaderApp.Lines[1], Role.Text).Bounds).IsEqualTo(before);
    }

    // A line pinned wholly out of its row, in a column moved up by Translate, isn't drawn, and was inspected where
    // layout and scrolling put it without the column's move: 150 px below its number, so check found it cut off. A
    // row drawn through the transform was its visible part, so a line in a row at the view's edge overran it.
    [Test]
    public async Task ALineMovedInsideATranslatedColumnIsInspectedWhereItsDrawn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new MovedReaderApp(),
            new HeadlessOptions { Width = 400, Height = 320, Fonts = fonts, Render = true });
        host.Settle();
        host.Click("Down", Role.Button);
        host.Settle();
        host.Click("Right", Role.Button);
        host.Settle();
        RectF number = host.Find("9", Role.Text).Bounds;
        RectF line = host.Find(MovedReaderApp.Lines[8], Role.Text).Bounds;
        await Assert.That(line.Y).IsEqualTo(number.Y).Because($"number {number}, line {line}");
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems.Where(problem => problem.Code == "cut-off")).IsEmpty()
            .Because(string.Join("\n", problems));
    }

    internal sealed class LinesApp : UiApp<ScrollAndFocusTests.PanelMsg>
    {
        protected override void Render(Ui<ScrollAndFocusTests.PanelMsg> ui)
        {
            using (ui.Column(key: 1, fillWidth: true))
            {
                for (int i = 0; i < 3; i++)
                {
                    // A wrapped added line, two lines tall, its number and text at its top.
                    using (ui.Row(key: i, fillWidth: true, fill: new ColorF(0.75f, 0.92f, 0.8f)))
                    {
                        ui.Text($"{i + 1}", key: 1, width: 40, padding: (12, 0));
                        ui.Text("const total = clamp(12, 0, 999) + offset;", key: 2, width: 120, wrap: true);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, ScrollAndFocusTests.PanelMsg message)
        {
        }
    }

    // A text reader's line-number gutter: a filled column that scrolls itself, its numbers flush in their 20 px
    // lines to stay level with the text and moved by Translate as the text scrolls. Where they rest is the app's.
    internal sealed class GutterApp(bool scrollsItself, float scrolled) : UiApp<ScrollAndFocusTests.PanelMsg>
    {
        private static readonly string[] Numbers = [.. Enumerable.Range(1, 30).Select(line => $"{line}")];

        protected override void Render(Ui<ScrollAndFocusTests.PanelMsg> ui)
        {
            ScrollMode moves = scrollsItself ? ScrollMode.Vertical : ScrollMode.None;
            using (ui.Row(key: 1, fillWidth: true))
            {
                using (ui.Column().Key(2).Width(56).Height(200).Fill(ui.Theme.Surface).Clip().ScrollsItself(moves)
                    .Begin())
                {
                    using (ui.Column().Key(3).Translate(0, -scrolled).Begin())
                    {
                        for (int line = 0; line < Numbers.Length; line++)
                        {
                            ui.Text(Numbers[line]).Key(line).Height(20).Width(56).Padding(0, 0, 8, 0)
                                .TextAlign(TextAlign.End);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, ScrollAndFocusTests.PanelMsg message)
        {
        }
    }

    [Test]
    [Arguments(true, 0f, 0)]
    [Arguments(true, 30f, 0)]
    [Arguments(false, 0f, 1)]
    public async Task AGutterThatScrollsItselfIsntABoxWithNoPadding(bool scrollsItself, float scrolled, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new GutterApp(scrollsItself, scrolled) { Theme = Theme.Light },
            new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        List<string> problems =
        [
            .. host.Check().Where(problem => problem.Code == "no-padding").Select(problem => problem.ToString()),
        ];
        Console.WriteLine(string.Join("\n", problems));
        await Assert.That(problems.Count).IsEqualTo(expected);
    }

    [Test]
    public async Task ALineScrolledPastTheViewsEdgeIsntTextAtItsEdge()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new CodeApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        string[] found = [.. host.Check().Select(problem => problem.Code)];
        await Assert.That(found).DoesNotContain("no-padding");
    }

    internal sealed class CodeApp : UiApp<int>
    {
        private const string LongLine = "string names = string.Join(\", \", projects.Select(project => project.Name));";

        protected override void Render(Ui<int> ui)
        {
            using (ui.Column(
                key: 1,
                role: Role.ScrollView,
                label: "Program.cs",
                width: 240,
                height: 120,
                padding: (0, 6),
                fill: ui.Theme.Surface,
                border: (1, ui.Theme.Border),
                scroll: ScrollMode.Both))
            {
                for (int line = 0; line < 2; line++)
                {
                    using (ui.Row(key: line, fillWidth: true, height: 20, alignItems: Align.Center))
                    {
                        ui.Text(ui.Format($"{line + 1}"), role: Role.Decoration, width: 32, textAlign: TextAlign.End);
                        using (ui.Paragraph(key: "text", grow: true, wrap: false))
                        {
                            ui.Span(line == 0 ? "short line" : LongLine, key: 0);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }
}

// A reader that scrolls itself: its rows are a column moved up by Translate, and each line is pinned sideways inside a
// row that clips it, by as far as the view is scrolled sideways.
internal sealed partial class MovedReaderApp : UiApp
{
    public static readonly string[] Lines =
    [
        .. Enumerable.Range(1, 30).Select(line => $"Line {line} " + new string('w', 40)),
    ];

    private float _shift;
    private float _left;

    // Into a row, so the rows at the view's top and bottom edges are cut by it.
    [Command]
    private void Down() => _shift = 150;

    // Far enough that every line is out of its row to the left, as a long line scrolled to its end leaves the rest.
    [Command]
    private void Right() => _left = 2000;

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Column(key: 1, gap: 8, padding: 16))
        {
            ui.Button(DownCommand, "Down", key: 1);
            ui.Button(RightCommand, "Right", key: 2);
            using (ui.Column(key: 3, label: "Reader", width: 300, height: 200, clip: true,
                scrollsItself: ScrollMode.Both))
            {
                using (ui.Column(key: 1).Translate(0, -_shift))
                {
                    for (int line = 0; line < Lines.Length; line++)
                    {
                        using (ui.Row(key: line, height: 20, fillWidth: true))
                        {
                            ui.Text(ui.Format($"{line + 1}"), key: 1, width: 40);
                            using (ui.Row(key: 2, grow: true, height: 20, clip: true,
                                scrollsItself: ScrollMode.Horizontal))
                            {
                                ui.Text(Lines[line], key: 1, height: 20, shrink: false,
                                    pin: (Align.Start, Align.Start, -_left, 0));
                            }
                        }
                    }
                }
            }
        }
    }
}
