using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>
/// A run of wheel events stays on the scroller it began on until it rests, so a fling down a page isn't caught by a
/// list inside it that the fling brings under the pointer.
/// </summary>
public class WheelLatchTests
{
    private const float Step = 40;
    private static readonly WheelState MapWheel = new();

    // A page 200 px tall: 5 rows, a list 100 px tall of 10 rows, 20 more rows. Beside it, a panel that scrolls too.
    private static void Render(Ui<Msg> ui)
    {
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start).Direction(Axis.Row);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
        {
            for (int i = 0; i < 5; i++)
            {
                ui.Box().Key(100 + i).Height(20).Fill(ColorF.White);
            }

            using (ui.Column().Key(1).Size(200, 100).Scroll().Begin())
            {
                for (int i = 0; i < 10; i++)
                {
                    ui.Box().Key(i).Height(20).Fill(ColorF.White);
                }
            }

            ui.Box().Key(3).Height(60).Fill(ColorF.White).OnWheel(MapWheel, Msg.Inner); // a map: takes the wheel
            for (int i = 0; i < 20; i++)
            {
                ui.Box().Key(200 + i).Height(20).Fill(ColorF.White);
            }
        }

        using (ui.Column().Key(2).Size(150, 100).Scroll().Begin())
        {
            for (int i = 0; i < 10; i++)
            {
                ui.Box().Key(i).Height(20).Fill(ColorF.White);
            }
        }
    }

    private static void Settle(Compositor compositor, double until)
    {
        var scene = new SceneT();
        for (double time = 0; time <= until; time += 1 / 240.0)
        {
            compositor.Tick(time);
            compositor.BuildScene(scene, time);
        }
    }

    // The page's wheel brought the list under the pointer after its first event: the list caught the rest of the
    // fling and the page stopped, 80 px of 120 going to the list.
    [Test]
    public async Task AFlingStaysOnThePageAsAListInsideItPassesUnderThePointer()
    {
        var (tree, ui, sink) = ScrollChainAndHoverTests.Make();
        Render(ui);
        tree.Update(ui, 0);
        int page = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int list = tree.FindChild(page, 1);
        int pageRow = tree.FindChild(page, 104);
        int listRow = tree.FindChild(list, 2);

        tree.Wheel(pageRow, 0, Step, 0);
        tree.Wheel(listRow, 0, Step, 0.05); // the list is under the pointer now
        tree.Wheel(listRow, 0, Step, 0.10);
        Settle(sink.Compositor, 0.6);
        await Assert.That(sink.Compositor.GetScrollOffset(list, 0.6).Y).IsEqualTo(0f);
        await Assert.That(sink.Compositor.GetScrollOffset(page, 0.6).Y).IsEqualTo(3 * Step);

        // After half a second's rest a new run starts where the pointer is: on the list.
        tree.Wheel(listRow, 0, Step, 0.65);
        Settle(sink.Compositor, 1.5);
        await Assert.That(sink.Compositor.GetScrollOffset(list, 1.5).Y).IsEqualTo(Step);
        await Assert.That(sink.Compositor.GetScrollOffset(page, 1.5).Y).IsEqualTo(3 * Step);
    }

    // A map inside the page that takes the wheel itself: the fling goes past it, and a run that starts on it is its.
    [Test]
    public async Task AFlingGoesPastAnElementThatTakesTheWheelItself()
    {
        var (tree, ui, _) = ScrollChainAndHoverTests.Make();
        Render(ui);
        tree.Update(ui, 0);
        int page = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int map = tree.FindChild(page, 3);

        tree.Wheel(tree.FindChild(page, 104), 0, Step, 0);
        bool took = tree.ElementWheel(map, 10, 10, 0, Step, KeyModifiers.None, 0.05, out _, out _);
        await Assert.That(took).IsFalse();
        await Assert.That(tree.ElementWheel(map, 10, 10, 0, Step, KeyModifiers.None, 0.6, out _, out _)).IsTrue();
    }

    // The latch holds only while the pointer stays in what it latched: moved to another scroller mid-run, the wheel
    // scrolls that one at once.
    [Test]
    public async Task APointerMovedOutOfTheLatchedScrollerScrollsWhereItIs()
    {
        var (tree, ui, sink) = ScrollChainAndHoverTests.Make();
        Render(ui);
        tree.Update(ui, 0);
        int page = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int panel = tree.FindChild(ElementTree<Msg>.RootVisualId, 2);

        tree.Wheel(tree.FindChild(page, 104), 0, Step, 0);
        tree.Wheel(tree.FindChild(panel, 1), 0, Step, 0.05);
        Settle(sink.Compositor, 0.6);
        await Assert.That(sink.Compositor.GetScrollOffset(page, 0.6).Y).IsEqualTo(Step);
        await Assert.That(sink.Compositor.GetScrollOffset(panel, 0.6).Y).IsEqualTo(Step);
    }
}
