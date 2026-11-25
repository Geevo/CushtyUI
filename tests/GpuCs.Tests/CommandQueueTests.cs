using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

public class CommandQueueTests
{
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
