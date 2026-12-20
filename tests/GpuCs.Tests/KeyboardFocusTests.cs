using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>What has the focus, how it came to and what it leaves behind, with no tree round it.</summary>
public class KeyboardFocusTests
{
    // Each element in the one before it, a window's root first, with its place in the chain as its path.
    private static (KeyboardFocus Focus, Nodes Nodes, int[] Chain) Of(int depth, params int[] hears)
    {
        var nodes = new Nodes();
        int[] chain = new int[depth];
        for (int level = 0; level < depth; level++)
        {
            chain[level] = nodes.Add(level == 0 ? -1 : chain[level - 1], level);
            nodes[chain[level]].Path = 100 + level;
            if (level > 0)
            {
                nodes[chain[level - 1]].FirstChild = chain[level];
            }
        }

        var focus = new KeyboardFocus(nodes, node => hears.Contains(Array.IndexOf(chain, node)));
        return (focus, nodes, chain);
    }

    [Test]
    public async Task APresssFocusIsQuietUntilAKey()
    {
        (KeyboardFocus focus, _, int[] chain) = Of(3);

        bool moved = focus.MoveTo(chain[1]);
        focus.Quieten(byPress: true);
        bool quiet = focus.IsQuiet && focus.IsByPress;
        bool again = focus.MoveTo(chain[1]);

        await Assert.That(moved && quiet).IsTrue();
        await Assert.That(again).IsFalse();

        focus.PointerLed = false;
        focus.Ring();

        await Assert.That(focus.IsQuiet || focus.IsByPress).IsFalse();

        focus.MoveTo(chain[2]);

        await Assert.That(focus.IsQuiet).IsFalse();
        await Assert.That(focus.IsIn(chain[1])).IsTrue();
        await Assert.That(focus.IsIn(chain[2])).IsTrue();
        focus.MoveTo(-1);
        await Assert.That(focus.IsIn(chain[0])).IsFalse();
    }

    [Test]
    public async Task AParkedTextIsLeftOnceTheFocusGoesElsewhere()
    {
        (KeyboardFocus focus, _, int[] chain) = Of(4);
        int text = chain[1];

        focus.Park(text);

        await Assert.That(focus.Unpark(chain[2], toMenu: true)).IsEqualTo(-1);
        await Assert.That(focus.Parked).IsEqualTo(text);
        await Assert.That(focus.Unpark(chain[3], toMenu: false)).IsEqualTo(text);
        await Assert.That(focus.Parked).IsEqualTo(-1);

        focus.Park(text);

        await Assert.That(focus.Unpark(text, toMenu: false)).IsEqualTo(-1);
        await Assert.That(focus.Parked).IsEqualTo(-1);

        focus.Park(text);
        focus.Forget(text);

        await Assert.That(focus.Parked).IsEqualTo(-1);
    }

    [Test]
    public async Task WhatHeldAnElementThatWentIsKeptOnce()
    {
        (KeyboardFocus focus, Nodes nodes, int[] chain) = Of(4);
        focus.MoveTo(chain[3]);
        nodes.Remove(chain[3]);

        focus.Leave(list: -1);
        string lost = string.Join(' ', focus.TakeLost(out bool quiet).ToArray().Select(place => place.Around));

        await Assert.That(focus.Node).IsEqualTo(-1);
        await Assert.That(lost).IsEqualTo("102 101 100");
        await Assert.That(quiet).IsTrue();
        await Assert.That(focus.TakeLost(out _).Length).IsEqualTo(0);
    }

    [Test]
    public async Task ARowThatScrollsAwayIsNotLost()
    {
        (KeyboardFocus focus, Nodes nodes, int[] chain) = Of(3);
        nodes[chain[1]].Virtual = true;
        focus.MoveTo(chain[2]);

        focus.Leave(list: chain[1]);

        await Assert.That(focus.Node).IsEqualTo(chain[1]);

        focus.HandTo(chain[2]);
        focus.Leave(list: -1);

        await Assert.That(focus.TakeLost(out _).Length).IsEqualTo(0);
    }

    [Test]
    public async Task ThoseRoundOnlyOneOfTheTwoPlacesAreTold()
    {
        (KeyboardFocus focus, Nodes nodes, int[] chain) = Of(4, 0, 2);
        int beside = nodes.Add(chain[0], 9);

        focus.MoveTo(chain[3]);
        string entered = string.Join(' ', focus.TakeChanged());
        string unmoved = string.Join(' ', focus.TakeChanged());
        focus.MoveTo(beside);
        string left = string.Join(' ', focus.TakeChanged());

        await Assert.That(entered).IsEqualTo($"{chain[2]} {chain[0]}");
        await Assert.That(unmoved).IsEqualTo("");
        await Assert.That(left).IsEqualTo($"{chain[2]}");
    }
}
