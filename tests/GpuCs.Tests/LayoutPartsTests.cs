using System.Numerics;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>How a line's room is shared, where lines wrap and where a grid's children go, with no tree.</summary>
public class LayoutPartsTests
{
    private readonly ElementsOnScreen _elements = new(400, 300);
    private readonly ChildRoom _room;
    private readonly WrappedLines _lines;
    private readonly Grids _grids;

    public LayoutPartsTests()
    {
        _room = new ChildRoom(_elements.Nodes);
        _lines = new WrappedLines(_elements.Nodes, _room);
        _grids = new Grids(_elements.Nodes, _room);
    }

    private int Child(float width, float height, float grow = 0)
    {
        int child = _elements.Add(_elements.Window, default);
        _elements.Nodes[child].Measured = new Vector2(width, height);
        _elements.Nodes[child].Layout.Grow = grow;
        return child;
    }

    [Test]
    public async Task AGrowingChildStopsAtItsMostAndTheRestShareWhatItLeft()
    {
        int held = Child(10, 10, grow: 1);
        _elements.Nodes[held].Layout.MaxWidth = 30;
        Child(10, 10, grow: 1);
        float growTotal = 2;

        float free = _room.Cap(_elements.Window, row: true, free: 100, ref growTotal, byContent: false);

        await Assert.That(_elements.Nodes[held].CappedAt).IsEqualTo(30);
        await Assert.That(free).IsEqualTo(80);
        await Assert.That(growTotal).IsEqualTo(1);
    }

    [Test]
    public async Task AShrinkingChildKeepsItsLeastAndTheOthersGiveTheRest()
    {
        int held = Child(100, 10);
        int gives = Child(100, 10);
        _elements.Nodes[held].Layout.Shrink = _elements.Nodes[gives].Layout.Shrink = true;
        _elements.Nodes[held].Layout.MinWidth = 90;

        float factor = _room.ShrinkFactor(_elements.Window, row: true, deficit: 50, shrinkTotal: 200, byContent: false);

        await Assert.That(factor).IsEqualTo(0.4f).Within(0.001f);
    }

    [Test]
    public async Task LinesBreakAtTheLimitAndABalancedOneEvensThem()
    {
        _elements.Nodes[_elements.Window].Layout.Gap = 10;
        _elements.Nodes[_elements.Window].Layout.RowGap = 5;
        int[] children = [Child(40, 20), Child(40, 30), Child(40, 20), Child(40, 20)];

        int next = _lines.EndOf(children[0], row: true, 140, 10, out float length, out float depth, out _);
        await Assert.That(next).IsEqualTo(children[3]);
        await Assert.That(length).IsEqualTo(140);
        await Assert.That(depth).IsEqualTo(30);
        await Assert.That(_lines.DepthAt(_elements.Window, row: true, 140)).IsEqualTo(55);

        _elements.Nodes[_elements.Window].Layout.Balance = true;
        await Assert.That(_lines.BalancedLimit(_elements.Window, row: true, 140)).IsEqualTo(90).Within(0.2f);
    }

    [Test]
    public async Task AGridsChildrenGoInTheNextFreeCellsAndItsTracksShareTheRoom()
    {
        int grid = _elements.Window;
        _elements.Nodes[grid].Layout.AlignItems = Align.Stretch;
        Track[] columns = [Track.Px(100), Track.Fr(1), Track.Fr(2)];
        await Assert.That(_grids.SetTracks(grid, columns, [])).IsTrue();
        await Assert.That(_grids.SetTracks(grid, columns, [])).IsFalse();
        int wide = Child(120, 20);
        _elements.Nodes[wide].Layout.ColumnSpan = 2;
        Child(40, 20);
        int below = Child(10, 30);

        Vector2 needs = _grids.Measure(grid);
        _grids.Place(grid, new RectF(0, 0, 400, 50));

        await Assert.That(needs).IsEqualTo(new Vector2(160, 50));
        await Assert.That(_grids.CellOf(grid, wide)).IsEqualTo(new RectF(0, 0, 200, 20));
        await Assert.That(_grids.CellOf(grid, below)).IsEqualTo(new RectF(0, 20, 100, 30));
    }

    [Test]
    [Arguments(Justify.Start, 0, 8)]
    [Arguments(Justify.Center, 30, 8)]
    [Arguments(Justify.End, 60, 8)]
    [Arguments(Justify.SpaceBetween, 0, 38)]
    [Arguments(Justify.SpaceAround, 10, 28)]
    public async Task WhatALineLeavesGoesByTheJustify(Justify justify, float lead, float between) =>
        await Assert.That(LayoutRules.Spread(justify, free: 60, count: 3, gap: 8)).IsEqualTo((lead, between));
}
