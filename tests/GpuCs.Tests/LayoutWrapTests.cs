using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Wrapping follows the arranged width (FakeShaper: 5 px per char at size 10, 10 px lines).</summary>
public class LayoutWrapTests
{
    private const string Words = "aaaa bbbb cccc dddd"; // 95 px unwrapped

    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink, FakeShaper Shaper) Make()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        var shaper = new FakeShaper();
        return (new ElementTree<Msg>(sink) { Shaper = shaper }, new Ui<Msg>(), sink, shaper);
    }

    private static int Child(ElementTree<Msg> tree, int parent, int key) => tree.FindChild(parent, key);

    [Test]
    public async Task TextInAStretchedColumnWrapsAtTheColumnWidth()
    {
        var (tree, ui, _, _) = Make();
        void Render(float width)
        {
            ui.Reset(400, 300);
            ui.Root.AlignItems(Align.Start);
            using (ui.Column().Key(1).Width(width).Begin())
            {
                ui.Text(Words).Key(1).FontSize(10).Wrap();
            }
        }

        Render(60);
        tree.Update(ui, 0);
        int column = Child(tree, ElementTree<Msg>.RootVisualId, 1), text = Child(tree, column, 1);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(2);   // "aaaa bbbb" / "cccc dddd"
        await Assert.That(tree.LayoutRect(text).Height).IsEqualTo(20f);
        await Assert.That(tree.LayoutRect(column).Height).IsEqualTo(20f);      // the parent grew with it

        Render(200);
        tree.Update(ui, 1);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(1);
        await Assert.That(tree.LayoutRect(column).Height).IsEqualTo(10f);
    }

    [Test]
    public async Task WindowResizeRewrapsWithoutReshaping()
    {
        var (tree, ui, _, shaper) = Make();
        void Render(float width)
        {
            ui.Reset(width, 300);
            ui.Text(Words).Key(1).FontSize(10).Wrap();
        }

        Render(400);
        tree.Update(ui, 0);
        int text = Child(tree, ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(1);
        int shapes = shaper.ShapeCalls;

        Render(30); // 6 chars per line
        tree.Update(ui, 1, animate: false);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(4);
        await Assert.That(tree.LayoutRect(text).Height).IsEqualTo(40f);

        Render(400);
        tree.Update(ui, 2, animate: false);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(1);
        await Assert.That(shaper.ShapeCalls).IsEqualTo(shapes); // re-broken, never re-shaped
    }

    [Test]
    public async Task WrappingTextShrinksBesideFixedSiblingsInARow()
    {
        var (tree, ui, _, _) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Row().Key(1).Width(Length.Fill()).AlignItems(Align.Start).Begin())
        {
            ui.Box().Key(1).Size(300, 10);
            ui.Text("aaaa bbbb cccc dddd eeee ffff gggg hhhh").Key(2).FontSize(10).Wrap(); // 195 px
        }

        tree.Update(ui, 0);
        int row = Child(tree, ElementTree<Msg>.RootVisualId, 1), text = Child(tree, row, 2);
        await Assert.That(tree.LayoutRect(text).Width).IsEqualTo(100f);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(2);   // four words (20 chars) per 100 px line
        await Assert.That(tree.LayoutRect(row).Height).IsEqualTo(20f);
    }

    [Test]
    public async Task UnstretchedWrappingTextFitsItsColumn()
    {
        var (tree, ui, _, _) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Width(60).AlignItems(Align.Start).Begin())
        {
            ui.Text(Words).Key(1).FontSize(10).Wrap();
        }

        tree.Update(ui, 0);
        int column = Child(tree, ElementTree<Msg>.RootVisualId, 1), text = Child(tree, column, 1);
        await Assert.That(tree.LayoutRect(text).Width).IsEqualTo(60f);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(2);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task UnchangedWrappedLabelsReRenderWithoutAllocatingSendingOrRelayingOut()
    {
        var (tree, ui, sink, shaper) = Make();
        void Render()
        {
            ui.Reset(400, 300);
            using (ui.Column().Key(1).Width(120).Begin())
            {
                for (int i = 0; i < 20; i++)
                {
                    ui.Text(Words).Key(i).FontSize(10).Wrap();
                }
            }
        }

        Render();
        tree.Update(ui, 0);
        Render();
        tree.Update(ui, 1); // warm
        int passes = tree.LayoutPasses, shapes = shaper.ShapeCalls;
        sink.Reset();
        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            Render();
            tree.Update(ui, 2 + i);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Allocations.AssertNone(allocated);
        await Assert.That(sink.Commands).IsEqualTo(0);
        await Assert.That(tree.LayoutPasses).IsEqualTo(passes);
        await Assert.That(shaper.ShapeCalls).IsEqualTo(shapes);
    }

    [Test]
    public async Task RebreakReportsOnlyRealChanges()
    {
        var layout = new TextLayout();
        var shaper = new FakeShaper();
        layout.Layout(shaper, Words, new TextStyle { Size = 10, Wrap = true }, 0);
        await Assert.That(layout.MaxContentWidth).IsEqualTo(95f);
        await Assert.That(layout.Rebreak(500)).IsFalse();  // wider than the text: still one line
        await Assert.That(layout.Rebreak(60)).IsTrue();
        await Assert.That(layout.LineCount).IsEqualTo(2);
        await Assert.That(layout.Rebreak(62)).IsFalse();   // same breaks
        await Assert.That(layout.Rebreak(95)).IsTrue();
        await Assert.That(layout.LineCount).IsEqualTo(1);
        await Assert.That(shaper.ShapeCalls).IsEqualTo(1);
    }

    // Wrap() on a row did nothing: it set the row's text wrapping, and a row has no text. Chips in a narrow row now
    // wrap onto a second line, as WrapItems() does.
    [Test]
    public async Task WrapOnARowWrapsItsItems()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Width(200).Gap(8).Wrap().Begin())
            {
                for (int i = 0; i < 4; i++)
                {
                    ui.Box().Key(i + 1).Size(80, 24);
                }
            }
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        var tops = new HashSet<float>();
        for (int id = 0; id < 64; id++)
        {
            if (host.Elements.TryInspect(id, out ElementInfo element) && element.Bounds.Width == 80)
            {
                tops.Add(element.Bounds.Y);
            }
        }

        await Assert.That(tops.Count).IsEqualTo(2);
    }

    // Wrapping rows ------------------------------------------------------------------------------

    [Test]
    public async Task AWrappingRowBreaksIntoLinesAndTheGrowableItemTakesTheRestOfItsLine()
    {
        // 300 wide, gaps 10 along and 6 between lines: 100 + 10 + 100 fit, a third 100 doesn't (320).
        // Line two: 100, 100 and the growable box (at least 50: 270 fits), which takes the 30 left: 80 wide.
        float width = 300;
        using var fixture = new GridTests.Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Row().Key(1).Width(width).WrapItems().Gap(10, 6).AlignItems(Align.Start).Begin())
            {
                for (int i = 0; i < 4; i++)
                {
                    ui.Box().Key(i).Size(100, 20).Fill(GridTests.Cell);
                }

                ui.Box().Key(9).Grow().MinWidth(50).Height(30).Fill(GridTests.Cell);
            }
        });
        await GridTests.Is(fixture.Child(0), 0, 0, 100, 20);
        await GridTests.Is(fixture.Child(1), 110, 0, 100, 20);
        await GridTests.Is(fixture.Child(2), 0, 26, 100, 20);
        await GridTests.Is(fixture.Child(3), 110, 26, 100, 20);
        await GridTests.Is(fixture.Child(9), 220, 26, 80, 30);
        await GridTests.Is(fixture.Grid(), 0, 0, 300, 56); // 20 + 6 + 30
        // Wider, it lays out again in fewer lines: 100 × 4 + 30 = 430 leaves the box 500 - 430 - 50 + 50 = 70.
        width = 500;
        fixture.App.Rerender();
        fixture.Host.Settle();
        await GridTests.Is(fixture.Child(3), 330, 0, 100, 20);
        await GridTests.Is(fixture.Child(9), 440, 0, 60, 30);
        await GridTests.Is(fixture.Grid(), 0, 0, 500, 30);
    }

    [Test]
    public async Task AWrappingRowInARowShrinksToFitAndWraps()
    {
        // The outer row is 300: a fixed 100 and the wrapping row, which asks for 4 × 60 = 240 and gets 200.
        // Three fit a line; the fourth goes below.
        using var fixture = new GridTests.Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Row().Key(1).Width(300).AlignItems(Align.Start).Begin())
            {
                ui.Box().Key(1).Size(100, 10).Fill(GridTests.Cell);
                using (ui.Row().Key(2).WrapItems().Begin())
                {
                    for (int i = 0; i < 4; i++)
                    {
                        ui.Box().Key(i).Size(60, 20).Fill(GridTests.Cell);
                    }
                }
            }
        });
        int outer = fixture.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = fixture.Tree.FindChild(outer, 2);
        RectF wrap = fixture.Tree.LayoutRect(inner);
        await GridTests.Is(fixture.Child(2), 100, 0, 200, 40);
        RectF last = fixture.Tree.LayoutRect(fixture.Tree.FindChild(inner, 3));
        await Assert.That(last.X - wrap.X).IsEqualTo(0);
        await Assert.That(last.Y - wrap.Y).IsEqualTo(20);
        await GridTests.Is(fixture.Grid(), 0, 0, 300, 40);
    }

    [Test]
    public async Task AWrappingRowNarrowerThanItsPaddingStacksItsChildren()
    {
        // 10 wide with 12 of padding each side: no length is left for a line, so each box is a line of its own,
        // 16 + 16 + 24 deep. It was measured as one line for good, 16 + 24, as a line of 0 or less read as "not
        // arranged yet"; a tree that had been arranged wider got it right, so the same page laid out two ways.
        using var fixture = new GridTests.Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Row().Key(1).Width(10).Padding(12).WrapItems().AlignItems(Align.Start).Begin())
            {
                ui.Box().Key(1).Size(20, 16).Fill(GridTests.Cell);
                ui.Box().Key(2).Size(20, 16).Fill(GridTests.Cell);
            }
        });
        await GridTests.Is(fixture.Grid(), 0, 0, 10, 56);
        await GridTests.Is(fixture.Child(2), 12, 28, 20, 16);
    }

    // A wrapping row of images: one wider than the text was drawn at its own width past the row, as a wrapping row
    // took a child's max width but not its share of the parent.
    [Test]
    public async Task AShareOfTheParentHoldsInAWrappingRow()
    {
        var (tree, ui, _, _) = Make();
        ui.Reset(400, 300);
        using (ui.Row().Key(1).Width(300).WrapItems().Begin())
        {
            ui.Box().Key(1).Size(1000, 40).MaxWidthOfParent(1);
            ui.Box().Key(2).Size(500, 40).MaxWidthOfParent(0.5f);
        }

        tree.Update(ui, 0);
        int row = Child(tree, ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(Child(tree, row, 1)).Width).IsEqualTo(300f);
        await Assert.That(tree.LayoutRect(Child(tree, row, 2)).Width).IsEqualTo(150f);
    }

    // A centred row of badges that wraps was drawn from the left: a wrapping row took no justify.
    [Test]
    [Arguments(Justify.Center, 50f, 150f)]
    [Arguments(Justify.End, 100f, 300f)]
    [Arguments(Justify.Start, 0f, 0f)]
    public async Task EachLineOfAWrappingRowIsJustified(Justify justify, float firstX, float thirdX)
    {
        var (tree, ui, _, _) = Make();
        ui.Reset(500, 300);
        using (ui.Row().Key(1).Width(500).WrapItems().Justify(justify).Begin())
        {
            ui.Box().Key(1).Size(200, 40);
            ui.Box().Key(2).Size(200, 40);
            ui.Box().Key(3).Size(200, 40);
        }

        tree.Update(ui, 0);
        int row = Child(tree, ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.LayoutRect(Child(tree, row, 1)).X).IsEqualTo(firstX);
        await Assert.That(tree.LayoutRect(Child(tree, row, 2)).X).IsEqualTo(firstX + 200);
        await Assert.That(tree.LayoutRect(Child(tree, row, 3)).X).IsEqualTo(thirdX);
    }
}
