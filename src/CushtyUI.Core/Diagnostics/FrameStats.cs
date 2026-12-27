namespace CushtyUI.Diagnostics;

/// <summary>Percentile summary of a window of samples (milliseconds unless noted).</summary>
internal readonly record struct Percentiles(int Count, double P50, double P95, double P99, double Max)
{
    public override string ToString() => Count == 0
        ? "n/a"
        : $"p50 {P50:F2} p95 {P95:F2} p99 {P99:F2} max {Max:F2}";

    /// <summary>Same text as <see cref="ToString"/>, without allocating.</summary>
    public void AppendTo(System.Text.StringBuilder builder)
    {
        if (Count == 0)
        {
            builder.Append("n/a");
            return;
        }

        builder.Append("p50 ").AppendNumber(P50, "F2").Append(" p95 ").AppendNumber(P95, "F2")
          .Append(" p99 ").AppendNumber(P99, "F2").Append(" max ").AppendNumber(Max, "F2");
    }
}

/// <summary>A fixed-capacity sample window with allocation-free percentile queries.</summary>
internal sealed class SampleWindow(int capacity = 4096)
{
    private readonly double[] _samples = new double[capacity];
    private readonly double[] _scratch = new double[capacity];
    private int _next;

    public int Count { get; private set; }

    public void Add(double value)
    {
        _samples[_next] = value;
        _next = (_next + 1) % _samples.Length;
        if (Count < _samples.Length)
        {
            Count++;
        }
    }

    public void Clear() => Count = _next = 0;

    public Percentiles Compute()
    {
        if (Count == 0)
        {
            return default;
        }

        Span<double> sorted = _scratch.AsSpan(0, Count);
        _samples.AsSpan(0, Count).CopyTo(sorted);
        HeapSort(sorted); // Span.Sort allocated 48 B per call under NativeAOT (measured); this allocates nothing
        return new Percentiles(Count, At(sorted, 0.50), At(sorted, 0.95), At(sorted, 0.99), sorted[^1]);
    }

    private static void HeapSort(Span<double> values)
    {
        int count = values.Length;
        for (int i = (count / 2) - 1; i >= 0; i--)
        {
            SiftDown(values, i, count);
        }

        for (int end = count - 1; end > 0; end--)
        {
            (values[0], values[end]) = (values[end], values[0]);
            SiftDown(values, 0, end);
        }
    }

    private static void SiftDown(Span<double> heap, int root, int count)
    {
        while (true)
        {
            int child = (2 * root) + 1;
            if (child >= count)
            {
                return;
            }

            if (child + 1 < count && heap[child + 1] > heap[child])
            {
                child++;
            }

            if (heap[root] >= heap[child])
            {
                return;
            }

            (heap[root], heap[child]) = (heap[child], heap[root]);
            root = child;
        }
    }

    private static double At(Span<double> sorted, double fraction) =>
        sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(fraction * sorted.Length) - 1)];
}

/// <summary>Per-frame measurements gathered on the render thread.</summary>
internal sealed class FrameStats
{
    /// <summary>CPU time from frame start (after vsync acquire) to submit+present returning.</summary>
    public SampleWindow CpuMs { get; } = new();
    /// <summary>Wall time between consecutive presents while continuously animating.</summary>
    public SampleWindow IntervalMs { get; } = new();
    /// <summary>Input event timestamp → present() returned, for frames triggered by input.</summary>
    public SampleWindow InputLatencyMs { get; } = new();
    /// <summary>
    /// GPU time of the frame's render pass in microseconds, from timestamp queries (empty when unsupported).
    /// </summary>
    public SampleWindow GpuUs { get; } = new();
    /// <summary>Whether the device supports timestamp queries, so <see cref="GpuUs"/> is being filled.</summary>
    public bool GpuTimingSupported;

    public long FramesRendered;
    /// <summary>Frames that went on with an animation, or were one of a page rendering every frame.</summary>
    public long ContinuingFrames;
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
    /// <summary>
    /// GPU devices lost and replaced, and how long the last replacement took (dispose to first present).
    /// </summary>
    public int DeviceLosses;
    /// <summary>Glyph atlas bytes uploaded while recovering from device losses, all losses together.</summary>
    public long RecoveryAtlasBytes;
    public SampleWindow RecoveryMs { get; } = new(64);

    /// <summary>
    /// Starts the measurements over: every window and count, not what the device supports, the scene's capacity
    /// or the device losses. Call it from the thread that records them (RenderLoop.RequestStatsReset asks it to).
    /// </summary>
    public void Reset()
    {
        CpuMs.Clear();
        IntervalMs.Clear();
        InputLatencyMs.Clear();
        GpuUs.Clear();
        FramesRendered = 0;
        ContinuingFrames = 0;
        DeferredForBatch = 0;
        FrameAllocatedBytes = 0;
        AllocatingFrames = 0;
        GrowthFrames = 0;
        GrowthBytes = 0;
        IdleWakeups = 0;
        InputsWithoutPresent = 0;
    }
}

/// <summary>
/// Allocation-free number formatting into a <see cref="System.Text.StringBuilder"/>. Interpolated appends
/// (<c>sb.Append($"{x:F2}")</c>) allocated 24 B per numeric hole in measurements here; TryFormat into a
/// stack buffer allocates nothing.
/// </summary>
internal static class StringBuilderNumbers
{
    public static System.Text.StringBuilder AppendNumber<T>(
        this System.Text.StringBuilder builder, T value, string? format = null, int width = 0)
        where T : ISpanFormattable
    {
        Span<char> buffer = stackalloc char[48];
        if (!value.TryFormat(buffer, out int written, format, System.Globalization.CultureInfo.InvariantCulture))
        {
            return builder.Append('?');
        }

        if (written < width)
        {
            builder.Append(' ', width - written);
        }

        return builder.Append(buffer[..written]);
    }
}
