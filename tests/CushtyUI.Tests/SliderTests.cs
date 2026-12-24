using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>Sliders: the pointer, keys and step, and moves sent at most once a presented frame.</summary>
public class SliderTests
{
    // A step that doesn't land on the end made it unreachable: 0 to 10 in threes stopped at 9 on End and past the
    // end. The end is a value too, taken when nearer than the last step.
    [Test]
    [Arguments(10f, 10f)]
    [Arguments(40f, 10f)]
    [Arguments(9.6f, 10f)]
    [Arguments(9.4f, 9f)]
    [Arguments(5f, 6f)]
    [Arguments(0f, 0f)]
    public async Task ASteppedSlidersEndCanBeReached(float wanted, float value)
    {
        var slider = new SliderState(0, 10, 0, step: 3);
        slider.Set(wanted);
        await Assert.That(slider.Value).IsEqualTo(value);
    }

    [Test, NotInParallel] // allocation counters
    public async Task ASliderFollowsThePointerAndKeysAndSnapsToItsStep()
    {
        var tree = new ElementTree<Msg>(new CompositorSink());
        var ui = new Ui<Msg>();
        var volume = new SliderState(0, 100, 50, step: 1);
        void Describe()
        {
            ui.Reset(400, 300);
            ui.Root.Pad(10).AlignItems(Align.Start);
            ui.Slider(volume, Msg.Toggle).Id(1).Width(216);
        }

        Describe();
        tree.Update(ui, 0);
        int slider = ControlFixtures.Child(tree, 1);
        // The knob's centre travels 200 px, from x = 18 to x = 218.
        await Assert.That(tree.LayoutRect(tree.ChildAt(slider, 1)).X).IsEqualTo(110f);

        await Assert.That(tree.SliderPointerDown(tree.ChildAt(slider, 2), 118, 0, out bool changed, out Msg message))
            .IsTrue();
        await Assert.That(changed).IsFalse(); // already 50
        await Assert.That(tree.FocusedVisualId).IsEqualTo(slider);
        await Assert.That(tree.SliderPointerMove(68.4f, out changed, out message)).IsTrue();
        await Assert.That(changed).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Toggle);
        await Assert.That(volume.Value).IsEqualTo(25f);
        Describe();
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(tree.ChildAt(slider, 1)).X).IsEqualTo(60f);

        tree.SliderPointerMove(500, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(100f);
        tree.SliderPointerMove(-500, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(0f);
        await Assert.That(tree.SliderPointerUp()).IsTrue();
        await Assert.That(tree.SliderPointerMove(100, out _, out _)).IsFalse();

        await Assert.That(tree.SliderKey(Keys.Right, out changed, out _)).IsTrue();
        await Assert.That(volume.Value).IsEqualTo(1f);
        tree.SliderKey(Keys.PageUp, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(11f);
        tree.SliderKey(Keys.End, out _, out _);
        await Assert.That(volume.Value).IsEqualTo(100f);
        await Assert.That(tree.SliderKey(Keys.Right, out changed, out _)).IsTrue();
        await Assert.That(changed).IsFalse(); // already at the end
        await Assert.That(tree.SliderKey(Keys.Tab, out _, out _)).IsFalse();

        // Dragging allocates nothing.
        tree.SliderPointerDown(slider, 20, 0, out _, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            tree.SliderPointerMove(18 + i % 200, out _, out _);
        }

        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    public async Task SliderMovesAreDeliveredAtMostOncePerPresentedFrameAndOnRelease()
    {
        var (host, app) = ControlFixtures.Start();
        RectF slider = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 1));
        float y = slider.Y + slider.Height / 2;

        host.Send(app, PlatformEventKind.PointerDown, 18, y); // at 0 already: no message
        host.Frame();
        await Assert.That(app.AppTree.DraggingSlider).IsTrue();
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(0);

        // Eight moves in one batch: one message and one render, for the last position.
        int renders = app.RenderStats.RenderCount;
        for (int move = 1; move <= 8; move++)
        {
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = 18 + move * 10, Y = y });
        }

        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(1);
        await Assert.That(app.Volume.Value).IsEqualTo(40f);

        // More moves before the next present: held back, and a wake-up is requested.
        host.Send(app, PlatformEventKind.PointerMove, 118, y);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsTrue();
        host.Frame();
        app.OnEventsHandled(host.Ui); // the wake-up
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 2);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(2);

        // A move then the release in the same frame: the final value goes at once, then the release.
        app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = 168, Y = y });
        app.OnEvent(host.Ui,
            new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = 168, Y = y });
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(4);
        await Assert.That(app.Volume.Value).IsEqualTo(75f);
        await Assert.That(app.AppTree.DraggingSlider).IsFalse();
    }

    // Letting go sent nothing, so a page had no moment to save at but each step of the drag.
    [Test]
    public async Task ASliderMovedRunsItsCommandAsItIsLetGo()
    {
        var (host, app) = ControlFixtures.Start();
        RectF slider = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 1));
        float y = slider.Y + slider.Height / 2;
        host.Send(app, PlatformEventKind.PointerDown, 118, y); // to the middle
        host.Frame();
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(1);
        await Assert.That(app.Volume.Held).IsTrue();
        host.Send(app, PlatformEventKind.PointerUp, 118, y);
        host.Frame();
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(2);
        await Assert.That(app.Volume.Held).IsFalse();

        // Pressed where it is already and let go: nothing changed, so nothing is said.
        host.Send(app, PlatformEventKind.PointerDown, 118, y);
        host.Send(app, PlatformEventKind.PointerUp, 118, y);
        host.Frame();
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(2);
    }

    [Test]
    public async Task AHeldBackSliderMoveGoesOutWhenTheRenderThreadIsIdleInsteadOfPresenting()
    {
        // A flush that changes nothing on screen produces no present. The held-back move must still go
        // out once the render thread says it is idle; waiting for a present left the two threads waking
        // each other ~120,000 times a second with the move never applied (seen after a display-scale change).
        var (host, app) = ControlFixtures.Start();
        RectF slider = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 1));
        float y = slider.Y + slider.Height / 2;
        host.Send(app, PlatformEventKind.PointerDown, 18, y);
        host.Frame();
        host.Send(app, PlatformEventKind.PointerMove, 68, y);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(1);

        host.Send(app, PlatformEventKind.PointerMove, 118, y); // no present since the last flush: held back
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(1);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsTrue();
        host.Snapshot.MarkCaughtUp(); // the render thread's answer when it has nothing to present
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.Received[(int)Msg.None]).IsEqualTo(2);
        await Assert.That(app.Volume.Value).IsEqualTo(50f);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsFalse(); // flushed, not re-requested
    }
}
