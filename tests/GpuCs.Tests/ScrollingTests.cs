using System.Numerics;
using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>The wheel, the scrollbars and the scrolling keys, with no tree.</summary>
public class ScrollingTests
{
    private readonly ElementsOnScreen _elements = new(400, 300);
    private readonly WheelScroll _wheel;
    private readonly ScrollbarInput _bars;
    private readonly Scrollers _scrollers;
    private readonly int _page;
    private readonly int _list;

    public ScrollingTests()
    {
        _wheel = new WheelScroll(_elements.Nodes, _elements.Sender);
        _bars = new ScrollbarInput(_elements.Nodes, _elements.Sender, _elements.Popups, _ => { });
        _scrollers = new Scrollers(_elements.Nodes, _elements.Sender);
        _page = _elements.AddPane(_elements.Window, new RectF(0, 0, 400, 300), 1200);
        _list = _elements.AddPane(_page, new RectF(0, 100, 200, 100), 400);
        _elements.Present();
    }

    // The middle of the page's bar, down its right edge.
    private static Vector2 OnPageBar(float y) => new(396, y);

    [Test]
    public async Task ARunOfTheWheelStaysOnThePaneItBeganOn()
    {
        _wheel.Turn(_page, 0, 40, now: 1);
        _wheel.Turn(_list, 0, 40, now: 1.2);
        int[] inOneRun = _elements.TakeScrolled();

        _wheel.Turn(_list, 0, 40, now: 1.2 + WheelScroll.Rest);

        await Assert.That(string.Join(' ', inOneRun)).IsEqualTo($"{_page} {_page}");
        await Assert.That(_elements.TakeScrolled()[0]).IsEqualTo(_list);
    }

    [Test]
    public async Task TheWheelOverADialogLeavesThePageUnderItAlone()
    {
        int dialog = _elements.AddDialog(_page, new RectF(100, 100, 100, 100));

        bool scrolled = _wheel.Turn(dialog, 0, 40, now: 1);

        await Assert.That(scrolled).IsFalse();
        await Assert.That(_wheel.IsIn(dialog, _page)).IsFalse();
    }

    [Test]
    public async Task AThumbFollowsThePointerAndIsSentOnceAFrame()
    {
        bool taken = _bars.Press(_page, OnPageBar(10), _elements.Snapshot, Theme.Light);
        _elements.TakeScrolled();
        _bars.DragTo(OnPageBar(60));
        _bars.DragTo(OnPageBar(85));
        int beforeFlush = _elements.Commands.Count;
        _bars.Flush();
        float down = _elements.Commands[^1].Value.Y;
        _bars.Release();

        await Assert.That(taken).IsTrue();
        await Assert.That(beforeFlush).IsEqualTo(0);
        await Assert.That(down).IsBetween(280, 320); // a quarter of the way down a bar for 1,200 px
        await Assert.That(_bars.Held).IsEqualTo(-1);
    }

    [Test]
    public async Task APressOnTheTrackPages()
    {
        _bars.Press(_page, OnPageBar(250), _elements.Snapshot, Theme.Light);

        await Assert.That(_bars.Held).IsEqualTo(-1);
        await Assert.That(_elements.Commands[^1].Value.Y).IsEqualTo(300 * Scrollers.PageFraction);
    }

    [Test]
    public async Task AThumbLetsGoWhenADialogOpensOrItsPaneGoes()
    {
        _bars.Press(_page, OnPageBar(10), _elements.Snapshot, Theme.Light);
        _elements.AddDialog(_elements.Window, new RectF(100, 100, 100, 100));
        bool dragged = _bars.DragTo(OnPageBar(60));

        await Assert.That(dragged).IsFalse();
        await Assert.That(_bars.Held).IsEqualTo(-1);

        _bars.Press(_page, OnPageBar(10), _elements.Snapshot, Theme.Light);
        _bars.Forget(_page);

        await Assert.That(_bars.Held).IsEqualTo(-1);
    }

    [Test]
    public async Task KeysScrollThePaneRoundTheFocusElseTheFirst()
    {
        int row = _elements.Add(_list, new RectF(0, 100, 200, 20));

        await Assert.That(_scrollers.DownAbove(row)).IsEqualTo(_list);
        await Assert.That(_scrollers.DownFrom(0)).IsEqualTo(_page);

        _scrollers.ByKey(_list, Keys.PageDown);
        _scrollers.ByKey(_list, Keys.Up);

        await Assert.That(_elements.Commands[0].Value.Y).IsEqualTo(100 * Scrollers.PageFraction);
        await Assert.That(_elements.Commands[1].Value.Y).IsEqualTo(-Scrollers.LineStep);
    }
}
