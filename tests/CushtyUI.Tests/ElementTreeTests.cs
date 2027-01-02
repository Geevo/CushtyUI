using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>Applies commands straight to a compositor (no thread hop) and counts them by kind.</summary>
internal sealed class CompositorSink : ICompositorSink
{
    public readonly Compositor Compositor = new();
    public int Creates, Removes, Orders, Sets, Animates;

    public void SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs) => Compositor.AddGlyphs(visual, glyphs);

    public void Send(in CompositorCommand command)
    {
        Compositor.Apply(command);
        switch (command.Kind)
        {
            case CommandKind.CreateVisual:
                Creates++;
                break;
            case CommandKind.RemoveVisual:
                Removes++;
                break;
            case CommandKind.SetOrder:
                Orders++;
                break;
            case CommandKind.SetProperty when command.SpringDuration > 0:
                Animates++;
                break;
            case CommandKind.SetProperty:
                Sets++;
                break;
        }
    }

    public void ResetCounts() => Creates = Removes = Orders = Sets = Animates = 0;
}

public class ElementTreeTests
{
    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, CompositorSink Sink) Make()
    {
        var sink = new CompositorSink();
        return (new ElementTree<Msg>(sink), new Ui<Msg>(), sink);
    }

    private static RectF Rect(ElementTree<Msg> tree, params int[] path)
    {
        int id = ElementTree<Msg>.RootVisualId;
        foreach (int child in path)
        {
            id = tree.ChildAt(id, child);
        }

        return tree.LayoutRect(id);
    }

    // A column stretches its children across, but not one keeping its natural width, as a button is made: that one
    // sits at the start at its own width, a row's children are as before, and SelfStretch or FillWidth widens it.
    [Test]
    public async Task AChildKeepingItsNaturalWidthIsNotStretchedAcrossAColumn()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        ui.Root.Pad(10);
        ui.Box().Height(20).PadX(30).NaturalWidth();
        ui.Box().Height(20).PadX(30).NaturalWidth().SelfStretch();
        ui.Box().Height(20).PadX(30).NaturalWidth().FillWidth();
        ui.Box().Height(20).PadX(30);
        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0)).IsEqualTo(new RectF(10, 10, 60, 20));
        await Assert.That(Rect(tree, 1).Width).IsEqualTo(380);
        await Assert.That(Rect(tree, 2).Width).IsEqualTo(380);
        await Assert.That(Rect(tree, 3).Width).IsEqualTo(380);
    }

    // PadX, PadY and the one-side setters change only their own sides, so they chain after Pad and each other:
    // PadY after PadX keeps the left and right, and PadTop after Pad keeps the other three.
    [Test]
    public async Task PaddingBySideChangesOnlyItsSides()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        ui.Root.Pad(8).PadX(16).PadTop(2);
        ui.Box().Height(20);
        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0)).IsEqualTo(new RectF(16, 2, 368, 20));

        ui.Reset(400, 300);
        ui.Root.PadX(12).PadY(4).PadEnd(20).ItemsStart();
        ui.Box().Height(20).Width(10);
        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0)).IsEqualTo(new RectF(12, 4, 10, 20));
    }

    [Test]
    public async Task ColumnStacksChildrenWithPaddingAndGap()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        ui.Root.Pad(10).Gap(5);
        ui.Box().Height(20);
        ui.Box().Height(30);
        ui.Box().Height(40).Width(100);
        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0)).IsEqualTo(new RectF(10, 10, 380, 20)); // stretched
        await Assert.That(Rect(tree, 1)).IsEqualTo(new RectF(10, 35, 380, 30));
        await Assert.That(Rect(tree, 2)).IsEqualTo(new RectF(10, 70, 100, 40)); // fixed width wins over stretch
    }

    // Padding on one side: a four-tuple, left, top, right, bottom as Edges takes them, or the side by name.
    [Test]
    public async Task PaddingOnOneSideIsAFourTupleOrANamedSide()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        using (ui.Column().PadTop(8))
        {
            ui.Box().Height(10);
        }

        using (ui.Column().Pad(new Edges(Start: 12)))
        {
            ui.Box().Height(10);
        }

        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0, 0)).IsEqualTo(new RectF(0, 8, 400, 10));
        await Assert.That(Rect(tree, 1, 0)).IsEqualTo(new RectF(12, 18, 388, 10));
    }

    // A margin keeps room round a child in its row or column on top of the gap, and the parent is that much bigger:
    // 16 more above the middle box of a column and 10 at its left, which it gives up across from its stretch; 20 left,
    // 4 above and 5 right of a box in a row, the box beside it starting after them and as tall as the row.
    [Test]
    public async Task AMarginKeepsRoomRoundAChildInItsRowOrColumn()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        using (ui.Column().Gap(8))
        {
            ui.Box().Height(10);
            ui.Box().Height(10).Margin(new Edges(Start: 10, Top: 16));
            ui.Box().Height(10);
        }

        using (ui.Row())
        {
            ui.Box().Width(50).Height(10).Margin((20, 4, 5, 0));
            ui.Box().Grow();
        }

        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0)).IsEqualTo(new RectF(0, 0, 400, 62));
        await Assert.That(Rect(tree, 0, 0)).IsEqualTo(new RectF(0, 0, 400, 10));
        await Assert.That(Rect(tree, 0, 1)).IsEqualTo(new RectF(10, 34, 390, 10));
        await Assert.That(Rect(tree, 0, 2)).IsEqualTo(new RectF(0, 52, 400, 10));
        await Assert.That(Rect(tree, 1)).IsEqualTo(new RectF(0, 62, 400, 14));
        await Assert.That(Rect(tree, 1, 0)).IsEqualTo(new RectF(20, 66, 50, 10));
        await Assert.That(Rect(tree, 1, 1)).IsEqualTo(new RectF(75, 62, 325, 14));
    }

    // A child's max can be a share of its parent's content box, as CSS's max-height: 55%: the share holds where the
    // parent places it, and the smaller of it and a max in pixels wins.
    [Test]
    public async Task AMaxCanBeAShareOfTheParent()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 500);
        using (ui.Row().Height(200))
        {
            using (ui.Column().Grow().Pad(10))
            {
                using (ui.Column().MaxHeightOfParent(0.5f).Scroll(ScrollMode.Vertical))
                {
                    ui.Box().Height(600);
                }
            }

            ui.Box().Width(300).Height(10).MaxWidth(90).MaxWidthOfParent(0.25f);
            ui.Box().Width(300).Height(10).MaxWidthOfParent(0.25f);
        }

        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0, 0, 0).Height).IsEqualTo(90f);
        await Assert.That(Rect(tree, 0, 1).Width).IsEqualTo(90f);
        await Assert.That(Rect(tree, 0, 2).Width).IsEqualTo(100f);
    }

    // A width or height as a share of the parent's content box, as CSS's width: 25%, whatever is beside it: along the
    // line, across it, out of flow and in a line that wraps. In a column as tall as its content the height is auto.
    [Test]
    public async Task ASizeCanBeAShareOfTheParent()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 500);
        using (ui.Row().Size(400, 200).Pad(10))
        {
            ui.Box().WidthOfParent(0.25f).HeightOfParent(0.5f);
            ui.Box().Grow();
            ui.Box().Grow();
            ui.Box().WidthOfParent(0);
            ui.Box().WidthOfParent(0.5f).Height(20).Absolute(0, 0);
        }

        using (ui.Row().Width(200).WrapItems())
        {
            ui.Box().WidthOfParent(0.75f).Height(10);
            ui.Box().WidthOfParent(0.75f).Height(10);
        }

        using (ui.Column())
        {
            using (ui.Column().HeightOfParent(0.5f))
            {
                ui.Box().Height(40);
            }
        }

        using (ui.Column().Height(100))
        {
            ui.Box().HeightOfParent(0.25f).WidthOfParent(0.5f);
            ui.Box().Height(100);
        }

        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0, 0).Width).IsEqualTo(95f);
        await Assert.That(Rect(tree, 0, 0).Height).IsEqualTo(90f);
        await Assert.That(Rect(tree, 0, 1).Width).IsEqualTo(142.5f);
        await Assert.That(Rect(tree, 0, 3).Width).IsEqualTo(0f);
        await Assert.That(Rect(tree, 0, 4).Width).IsEqualTo(190f);
        await Assert.That(Rect(tree, 1, 0).Width).IsEqualTo(150f);
        await Assert.That(Rect(tree, 1, 1).Y).IsEqualTo(Rect(tree, 1, 0).Y + 10);
        await Assert.That(Rect(tree, 2, 0).Height).IsEqualTo(40f);
        await Assert.That(Rect(tree, 3, 0).Height).IsEqualTo(25f);
        await Assert.That(Rect(tree, 3, 0).Width).IsEqualTo(200f);
    }

    // A select's height: is the height drawn, where its own 30 px minimum won; a minHeight: given with it still holds.
    [Test]
    public async Task ASelectsHeightWinsOverItsOwnMinimum()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        SelectOption[] options = ["One", "Two"];
        ui.Select(new SelectState(0), options, Msg.None, id: 1, label: "Low").Height(22);
        ui.Select(new SelectState(0), options, Msg.None, id: 2, label: "Held").Height(22).MinHeight(26);
        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0).Height).IsEqualTo(22f);
        await Assert.That(Rect(tree, 1).Height).IsEqualTo(26f);
    }

    // A list that scrolls and shrinks, under a header in a column with only a max height, as CSS's flex: its base
    // size is its content's, so it is as tall as its rows until the column reaches its max, and only then shrinks.
    [Test]
    public async Task AShrinkingScrollerIsItsContentsHeightUntilItsColumnIsFull()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 600);
        using (ui.Column().MaxHeight(200))
        {
            ui.Box().Height(40);
            using (ui.Column().MinHeight(0).Shrink().Scroll(ScrollMode.Vertical))
            {
                ui.Box().Height(30);
                ui.Box().Height(30);
            }
        }

        using (ui.Column().MaxHeight(200))
        {
            ui.Box().Height(40);
            using (ui.Column().MinHeight(0).Shrink().Scroll(ScrollMode.Vertical))
            {
                for (int i = 0; i < 10; i++)
                {
                    ui.Box(id: i).Height(30);
                }
            }
        }

        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0)).IsEqualTo(new RectF(0, 0, 400, 100));
        await Assert.That(Rect(tree, 0, 1)).IsEqualTo(new RectF(0, 40, 400, 60));
        await Assert.That(Rect(tree, 1)).IsEqualTo(new RectF(0, 100, 400, 200));
        await Assert.That(Rect(tree, 1, 1)).IsEqualTo(new RectF(0, 140, 400, 160));
    }

    [Test]
    public async Task RowDistributesFreeSpaceByGrowWeight()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 100);
        using (ui.Row().FillWidth().Height(50))
        {
            ui.Box().Width(100);
            ui.Box().Grow(1);
            ui.Box().Width(Length.Fill(2));
        }

        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0, 0)).IsEqualTo(new RectF(0, 0, 100, 50));
        await Assert.That(Rect(tree, 0, 1)).IsEqualTo(new RectF(100, 0, 100, 50));
        await Assert.That(Rect(tree, 0, 2)).IsEqualTo(new RectF(200, 0, 200, 50));
    }

    [Test]
    public async Task JustifyAndAlignPlaceChildren()
    {
        var (tree, ui, _) = Make();
        ui.Reset(300, 100);
        using (ui.Row().FillWidth().FillHeight().Justify(Justify.SpaceBetween).AlignItems(Align.Center))
        {
            ui.Box().Size(50, 20);
            ui.Box().Size(50, 40);
            ui.Box().Size(50, 60);
        }

        tree.Update(ui, 0);

        await Assert.That(Rect(tree, 0, 0)).IsEqualTo(new RectF(0, 40, 50, 20));
        await Assert.That(Rect(tree, 0, 1)).IsEqualTo(new RectF(125, 30, 50, 40));
        await Assert.That(Rect(tree, 0, 2)).IsEqualTo(new RectF(250, 20, 50, 60));
    }

    [Test]
    public async Task AutoSizedContainerWrapsContent()
    {
        var (tree, ui, _) = Make();
        ui.Reset(500, 500);
        ui.Root.AlignItems(Align.Start);
        using (ui.Row().Pad(8).Gap(4))
        {
            ui.Box().Size(10, 30);
            ui.Box().Size(20, 10);
        }

        tree.Update(ui, 0);
        await Assert.That(Rect(tree, 0)).IsEqualTo(new RectF(0, 0, 8 + 10 + 4 + 20 + 8, 8 + 30 + 8));
    }

    [Test]
    public async Task AbsoluteChildIsOutOfFlow()
    {
        var (tree, ui, _) = Make();
        ui.Reset(200, 200);
        using (ui.Column().Pad(10).FillWidth())
        {
            ui.Box().Size(15, 15).Absolute(30, 40);
            ui.Box().Height(10);
        }

        tree.Update(ui, 0);
        await Assert.That(Rect(tree, 0, 0)).IsEqualTo(new RectF(40, 50, 15, 15));
        await Assert.That(Rect(tree, 0, 1)).IsEqualTo(new RectF(10, 10, 180, 10)); // unaffected by the absolute sibling
        await Assert.That(Rect(tree, 0).Height).IsEqualTo(30f);
    }

    [Test]
    public async Task MinAndMaxClampSizes()
    {
        var (tree, ui, _) = Make();
        ui.Reset(1000, 100);
        using (ui.Row().FillWidth())
        {
            ui.Box().Grow().MaxWidth(200).Height(10);
            ui.Box().Width(5).MinWidth(50).Height(10);
        }

        tree.Update(ui, 0);
        await Assert.That(Rect(tree, 0, 0).Width).IsEqualTo(200f);
        await Assert.That(Rect(tree, 0, 1).Width).IsEqualTo(50f);
    }

    private static void RenderList(Ui<Msg> ui, IReadOnlyList<int> keys)
    {
        ui.Reset(400, 1000);
        ui.Root.Gap(2);
        foreach (int key in keys)
        {
            ui.Box().Id(key).Height(10).Fill(new ColorF(key / 10f, 0, 0));
        }
    }

    [Test]
    public async Task KeyedReorderPreservesIdentity()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui, [1, 2, 3, 4]);
        tree.Update(ui, 0);
        int id3 = tree.FindChild(ElementTree<Msg>.RootVisualId, 3);
        sink.ResetCounts();

        RenderList(ui, [3, 1, 2, 4]);
        tree.Update(ui, 0);

        await Assert.That(tree.FindChild(ElementTree<Msg>.RootVisualId, 3)).IsEqualTo(id3);
        await Assert.That(sink.Creates).IsEqualTo(0);
        await Assert.That(sink.Removes).IsEqualTo(0);
        await Assert.That(sink.Orders).IsGreaterThan(0);
        await Assert.That(tree.LayoutRect(id3).Y).IsEqualTo(0f);
    }

    [Test]
    public async Task InsertAndRemoveTouchOnlyAffectedNodes()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui, [1, 2, 3, 4]);
        tree.Update(ui, 0);
        sink.ResetCounts();

        RenderList(ui, [1, 2, 9, 4]);
        tree.Update(ui, 0);
        await Assert.That(sink.Creates).IsEqualTo(1);
        await Assert.That(sink.Removes).IsEqualTo(1);
        await Assert.That(tree.NodeCount).IsEqualTo(5); // root + 4
        // The removed one fades out under a ghost id: root + 4 + it.
        await Assert.That(sink.Compositor.RetiringVisualCount).IsEqualTo(1);
        await Assert.That(sink.Compositor.VisualCount).IsEqualTo(6);
    }

    [Test]
    public async Task UnkeyedChildrenMatchByCallSite()
    {
        // An element with no id is known by the line that made it and how many that line made before it: the same
        // render twice keeps its elements, and two from one line (a loop) go by their order.
        var (tree, ui, sink) = Make();
        void Render(float second)
        {
            ui.Reset(100, 100);
            ui.Box().Height(10);
            for (int i = 0; i < 2; i++)
            {
                ui.Box().Height(i == 0 ? second : 5);
            }

            tree.Update(ui, 0);
        }

        Render(10);
        sink.ResetCounts();
        Render(25);
        await Assert.That(sink.Creates).IsEqualTo(0);
        await Assert.That(Rect(tree, 1).Height).IsEqualTo(25f);
    }

    [Test]
    public async Task DuplicateKeysKeepBothSiblingsAndStayStable()
    {
        var (tree, ui, sink) = Make();
        ui.Reset(100, 100);
        ui.Box().Id(1).Height(10);
        ui.Box().Id(1).Height(20);
        ui.Box().Id(2).Height(30);
        tree.Update(ui, 0);
        await Assert.That(tree.DuplicateIds).IsEqualTo(1);
        await Assert.That(Rect(tree, 0).Height).IsEqualTo(10f);
        await Assert.That(Rect(tree, 1).Height).IsEqualTo(20f);
        await Assert.That(Rect(tree, 2).Height).IsEqualTo(30f);

        // Same order next update: the derived key finds the same node, nothing is created.
        sink.ResetCounts();
        ui.Reset(100, 100);
        ui.Box().Id(1).Height(10);
        ui.Box().Id(1).Height(25);
        ui.Box().Id(2).Height(30);
        tree.Update(ui, 0);
        await Assert.That(sink.Creates).IsEqualTo(0);
        await Assert.That(Rect(tree, 1).Height).IsEqualTo(25f);
    }

    [Test]
    public async Task AReplacedElementIsNotMetByTheNextOneWithItsKey()
    {
        // One that starts to spin is a new element and the old one goes. The next sibling has the same id by mistake:
        // it's new too, and mustn't take the old one, which is on its way out.
        var (tree, ui, sink) = Make();
        void Render(bool spins)
        {
            ui.Reset(100, 100);
            Element<Msg> first = ui.Box().Id(1).Height(10);
            if (spins)
            {
                first.Spin(1);
                ui.Box().Id(1).Height(20);
            }

            ui.Box().Id(2).Height(30);
            tree.Update(ui, 0);
        }

        Render(spins: false);
        sink.ResetCounts();
        Render(spins: true);
        await Assert.That(sink.Creates).IsEqualTo(2);
        await Assert.That(tree.NodeCount).IsEqualTo(4); // root + 3
    }

    [Test]
    public async Task ExplicitKeyEqualToAnUnkeyedPositionDoesNotThrow()
    {
        var (tree, ui, _) = Make();
        ui.Reset(100, 100);
        ui.Box().Id(1).Height(10); // position 0, key 1
        ui.Box().Height(20);        // position 1, implicit key 1
        tree.Update(ui, 0);
        await Assert.That(Rect(tree, 0).Height).IsEqualTo(10f);
        await Assert.That(Rect(tree, 1).Height).IsEqualTo(20f);
    }

    [Test]
    public async Task UnbalancedScopesThrow()
    {
        var (tree, ui, _) = Make();
        ui.Reset(100, 100);
        ui.Column(); // never disposed
        await Assert.That(() => tree.Update(ui, 0)).Throws<InvalidOperationException>();
    }

    // Incremental behaviour ---------------------------------------------------------------------

    private static void RenderGrid(Ui<Msg> ui, int rows, int cols, int highlight = -1, float wideCell = -1)
    {
        ui.Reset(1600, 1200);
        ui.Root.Pad(8).Gap(2);
        for (int row = 0; row < rows; row++)
        {
            using (ui.Row().Id(row).Gap(2).Height(20))
            {
                for (int column = 0; column < cols; column++)
                {
                    int index = row * cols + column;
                    var cell = ui.Box().Id(column).Grow().Radius(3)
                        .Fill(index == highlight ? new ColorF(1, 0.5f, 0) : new ColorF(0.2f, 0.3f, 0.4f))
                        .HoverFill(new ColorF(0.3f, 0.4f, 0.5f)).OnClick(Msg.Toggle);
                    if (index == 0 && wideCell > 0)
                    {
                        cell.MinWidth(wideCell);
                    }
                }
            }
        }
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task UnchangedThousandNodeTreeDoesNoWorkAndAllocatesNothing()
    {
        var (tree, ui, sink) = Make();
        RenderGrid(ui, 40, 25); // 1,000 cells + 40 rows + root
        tree.Update(ui, 0);
        await Assert.That(tree.NodeCount).IsEqualTo(1041);
        // Warm-up.
        for (int i = 0; i < 3; i++)
        {
            RenderGrid(ui, 40, 25);
            tree.Update(ui, 0);
        }

        using var noGc = NoGc.Region();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            RenderGrid(ui, 40, 25);
            tree.Update(ui, i);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Allocations.AssertNone(allocated);
        await Assert.That(tree.LastCommands).IsEqualTo(0);
        await Assert.That(tree.LastMeasured).IsEqualTo(0);
        await Assert.That(tree.LastArranged).IsEqualTo(0);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task ChangingAndToggling1000NodesAllocatesNothing()
    {
        var (tree, ui, sink) = Make();
        for (int i = 0; i < 4; i++)
        {
            RenderGrid(ui, 40, 25, highlight: i, wideCell: i % 2 == 0 ? 80 : -1);
            tree.Update(ui, i);
            sink.Compositor.Tick(i);
        }

        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            RenderGrid(ui, 40, 25, highlight: i * 7 % 1000, wideCell: i % 2 == 0 ? 80 : -1);
            tree.Update(ui, i);
            tree.PointerMove(tree.ChildAt(tree.ChildAt(1, i % 40), i % 25), i);
            sink.Compositor.Tick(i + 0.5); // its fades end, as a window's do
        }

        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    public async Task PaintChangeCausesNoLayout()
    {
        var (tree, ui, _) = Make();
        RenderGrid(ui, 40, 25);
        tree.Update(ui, 0);
        RenderGrid(ui, 40, 25, highlight: 517);
        tree.Update(ui, 1);
        await Assert.That(tree.LastMeasured).IsEqualTo(0);
        await Assert.That(tree.LastArranged).IsEqualTo(0);
        await Assert.That(tree.LastCommands).IsEqualTo(1); // one fill
    }

    [Test]
    public async Task LayoutChangeRemeasuresOnlyThePathToTheRoot()
    {
        var (tree, ui, _) = Make();
        RenderGrid(ui, 40, 25);
        tree.Update(ui, 0);
        RenderGrid(ui, 40, 25, wideCell: 300);
        tree.Update(ui, 1);
        await Assert.That(tree.LastMeasured).IsEqualTo(3); // cell, its row, root (depth + 1)
        // The cell's row re-arranges its 25 cells; the other 39 rows keep their rects and are skipped.
        await Assert.That(tree.LastArranged).IsLessThanOrEqualTo(1 + 1 + 25);
    }

    // Animation ---------------------------------------------------------------------------------

    [Test]
    public async Task AnimatedElementsSpringToNewLayoutAndChildrenFollow()
    {
        var (tree, ui, sink) = Make();
        void Render(float height)
        {
            ui.Reset(400, 400);
            using (ui.Column().Id(1).Height(height).Animate(SpringSpec.Snappy))
            {
                ui.Box().Id(2).Height(10);
            }

            ui.Box().Id(3).Height(10); // pushed down by the animated sibling, not animated itself
        }

        Render(50);
        tree.Update(ui, 0);
        sink.ResetCounts();

        Render(100);
        tree.Update(ui, 0);
        await Assert.That(sink.Animates).IsEqualTo(2); // the column's bounds, and the sibling it pushes down
        await Assert.That(sink.Sets).IsEqualTo(0);     // the child's rect is unchanged

        // Without default motion only the Animate() column springs; the sibling it pushes snaps.
        tree.Motion = MotionMode.Off;
        sink.ResetCounts();
        Render(50);
        tree.Update(ui, 0);
        await Assert.That(sink.Animates).IsEqualTo(1);
        await Assert.That(sink.Sets).IsEqualTo(1);
        tree.Motion = MotionMode.Full;

        sink.ResetCounts();
        ui.Reset(400, 400);
        ui.Root.Pad(20);
        using (ui.Column().Id(1).Height(100).Animate(SpringSpec.Snappy))
        {
            ui.Box().Id(2).Height(10);
        }

        ui.Box().Id(3).Height(10);
        tree.Update(ui, 0);
        // The column moves, its child inherits the spring, the sibling moves too.
        await Assert.That(sink.Animates).IsEqualTo(3);
    }

    [Test]
    public async Task ResizeUpdatesSnapEvenForAnimatedElements()
    {
        var (tree, ui, sink) = Make();
        ui.Reset(400, 400);
        ui.Box().FillWidth().Height(10).Animate(SpringSpec.Smooth);
        tree.Update(ui, 0);
        sink.ResetCounts();
        ui.Reset(500, 400);
        ui.Box().FillWidth().Height(10).Animate(SpringSpec.Smooth);
        tree.Update(ui, 0, animate: false);
        await Assert.That(sink.Animates).IsEqualTo(0);
    }

    // Interaction -------------------------------------------------------------------------------

    private static void RenderButton(Ui<Msg> ui)
    {
        ui.Reset(400, 400);
        using (ui.Row().Id(1).Size(100, 40).Fill(ColorF.White).HoverFill(ColorF.Black).OnClick(Msg.Toggle))
        {
            ui.Box().Id(2).Size(10, 10).Fill(new ColorF(1, 0, 0)); // inner child: clicks bubble to the row
        }

        ui.Box().Id(3).Size(50, 50).OnClick(Msg.Remove);
    }

    [Test]
    public async Task ClickBubblesToNearestHandler()
    {
        var (tree, ui, _) = Make();
        RenderButton(ui);
        tree.Update(ui, 0);
        int row = tree.FindChild(1, 1), inner = tree.FindChild(row, 2);

        await Assert.That(tree.PointerDown(inner, 0)).IsTrue();
        await Assert.That(tree.PressedVisualId).IsEqualTo(row);
        await Assert.That(tree.PointerUp(inner, 0, out Msg message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Toggle);
    }

    [Test]
    public async Task ReleasingOutsideCancelsClick()
    {
        var (tree, ui, _) = Make();
        RenderButton(ui);
        tree.Update(ui, 0);
        int row = tree.FindChild(1, 1), other = tree.FindChild(1, 3);
        tree.PointerDown(row, 0);
        await Assert.That(tree.PointerUp(other, 0, out _)).IsFalse();
        await Assert.That(tree.PointerUp(row, 0, out _)).IsFalse(); // nothing pressed any more
    }

    [Test]
    public async Task HoverAnimatesFillWithoutReRender()
    {
        var (tree, ui, sink) = Make();
        RenderButton(ui);
        tree.Update(ui, 0);
        int row = tree.FindChild(1, 1), inner = tree.FindChild(row, 2);
        sink.ResetCounts();

        await Assert.That(tree.PointerMove(inner, 0)).IsTrue();
        await Assert.That(tree.HoveredVisualId).IsEqualTo(row);
        await Assert.That(sink.Animates).IsEqualTo(1);
        await Assert.That(tree.PointerMove(row, 0)).IsFalse(); // same hover target: nothing to do

        // A re-render while hovered keeps the hover fill instead of resetting it.
        sink.ResetCounts();
        RenderButton(ui);
        tree.Update(ui, 0);
        await Assert.That(tree.LastCommands).IsEqualTo(0);

        tree.PointerLeave(0);
        await Assert.That(tree.HoveredVisualId).IsEqualTo(-1);
    }

    // End to end through the compositor -----------------------------------------------------------

    [Test]
    public async Task CompositorDrawsVisibleNodesInTreeOrder()
    {
        var (tree, ui, sink) = Make();
        tree.Motion = MotionMode.Off; // positions are read at once, not mid-spring
        ui.Reset(200, 200);
        using (ui.Column().Id(1).Pad(10)) // transparent container: not drawn, still hit-testable
        {
            ui.Box().Id(2).Height(20).Fill(new ColorF(1, 0, 0));
            ui.Box().Id(3).Height(20).Fill(new ColorF(0, 1, 0)).Border(1, ColorF.White);
        }

        tree.Update(ui, 0);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        await Assert.That(scene.QuadCount).IsEqualTo(2);
        await Assert.That(scene.Quads[0].Bounds.Y).IsEqualTo(10f);
        await Assert.That(scene.Quads[1].Bounds.Y).IsEqualTo(30f);

        // Move the green box before the red one: paint order and positions follow.
        ui.Reset(200, 200);
        using (ui.Column().Id(1).Pad(10))
        {
            ui.Box().Id(3).Height(20).Fill(new ColorF(0, 1, 0)).Border(1, ColorF.White);
            ui.Box().Id(2).Height(20).Fill(new ColorF(1, 0, 0));
        }

        tree.Update(ui, 0);
        sink.Compositor.BuildScene(scene, 0);
        await Assert.That(scene.Quads[0].Background.Y).IsEqualTo(1f); // green first
        await Assert.That(scene.Quads[0].Bounds.Y).IsEqualTo(10f);

        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, 0);
        int hit = snapshot.HitTest(15, 15);
        await Assert.That(hit).IsEqualTo(tree.FindChild(tree.FindChild(1, 1), 3));
    }

    [Test]
    // Layout doesn't round to device pixels: a third of 100 px stays a third at scale 2. Only text, icons and scroll
    // offsets land on whole pixels, where the compositor places them.
    public async Task LayoutKeepsBoundsThatFallBetweenDevicePixels()
    {
        var (tree, ui, _) = Make();
        tree.PixelScale = 2;
        ui.Reset(100, 100);
        using (ui.Row().FillWidth().Height(10))
        {
            ui.Box().Grow();
            ui.Box().Grow();
            ui.Box().Grow();
        }

        tree.Update(ui, 0);
        await Assert.That(Rect(tree, 0, 1).X).IsEqualTo(100f / 3);
    }

    // ---- Keys past an int -------------------------------------------------------------------------------------------

    [Test]
    public async Task LongKeysKeepTheirIdentityPastAnInt()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        long firstKey = 1L << 40, secondKey = 2L << 40; // the same low 32 bits
        void Describe(bool swapped)
        {
            ui.Reset(400, 100);
            using (ui.Column().Id(1))
            {
                ui.Box().Id(swapped ? secondKey : firstKey).Size(10, 10);
                ui.Box().Id(swapped ? firstKey : secondKey).Size(20, 20);
                ui.Box().Id(0).Size(30, 30); // an int key 0 is not the long key 0 << 40
            }
        }

        Describe(false);
        tree.Update(ui, 0);
        int col = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int first = tree.ChildAt(col, 0), second = tree.ChildAt(col, 1);
        await Assert.That(first).IsNotEqualTo(second);
        await Assert.That(tree.ChildAt(col, 2)).IsEqualTo(tree.FindChild(col, 0));
        Describe(true);
        tree.Update(ui, 0);
        await Assert.That(tree.ChildAt(col, 0)).IsEqualTo(second); // moved, not re-made
        await Assert.That(tree.ChildAt(col, 1)).IsEqualTo(first);
    }
}
