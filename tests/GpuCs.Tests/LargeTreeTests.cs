using System.Globalization;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using static GpuCs.Tests.RandomTreeTests;
using Node = GpuCs.Tests.RandomTreeTests.Node;

namespace GpuCs.Tests;

// Pages of thousands of elements from the random tree's maker: a frame where nothing changed lays out nothing, one
// where a word changed lays out its way to the root, and a page costs the same an element at any size, wide or deep.
// Each frame's figures go to the test's output: on this machine, 10,000 elements take about 5 ms a frame where
// nothing changed, about 2 ms the page's own Render and 3 ms the tree matching it to what it had.
[NotInParallel]
public class LargeTreeTests
{
    private const int Elements = 10_000;

    [Test, NotInParallel] // allocation counters
    public async Task ATenThousandElementPageLaysOutOnlyWhatChanged()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 1280, Height = 800, Fonts = fonts };
        var maker = new Maker(21);
        Node root = maker.Page(Elements, 760);
        var app = new RandomTreeTests.TreeApp { Top = root.Copy() };
        using var host = new HeadlessHost(app, options);
        host.Settle();

        Frame same = Fastest(app, host, () => app.Show(root.Copy()));
        Node leaf = Deepest(root, out int depth);
        int word = 0;
        Frame text = Fastest(app, host, () =>
        {
            leaf.Text = word++ % 2 == 0 ? "one" : "two";
            app.Show(root.Copy());
        });
        Frame moved = Fastest(app, host, () =>
        {
            for (int i = 0; i < 3; i++)
            {
                maker.Change(root);
            }

            app.Show(root.Copy());
        });
        TestContext.Current?.OutputWriter.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{app.Tree.NodeCount:N0} elements\nnothing changed: {same}\na word changed: {text}"));
        TestContext.Current?.OutputWriter.WriteLine($"three changes: {moved}");

        await Assert.That(app.Tree.NodeCount).IsGreaterThan(Elements);
        await Assert.That(same.Measured + same.Arranged).IsEqualTo(0);
        // The word's text, then each box round it to the page's root and the window's: its width can change theirs.
        await Assert.That(text.Measured).IsLessThanOrEqualTo(depth + 2);
        await Assert.That(moved.Measured).IsLessThan(200);
        await Allocations.AssertNone(same.Bytes + text.Bytes);
    }

    [Test]
    public async Task APageCostsTheSameAnElementAtAnySize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 1280, Height = 800, Fonts = fonts };
        double largeWide = 0, smallWide = 1, largeDeep = 0, smallDeep = 1;
        string seen = "";
        // The suite runs beside other tests, which can take the CPU from one size and not the other: a ratio past the
        // bound is measured again, up to three times.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            smallWide = PerElement(new Maker(21).Page(Elements / 4, 760), options, out string smallSeen);
            largeWide = PerElement(new Maker(21).Page(Elements, 760), options, out string largeSeen);
            string shallowSeen = "", deepSeen = "";
            smallDeep = OnBigStack(() => PerElement(Chain(500), options, out shallowSeen));
            largeDeep = OnBigStack(() => PerElement(Chain(2000), options, out deepSeen));
            seen = $"{smallSeen}\n{largeSeen}\n{shallowSeen}\n{deepSeen}";
            TestContext.Current?.OutputWriter.WriteLine(seen);
            if (largeWide / smallWide < 2.5 && largeDeep / smallDeep < 2.5)
            {
                break;
            }
        }

        // An update that walked siblings or ancestors for each element would take four times as long an element at
        // four times the size. The cache takes some: 10,000 elements are about 25 MB of nodes and descriptions.
        await Assert.That(largeWide / smallWide).IsLessThan(2.5).Because(seen);
        await Assert.That(largeDeep / smallDeep).IsLessThan(2.5).Because(seen);
    }

    // A thread's stack is 8 MB on Linux and 1 MB on Windows, which 2,000 levels of Reconcile overflow: the chains run
    // on a thread of their own, as the desktop host runs a Windows app's loop on one with 16 MB.
    private static T OnBigStack<T>(Func<T> work)
    {
        T result = default!;
        Exception? failed = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = work();
                }
                catch (Exception error)
                {
                    failed = error;
                }
            },
            64 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (failed != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
        }

        return result;
    }

    // Columns and rows each inside the one before, down to a word: an app's own Render recurses as deep, and a
    // control's call takes its stack too, so a few thousand levels is past what an app can describe.
    private static Node Chain(int levels)
    {
        var root = new Node { Id = 1, Kind = NodeKind.Column };
        Node parent = root;
        for (int level = 0; level < levels; level++)
        {
            var child = new Node { Id = level + 2, Kind = level % 2 == 0 ? NodeKind.Row : NodeKind.Column };
            parent.Children.Add(child);
            parent = child;
        }

        parent.Children.Add(new Node { Id = levels + 2, Kind = NodeKind.Text, Text = "deep" });
        return root;
    }

    // What a frame where nothing changed takes an element, in nanoseconds.
    private static double PerElement(Node root, HeadlessOptions options, out string seen)
    {
        var app = new RandomTreeTests.TreeApp { Top = root.Copy() };
        using var host = new HeadlessHost(app, options);
        host.Settle();
        Frame same = Fastest(app, host, () => app.Show(root.Copy()));
        double perElement = same.Ms * 1e6 / app.Tree.NodeCount;
        seen = string.Create(
            CultureInfo.InvariantCulture, $"{app.Tree.NodeCount:N0} elements: {same}, {perElement:0} ns an element");
        return perElement;
    }

    private readonly record struct Frame(double Ms, int Measured, int Arranged, long Bytes)
    {
        public override string ToString() => string.Create(
            CultureInfo.InvariantCulture,
            $"{Ms:0.00} ms, {Measured:N0} measured, {Arranged:N0} arranged, {Bytes:N0} B");
    }

    // The fastest of enough frames for the JIT to have compiled the update at its last tier.
    private static Frame Fastest(RandomTreeTests.TreeApp app, HeadlessHost host, Action change)
    {
        const int Runs = 40;
        Frame best = new(double.MaxValue, 0, 0, 0);
        for (int run = 0; run < Runs; run++)
        {
            change();
            host.Pump();
            host.Settle();
            var frame = new Frame(
                app.RenderStats.LastUpdateMs, app.Tree.LastMeasured, app.Tree.LastArranged,
                app.RenderStats.LastUpdateAllocatedBytes);
            if (frame.Ms < best.Ms)
            {
                best = frame;
            }
        }

        return best;
    }

    private static Node Deepest(Node root, out int depth)
    {
        Node deepest = root;
        int deepestLevel = -1;
        Walk(root, 0);
        depth = deepestLevel;
        return deepest;

        void Walk(Node node, int level)
        {
            if (node.Kind == NodeKind.Text && level > deepestLevel)
            {
                deepest = node;
                deepestLevel = level;
            }

            foreach (Node child in node.Children)
            {
                Walk(child, level + 1);
            }
        }
    }
}
