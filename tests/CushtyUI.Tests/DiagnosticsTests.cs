using System.Text;
using CushtyUI.Diagnostics;

namespace CushtyUI.Tests;

public class DiagnosticsTests
{
    [Test]
    [NotInParallel] // allocation counters
    public async Task TheLiveStatsLineFormatsNumbersWithoutAllocating()
    {
        var sb = new StringBuilder(512);
        var percentiles = new Percentiles(10, 0.4567, 1.5, 2.25, 13.0);
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            sb.Clear();
            long before = GC.GetAllocatedBytesForCurrentThread();
            sb.Append("[frames] ").AppendNumber(183L, null, 4)
                .Append(" in ").AppendNumber(1.0012, "F2", 5)
                .Append(" | cpu ");
            percentiles.AppendTo(sb);
            sb.Append(" | gen0 +").AppendNumber(0);
            if (i > 0)
            {
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        await Allocations.AssertNone(allocated);
        await Assert.That(sb.ToString())
            .IsEqualTo("[frames]  183 in  1.00 | cpu p50 0.46 p95 1.50 p99 2.25 max 13.00 | gen0 +0");
        await Assert.That(percentiles.ToString()).IsEqualTo("p50 0.46 p95 1.50 p99 2.25 max 13.00");
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task PercentilesMatchASortedCopyAndAllocateNothing()
    {
        var samples = new SampleWindow(1000);
        var rng = new Random(7);
        var copy = new double[1000];
        for (int i = 0; i < 1000; i++)
        {
            samples.Add(copy[i] = rng.NextDouble() * 10);
        }

        Array.Sort(copy);
        samples.Compute();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Percentiles percentiles = samples.Compute();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Allocations.AssertNone(allocated);
        await Assert.That(percentiles.P50).IsEqualTo(copy[499]);
        await Assert.That(percentiles.P95).IsEqualTo(copy[949]);
        await Assert.That(percentiles.P99).IsEqualTo(copy[989]);
        await Assert.That(percentiles.Max).IsEqualTo(copy[999]);
    }
}
