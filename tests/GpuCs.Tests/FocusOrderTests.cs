using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Where Tab and the arrows in a group go, with no tree.</summary>
public class FocusOrderTests : IFocusable
{
    private readonly ElementsOnScreen _elements = new(400, 300);
    private readonly RovingGroups _groups;
    private readonly TabOrder _order;
    private readonly Dictionary<int, int> _tabIndex = [];
    private readonly HashSet<int> _stops = [];
    private readonly HashSet<int> _tabGroups = [];
    private int _currentRow = -1;

    public FocusOrderTests()
    {
        _groups = new RovingGroups(_elements.Nodes, this);
        _order = new TabOrder(_elements.Nodes, _groups, this);
    }

    bool IFocusable.TakesFocus(int node) => _stops.Contains(node);

    int IFocusable.TabIndexOf(int node) => _tabIndex.GetValueOrDefault(node);

    bool IFocusable.IsTabGroup(int node) => _tabGroups.Contains(node);

    bool IFocusable.IsEntry(int node) => false;

    int IFocusable.CurrentRowOf(int list) => _currentRow;

    private void GoToRow(int row) => _currentRow = row;

    private int Stop(int parent, int tabIndex = 0)
    {
        int stop = _elements.Add(parent, default);
        _stops.Add(stop);
        _tabIndex[stop] = tabIndex;
        return stop;
    }

    private int Group(Roving roving)
    {
        int group = _elements.Add(_elements.Window, default);
        _elements.Nodes[group].Roving = roving;
        return group;
    }

    private int Next(int from, bool backward = false) =>
        _order.Next(from, from < 0 ? -1 : _groups.Of(from), 0, -1, backward);

    [Test]
    public async Task TabGoesRoundThePositiveIndicesFirstAndLeavesOutTheNegative()
    {
        int third = Stop(_elements.Window);
        int notAStop = Stop(_elements.Window, -1);
        int second = Stop(_elements.Window, 2);
        int first = Stop(_elements.Window, 1);

        await Assert.That(Next(-1)).IsEqualTo(first);
        await Assert.That(Next(first)).IsEqualTo(second);
        await Assert.That(Next(second)).IsEqualTo(third);
        await Assert.That(Next(third)).IsEqualTo(first);
        await Assert.That(Next(first, backward: true)).IsEqualTo(third);
        await Assert.That(Next(notAStop)).IsEqualTo(first);
    }

    [Test]
    public async Task ATabGroupsStopsAreInOrderAmongThemselves()
    {
        int before = Stop(_elements.Window);
        int group = _elements.Add(_elements.Window, default);
        _tabGroups.Add(group);
        int second = Stop(group, 2);
        int first = Stop(group, 1);
        int after = Stop(_elements.Window);

        await Assert.That(Next(before)).IsEqualTo(first);
        await Assert.That(Next(first)).IsEqualTo(second);
        await Assert.That(Next(second)).IsEqualTo(after);
    }

    [Test]
    public async Task AGroupIsOneStopAtItsChosenItem()
    {
        int before = Stop(_elements.Window);
        int radio = Group(Roving.Radio);
        int one = Stop(radio);
        int two = Stop(radio);
        _elements.Nodes[two].Checked = true;
        int after = Stop(_elements.Window);

        await Assert.That(Next(before)).IsEqualTo(two);
        await Assert.That(Next(one)).IsEqualTo(after);
        await Assert.That(Next(after, backward: true)).IsEqualTo(two);
    }

    [Test]
    public async Task AListIsEnteredAtItsCurrentRow()
    {
        int list = Group(Roving.List);
        int first = Stop(list);
        int second = Stop(list);

        GoToRow(second);

        await Assert.That(_groups.EntryOf(list)).IsEqualTo(second);

        GoToRow(-1);

        await Assert.That(_groups.EntryOf(list)).IsEqualTo(first);
    }

    [Test]
    public async Task TheArrowsGoRoundAGroup()
    {
        int tabs = Group(Roving.Tabs);
        int one = Stop(tabs);
        int two = Stop(tabs);
        int three = Stop(tabs);

        await Assert.That(_groups.Around(tabs, two)).IsEqualTo(new GroupNeighbours(one, three, one, three));
        await Assert.That(_groups.Around(tabs, three).Next).IsEqualTo(one);
        await Assert.That(_groups.Around(tabs, one).Previous).IsEqualTo(three);
    }

    [Test]
    public async Task EachKindOfGroupHasItsKeys()
    {
        int radio = Group(Roving.Radio);
        int tabs = Group(Roving.Tabs);
        int list = Group(Roving.Options);
        int segments = Group(Roving.Segments);
        _elements.Nodes[tabs].Layout.Direction = Axis.Row;

        await Assert.That(_groups.StepFor(radio, Keys.Down)).IsEqualTo(new GroupStep(Forward: true, ToEnd: false));
        await Assert.That(_groups.StepFor(radio, Keys.Home)).IsNull();
        await Assert.That(_groups.StepFor(tabs, Keys.Down)).IsNull();
        await Assert.That(_groups.StepFor(tabs, Keys.End)).IsEqualTo(new GroupStep(Forward: true, ToEnd: true));
        await Assert.That(_groups.StepFor(list, Keys.Left)).IsNull();
        await Assert.That(_groups.StepFor(segments, Keys.Right)).IsEqualTo(new GroupStep(Forward: true, ToEnd: false));

        _elements.Nodes[tabs].Layout.Direction = Axis.Column;

        await Assert.That(_groups.StepFor(tabs, Keys.Up)).IsEqualTo(new GroupStep(Forward: false, ToEnd: false));
    }

    [Test]
    public async Task TheNearestTabListIsTheOneBesideItsPanel()
    {
        int first = Group(Roving.Tabs);
        int view = _elements.Add(_elements.Window, default);
        int beside = _elements.Add(view, default);
        _elements.Nodes[beside].Roving = Roving.Tabs;
        int panel = _elements.Add(view, default);
        int button = Stop(panel);

        await Assert.That(_groups.NearestTabList(button)).IsEqualTo(beside);
        await Assert.That(_groups.NearestTabList(-1)).IsEqualTo(first);
    }
}
