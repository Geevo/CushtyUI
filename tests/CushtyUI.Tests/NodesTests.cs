namespace CushtyUI.Tests;

/// <summary>The list of a tree's elements, by itself: which there are, which is in which, and finding one.</summary>
public class NodesTests
{
    private const long Morph = 7;

    // A root with two children, the first with two of its own.
    private static (Nodes Nodes, int Root, int First, int Inner, int Last, int Second) Family()
    {
        var nodes = new Nodes();
        int root = nodes.Add(-1, 0);
        int first = nodes.Add(root, 1);
        int inner = nodes.Add(first, 1);
        int last = nodes.Add(first, 2);
        int second = nodes.Add(root, 2);
        nodes[root].FirstChild = first;
        nodes[first].NextSibling = second;
        nodes[first].FirstChild = inner;
        nodes[inner].NextSibling = last;
        return (nodes, root, first, inner, last, second);
    }

    [Test]
    public async Task TheyAreWalkedInTheOrderOfThePage()
    {
        (Nodes nodes, int root, int first, int inner, int last, int second) = Family();

        var order = new List<int>();
        for (int node = root; node >= 0; node = nodes.Next(node))
        {
            order.Add(node);
        }

        await Assert.That(order.SequenceEqual([root, first, inner, last, second])).IsTrue();
        await Assert.That(nodes.NextOutside(first)).IsEqualTo(second);
        await Assert.That(nodes.NextOutside(root)).IsEqualTo(-1);
        await Assert.That(nodes.LastInSubtree(first)).IsEqualTo(last);
        await Assert.That(nodes.IsInside(last, root)).IsTrue();
        await Assert.That(nodes.IsInside(second, first)).IsFalse();
    }

    [Test]
    public async Task ARemovedOneIsNotFoundAndItsPlaceIsTakenAgain()
    {
        (Nodes nodes, int root, _, _, _, int second) = Family();
        uint made = nodes[second].Made;

        nodes.Remove(second);

        await Assert.That(nodes.Count).IsEqualTo(4);
        await Assert.That(nodes.Find(root, 2)).IsEqualTo(-1);
        await Assert.That(nodes.OfVisual(second + 1)).IsEqualTo(-1);

        int other = nodes.Add(root, 3);

        await Assert.That(other).IsEqualTo(second);
        await Assert.That(nodes[other].Made).IsNotEqualTo(made);
        await Assert.That(nodes.Find(root, 3)).IsEqualTo(other);
    }

    [Test]
    public async Task OneThatGoesLateLeavesItsKeyToTheOneThatTookIt()
    {
        var nodes = new Nodes();
        int root = nodes.Add(-1, 0);
        int old = nodes.Add(root, Morph);
        nodes.ForgetKey(old);
        int replacement = nodes.Add(root, Morph);

        nodes.Remove(old);

        await Assert.That(nodes.Find(root, Morph)).IsEqualTo(replacement);
    }

    [Test]
    public async Task RoomIsMadeOnceForThoseExpected()
    {
        const int Many = 5_000;
        var nodes = new Nodes();
        int root = nodes.Add(-1, 0);

        await Assert.That(nodes.Expect(Many)).IsTrue();
        object made = nodes.Array;
        for (int key = 1; key < Many; key++)
        {
            nodes.Add(root, key);
        }

        await Assert.That(ReferenceEquals(nodes.Array, made)).IsTrue();
        await Assert.That(nodes.Expect(Many)).IsFalse();
        await Assert.That(nodes.Find(root, Many - 1)).IsEqualTo(Many - 1);
    }

    // A chat or a log: an array sized to each new length would be copied at every few lines.
    [Test]
    public async Task ThoseThatComeAFewAtATimeStillDoubleTheRoom()
    {
        const int Many = 5_000;
        const int Few = 3;
        var nodes = new Nodes();
        int grown = 0;
        for (int count = Few; count <= Many; count += Few)
        {
            grown += nodes.Expect(count) ? 1 : 0;
        }

        await Assert.That(grown).IsLessThanOrEqualTo(5);
    }

    [Test]
    public async Task ATrimKeepsTheLivingAndForgetsThePlacesPastThem()
    {
        const int Many = 5_000;
        var nodes = new Nodes();
        int root = nodes.Add(-1, 0);
        for (int key = 1; key <= Many; key++)
        {
            nodes.Add(root, key);
        }

        int grown = nodes.Capacity;
        for (int node = nodes.HighWater - 1; node > 1; node--)
        {
            nodes.Remove(node);
        }

        nodes.Trim();

        await Assert.That(nodes.Capacity).IsLessThan(grown);
        await Assert.That(nodes.HighWater).IsEqualTo(2);
        await Assert.That(nodes.Find(root, 1)).IsEqualTo(1);
        await Assert.That(nodes.Add(root, Many)).IsEqualTo(2);
    }
}
