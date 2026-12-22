using System.Numerics;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>The layout of elements, measured up and arranged down, with no tree.</summary>
public class ElementLayoutTests
{
    private readonly ElementsOnScreen _elements = new(400, 300);
    private readonly Host _host = new();
    private readonly ElementLayout _layout;

    // Takes down what the layout said.
    private sealed class Host : ILayoutHost
    {
        public readonly List<int> PlacedElements = [];

        public LayoutState? OwnLayoutOf(int node) => null;
        public void Placed(int node) => PlacedElements.Add(node);
        public void Turned(int node) { }
        public void TextPlaced(int node) { }
        public void TabChosen(int tab) { }
    }

    public ElementLayoutTests()
    {
        Nodes nodes = _elements.Nodes;
        var popups = new Popups(nodes);
        var marks = new Marks(nodes, _elements.Sender);
        _layout = new ElementLayout(
            nodes,
            _elements.Sender,
            new Fields(nodes, _elements.Sender, marks, new Scrollers(nodes, _elements.Sender)),
            popups,
            new PopupBounds(nodes, _elements.OnScreen),
            new ListPlace(nodes, _elements.Sender, _elements.OnScreen, _ => { }, _ => { }),
            new NodeStore<SentPicture>(),
            _host);
        ref LayoutStyle window = ref nodes[_elements.Window].Layout;
        window.Width = Length.Px(400);
        window.Height = Length.Px(300);
        window.Direction = Axis.Row;
    }

    private int Child(int parent, float width, float height)
    {
        int child = _elements.Add(parent, default);
        ref LayoutStyle layout = ref _elements.Nodes[child].Layout;
        layout.Width = Length.Px(width);
        layout.Height = Length.Px(height);
        _elements.Nodes.MarkDirty(child);
        return child;
    }

    private RectF RectOf(int node) => _elements.Nodes[node].Rect;

    [Test]
    public async Task ARowPutsItsChildrenOneAfterAnotherAndAGrowingOneTakesTheRest()
    {
        _elements.Nodes[_elements.Window].Layout.Gap = 10;
        int first = Child(_elements.Window, 100, 40);
        int grows = Child(_elements.Window, 50, 40);
        _elements.Nodes[grows].Layout.Grow = 1;
        int last = Child(_elements.Window, 80, 40);

        _layout.Run();

        await Assert.That(RectOf(first)).IsEqualTo(new RectF(0, 0, 100, 40));
        await Assert.That(RectOf(grows)).IsEqualTo(new RectF(110, 0, 200, 40));
        await Assert.That(RectOf(last)).IsEqualTo(new RectF(320, 0, 80, 40));
    }

    [Test]
    public async Task OnlyWhatChangedIsMeasuredAndWhatMovedIsTold()
    {
        int left = Child(_elements.Window, 100, 40);
        int inLeft = Child(left, 20, 20);
        int right = Child(_elements.Window, 100, 40);
        int inRight = Child(right, 20, 20);
        _layout.Run();
        _host.PlacedElements.Clear();

        _layout.Run();
        await Assert.That(_layout.Measured).IsEqualTo(0);
        await Assert.That(_host.PlacedElements).IsEmpty();

        _elements.Nodes[inRight].Layout.Width = Length.Px(30);
        _elements.Nodes.MarkDirty(inRight);
        _layout.Run();
        await Assert.That(_layout.Measured).IsEqualTo(3); // it, what it's in and the window
        await Assert.That(_host.PlacedElements.Contains(inRight)).IsTrue();
        await Assert.That(_host.PlacedElements.Contains(inLeft)).IsFalse();
    }
}
