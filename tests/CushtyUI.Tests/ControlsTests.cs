using System.Numerics;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

/// <summary>
/// The app's own controls, their parts, a held drag and the areas a key moves the focus to, with no tree.
/// </summary>
public class ControlsTests : IControlElements, IControlHost, IFocusable
{
    private readonly ElementsOnScreen _elements = new(400, 300);
    private readonly Dictionary<int, ControlState> _states = [];
    private readonly Dictionary<int, int> _parts = [];
    private readonly HashSet<int> _stops = [];
    private readonly HashSet<int> _expanded = [];
    private readonly KeyboardFocus _focus;
    private readonly Pointer _pointer;
    private readonly ControlParts _controlParts;
    private readonly Controls _controls;
    private readonly FocusAreas _areas;

    public ControlsTests()
    {
        _focus = new KeyboardFocus(_elements.Nodes, _ => false);
        _pointer = new Pointer(_elements.Nodes);
        _controlParts = new ControlParts(_elements.Nodes, this, this);
        _controls = new Controls(
            _elements.Nodes, _elements.Sender, _pointer, _focus, _elements.Popups, this, _controlParts, this);
        _areas = new FocusAreas(_elements.Nodes, _focus, this);
    }

    private int Control(int parent, Recorder state)
    {
        int control = _elements.Add(parent, default);
        _states[control] = state;
        _controls.Add(control);
        return control;
    }

    private int Part(int parent, int number, bool takesFocus = true)
    {
        int part = _elements.Add(parent, default);
        _parts[part] = number;
        if (takesFocus)
        {
            _stops.Add(part);
        }

        return part;
    }

    private int Stop(int parent)
    {
        int stop = _elements.Add(parent, default);
        _stops.Add(stop);
        return stop;
    }

    [Test]
    public async Task AControlsPartsAreItsOwnNotThoseOfAControlInIt()
    {
        int outer = Control(_elements.Window, new Recorder());
        int second = Part(outer, 2);
        int inner = Control(second, new Recorder());
        int innerFirst = Part(inner, 1);
        int first = Part(outer, 1);
        Part(outer, 3, takesFocus: false);
        int text = _elements.Add(first, default);

        await Assert.That(_controlParts.Around(innerFirst)).IsEqualTo(inner);
        await Assert.That(_controlParts.NumberOf(outer, innerFirst)).IsNull();
        await Assert.That(_controlParts.Holding(outer, innerFirst)).IsEqualTo(2);
        await Assert.That(_controlParts.Holding(outer, text)).IsEqualTo(1);
        await Assert.That(_controlParts.Find(outer, 1)).IsEqualTo(first);
        await Assert.That(_controlParts.Find(outer, 3)).IsGreaterThan(0);
        await Assert.That(_controlParts.FindFocusable(outer, 3)).IsEqualTo(-1);
    }

    [Test]
    public async Task ThePartAfterIsByNumberAndOneThatTakesTheFocus()
    {
        int control = Control(_elements.Window, new Recorder());
        Part(control, 5);
        Part(control, 1);
        Part(control, 3, takesFocus: false);

        await Assert.That(_controlParts.After(control, null, 1)).IsEqualTo(1);
        await Assert.That(_controlParts.After(control, 1, 1)).IsEqualTo(5);
        await Assert.That(_controlParts.After(control, 5, 1)).IsNull();
        await Assert.That(_controlParts.After(control, null, -1)).IsEqualTo(5);
    }

    [Test]
    public async Task AControlIsToldAsThePointerAndTheFocusComeIn()
    {
        var state = new Recorder();
        int control = Control(_elements.Window, state);
        int part = Part(control, 4);
        int outside = Stop(_elements.Window);

        _pointer.Hover(part);
        _controls.TellHover();
        _controls.TellHover();
        _controls.TellInside();
        _focus.MoveTo(part);
        _controls.TellFocus();
        _controls.TellPressOutside(outside);
        _controls.TellPressOutside(part);

        await Assert.That(state.Told).IsEqualTo("hover 4; inside; focus 4; press outside; ");
    }

    [Test]
    public async Task AControlHoldsAPartUntilItsReleasedOrADialogCoversIt()
    {
        var state = new Recorder();
        int control = Control(_elements.Window, state);
        int part = Part(control, 7);

        await Assert.That(_controls.Press(control, 1)).IsFalse();
        await Assert.That(_controls.Press(part, 1)).IsTrue();
        _controls.Release();
        _controls.Release();
        await Assert.That(state.Told).IsEqualTo("press 7; release; ");

        _controls.Press(part, 1);
        _pointer.Hold(part, taken: true);
        _elements.Sender.Now = 1;
        _controls.RunTimers();
        _elements.AddDialog(_elements.Window, default);
        _elements.Sender.Now = 2;
        _controls.RunTimers();
        await Assert.That(state.Told).IsEqualTo("press 7; release; press 7; timer; release; ");
    }

    [Test]
    public async Task AStateTheWindowMadeIsUsedAgainForTheNextElement()
    {
        ControlKind kind = ControlKind<Recorder>.Instance;
        ControlState first = _controls.Keep(kind, had: null)!;

        await Assert.That(_controls.Keep(kind, had: first)).IsSameReferenceAs(first);
        await Assert.That(_controls.Keep(kind: null, had: first)).IsNull();
        await Assert.That(_controls.Keep(kind, had: null)).IsSameReferenceAs(first);
        await Assert.That(_controls.Keep(kind, had: null)).IsNotSameReferenceAs(first);
    }

    [Test]
    public async Task AHeldDragFollowsThePointerAndCanBeGivenUp()
    {
        int knob = _elements.Add(_elements.Window, new RectF(100, 50, 40, 20));
        _elements.Present();
        var held = new HeldDrag(_elements.OnScreen);
        var drag = new PointerDrag(PointerButton.Right);

        var press = new PlatformEvent { X = 110, Y = 55, Button = PointerButton.Right, Modifiers = KeyModifiers.Shift };
        held.Press(knob, drag, in press);
        await Assert.That(held.Node).IsEqualTo(knob);
        await Assert.That(drag.StartPoint).IsEqualTo(new Vector2(10, 5));
        await Assert.That(drag.Clicks).IsEqualTo(1);

        held.Move(new Vector2(130, 60));
        await Assert.That(drag.Point).IsEqualTo(new Vector2(30, 10));
        await Assert.That(drag.Travel).IsEqualTo(new Vector2(20, 5));

        held.Release(null);
        await Assert.That(drag.Cancelled).IsTrue();
        await Assert.That(drag.Button).IsEqualTo(PointerButton.Right);
        await Assert.That(drag.Held).IsFalse();
        await Assert.That(held.Node).IsEqualTo(-1);
    }

    [Test]
    public async Task AKeyMovesTheFocusFromAreaToAreaAndBack()
    {
        int page = Stop(_elements.Window);
        int first = _elements.Add(_elements.Window, default);
        int inFirst = Stop(first);
        Stop(first);
        int second = _elements.Add(_elements.Window, default);
        Stop(second);
        int lastInSecond = Stop(second);
        var key = new KeyChord(Keys.Right, KeyModifiers.Ctrl);
        _areas.Add(first, key, takesLast: false);
        _areas.Add(second, key, takesLast: true);
        _focus.MoveTo(page);

        foreach (int expected in new[] { inFirst, lastInSecond, page })
        {
            await Assert.That(_areas.TryMove(key, -1, out int target)).IsTrue();
            await Assert.That(target).IsEqualTo(expected);
            _focus.MoveTo(target);
        }

        int dialog = _elements.AddDialog(_elements.Window, default);
        await Assert.That(_areas.TryMove(key, dialog, out _)).IsFalse();
        await Assert.That(_areas.TryMove(new KeyChord(Keys.Left, KeyModifiers.Ctrl), -1, out _)).IsFalse();
    }

    ControlState? IControlElements.ControlAt(int node) => _states.GetValueOrDefault(node);

    int? IControlElements.ClickPartOf(int node) => _parts.TryGetValue(node, out int part) ? part : null;

    bool? IControlElements.ExpandedAt(int node) => _expanded.Contains(node);

    bool IFocusable.TakesFocus(int node) => _stops.Contains(node);

    int IFocusable.TabIndexOf(int node) => 0;

    bool IFocusable.IsTabGroup(int node) => false;

    bool IFocusable.IsEntry(int node) => false;

    int IFocusable.CurrentRowOf(int list) => -1;

    double IControlHost.Now => _elements.Sender.Now;

    void IControlHost.AfterHook(int node, bool send, bool redraw)
    {
    }

    void IControlHost.FocusMainPart(int node)
    {
    }

    void IControlHost.FocusPart(int node, int part, bool afterRender)
    {
    }

    void IControlHost.FocusLetter(int node, char letter)
    {
    }

    void IControlHost.Click(int node, int part)
    {
    }

    bool IControlHost.Dismiss(int node, int part) => false;

    int? IControlHost.PartAfter(int node, int? from, int step) => null;

    int? IControlHost.ExpandedPart(int node) => null;

    bool? IControlHost.IsExpanded(int node, int part) => null;

    void IControlHost.RevealPart(int node, int part)
    {
    }

    void IControlHost.RevealRow(int node, int row)
    {
    }

    bool IControlHost.EscapeGoesOn() => false;

    void IControlHost.ScrollToTop(int node)
    {
    }

    void IControlHost.MoveToRow(int node, int row, int cell, bool centred)
    {
    }

    int IControlHost.RowsInView(int node) => 0;

    float IControlHost.WidestCell(int node, int place) => 0;

    float IControlHost.NaturalWidthOf(int node, int part) => 0;

    RectF IControlHost.BoundsOf(int node, int part) => default;

    /// <summary>Writes down what it's told, and wants its timer each second while a part is held.</summary>
    private sealed class Recorder : ControlState
    {
        public string Told { get; private set; } = "";

        protected override void OnHover() => Told += $"hover {HoveredPart}; ";

        protected override void OnInside() => Told += "inside; ";

        protected override void OnFocus() => Told += $"focus {FocusedPart}; ";

        protected override void OnPressOutside() => Told += "press outside; ";

        protected override bool OnPress(int part)
        {
            Told += $"press {part}; ";
            Due = Now + 1;
            return true;
        }

        protected override void OnRelease()
        {
            Told += "release; ";
            Due = double.PositiveInfinity;
        }

        protected override void OnTimer()
        {
            Told += "timer; ";
            Due = Now + 1;
        }
    }
}
