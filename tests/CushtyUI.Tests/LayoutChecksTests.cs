using System.Runtime.CompilerServices;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// What only looking at a page showed before: items from a loop with no keys, a tile alone on a wrapped line, a grid
// child that doesn't fill its cell, text against a card's edge and text running past it. Each is found at its line,
// and the page written well reports none. Then the script's sweep, diff and alloc, balanced wrapping, and a key on a
// control that hands back its body.
[NotInParallel]
public class LayoutChecksTests
{
    internal sealed class PageApp(bool broken) : App<SubMsg>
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

        protected override void Render()
        {
            Theme theme = Colors;
            Root.Pad(10).Gap(10);
            if (Allocate)
            {
                Text(DateTime.Now.Ticks.ToString()).Id(99); // a string made each render
            }

            using (Row().Id(1).Gap(8))
            {
                for (int i = 0; i < Names.Length; i++)
                {
                    NextLine("no-id");
                    Element<SubMsg> label = Text(Names[i]);
                    if (!broken)
                    {
                        label.Id(Names[i]);
                    }
                }
            }

            Wrapping wrapping = broken ? Wrapping.Filled : Wrapping.Balanced;
            using (Row().Id(2).Width(300).Gap(10).WrapItems(wrapping))
            {
                for (int i = 0; i < 4; i++)
                {
                    NextLine("lone-item");
                    Box().Id(i + 1).Size(80, 50);
                }
            }

            using (Grid().Id(3).Width(300).Columns(2).Gap(10))
            {
                Box().Id(1).FillWidth().Height(20);
                NextLine("cell-fill");
                Element<SubMsg> box = Box().Id(2).Height(20);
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
            using (Column().Id(4)
                .Width(200).Fill(theme.Surface).Border(1, theme.Border)
                .Pad(broken ? 0 : 12).MinHeight(60))
            {
                Text("Card title").Id(1);
            }

            // In a row, which takes its children's width: the text fits its own box, the box runs past the card.
            using (Column().Id(5).Width(160).Fill(theme.Surface).Border(1, theme.Border).Pad(12))
            using (Row().Id(1))
            {
                NextLine("spills");
                Element<SubMsg> caption = Text("A caption far longer than its card is wide").Id(1);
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

    // Two siblings with one id: the check says so of the later, by its line, for as long as they share it.
    [Test]
    public async Task TwoSiblingsWithOneIdAreFound()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int second = 1;
        int line = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Gap(8))
            {
                ui.Text("Milk").Id(1);
                line = LineHere() + 1;
                ui.Text("Bread").Id(second);
                ui.Text("Eggs").Id("eggs");
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems.Count).IsEqualTo(1);
        await Assert.That(problems[0].Code).IsEqualTo("same-id");
        await Assert.That(problems[0].SourceLine).IsEqualTo(line);
        await Assert.That(problems[0].Message).Contains("(#1)");

        // The same page rendered again still shares it; given its own, it's gone.
        app.Rerender();
        host.Settle();
        await Assert.That(host.Check().Count).IsEqualTo(1);
        second = 2;
        app.Rerender();
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }

    private static int LineHere([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;

    // Expander and Table hand back their body: a key on it keys the whole control, so a section removed from the
    // middle doesn't hand its open state to the next.
    [Test]
    public async Task AKeyOnAControlsBodyKeysTheControl()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1))
            {
                foreach (int section in state.Open ? (int[])[2, 3] : [1, 2, 3])
                {
                    using (ui.Expander($"Section {section}", section == 2, Msg.Inner).Id(section))
                    {
                        ui.Text($"Body {section}").Id(1);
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
            using (ui.Column().Id(1).Pad(20))
            {
                using (ui.Row().Id(1).Gap(16))
                {
                    ui.Text("Date").Id(1).Share();
                    ui.Text("Amount").Id(2).Share();
                    ui.Text("Status").Id(3).Width(headerStatus);
                }

                for (int i = 0; i < 4; i++)
                {
                    using (ui.Row().Id(10 + i).Gap(16))
                    {
                        ui.Text("3 Nov").Id(1).Share();
                        ui.Text("$12.00").Id(2).Share();
                        ui.Text("Paid").Id(3).Width(48);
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
    public async Task ALineNamingItsListsRowsIsNoTableHeader()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column(role: Role.List).Id(1).Pad(20))
            {
                using (ui.Row(role: Role.ListItem).Id(1).Gap(16))
                {
                    ui.Text("Acme").Id(1);
                    ui.Text("7 items").Id(2).Grow();
                    ui.Text("$84.00").Id(3);
                }

                for (int i = 0; i < 4; i++)
                {
                    using (ui.Row(role: Role.ListItem).Id(10 + i).Gap(16))
                    {
                        ui.Text("Brass bolt").Id(1).Share();
                        ui.Text("4").Id(2).Width(48);
                        ui.Text("$12.00").Id(3).Width(64);
                    }
                }
            }
        });
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "columns")).IsEqualTo(0);
    }

    [Test]
    [Arguments(94f, 1)]
    [Arguments(88f, 0)]
    public async Task ARowOutOfWidthRunsIntoItsPadding(float width, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Id(1).FillWidth().PadX(16))
            {
                for (int i = 0; i < 3; i++)
                {
                    ui.Button("Move", default).Id(10 + i).Width(width).KeepSize();
                }
            }
        });
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        ElementProblem[] spills = [.. host.Check().Where(problem => problem.Code == "spills")];
        await Assert.That(spills.Length).IsEqualTo(expected);
    }

    // The place was measured as drawn and the padding as laid out, so all of a canvas zoomed out was out of width.
    [Test]
    [Arguments(60f, 0)]
    [Arguments(70f, 1)]
    public async Task ARowDrawnSmallerIsJudgedByItsPaddingDrawnSmaller(float width, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Width(300).Scale(0.7f))
            using (ui.Row().Id(1).Width(3 * 60 + 32).PadX(16))
            {
                for (int i = 0; i < 3; i++)
                {
                    ui.Box(id: 10 + i, role: Role.Button, label: "Move").Size(i == 2 ? width : 60, 30).KeepSize();
                }
            }
        });
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        ElementProblem[] spills = [.. host.Check().Where(problem => problem.Code == "spills")];
        await Assert.That(spills.Length).IsEqualTo(expected);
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

    // A shortcut in a thin outline is a small label at any text size: larger text grows it, but not into a card.
    [Test]
    public async Task ASmallLabelInLargeTextIsntACardThatNeedsPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteTests.PaletteApp { Theme = Theme.Light with { FontSize = 15 } };
        app.Palette.Open();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts, Render = false, TextScale = 1.5f });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "no-padding")).IsEqualTo(0);
    }

    [Test]
    public async Task ACardInLargeTextStillNeedsPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BareCardApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false, TextScale = 1.5f });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "no-padding")).IsEqualTo(1);
    }

    [Test]
    public async Task LargeTextPastAShortBoxIsStillReported()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ShortBoxApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false, TextScale = 1.5f });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "spills")).IsEqualTo(1);
    }

    // A notice in a column of at most 440 px, centred in a page that scrolls down, as wide as the one long path in it
    // that has no place to break: it runs out of both sides of the window, and nothing scrolls sideways to it.
    internal sealed class NoticeApp : App<int>
    {
        public const string Path = @"D:\Backups\2026\November\Projects\HarbourLights\Exports\FinalFinal\"
            + "PhotographsForTheCatalogue_2026_11_24.tar.zst";

        public int ColumnLine;

        protected override void Render()
        {
            using (Column(id: 1).FillWidth().Grow().Pad(24).Center().Scroll(ScrollMode.Vertical))
            {
                ColumnLine = LineAfter();
                using (Column(id: 1).MaxWidth(440).Gap(8).AlignItems(Align.Center))
                {
                    Text("Open an archive", id: 1, role: Role.Heading).FontSize(20).Bold();
                    using (Row(id: 2, role: Role.Alert, label: "The archive could not be opened")
                        .PadX(12).PadY(10).Gap(10)
                        .Border(1, Colors.Error))
                    {
                        using (Column(id: 1).Gap(2))
                        {
                            Text("The archive could not be opened", id: 1).Bold();
                            Text(Path, id: 2).TextColor(Colors.MutedText);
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
    internal sealed class ReaderApp : App<Msg>
    {
        public static readonly string[] Lines =
        [
            .. Enumerable.Range(1, 8).Select(line => $"Line {line} " + new string('w', 60)),
        ];

        public bool ScrollsItself { get; init; }

        protected override void Render()
        {
            ScrollMode axes = ScrollsItself ? ScrollMode.Both : ScrollMode.None;
            using (Column(id: 1, label: "Reader").Width(300).Height(100).ScrollsItself(axes).Clip()
                .Focusable())
            {
                using (Column(id: 1).Translate(0, -7))
                {
                    for (int line = 0; line < Lines.Length; line++)
                    {
                        Text(Lines[line], id: line).Height(20).KeepSize();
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

    internal sealed class LinesApp : App<ScrollAndFocusTests.PanelMsg>
    {
        protected override void Render()
        {
            using (Column(id: 1).FillWidth())
            {
                for (int i = 0; i < 3; i++)
                {
                    // A wrapped added line, two lines tall, its number and text at its top.
                    using (Row(id: i).FillWidth().Fill(new ColorF(0.75f, 0.92f, 0.8f)))
                    {
                        Text($"{i + 1}", id: 1).Width(40).PadX(12);
                        Text("const total = clamp(12, 0, 999) + offset;", id: 2).Width(120).Wrap();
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
    internal sealed class GutterApp(bool scrollsItself, float scrolled) : App<ScrollAndFocusTests.PanelMsg>
    {
        private static readonly string[] Numbers = [.. Enumerable.Range(1, 30).Select(line => $"{line}")];

        protected override void Render()
        {
            ScrollMode moves = scrollsItself ? ScrollMode.Vertical : ScrollMode.None;
            using (Row(id: 1).FillWidth())
            {
                using (Column().Id(2).Width(56).Height(200).Fill(Colors.Surface).Clip().ScrollsItself(moves))
                {
                    using (Column().Id(3).Translate(0, -scrolled))
                    {
                        for (int line = 0; line < Numbers.Length; line++)
                        {
                            Text(Numbers[line]).Id(line).Height(20).Width(56).PadEnd(8)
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

    internal sealed class CodeApp : App<int>
    {
        private const string LongLine = "string names = string.Join(\", \", projects.Select(project => project.Name));";

        protected override void Render()
        {
            using (Column(id: 1, role: Role.ScrollView, label: "Program.cs")
                .Width(240).Height(120).PadY(6).Scroll(ScrollMode.Both)
                .Fill(Colors.Surface).Border(1, Colors.Border))
            {
                for (int line = 0; line < 2; line++)
                {
                    using (Row(id: line).Height(20).FillWidth().AlignItems(Align.Center))
                    {
                        Text(Format($"{line + 1}"), role: Role.Decoration).Width(32).TextAlign(TextAlign.End);
                        using (Paragraph(id: "text").Grow())
                        {
                            Span(line == 0 ? "short line" : LongLine, id: 0);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // A control's text past its box was let by, as controls were left out with their small padding.
    [Test]
    public async Task TextPastAControlsEdgeSpills()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new SpillingButtonApp(), new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        string found = string.Join("\n", host.Check());
        await Assert.That(found).Contains("spills");
    }

    // What an open menu lies over isn't beside its items.
    [Test]
    public async Task AMenuOverASmallButtonDoesntCrowdIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new MenuOverButtonApp(), new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        string found = string.Join("\n", host.Check());
        await Assert.That(found).DoesNotContain("small-target");
    }
}

// A reader that scrolls itself: its rows are a column moved up by Translate, and each line is pinned sideways inside a
// row that clips it, by as far as the view is scrolled sideways.
internal sealed partial class MovedReaderApp : App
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

    protected override void Render()
    {
        using (Column(id: 1).Pad(16).Gap(8))
        {
            Button("Down", DownCommand, id: 1);
            Button("Right", RightCommand, id: 2);
            using (Column(id: 3, label: "Reader").Width(300).Height(200).ScrollsItself(ScrollMode.Both).Clip())
            {
                using (Column(id: 1).Translate(0, -_shift))
                {
                    for (int line = 0; line < Lines.Length; line++)
                    {
                        using (Row(id: line).Height(20).FillWidth())
                        {
                            Text(Format($"{line + 1}"), id: 1).Width(40);
                            using (Row(id: 2).Height(20).Grow().ScrollsItself(ScrollMode.Horizontal).Clip())
                            {
                                Text(Lines[line], id: 1)
                                    .Height(20).KeepSize().Pin(Align.Start, Align.Start, -_left, 0);
                            }
                        }
                    }
                }
            }
        }
    }
}

internal sealed partial class SpillingButtonApp : App
{
    protected override void Render()
    {
        using (Row(role: Role.Button, label: "Pick").Size(80, 32).PadX(6).Border(1, Colors.Border).OnClick(PickCommand))
        {
            Text("A name far longer than its button");
        }
    }

    [Command]
    private void Pick()
    {
    }
}

internal sealed class ShortBoxApp : App
{
    protected override void Render()
    {
        Root.Pad(20).ItemsStart().Fill(Colors.Background);
        using (Row().Size(120, 30).PadX(12).ItemsCenter().Border(1, Colors.Border))
        {
            Text("Wider than its box").KeepSize();
        }
    }
}

internal sealed class BareCardApp : App
{
    protected override void Render()
    {
        Root.Pad(20).Fill(Colors.Background);
        using (Column().Border(1, Colors.Border))
        {
            Text("Two lines of text");
            Text("in a card with no padding");
        }
    }
}

internal sealed partial class MenuOverButtonApp : App
{
    protected override void Render()
    {
        using (Row(role: Role.Button, label: "Sort").Size(120, 30).OnClick(PickCommand))
        {
            using (Menu().OnDismiss(PickCommand))
            {
                MenuItem("Name", PickCommand);
                MenuItem("Date", PickCommand);
            }
        }

        Box(role: Role.Button, label: "Close").Size(16).Margin(new Edges(20, 8, 0, 0)).OnClick(PickCommand);
    }

    [Command]
    private void Pick()
    {
    }
}
