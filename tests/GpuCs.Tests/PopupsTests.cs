using System.Numerics;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Which popups are open, where each goes and what has the focus back after, with no tree.</summary>
public class PopupsTests
{
    private readonly Nodes _nodes = new();
    private readonly Popups _popups;
    private readonly PopupBounds _bounds;
    private readonly int _window;

    public PopupsTests()
    {
        _popups = new Popups(_nodes);
        _bounds = new PopupBounds(_nodes, new OnScreen(_nodes, new()));
        _window = Laid(_nodes.Add(-1, 0), new RectF(0, 0, 400, 300));
    }

    private int Laid(int node, RectF rect)
    {
        _nodes[node].Rect = rect;
        return node;
    }

    private int Open(int parent, int key, bool modal = false, bool dismissed = true)
    {
        int popup = _nodes.Add(parent, key);
        _nodes[popup].Overlay = true;
        _nodes[popup].Modal = modal;
        _nodes[popup].HasDismiss = dismissed;
        _popups.Open.Add(popup);
        return popup;
    }

    private int OpenAt(RectF anchor, PopupPlacement placement, float width, float height)
    {
        int opener = Laid(_nodes.Add(_window, 50 + _nodes.Count), anchor);
        int popup = Open(opener, 1);
        _nodes[popup].AnchorNode = -1;
        _nodes[popup].Placement = placement;
        _nodes[popup].Measured = new Vector2(width, height);
        return popup;
    }

    [Test]
    public async Task TheTopmostThatTakesKeysHoldsThem()
    {
        int dialog = Open(_window, 1, modal: true, dismissed: false);
        int menu = Open(dialog, 2);
        int tooltip = Open(menu, 3, dismissed: false);

        await Assert.That(_popups.Top).IsEqualTo(menu);
        await Assert.That(_popups.TopModal).IsEqualTo(dialog);
        await Assert.That(_popups.IsInTop(tooltip)).IsTrue();
        await Assert.That(_popups.IsUnderModal(_window)).IsTrue();
        await Assert.That(_popups.IsUnderModal(menu)).IsFalse();
    }

    [Test]
    public async Task APressOutsideMenusClosesTheOutermostItIsOutsideOf()
    {
        int menu = Open(_window, 1);
        int submenu = Open(menu, 2);
        int sub = Open(submenu, 3);
        _nodes[menu].PressGoesOn = true;

        int outside = _popups.ClosedFrom(_window, rightClick: false, wheel: false, out bool goesOn);

        await Assert.That(outside).IsEqualTo(menu);
        await Assert.That(goesOn).IsFalse();

        int inParent = _popups.ClosedFrom(menu, rightClick: false, wheel: false, out goesOn);

        await Assert.That(inParent).IsEqualTo(submenu);
        await Assert.That(goesOn).IsTrue();
        await Assert.That(_popups.ClosedFrom(sub, rightClick: false, wheel: false, out _)).IsEqualTo(-1);

        _popups.ClosedFrom(_window, rightClick: true, wheel: false, out goesOn);

        await Assert.That(goesOn).IsTrue();
    }

    [Test]
    public async Task ADialogClosesFromOutsideOnlyWhenItSaysSoAndNeverByTheWheel()
    {
        int dialog = Open(_window, 1, modal: true);

        await Assert.That(_popups.ClosedFrom(_window, rightClick: false, wheel: false, out _)).IsEqualTo(-1);

        _nodes[dialog].DismissOnScrim = true;

        await Assert.That(_popups.ClosedFrom(_window, rightClick: false, wheel: false, out _)).IsEqualTo(dialog);
        await Assert.That(_popups.ClosedFrom(_window, rightClick: false, wheel: true, out _)).IsEqualTo(-1);
    }

    [Test]
    public async Task APopupGoesToTheSideWithRoom()
    {
        int below = OpenAt(new RectF(20, 40, 80, 20), PopupPlacement.Below, 100, 120);
        int flipped = OpenAt(new RectF(20, 260, 80, 20), PopupPlacement.Below, 100, 120);
        int kept = OpenAt(new RectF(350, 40, 40, 20), PopupPlacement.Below, 100, 120);
        int side = OpenAt(new RectF(320, 40, 40, 20), PopupPlacement.End, 100, 120);

        await Assert.That(_bounds.Of(below, 1)).IsEqualTo(new RectF(20, 60 + PopupBounds.Gap, 100, 120));
        await Assert.That(_bounds.Of(flipped, 1)).IsEqualTo(new RectF(20, 140 - PopupBounds.Gap, 100, 120));
        await Assert.That(_bounds.Of(kept, 1).Right).IsEqualTo(400 - PopupBounds.Gap);
        await Assert.That(_bounds.Of(side, 1).Right).IsEqualTo(320 - PopupBounds.Gap);
    }

    // Right to left, a popup at the end opens to the anchor's left, and one below lines up with its right edge.
    [Test]
    public async Task APopupBesideTurnsRoundRightToLeft()
    {
        int side = OpenAt(new RectF(200, 40, 40, 20), PopupPlacement.End, 100, 120);
        int below = OpenAt(new RectF(200, 40, 40, 20), PopupPlacement.Below, 100, 120);
        _nodes[_nodes[side].Parent].RightToLeft = true; // the openers, as laid out in a language right to left
        _nodes[_nodes[below].Parent].RightToLeft = true;

        await Assert.That(_bounds.Of(side, 1).Right).IsEqualTo(200 - PopupBounds.Gap);
        await Assert.That(_bounds.Of(below, 1).Right).IsEqualTo(240);
    }

    [Test]
    public async Task ADialogIsInTheMiddleAndKeepsItsMargin()
    {
        int dialog = Open(_window, 1, modal: true);
        _nodes[dialog].Measured = new Vector2(200, 100);

        await Assert.That(_bounds.Of(dialog, 1)).IsEqualTo(new RectF(100, 100, 200, 100));

        _nodes[dialog].Measured = new Vector2(1000, 1000);
        RectF tooBig = _bounds.Of(dialog, 1);

        await Assert.That(tooBig.Y).IsEqualTo(PopupBounds.DialogMargin);
        await Assert.That(tooBig.Height).IsEqualTo(300 - (2 * PopupBounds.DialogMargin));
    }

    [Test]
    public async Task TheFocusGoesBackToWhatTheOutermostClosedTookItFrom()
    {
        var menus = new OpenMenus(_nodes, _popups);
        int button = _nodes.Add(_window, 9);
        int menu = Open(_window, 1);
        int submenu = Open(menu, 2);
        menus.Open(menu, new FocusReturn(button, Quiet: true));
        menus.Open(submenu, new FocusReturn(menu, Quiet: false));

        await Assert.That(menus.TakeClosed(out _, out _)).IsFalse();

        _nodes[submenu].Overlay = _nodes[menu].Overlay = false;
        bool closed = menus.TakeClosed(out FocusReturn back, out _);

        await Assert.That(closed).IsTrue();
        await Assert.That(back).IsEqualTo(new FocusReturn(button, Quiet: true));
        await Assert.That(menus.Last).IsEqualTo(-1);
    }

    [Test]
    public async Task AnOpenerThatWentHasNoFocusBack()
    {
        var menus = new OpenMenus(_nodes, _popups);
        int button = _nodes.Add(_window, 9);
        int menu = Open(_window, 1);
        menus.Open(menu, new FocusReturn(button, Quiet: false));

        menus.Forget(button, list: -1);
        menus.Forget(menu, list: -1);
        bool closed = menus.TakeClosed(out FocusReturn back, out _);

        await Assert.That(closed).IsTrue();
        await Assert.That(back.Node).IsEqualTo(-1);
    }
}
