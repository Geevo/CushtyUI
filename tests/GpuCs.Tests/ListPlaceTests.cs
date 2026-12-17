using System.Numerics;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Where a list's rows are and how it keeps its place among them, with no tree.</summary>
public class ListPlaceTests
{
    private const float ViewHeight = 100;

    private readonly ElementsOnScreen _elements = new(400, 300);
    private readonly ListPlace _place;
    private int _topRowChanges;
    private int _edgeChanges;

    public ListPlaceTests() => _place = new ListPlace(
        _elements.Nodes, _elements.Sender, _elements.OnScreen, _ => _topRowChanges++, _ => _edgeChanges++);

    // A list of rows each 20 px tall, laid out once.
    private int List(ListRows rows, bool sticksToEnd = false)
    {
        int list = _elements.AddPane(_elements.Window, new RectF(0, 0, 400, ViewHeight), rows.Count * 20);
        ref Node node = ref _elements.Nodes[list];
        node.Virtual = true;
        node.VRows = rows;
        node.VCount = rows.Count;
        node.VRowHeight = rows.Estimate;
        node.Layout.StickToEnd = sticksToEnd;
        LayOut(list);
        return list;
    }

    private void LayOut(int list)
    {
        ref Node node = ref _elements.Nodes[list];
        node.VCount = node.VRows!.Count;
        _place.Rebase(list);
        node.SentExtent = new Vector2(400, RowPlaces.RowsHeight(ref node, node.VCount, 20));
        _place.Hold(list);
    }

    private float ScrollOf(int list) => _elements.Nodes[list].ScrollY;

    private void ScrollTo(int list, float y)
    {
        _elements.Nodes[list].ScrollY = y;
        _place.Anchor(list);
    }

    [Test]
    public async Task RowsInsertedAboveLeaveTheRowBeingReadWhereItIs()
    {
        var rows = new ListRows(20);
        rows.Add(100);
        int list = List(rows);
        ScrollTo(list, 405);

        rows.Insert(0, 3);
        LayOut(list);

        await Assert.That(ScrollOf(list)).IsEqualTo(465);
        await Assert.That(rows.TopRow).IsEqualTo(23);
        await Assert.That(_topRowChanges).IsGreaterThan(0);
    }

    [Test]
    public async Task AListThatSticksToItsEndOpensThere()
    {
        var rows = new ListRows(20);
        rows.Add(100);

        int list = List(rows, sticksToEnd: true);
        await Assert.That(ScrollOf(list)).IsEqualTo(2000 - ViewHeight);

        ScrollTo(list, 500);
        await Assert.That(rows.AtEnd).IsFalse();
        await Assert.That(_edgeChanges).IsGreaterThan(0);
    }

    [Test]
    public async Task ALongDocumentIsLaidOutABandAtATime()
    {
        var rows = new ListRows(20);
        rows.Add(1_000_000);
        int list = List(rows);
        rows.ShowAtTop(500_000);

        LayOut(list);

        double origin = _elements.Nodes[list].VOrigin;
        await Assert.That(origin).IsGreaterThan(0);
        await Assert.That(origin + ScrollOf(list)).IsEqualTo(10_000_000);
        await Assert.That((double)ScrollOf(list)).IsLessThan(RowPlaces.BandLength);
    }

    [Test]
    public async Task ARowWithAHeaderIsTallerAndThoseAfterItLower()
    {
        int list = _elements.Add(_elements.Window, default);
        var headers = new ListDesc { HeaderRows = [0, 5], HeaderCount = 2, HeaderHeight = 30 };
        _elements.Nodes[list].VRowHeight = 20;

        await Assert.That(RowPlaces.TakeHeaders(ref _elements.Nodes[list], headers)).IsTrue();
        await Assert.That(RowPlaces.TakeHeaders(ref _elements.Nodes[list], headers)).IsFalse();
        await Assert.That(RowPlaces.SlotOf(ref _elements.Nodes[list], 5)).IsEqualTo(50);
        await Assert.That(RowPlaces.SlotOf(ref _elements.Nodes[list], 6)).IsEqualTo(20);
        await Assert.That(RowPlaces.TopOf(ref _elements.Nodes[list], 5)).IsEqualTo(130);
        await Assert.That(RowPlaces.TopOf(ref _elements.Nodes[list], 6)).IsEqualTo(180);
    }

    [Test]
    public async Task TheRowsRealisedChangeAPageAtATime()
    {
        int list = _elements.Add(_elements.Window, new RectF(0, 0, 400, ViewHeight));
        _elements.Nodes[list].VRowHeight = 20;
        _elements.Nodes[list].VCount = 1000;

        _elements.Nodes[list].ScrollY = 410;
        VirtualWindow window = RowPlaces.WindowOf(ref _elements.Nodes[list], 1000, 20);
        _elements.Nodes[list].ScrollY = 490;
        VirtualWindow later = RowPlaces.WindowOf(ref _elements.Nodes[list], 1000, 20);

        await Assert.That((window.First, window.End)).IsEqualTo((15, 35));
        await Assert.That((later.First, later.End)).IsEqualTo((15, 35));
    }
}
