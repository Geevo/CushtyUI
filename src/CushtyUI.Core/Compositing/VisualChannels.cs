using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CushtyUI.Motion;

namespace CushtyUI.Compositing;

/// <summary>
/// The animated values of every visual (its place, colours, opacity, scroll offsets), by slot. A still visual keeps one
/// number a channel; the springs, twenty times the size, are lent to it while any of its channels moves. Out of line
/// from the visuals, so closing them up and sorting them into paint order moves only their small headers.
/// </summary>
/// <param name="restDelta">How near its target each channel counts as there (<see cref="SpringTrack.RestDelta"/>).
/// </param>
internal sealed class VisualChannels(double[] restDelta)
{
    /// <summary>How many values a visual has.</summary>
    public const int Count = 21;

    /// <summary>
    /// The first of the channels kept in double precision, the scroll offsets: a 100,000-row list scrolls millions of
    /// px, where a float resolves to 0.5 px. The others come in as floats, and rest as they came.
    /// </summary>
    public const int FirstExact = 19;

    private const int FirstSlots = 64;
    private const int FirstSprings = 16;

    [InlineArray(FirstExact)]
    private struct Floats
    {
        private float _element0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly float At(int index) => MemoryMarshal.CreateReadOnlySpan(in _element0, FirstExact)[index];
    }

    [InlineArray(Count - FirstExact)]
    private struct Doubles
    {
        private double _element0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly double At(int index) =>
            MemoryMarshal.CreateReadOnlySpan(in _element0, Count - FirstExact)[index];
    }

    internal struct Values
    {
        private Doubles _exact;
        private Floats _floats;

        public double this[int channel]
        {
            // Read for each of a visual's channels each frame. NativeAOT makes a call of an inline array's own indexer,
            // and another of this one.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => channel < FirstExact ? _floats.At(channel) : _exact.At(channel - FirstExact);
            set
            {
                if (channel < FirstExact)
                {
                    _floats[channel] = (float)value;
                }
                else
                {
                    _exact[channel - FirstExact] = value;
                }
            }
        }
    }

    [InlineArray(Count)]
    internal struct Springs
    {
        private SpringTrack _element0;
    }

    // By slot: its values while it is still, and 1 + the springs lent to it (0: none, and its values are current).
    private Values[] _still = new Values[FirstSlots];
    private int[] _lent = new int[FirstSlots];
    private int[] _freeSlots = new int[FirstSlots];
    private int _freeSlotCount, _slotTop;

    private Springs[] _springs = new Springs[FirstSprings];
    private int[] _freeSprings = new int[FirstSprings];
    private int _freeSpringCount, _springTop;

    /// <summary>How many slots there is room for.</summary>
    public int Capacity => _still.Length;

    /// <summary>How many visuals' springs there is room for (tests).</summary>
    public int SpringCapacity => _springs.Length;

    /// <summary>How many visuals have springs lent to them (tests).</summary>
    public int Moving => _springTop - _freeSpringCount;

    /// <summary>How many times an array grew.</summary>
    public int Growths { get; private set; }

    public Channels this[int slot] => new(this, slot);

    /// <summary>A visual's values to read, found once: what drawing uses, which reads many and changes none.</summary>
    public Reading Read(int slot)
    {
        int lent = _lent[slot];
        return lent == 0
            ? new Reading(ref _still[slot], ref Unsafe.NullRef<Springs>())
            : new Reading(ref _still[slot], ref _springs[lent - 1]);
    }

    /// <summary>Makes room for <paramref name="slots"/>, where there is less.</summary>
    public void Expect(int slots)
    {
        if (slots <= _still.Length)
        {
            return;
        }

        Array.Resize(ref _still, slots);
        Array.Resize(ref _lent, slots);
        Array.Resize(ref _freeSlots, slots);
        Growths++;
    }

    /// <summary>A slot whose values are all 0 and still.</summary>
    public int Take()
    {
        if (_freeSlotCount == 0 && _slotTop == _still.Length)
        {
            Expect(_slotTop * 2);
        }

        int slot = _freeSlotCount > 0 ? _freeSlots[--_freeSlotCount] : _slotTop++;
        _still[slot] = default;
        return slot;
    }

    /// <summary>Gives a slot back, with any springs lent to it.</summary>
    public void Free(int slot)
    {
        TakeBack(slot);
        _freeSlots[_freeSlotCount++] = slot;
    }

    /// <summary>
    /// Moves a visual's springs on to <paramref name="time"/>, and takes them back once all have come to rest. How many
    /// still move; <paramref name="moved"/> has a bit for each channel that was moving.
    /// </summary>
    public int Update(int slot, double time, out uint moved)
    {
        moved = 0;
        if (_lent[slot] == 0)
        {
            return 0;
        }

        int active = 0;
        ref Springs springs = ref _springs[_lent[slot] - 1];
        for (int channel = 0; channel < Count; channel++)
        {
            ref SpringTrack track = ref springs[channel];
            if (track.IsActive)
            {
                moved |= 1u << channel;
                active += track.Update(time) ? 1 : 0;
            }
        }

        if (active == 0)
        {
            TakeBack(slot);
        }

        return active;
    }

    /// <summary>Whether there is room for four times <paramref name="count"/> visuals (<see cref="Trim"/>).</summary>
    public bool HoldsTooMany(int count) => TrimmedTo(count) < _still.Length;

    private int TrimmedTo(int count) => Collections.Capacity.Trimmed(_still.Length, count, FirstSlots);

    /// <summary>
    /// Shrinks to what <paramref name="count"/> visuals need, renumbering their slots: the visual at <c>i</c> has slot
    /// <c>i</c> after.
    /// </summary>
    public void Trim(int count, Func<int, int> slotOf)
    {
        int slots = TrimmedTo(count);
        var still = new Values[slots];
        int[] lent = new int[slots];
        for (int i = 0; i < count; i++)
        {
            int slot = slotOf(i);
            still[i] = _still[slot];
            lent[i] = _lent[slot];
        }

        _still = still;
        _lent = lent;
        _freeSlots = new int[slots];
        _freeSlotCount = 0;
        _slotTop = count;
    }

    /// <summary>Gives back springs lent for a busier moment, where there are four times what is lent now.</summary>
    public void TrimSprings()
    {
        int room = Collections.Capacity.Trimmed(_springs.Length, Moving, FirstSprings);
        if (room >= _springs.Length)
        {
            return;
        }

        var kept = new Springs[room];
        int top = 0;
        for (int slot = 0; slot < _slotTop; slot++)
        {
            if (_lent[slot] != 0)
            {
                kept[top] = _springs[_lent[slot] - 1];
                _lent[slot] = ++top;
            }
        }

        _springs = kept;
        _freeSprings = new int[room];
        _freeSpringCount = 0;
        _springTop = top;
    }

    // Springs at rest at the slot's values, one of them about to move.
    private ref Springs Lend(int slot)
    {
        if (_lent[slot] != 0)
        {
            return ref _springs[_lent[slot] - 1];
        }

        if (_freeSpringCount == 0 && _springTop == _springs.Length)
        {
            Array.Resize(ref _springs, _springTop * 2);
            Array.Resize(ref _freeSprings, _springTop * 2);
            Growths++;
        }

        int index = _freeSpringCount > 0 ? _freeSprings[--_freeSpringCount] : _springTop++;
        _lent[slot] = index + 1;
        ref Springs springs = ref _springs[index];
        for (int channel = 0; channel < Count; channel++)
        {
            springs[channel] = Still(slot, channel);
        }

        return ref springs;
    }

    private void TakeBack(int slot)
    {
        if (_lent[slot] == 0)
        {
            return;
        }

        int index = _lent[slot] - 1;
        for (int channel = 0; channel < Count; channel++)
        {
            _still[slot][channel] = _springs[index][channel].Target;
        }

        _lent[slot] = 0;
        _freeSprings[_freeSpringCount++] = index;
    }

    private SpringTrack Still(int slot, int channel) =>
        new(_still[slot][channel]) { RestDelta = restDelta[channel] };

    /// <summary>One visual's channels. Good until its slot is freed or renumbered.</summary>
    public readonly struct Channels(VisualChannels store, int slot)
    {
        public Channel this[int channel] => new(store, slot, channel);
    }

    /// <summary>One visual's values, as they are until something changes one.</summary>
    public readonly ref struct Reading
    {
        private readonly ref Values _still;
        private readonly ref Springs _springs; // null while it is still

        internal Reading(ref Values still, ref Springs springs)
        {
            _still = ref still;
            _springs = ref springs;
        }

        /// <summary>Where a channel is at <paramref name="time"/>.</summary>
        public double Value(int channel, double time) =>
            Unsafe.IsNullRef(ref _springs) ? _still[channel] : _springs[channel].Value(time);

        /// <summary>Where a channel is, or is going.</summary>
        public double Target(int channel) =>
            Unsafe.IsNullRef(ref _springs) ? _still[channel] : _springs[channel].Target;

        /// <summary>Whether a channel is moving.</summary>
        public bool IsActive(int channel) => !Unsafe.IsNullRef(ref _springs) && _springs[channel].IsActive;
    }

    /// <summary>One value of one visual: a <see cref="SpringTrack"/> kept as a number while it is still.</summary>
    public readonly struct Channel(VisualChannels store, int slot, int channel)
    {
        /// <summary>Whether it is moving.</summary>
        public bool IsActive
        {
            get
            {
                int lent = store._lent[slot];
                return lent != 0 && store._springs[lent - 1][channel].IsActive;
            }
        }

        /// <summary>Where it is, or is going.</summary>
        public double Target
        {
            get
            {
                int lent = store._lent[slot];
                return lent == 0 ? store._still[slot][channel] : store._springs[lent - 1][channel].Target;
            }
        }

        /// <summary>Where it is at <paramref name="time"/>.</summary>
        public double Value(double time)
        {
            int lent = store._lent[slot];
            return lent == 0 ? store._still[slot][channel] : store._springs[lent - 1][channel].Value(time);
        }

        /// <summary>As a spring: at rest where it is still.</summary>
        public SpringTrack Track
        {
            get
            {
                int lent = store._lent[slot];
                return lent == 0 ? store.Still(slot, channel) : store._springs[lent - 1][channel];
            }
        }

        public void Snap(double value)
        {
            int lent = store._lent[slot];
            if (lent == 0)
            {
                store._still[slot][channel] = value;
            }
            else
            {
                store._springs[lent - 1][channel].Snap(value);
            }
        }

        public void Shift(double delta)
        {
            int lent = store._lent[slot];
            if (lent == 0)
            {
                store._still[slot][channel] += delta;
            }
            else
            {
                store._springs[lent - 1][channel].Shift(delta);
            }
        }

        public void AnimateTo(double target, in SpringSpec spec, double time)
        {
            SpringTrack track = Track;
            track.AnimateTo(target, spec, time);
            Set(track);
        }

        /// <summary>Goes on as another does: the same place, speed and target.</summary>
        public void Follow(Channel other) => Set(other.Track);

        private void Set(SpringTrack track)
        {
            if (track.IsActive || store._lent[slot] != 0)
            {
                store.Lend(slot)[channel] = track;
            }
            else
            {
                store._still[slot][channel] = track.Target;
            }
        }
    }
}
