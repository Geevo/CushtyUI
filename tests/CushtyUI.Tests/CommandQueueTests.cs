using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

public class CommandQueueTests
{
    // The render loop drains once more after acquiring a drawable, and must leave a resize for the next frame: the
    // drawable keeps the size it was acquired at, so a frame laid out for the new size was drawn into it cut off, and
    // a fast drag of a window's top edge showed it so, black below, about one drag in seven (measured: 9 frames in
    // 64 drags, 1 once it waits).
    [Test]
    public async Task HoldsSaysAResizeWaitsWithoutTakingIt()
    {
        using var queue = new CommandQueue(64);
        queue.Enqueue(CompositorCommand.Create(1, 0));
        queue.Commit();
        await Assert.That(queue.Holds(CommandKind.SetViewport, queue.DrainLimit(committedOnly: true))).IsFalse();

        queue.Enqueue(CompositorCommand.Viewport(800, 600, 1, 0, 0));
        queue.Enqueue(CompositorCommand.Create(2, 0));
        queue.Commit();
        long limit = queue.DrainLimit(committedOnly: true);
        await Assert.That(queue.Holds(CommandKind.SetViewport, limit)).IsTrue();
        await Assert.That(queue.Count).IsEqualTo(3);

        queue.TryDequeue(limit, out _);
        queue.TryDequeue(limit, out _);
        await Assert.That(queue.Holds(CommandKind.SetViewport, limit)).IsFalse();
    }

    // With no window the app's thread also takes the commands, so nobody else can make room in a full ring.
    [Test]
    public async Task AFullRingIsTakenByTheThreadThatFillsIt()
    {
        const int Room = 64;
        const int Sent = 1000;
        using var queue = new CommandQueue(Room);
        List<int> taken = [];
        queue.Full = Take;
        for (int visual = 0; visual < Sent; visual++)
        {
            queue.Enqueue(CompositorCommand.Create(visual, 0));
        }

        queue.Commit();
        Take();
        await Assert.That(taken.SequenceEqual(Enumerable.Range(0, Sent))).IsTrue();
        await Assert.That(queue.Capacity).IsEqualTo(Room);

        void Take()
        {
            long limit = queue.DrainLimit();
            while (queue.TryDequeue(limit, out CompositorCommand command))
            {
                taken.Add(command.VisualId);
            }
        }
    }

    [Test]
    public async Task PreservesOrderAcrossThreadsUnderBackPressure()
    {
        using var queue = new CommandQueue(64);
        const int CommandCount = 200_000;
        var consumer = Task.Run(() =>
        {
            int expected = 0;
            while (expected < CommandCount)
            {
                if (queue.TryDequeue(out var cmd))
                {
                    if (cmd.VisualId != expected)
                    {
                        return false;
                    }

                    expected++;
                }
                else
                {
                    queue.WaitForWork(1);
                }
            }

            return true;
        });
        for (int i = 0; i < CommandCount; i++)
        {
            queue.Enqueue(CompositorCommand.Create(i, 0));
            if ((i & 31) == 0)
            {
                queue.Commit();
            }
        }

        queue.Commit();
        await Assert.That(await consumer).IsTrue();
        await Assert.That(queue.Count).IsEqualTo(0);
    }

    [Test]
    public async Task RejectsNonPowerOfTwoCapacity()
    {
        await Assert.That(() => new CommandQueue(100)).Throws<ArgumentException>();
    }

    [Test]
    public async Task ADrainStopsAtTheCommitPointItStartedFrom()
    {
        using var queue = new CommandQueue(64);
        for (int i = 0; i < 10; i++)
        {
            queue.Enqueue(CompositorCommand.Create(i + 1, 0));
        }

        queue.Commit();
        long limit = queue.DrainLimit();
        int applied = 0;
        while (queue.TryDequeue(limit, out _))
        {
            // The producer commits another batch mid-drain (faster than the consumer applies).
            if (applied++ == 3)
            {
                for (int i = 0; i < 10; i++)
                {
                    queue.Enqueue(CompositorCommand.Create(100 + i, 0));
                }

                queue.Commit();
            }
        }

        await Assert.That(applied).IsEqualTo(10);    // not 20: the new batch waits for the next frame
        await Assert.That(queue.AtCommitPoint).IsTrue();  // safe to present now
        await Assert.That(queue.InsideBatch).IsTrue();    // the old rule would have held the frame back
        limit = queue.DrainLimit();
        while (queue.TryDequeue(limit, out _))
        {
            applied++;
        }

        await Assert.That(applied).IsEqualTo(20);
        await Assert.That(queue.AtCommitPoint).IsTrue();
    }
}
