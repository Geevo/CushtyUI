using GpuCs.Compositing;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Render-side storage grows only on a new high-water mark, and says so.</summary>
public class CapacityGrowthTests
{
    private static void Build(SceneT scene, int quads)
    {
        scene.Clear();
        for (int i = 0; i < quads; i++)
        {
            scene.AddQuad();
        }
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task SceneGrowsOnceForANewHighWaterMarkAndNeverAgain()
    {
        var scene = new SceneT();
        Build(scene, 2000);
        int growths = scene.Growths;
        await Assert.That(scene.Capacity).IsGreaterThanOrEqualTo(2000);

        // What a bigger window does: one frame over the old maximum (the Inbox case, 3,013 quads).
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Build(scene, 3013);
            long grown = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That(scene.Growths).IsEqualTo(growths + 1);
            await Assert.That(scene.Capacity).IsGreaterThanOrEqualTo(3013);
            await Assert.That(grown).IsGreaterThan(0);

            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++)
            {
                Build(scene, 1000 + i * 60); // anything up to the new maximum
            }

            long after = GC.GetAllocatedBytesForCurrentThread() - before;
            await Allocations.AssertNone(after);
            await Assert.That(scene.Growths).IsEqualTo(growths + 1);
        }
    }
}
