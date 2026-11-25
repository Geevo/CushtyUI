using System.Runtime.CompilerServices;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.Text;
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

        private int Here(string code, [CallerLineNumber] int line = 0)
        {
            if (broken) Lines[code] = line;
            return line;
        }

        protected override void Render(Ui<SubMsg> ui)
        {
            Theme t = ui.Theme;
            ui.Root.Padding(10).Gap(10);
            if (Allocate) ui.Text(DateTime.Now.Ticks.ToString()).Key(99); // a string made each render

            using (ui.Row().Key(1).Gap(8).Begin())
                for (int i = 0; i < Names.Length; i++) { Here("unkeyed"); Element<SubMsg> n = ui.Text(Names[i]); if (!broken) n.Key(Names[i]); }

            using (ui.Row().Key(2).Width(300).Gap(10).WrapItems(balance: !broken).Begin())
                for (int i = 0; i < 4; i++) { Here("lone-item"); ui.Box().Key(i + 1).Size(80, 50); }

            using (ui.Grid().Key(3).Width(300).Columns(2).Gap(10).Begin())
            {
                ui.Box().Key(1).FillWidth().Height(20);
                Here("cell-fill"); Element<SubMsg> b = ui.Box().Key(2).Height(20); if (broken) b.Width(60); else b.FillWidth();
            }

            Here("no-padding"); using (ui.Column().Key(4).Width(200).Fill(t.Surface).Border(1, t.Border).Padding(broken ? 0 : 12).MinHeight(60).Begin())
                ui.Text("Card title").Key(1);

            // In a row, which takes its children's width: the text fits its own box, the box runs past the card.
            using (ui.Column().Key(5).Width(160).Fill(t.Surface).Border(1, t.Border).Padding(12).Begin())
            using (ui.Row().Key(1).Begin())
            {
                Here("spills"); Element<SubMsg> s = ui.Text("A caption far longer than its card is wide").Key(1); if (!broken) s.Wrap();
            }
        }

        protected override void Update(UiContext ui, SubMsg m) { }
    }

    internal static HeadlessHost Host(PageApp app, FontLibrary fonts, bool render = false)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 500, MinWidth = 400, MinHeight = 400, Fonts = fonts, Render = render });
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
        foreach (ElementProblem p in problems) Console.WriteLine(p);
        foreach ((string code, int line) in app.Lines)
        {
            ElementProblem? p = problems.Find(q => q.Code == code);
            await Assert.That(p).IsNotNull().Because(code);
            await Assert.That(p!.SourceLine).IsEqualTo(line).Because(code);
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
                foreach (int i in state.Open ? (int[])[2, 3] : [1, 2, 3])
                    using (ui.Expander(i == 2, Msg.Inner, $"Section {i}").Key(i).Begin())
                        ui.Text($"Body {i}").Key(1);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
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
                    using (ui.Row().Key(10 + i).Gap(16).Begin())
                    {
                        ui.Text("3 Nov").Key(1).Share();
                        ui.Text("$12.00").Key(2).Share();
                        ui.Text("Paid").Key(3).Width(48);
                    }
            }
        }) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        List<string> problems = [.. host.Check().Where(p => p.Code == "columns").Select(p => p.ToString())];
        Console.WriteLine(string.Join("\n", problems));
        await Assert.That(problems.Count).IsEqualTo(expected);
        if (expected > 0) await Assert.That(problems[0]).Contains("Text \"Amount\"");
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
