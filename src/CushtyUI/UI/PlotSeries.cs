namespace CushtyUI;

/// <summary>
/// Values for <c>ui.Plot(...)</c>: a line chart's points, owned by the app and changed in place, so a live chart
/// allocates nothing as it ticks. Value <c>i</c> is drawn at <see cref="XOf"/>(i) across the plot and
/// <see cref="YOf"/> up it; one that's missing is <see cref="float.NaN"/>, which leaves a gap in the line. Each change
/// bumps <see cref="Version"/>; the plot sends its points again on the next render only then. Make it once and keep it
/// (a field of the app), not in <c>Render</c>.
/// </summary>
public sealed class PlotSeries
{
    private static int s_nextId;
    private readonly float[] _values;
    private int _slots;
    private float _min = float.NaN;
    private float _max = float.NaN;
    private float _low, _high;
    private bool _rangeDirty;

    /// <summary>Room for <paramref name="capacity"/> values (2 to 4096), spread across the plot's width.</summary>
    public PlotSeries(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, 4096);
        _values = new float[capacity];
        _slots = capacity;
        Id = Interlocked.Increment(ref s_nextId);
    }

    /// <summary>Process-wide id: a plot shown a different series sends it.</summary>
    public int Id { get; }

    /// <summary>Goes up by one with every change.</summary>
    public int Version { get; private set; }

    /// <summary>How many values it has room for.</summary>
    public int Capacity => _values.Length;

    /// <summary>How many values it holds.</summary>
    public int Count { get; private set; }

    /// <summary>The values, oldest first.</summary>
    public ReadOnlySpan<float> Values => _values.AsSpan(0, Count);

    /// <summary>
    /// How many places across the width (default <see cref="Capacity"/>): value 0 on the left edge and value
    /// Slots - 1 on the right. A day's chart half way through the day has half its slots filled.
    /// </summary>
    public int Slots
    {
        get => _slots;
        set
        {
            value = Math.Max(2, value);
            if (value == _slots)
            {
                return;
            }

            _slots = value;
            Version++;
        }
    }

    /// <summary>A value, by its place from the oldest.</summary>
    public float this[int index]
    {
        get => Values[index];
        set
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            if (_values[index] == value)
            {
                return;
            }

            _values[index] = value;
            Changed();
        }
    }

    /// <summary>
    /// Adds a value after the last. When full, the oldest goes and the rest move left: a scrolling chart.
    /// </summary>
    public void Add(float value)
    {
        if (Count == _values.Length)
        {
            _values.AsSpan(1).CopyTo(_values);
            Count--;
        }

        _values[Count++] = value;
        Changed();
    }

    /// <summary>Replaces all the values (at most <see cref="Capacity"/> of them).</summary>
    public void Set(ReadOnlySpan<float> values)
    {
        int count = Math.Min(values.Length, _values.Length);
        values[..count].CopyTo(_values);
        Count = count;
        Changed();
    }

    /// <summary>Takes every value away.</summary>
    public void Clear()
    {
        if (Count == 0)
        {
            return;
        }

        Count = 0;
        Changed();
    }

    /// <summary>
    /// The values at the plot's bottom and top edges. NaN (the default) for either: the lowest or highest value,
    /// so the line fills the plot's height.
    /// </summary>
    public void SetRange(float min, float max)
    {
        if (min.Equals(_min) && max.Equals(_max))
        {
            return;
        }

        _min = min;
        _max = max;
        Changed();
    }

    /// <summary>The value at the plot's bottom edge: the one set, or the lowest value.</summary>
    public float Bottom
    {
        get
        {
            Range();
            return float.IsNaN(_min) ? _low : _min;
        }
    }

    /// <summary>The value at the plot's top edge: the one set, or the highest value.</summary>
    public float Top
    {
        get
        {
            Range();
            return float.IsNaN(_max) ? _high : _max;
        }
    }

    /// <summary>The lowest value (0 when empty).</summary>
    public float Low
    {
        get
        {
            Range();
            return _low;
        }
    }

    /// <summary>The highest value (0 when empty).</summary>
    public float High
    {
        get
        {
            Range();
            return _high;
        }
    }

    /// <summary>Where value <paramref name="index"/> is across the plot: 0 the left edge, 1 the right.</summary>
    public float XOf(int index) => index / (float)(_slots - 1);

    /// <summary>Where <paramref name="value"/> is up the plot: 0 the bottom edge, 1 the top.</summary>
    public float YOf(float value)
    {
        float bottom = Bottom;
        float top = Top;
        return top > bottom ? (value - bottom) / (top - bottom) : 0.5f;
    }

    /// <summary>The value nearest <paramref name="x"/> across the plot (0 to 1), or -1 when there are none.</summary>
    public int IndexAt(float x)
    {
        if (Count == 0)
        {
            return -1;
        }

        return Math.Clamp((int)MathF.Round(x * (_slots - 1)), 0, Count - 1);
    }

    private void Changed()
    {
        Version++;
        _rangeDirty = true;
    }

    private void Range()
    {
        if (!_rangeDirty)
        {
            return;
        }

        _rangeDirty = false;
        if (Count == 0)
        {
            _low = _high = 0;
            return;
        }

        float low = float.MaxValue;
        float high = float.MinValue;
        foreach (float value in Values)
        {
            if (float.IsNaN(value))
            {
                continue;
            }

            if (value < low)
            {
                low = value;
            }

            if (value > high)
            {
                high = value;
            }
        }

        if (low > high)
        {
            low = high = 0;
        }

        (_low, _high) = (low, high);
    }
}
