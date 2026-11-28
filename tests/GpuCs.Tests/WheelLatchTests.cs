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

    private static readonly WheelState PageWheel = new();

    // A page 200 px tall that scrolls, with a popup opened in it (made in the page, drawn over it). With
    // pageTakesWheel, the page takes the wheel itself, as a map or a terminal does.
    private static void RenderPopup(Ui<Msg> ui, bool popupOpen, bool pageTakesWheel)
    {
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        Element<Msg> page = ui.Column().Key(1).Size(200, 200).Scroll();
        if (pageTakesWheel)
        {
            page.OnWheel(PageWheel, Msg.Inner);
        }

        using (page.Begin())
        {
            for (int i = 0; i < 30; i++)
            {
                ui.Box().Key(100 + i).Height(20).Fill(ColorF.White);
            }

            if (popupOpen)
            {
                using (ui.Column().Key(2).Size(100, 30).Absolute(20, 60).Begin())
                {
                    using (ui.Popup(key: 1).OnDismiss(Msg.Toggle).Begin())
                    {
                        ui.Box().Key(1).Size(80, 20).Fill(ColorF.White);
                    }
                }
            }
        }
    }

    private static int PopupBox(ElementTree<Msg> tree, int page) =>
        tree.FindChild(tree.FindChild(tree.FindChild(page, 2), 1), 1);

    // The latch held while the pointer was in the page, and a popup made in the page is in it: a run begun on the page
    // went on scrolling it from over a popup opened mid-run, and the popup went with the page.
    [Test]
    public async Task ARunBegunOnThePageDoesntScrollItFromOverAPopupOpenedInIt()
    {
        var (tree, ui, sink) = ScrollChainAndHoverTests.Make();
        RenderPopup(ui, popupOpen: false, pageTakesWheel: false);
        tree.Update(ui, 0);
        int page = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        tree.Wheel(tree.FindChild(page, 104), 0, Step, 0);

        RenderPopup(ui, popupOpen: true, pageTakesWheel: false);
        tree.Update(ui, 0.05);
        int popupBox = PopupBox(tree, page);
        await Assert.That(popupBox).IsGreaterThan(0);
        tree.Wheel(popupBox, 0, Step, 0.1);
        tree.Wheel(popupBox, 0, Step, 0.15);
        Settle(sink.Compositor, 0.6);
        await Assert.That(sink.Compositor.GetScrollOffset(page, 0.6).Y).IsEqualTo(Step);
    }

    // The search for an element that takes the wheel went up from the popup to the page that made it: the page's own
    // OnWheel took a wheel over the popup.
    [Test]
    public async Task APagesOwnWheelDoesntTakeAWheelOverAPopupOpenedInIt()
    {
        var (tree, ui, _) = ScrollChainAndHoverTests.Make();
        RenderPopup(ui, popupOpen: true, pageTakesWheel: true);
        tree.Update(ui, 0);
        int page = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int popupBox = PopupBox(tree, page);
        await Assert.That(popupBox).IsGreaterThan(0);
        bool took = tree.ElementWheel(popupBox, 40, 70, 0, Step, KeyModifiers.None, 0, out _, out _);
        await Assert.That(took).IsFalse();
        int pageRow = tree.FindChild(page, 104);
        await Assert.That(tree.ElementWheel(pageRow, 10, 10, 0, Step, KeyModifiers.None, 1, out _, out _)).IsTrue();
    }

    // A popup in a page that scrolls down, holding a strip that scrolls only sideways (tabs).
    private static void RenderStripInPopup(Ui<Msg> ui)
    {
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
        {
            for (int i = 0; i < 30; i++)
            {
                ui.Box().Key(100 + i).Height(20).Fill(ColorF.White);
            }

            using (ui.Column().Key(2).Size(100, 30).Absolute(20, 60).Begin())
            {
                using (ui.Popup(key: 1).OnDismiss(Msg.Toggle).Begin())
                {
                    using (ui.Row().Key(1).Size(100, 20).Scroll(ScrollMode.Horizontal).Begin())
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            ui.Box().Key(i).Size(40, 20).Shrink(false).Fill(ColorF.White);
                        }
                    }
                }
            }
        }
    }

    // A plain wheel turns sideways over a strip with nothing round it that scrolls down, and the page round the popup
    // was counted though the wheel stops at the popup's edge: the strip took neither the turn nor the page's scroll.
    [Test]
    public async Task APlainWheelScrollsAStripInAPopupOverAPageThatScrollsDown()
    {
        var (tree, ui, sink) = ScrollChainAndHoverTests.Make();
        RenderStripInPopup(ui);
        tree.Update(ui, 0);
        int page = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int strip = tree.FindChild(tree.FindChild(tree.FindChild(page, 2), 1), 1);
        tree.Wheel(tree.FindChild(strip, 2), 0, Step, 0);
        Settle(sink.Compositor, 0.6);
        await Assert.That(sink.Compositor.GetScrollOffset(strip, 0.6).X).IsEqualTo(Step);
        await Assert.That(sink.Compositor.GetScrollOffset(page, 0.6).Y).IsEqualTo(0f);
    }
}
