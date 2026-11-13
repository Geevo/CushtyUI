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
