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
        using var q = new CommandQueue(64);
        const int N = 200_000;
        var consumer = Task.Run(() =>
        {
            int expected = 0;
            while (expected < N)
            {
                if (q.TryDequeue(out var cmd))
                {
                    if (cmd.VisualId != expected) return false;
                    expected++;
                }
                else q.WaitForWork(1);
            }
            return true;
        });
        for (int i = 0; i < N; i++)
        {
            q.Enqueue(CompositorCommand.Create(i, 0));
            if ((i & 31) == 0) q.Commit();
        }
        q.Commit();
        await Assert.That(await consumer).IsTrue();
        await Assert.That(q.Count).IsEqualTo(0);
    }

    [Test]
    public async Task RejectsNonPowerOfTwoCapacity()
    {
        await Assert.That(() => new CommandQueue(100)).Throws<ArgumentException>();
    }

    [Test]
    public async Task ADrainStopsAtTheCommitPointItStartedFrom()
    {
        using var q = new CommandQueue(64);
        for (int i = 0; i < 10; i++) q.Enqueue(CompositorCommand.Create(i + 1, 0));
        q.Commit();
        long limit = q.DrainLimit();
        int applied = 0;
        while (q.TryDequeue(limit, out _))
        {
            // The producer commits another batch mid-drain (faster than the consumer applies).
            if (applied++ == 3) { for (int i = 0; i < 10; i++) q.Enqueue(CompositorCommand.Create(100 + i, 0)); q.Commit(); }
        }
        await Assert.That(applied).IsEqualTo(10);    // not 20: the new batch waits for the next frame
        await Assert.That(q.AtCommitPoint).IsTrue();  // safe to present now
        await Assert.That(q.InsideBatch).IsTrue();    // the old rule would have held the frame back
        limit = q.DrainLimit();
        while (q.TryDequeue(limit, out _)) applied++;
        await Assert.That(applied).IsEqualTo(20);
        await Assert.That(q.AtCommitPoint).IsTrue();
    }
}
