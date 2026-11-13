using System.Runtime;

namespace GpuCs.Tests;

/// <summary>
/// Wraps an allocation measurement in a no-GC region. A GC triggered meanwhile by another thread (the
/// test runner's own background work) can skew <see cref="GC.GetAllocatedBytesForCurrentThread"/> by part of
/// an allocation context; with no GC the count is exact, and any real allocation still shows up.
/// </summary>
internal readonly struct NoGc : IDisposable
{
    private readonly bool _started;

    private NoGc(bool started) => _started = started;

    public static NoGc Region() => new(GC.TryStartNoGCRegion(64L << 20));

    public void Dispose()
    {
        if (_started && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
    }
}

/// <summary>
/// Allocation assertions, checked under NativeAOT only (the AOT test build), which is what ships. Under the
/// JIT, tiered compilation can allocate when it promotes a method, at a time that depends on what else is
/// running, so a JIT count says nothing about the code under test. The tests still run their code there.
/// </summary>
internal static class Allocations
{
    /// <summary>
    /// True under NativeAOT, where nothing is ever JIT-compiled. Not <c>RuntimeFeature.IsDynamicCodeSupported</c>:
    /// <c>PublishAot</c> switches that off for JIT runs of this project too.
    /// </summary>
    public static bool Measured { get; } = System.Runtime.JitInfo.GetCompiledMethodCount() == 0;

    public static async Task AssertNone(long bytes)
    {
        if (Measured) await Assert.That(bytes).IsEqualTo(0L);
    }

    public static async Task AssertExactly(long bytes, long expected)
    {
        if (Measured) await Assert.That(bytes).IsEqualTo(expected);
    }
}
