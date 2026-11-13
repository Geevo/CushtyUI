namespace GpuCs.Diagnostics;

/// <summary>Percentile summary of a window of samples (milliseconds unless noted).</summary>
public readonly record struct Percentiles(int Count, double P50, double P95, double P99, double Max)
{
    public override string ToString() => Count == 0
        ? "n/a"
        : $"p50 {P50:F2} p95 {P95:F2} p99 {P99:F2} max {Max:F2}";
}

/// <summary>A fixed-capacity sample window with allocation-free percentile queries.</summary>
public sealed class SampleWindow(int capacity = 4096)
{
    private readonly double[] _samples = new double[capacity];
    private readonly double[] _scratch = new double[capacity];
    private int _count;
    private int _next;

    public int Count => _count;

    public void Add(double value)
    {
        _samples[_next] = value;
        _next = (_next + 1) % _samples.Length;
        if (_count < _samples.Length) _count++;
    }

    public void Clear() => _count = _next = 0;

    public Percentiles Compute()
    {
        if (_count == 0) return default;
        Span<double> s = _scratch.AsSpan(0, _count);
        _samples.AsSpan(0, _count).CopyTo(s);
        s.Sort();
        return new Percentiles(_count, At(s, 0.50), At(s, 0.95), At(s, 0.99), s[^1]);
    }

    private static double At(Span<double> sorted, double q) =>
        sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];
}

/// <summary>Per-frame measurements gathered on the render thread.</summary>
public sealed class FrameStats
{
    /// <summary>CPU time from frame start (after vsync acquire) to submit+present returning.</summary>
    public SampleWindow CpuMs { get; } = new();
    /// <summary>Wall time between consecutive presents while continuously animating.</summary>
    public SampleWindow IntervalMs { get; } = new();
    /// <summary>Input event timestamp → present() returned, for frames triggered by input.</summary>
    public SampleWindow InputLatencyMs { get; } = new();
    /// <summary>GPU time of the frame's render pass in microseconds, from timestamp queries (empty when unsupported).</summary>
    public SampleWindow GpuUs { get; } = new();
    /// <summary>Whether the device supports timestamp queries, so <see cref="GpuUs"/> is being filled.</summary>
    public bool GpuTimingSupported;

    public long FramesRendered;
    /// <summary>Times the render loop held a frame back because a batch larger than the ring was mid-stream.</summary>
    public long DeferredForBatch;
    /// <summary>Managed bytes allocated on the render thread inside frame bodies, cumulative.</summary>
    public long FrameAllocatedBytes;
    /// <summary>Frames (after warm-up) whose body allocated &gt; 0 managed bytes.</summary>
    public long AllocatingFrames;
    /// <summary>
    /// The subset of <see cref="AllocatingFrames"/> in which some storage grew to a new high-water mark
    /// (scene quads, GPU quad buffer, glyph atlas, compositor visuals), and the bytes they allocated.
    /// Growth is one-time per size; any allocation outside it is steady-state churn.
    /// </summary>
    public long GrowthFrames;
    public long GrowthBytes;
    /// <summary>Capacity reached by the last growth, for the summary.</summary>
    public int SceneQuadCapacity;
    public long IdleWakeups;
    /// <summary>Input-stamped command batches that changed nothing visible, so had no present to time.</summary>
    public long InputsWithoutPresent;
    /// <summary>GPU devices lost and replaced, and how long the last replacement took (dispose to first present).</summary>
    public int DeviceLosses;
    public SampleWindow RecoveryMs { get; } = new(64);
}
