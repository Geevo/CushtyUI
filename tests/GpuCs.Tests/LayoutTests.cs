using System.Runtime.CompilerServices;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Sharing a row or column: growth, max sizes, shares, shrinking text and OnResize.</summary>
public class LayoutTests
{
    // ---- Flex: growth past a max size, ellipsised text --------------------------------------------------------------

    [Test]
    public async Task AGrowingChildStopsAtItsMaxAndTheOthersShareTheRest()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        ui.Reset(400, 100);
        using (ui.Row().Key(1).FillWidth().Begin())
        {
            ui.Box().Key(1).Grow().Height(10);
            ui.Box().Key(2).Grow(1000).MaxWidth(100).Height(10);
            ui.Box().Key(3).Grow().Height(10);
        }

        tree.Update(ui, 0);
        int row = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 1)).Width).IsEqualTo(150);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 2))).IsEqualTo(new RectF(150, 0, 100, 10)); // centred
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 3)).X).IsEqualTo(250);
    }

    [Test]
    public async Task EllipsisedTextShrinksToFitItsRow()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(200, 100);
        using (ui.Row().Key(1).Width(200).Begin())
        {
            ui.Text(new string('x', 100)).Key(1).Ellipsis(); // far wider than the row
            ui.Box().Key(2).Size(50, 10);
        }

        tree.Update(ui, 0);
        int row = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 1)).Width).IsEqualTo(150);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 2)).X).IsEqualTo(150); // the box stays in the row
    }

    // A source row: a file's name, whole, then the folder it came from, which gives way. Both ellipsise, and both
    // shrank in proportion to their size, squeezing the name to "d…" beside a long folder; shrink: false keeps it.
    [Test]
    public async Task AnEllipsisedTextThatMustNotShrinkKeepsItsSize()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 100);
        using (ui.Row().Key(1).Begin())
        {
            ui.Text("Quarterly figures.xlsx").Key(1);
        }

        using (ui.Row().Key(2).Width(200).Begin())
        {
            ui.Text("Quarterly figures.xlsx").Key(1).Ellipsis().Shrink(false);
            ui.Text(new string('x', 100)).Key(2).Ellipsis();
        }

        tree.Update(ui, 0);
        float whole = tree.LayoutRect(tree.FindChild(tree.FindChild(ElementTree<Msg>.RootVisualId, 1), 1)).Width;
        int row = tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 1)).Width).IsEqualTo(whole);
        RectF folder = tree.LayoutRect(tree.FindChild(row, 2));
        await Assert.That((folder.X, folder.Width)).IsEqualTo((whole, 200 - whole)).Because("the folder has the rest");
    }

    // A minWidth below what a child's content gives it lets the child shrink to it in a row short of room, as CSS's
    // min-width: 0 does a flex item: a growing field with a placeholder kept its text's width and ran past the row.
    [Test]
    public async Task AMinWidthBelowTheContentLetsAChildShrink()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 100);
        using (ui.Row().Key(1).Width(200).Begin())
        {
            ui.Box().Key(1).Size(120, 10);
            ui.TextField(new TextEditor(), "Find a path longer than the row").Key(2).Grow().MinWidth(0);
        }

        tree.Update(ui, 0);
        int row = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(tree.FindChild(row, 2)).Width).IsEqualTo(80f);
    }

    // ---- Placing one child: AlignSelf -----------------------------------------------------------------------------

    [Test]
    public async Task AChildPlacesItselfAcrossItsColumn()
    {
        var tree = new ElementTree<Msg>(new CompositorSink()) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 200);
        using (ui.Column().Key(1).Width(200).Begin())
        {
            ui.Text("abcd").Key(1);                       // stretched, as the column's items are
            ui.Text("abcd").Key(2).AlignSelf(Align.End);  // its own width, at the end
            ui.Text("abcd").Key(3).AlignSelf(Align.Center);
            ui.Text(new string('x', 400)).Key(4).AlignSelf(Align.Start); // wider than the column: fits it
        }

        tree.Update(ui, 0);
        int col = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        RectF stretched = tree.LayoutRect(tree.FindChild(col, 1)), atEnd = tree.LayoutRect(tree.FindChild(col, 2));
        RectF centred = tree.LayoutRect(tree.FindChild(col, 3)), atStart = tree.LayoutRect(tree.FindChild(col, 4));
        await Assert.That(stretched.Width).IsEqualTo(200);
        await Assert.That(atEnd.Width).IsLessThan(200);
        await Assert.That(atEnd.X + atEnd.Width).IsEqualTo(200);
        await Assert.That(centred.X).IsEqualTo((200 - centred.Width) / 2);
        await Assert.That(atStart.X).IsEqualTo(0);
        await Assert.That(atStart.Width).IsEqualTo(200);
    }

    // ---- Flex basis and min sizes ----------------------------------------------------------------------------------

    [Test]
    public async Task AFixedSizeThatGrowsIsWhereItsGrowthStarts()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        ui.Reset(400, 100);
        using (ui.Row().Key(1).Width(300).Begin())
        {
            ui.Box().Key(1).Width(50).Grow().Height(10);
            ui.Box().Key(2).Width(150).Grow().Height(10);
        }

        using (ui.Row().Key(2).Width(300).Begin())
        {
            ui.Box().Key(1).Width(0).Grow().MinWidth(200).Height(10); // its min doesn't count until the sharing
            ui.Box().Key(2).Width(0).Grow().Height(10);
        }

        tree.Update(ui, 0);
        int r1 = tree.FindChild(ElementTree<Msg>.RootVisualId, 1),
            r2 = tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        await Assert.That(tree.LayoutRect(tree.FindChild(r1, 1)).Width).IsEqualTo(100);
        await Assert.That(tree.LayoutRect(tree.FindChild(r1, 2)).Width).IsEqualTo(200);
        await Assert.That(tree.LayoutRect(tree.FindChild(r2, 1)).Width).IsEqualTo(200);
        await Assert.That(tree.LayoutRect(tree.FindChild(r2, 2))).IsEqualTo(new RectF(200, 10, 100, 10));
    }

    // Seven 80 px tiles in 600 px fit six to a line; balanced, they go four and three, every line as short as it can
    // be.
    [Test]
    public async Task BalancedLinesSplitEvenly()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool balance in (bool[])[false, true])
        {
            var app = new SceneApp(ui =>
            {
                using (ui.Row().Key(1).Width(560).Gap(10).WrapItems(balance: balance).Begin())
                {
                    for (int i = 0; i < 7; i++)
                    {
                        ui.Box().Key(i + 1).Size(80, 40).Role(Role.Button).Label($"Tile {i}");
                    }
                }
            });
            using var host = new HeadlessHost(app,
                new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
            host.Settle();
            float firstTop = host.Find("Tile 0").Bounds.Y;
            int onFirst = Enumerable.Range(0, 7).Count(tile => host.Find($"Tile {tile}").Bounds.Y == firstTop);
            await Assert.That(onFirst).IsEqualTo(balance ? 4 : 6);
            // Still two lines: balancing never adds one.
            await Assert.That(host.Find("Tile 6").Bounds.Y).IsEqualTo(firstTop + 50);
        }
    }

    // Three cards with one, three and nine words: Share() splits the row by weight alone, as CSS's flex: 1, where
    // Grow() starts from each one's text and gives the longest the most.
    [Test]
    public async Task ShareSplitsTheRowByWeightAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool share in (bool[])[false, true])
        {
            var app = new SceneApp(ui =>
            {
                using (ui.Row().Key(1).Width(620).Gap(10).Begin())
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Element<Msg> card = ui.Column().Key(i + 1).Role(Role.Group).Label($"Card {i}");
                        using ((share ? card.Share(i == 2 ? 2 : 1) : card.Grow(i == 2 ? 2 : 1)).Begin())
                        {
                            string words = i switch
                            {
                                0 => "One",
                                1 => "One two three",
                                _ => "One two three four five six seven eight nine",
                            };
                            ui.Text(words).Key(1);
                        }
                    }
                }
            });
            using var host = new HeadlessHost(app,
                new HeadlessOptions { Width = 700, Height = 200, Fonts = fonts, Render = false });
            host.Settle();
            float[] widths =
                [.. Enumerable.Range(0, 3).Select(cardNumber => host.Find($"Card {cardNumber}").Bounds.Width)];
            if (share)
            {
                await Assert.That(widths[0]).IsEqualTo(150);
                await Assert.That(widths[1]).IsEqualTo(150);
                await Assert.That(widths[2]).IsEqualTo(300);
            }
            else
            {
                await Assert.That(widths[1]).IsGreaterThan(widths[0] + 20);
            }
        }
    }

    // Two Share()d columns side by side when wide and stacked when narrow, in a page that scrolls: stacked, the column
    // is only as tall as the two need, so each takes its own height, where sharing it equally left the short one empty
    // below its text and cut the tall one short (a 110 px gap that check and sweep passed). In a
    // column taller than its content they still share it equally.
    [Test]
    public async Task ShareInAColumnSizedToItsContentGivesEachItsOwnHeight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool fixedHeight in (bool[])[false, true])
        {
            var app = new SceneApp(ui =>
            {
                using (ui.Column().Key(1).Scroll().Grow().Padding(10).Begin())
                using ((fixedHeight ? ui.Column().Key(1).Height(400) : ui.Column().Key(1)).Gap(10).Begin())
                {
                    using (ui.Column().Key(1).Share().Role(Role.Group).Label("Short").Begin())
                    {
                        ui.Text("One line").Key(1);
                    }

                    using (ui.Column().Key(2).Share().Role(Role.Group).Label("Tall").Begin())
                    {
                        for (int i = 0; i < 8; i++)
                        {
                            ui.Text(i == 7 ? "Last line" : "Another line").Key(i);
                        }
                    }
                }
            });
            using var host = new HeadlessHost(app,
                new HeadlessOptions { Width = 400, Height = 600, Fonts = fonts, Render = false });
            host.Settle();
            RectF shortBox = host.Find("Short").Bounds, tall = host.Find("Tall").Bounds;
            RectF line = host.Find("One line").Bounds, last = host.Find("Last line").Bounds;
            if (fixedHeight)
            {
                await Assert.That(shortBox.Height).IsEqualTo(tall.Height).Within(0.5f);
            }
            else
            {
                await Assert.That(shortBox.Height).IsEqualTo(line.Height).Within(0.5f);
                await Assert.That(tall.Bottom).IsGreaterThanOrEqualTo(last.Bottom - 0.5f);
            }
        }
    }

    [Test]
    public async Task OnResizeSaysWhenTheLaidOutSizeChangesAndOnlyThen()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        void Describe(float width)
        {
            ui.Reset(width, 100);
            ui.Box().Key(1).FillWidth().Height(20).OnResize(Msg.Toggle);
        }

        Describe(400);
        tree.Update(ui, 0);
        await Assert.That(Taken(tree, Msg.Toggle)).IsEqualTo(1); // its first size
        Describe(400);
        tree.Update(ui, 0);
        await Assert.That(Taken(tree, Msg.Toggle)).IsEqualTo(0);
        Describe(300);
        tree.Update(ui, 0);
        await Assert.That(Taken(tree, Msg.Toggle)).IsEqualTo(1);
    }

    // ---- OnResize ------------------------------------------------------------------------------------------------

    private static int Taken(ElementTree<Msg> tree, Msg wanted)
    {
        int count = 0;
        while (tree.TryTakeMessage(out Msg message))
        {
            if (message == wanted)
            {
                count++;
            }
        }

        return count;
    }

    [Test]
    public async Task GrowingTextDoesNotShrinkUnderWhatItSays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FitApp { BoxWidth = 120 };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RectF label = app.Laid("label"), price = app.Laid("price");
        // The row runs past its box, as text that doesn't wrap does, but the label's box stays as wide as what it
        // says: shrunk under it, the label's text was drawn over the price.
        await Assert.That(label.Right).IsLessThanOrEqualTo(price.X);
        await Assert.That(string.Join("\n", host.Check().FindAll(problem => problem.Code == "text-fit"))).IsEqualTo("");
    }

    [Test]
    public async Task OnResizeReadsTheNewSize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FitApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        await Assert.That(app.ChartWidth).IsEqualTo(580f);
        host.Resize(400, 400);
        host.Settle();
        await Assert.That(app.ChartWidth).IsEqualTo(380f);
    }

    internal sealed class FitApp : UiApp<SubMsg>
    {
        public float ChartWidth, BoxWidth = 300;
        public RectF Laid(string key) => Tree.TryGetLaidOutBounds(key, out RectF bounds) ? bounds : default;
        public bool Sideways;
        public readonly TableState Table = new(new TableColumn("Name", 200, 80), new TableColumn("Size", 100, 60),
            new TableColumn("Kind", 100, 60));

        protected override void Render(Ui<SubMsg> ui)
        {
            Table.ScrollSideways = Sideways;
            ui.Root.Fill(ui.Theme.Background).Padding(10).Gap(10);
            // A label that grows to push the price to the end, in a box too narrow for both.
            using (ui.Row().Key(1).Width(BoxWidth).Gap(8).Begin())
            {
                ui.Text("Estimated cost").Key("label").Grow();
                ui.Text("$1,831.70").Key("price");
            }

            ui.Box().Key("chart").FillWidth().Height(20).OnResize(new SubMsg(1));
            using (ui.Box().Key(3).Width(BoxWidth).Height(120).Begin())
            using (ChildScope<SubMsg> rows = ui.Table(Table, 3, new SubMsg(2)).Key(1).Label("Files").Begin())
            {
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (ui.TableRow(Table, row).Begin())
                    {
                        ui.Text($"n{row}").Key(1);
                        ui.Text($"s{row}").Key(2);
                        ui.Text($"k{row}").Key(3);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            // As a chart does: draw for the width it has now, not the one it had.
            if (message.Act == 1 && Tree.TryGetLaidOutBounds("chart", out RectF bounds))
            {
                ChartWidth = bounds.Width;
            }
        }
    }

    internal static HeadlessHost Open(FitApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
}
