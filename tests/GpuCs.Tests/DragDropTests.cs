using System.Numerics;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Drag and drop and the scrolling it does, with no tree.</summary>
public class DragDropTests
{
    private readonly ElementsOnScreen _elements = new(400, 300);
    private readonly DragDrop _drag;
    private readonly DragScroll _scroll;
    private readonly int _list;
    private readonly int[] _rows = new int[4];

    public DragDropTests()
    {
        Nodes nodes = _elements.Nodes;
        _drag = new DragDrop(nodes, _elements.OnScreen, _elements.Popups);
        _scroll = new DragScroll(
            nodes, _elements.Sender, new Scrollers(nodes, _elements.Sender), _elements.OnScreen, _elements.Popups);
        _list = _elements.AddPane(_elements.Window, new RectF(100, 50, 200, 200), 1000);
        nodes[_list].Layout.Direction = Axis.Column;
        nodes[_list].HasDrop = true;
        for (int row = 0; row < _rows.Length; row++)
        {
            _rows[row] = _elements.Add(_list, new RectF(100, 50 + (40 * row), 200, 40));
            nodes[_rows[row]].Draggable = true;
            nodes[_rows[row]].Payload = row;
        }

        _elements.Present();
    }

    [Test]
    public async Task APressBecomesADragOnceThePointerHasMovedFarEnough()
    {
        _drag.Press(_rows[1], new Vector2(110, 100));

        bool near = _drag.MoveTo(new Vector2(112, 100), out _);
        bool far = _drag.MoveTo(new Vector2(110, 110), out int started);

        await Assert.That((near, far)).IsEqualTo((false, true));
        await Assert.That(started).IsEqualTo(_rows[1]);
        await Assert.That(_drag.State.Payload).IsEqualTo(1);
        await Assert.That(_drag.State.Grab).IsEqualTo(new Vector2(10, 10));
    }

    [Test]
    public async Task TheSlotIsWhereItsEdgeIsNearest()
    {
        _drag.Press(_rows[0], new Vector2(110, 60));
        _drag.MoveTo(new Vector2(110, 135), out _); // its top edge is at 125, 75 px down rows of 40

        bool changed = _drag.Track(_rows[2]);

        await Assert.That(changed).IsTrue();
        await Assert.That(_drag.Target).IsEqualTo(_list);
        await Assert.That(_drag.State.Slot).IsEqualTo(2);
        await Assert.That(_drag.Track(_rows[1])).IsFalse();
    }

    [Test]
    public async Task ADialogOpenedOverTheTargetTakesTheDropFromIt()
    {
        _drag.Press(_rows[0], new Vector2(110, 60));
        _drag.MoveTo(new Vector2(110, 135), out _);
        _drag.Track(_rows[2]);
        _elements.AddDialog(_elements.Window, new RectF(0, 0, 50, 50));

        _drag.Track(_rows[2]);

        await Assert.That(_drag.Target).IsEqualTo(-1);
        await Assert.That(_drag.TryDrop()).IsFalse();
    }

    [Test]
    public async Task AnAxisDragStaysOnItsLineAndInItsParent()
    {
        _elements.Nodes[_rows[1]].DragAxis = DragAxis.Vertical;
        _drag.Press(_rows[1], new Vector2(110, 100));

        _drag.MoveTo(new Vector2(350, 20), out _);

        await Assert.That(_drag.State.Point).IsEqualTo(new Vector2(110, 60));
        await Assert.That(_drag.Pointer).IsEqualTo(new Vector2(350, 20));
    }

    [Test]
    public async Task ADropFromAnotherAppNeedsSomethingInIt()
    {
        _elements.Nodes[_list].HasFileDrop = true;
        _drag.BeginExternal();
        _drag.MoveExternalTo(new Vector2(110, 60));
        _drag.Track(_list);
        bool empty = _drag.TryDrop();
        _drag.State.Text = "dropped";

        await Assert.That(empty).IsFalse();
        await Assert.That(_drag.TryDrop()).IsTrue();
        await Assert.That(_drag.End()).IsTrue();
        await Assert.That(_drag.State.Active).IsFalse();
    }

    [Test]
    public async Task HeldAtAnEdgeItScrollsFasterTheFurtherOut()
    {
        _elements.ScrollTo(_list, 300);
        _scroll.Over(_rows[3], new Vector2(150, 150));
        bool inTheMiddle = _scroll.Step(new Vector2(150, 150), 0.1f);

        _scroll.Step(new Vector2(150, 249), 0.1f);
        float inside = _elements.Commands[^1].Value.Y;
        _scroll.Over(_elements.Window, new Vector2(150, 290));
        _scroll.Step(new Vector2(150, 290), 0.1f);
        float outside = _elements.Commands[^1].Value.Y;

        await Assert.That(inTheMiddle).IsFalse();
        await Assert.That(inside).IsBetween(80, 90);
        await Assert.That(outside).IsEqualTo(2 * DragScroll.EdgeSpeed * 0.1f);
    }

    [Test]
    public async Task AListAtItsEndScrollsNoFurther()
    {
        _elements.ScrollTo(_list, 800);
        _scroll.Over(_rows[3], new Vector2(150, 240));

        await Assert.That(_scroll.Step(new Vector2(150, 249), 0.1f)).IsFalse();
        await Assert.That(_scroll.Step(new Vector2(150, 51), 0.1f)).IsTrue();
    }
}
