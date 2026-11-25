using GpuCs.Compositing;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Commit gating: a render frame never shows half of a batch.</summary>
public class CommandBatchTests
{
    [Test]
    public async Task NothingIsVisibleBeforeCommit()
    {
        using var queue = new CommandQueue(64);
        for (int i = 0; i < 10; i++)
        {
            queue.Enqueue(CompositorCommand.Create(i, 0));
        }

        await Assert.That(queue.TryDequeue(out _)).IsFalse();
        queue.Commit();
        int count = 0;
        while (queue.TryDequeue(out _))
        {
            count++;
        }

        await Assert.That(count).IsEqualTo(10);
        await Assert.That(queue.InsideBatch).IsFalse();
    }

#if !NO_BATCH
    [Test]
    public async Task BatchesLargerThanTheRingArePresentedWhole()
    {
        // Producer: batches of 1000 commands (ring holds 64), each followed by Commit.
        // Consumer: emulates RenderLoop — drain, and "present" only when not inside a batch.
        using var queue = new CommandQueue(64);
        const int Batch = 1000, Batches = 50;
        // Dedicated threads: the runner keeps the thread pool busy, and a starved spinning task is not the queue's
        // fault.
        var consumer = Task.Factory.StartNew(() =>
        {
            long consumed = 0;
            int frames = 0, deferred = 0;
            while (consumed < Batch * Batches)
            {
                while (queue.TryDequeue(out _))
                {
                    consumed++;
                }

                if (queue.InsideBatch)
                {
                    deferred++;
                    queue.WaitForWork(1);
                    continue;
                }

                if (consumed % Batch != 0)
                {
                    return (false, frames, deferred); // would have shown a partial batch
                }

                frames++;
                queue.WaitForWork(1);
            }

            return (true, frames, deferred);
        }, TaskCreationOptions.LongRunning);
        var producer = Task.Factory.StartNew(() =>
        {
            for (int batch = 0; batch < Batches; batch++)
            {
                for (int i = 0; i < Batch; i++)
                {
                    queue.Enqueue(CompositorCommand.Create(i, 0));
                }

                queue.Commit();
            }
        }, TaskCreationOptions.LongRunning);
        // Bounded: a slow drain under back-pressure (one slot per wake-up) fails here instead of hanging.
        await producer.WaitAsync(TimeSpan.FromSeconds(20));
        var (whole, frames, deferred) = await consumer.WaitAsync(TimeSpan.FromSeconds(20));
        await Assert.That(whole).IsTrue();
        await Assert.That(frames).IsGreaterThan(0);
        await Assert.That(deferred).IsGreaterThan(0); // backpressure did split batches across drains
    }

#endif

    [Test]
    public async Task ABatchCommittedAfterAPartialDrainStillCountsAsInside()
    {
        // Regression: the consumer drained part of an overflowing batch, then the producer committed it.
        // head (2) < committed (6) is still mid-batch; presenting there would show a partial batch.
        using var queue = new CommandQueue(4);
        var producer = new Thread(() =>
        {
            for (int i = 0; i < 6; i++)
            {
                queue.Enqueue(CompositorCommand.Create(i, 0));
            }
        });
        producer.Start();
        int taken = 0;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (taken < 2 && DateTime.UtcNow < deadline)
        {
            if (queue.TryDequeue(out _))
            {
                taken++; // only possible once the producer blocks on the full ring
            }
            else
            {
                Thread.Yield();
            }
        }

        producer.Join();
        await Assert.That(taken).IsEqualTo(2);
        await Assert.That(queue.InsideBatch).IsTrue();
        queue.Commit(); // the producer thread has finished; commit its batch on its behalf
        await Assert.That(queue.InsideBatch).IsTrue();
        while (queue.TryDequeue(out _))
        {
            taken++;
        }

        await Assert.That(taken).IsEqualTo(6);
        await Assert.That(queue.InsideBatch).IsFalse();
    }

    [Test]
    public async Task CommittedOnlyDrainNeverEntersABatch()
    {
        using var queue = new CommandQueue(64);
        for (int i = 0; i < 5; i++)
        {
            queue.Enqueue(CompositorCommand.Create(i, 0));
        }

        queue.Commit();
        for (int i = 0; i < 5; i++)
        {
            queue.Enqueue(CompositorCommand.Create(i, 0)); // uncommitted
        }

        int count = 0;
        while (queue.TryDequeue(out _, committedOnly: true))
        {
            count++;
        }

        await Assert.That(count).IsEqualTo(5);
        await Assert.That(queue.InsideBatch).IsFalse();
    }
}
