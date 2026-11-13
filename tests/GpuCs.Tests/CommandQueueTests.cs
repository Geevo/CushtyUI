using GpuCs.Compositing;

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
}
