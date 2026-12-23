namespace GpuCs.UI;

/// <summary>What last happened to a toast (see <see cref="ToastState.Event"/>).</summary>
public enum ToastEvent : byte
{
    /// <summary>Nothing: it's open, or was never shown.</summary>
    None,
    /// <summary>Its action button was pressed (it closes too).</summary>
    Action,
    /// <summary>Its close button was pressed, or the app dismissed it.</summary>
    Closed,
    /// <summary>Its time ran out.</summary>
    TimedOut,
}

/// <summary>One toast as <see cref="ToastState"/> holds it.</summary>
/// <param name="Id">What <see cref="ToastState.Show"/> returned.</param>
/// <param name="Text">What it says.</param>
/// <param name="Kind">Its colour and icon; an <see cref="NoticeKind.Error"/> doesn't time out.</param>
/// <param name="Action">Its action button's label (such as "Undo"), or null for none.</param>
/// <param name="Timeout">Seconds it stays while not hovered or focused; 0 or less, until closed.</param>
public readonly record struct Toast(int Id, string Text, NoticeKind Kind, string? Action, double Timeout);

/// <summary>
/// App-owned toasts for <c>Toasts</c>: keep one instance per window and pass it on every render.
/// <see cref="Show"/> adds a toast; their timers run (paused while the pointer is over the stack or
/// the focus is in it), and each one that closes, times out or has its action pressed sets <see cref="Event"/> and
/// <see cref="Target"/> and delivers the stack's message. Showing, closing and timing out allocate nothing once the
/// toast list has grown (the strings are the app's).
/// </summary>
/// <param name="maxVisible">How many toasts show at once: the newest; older ones wait (their time doesn't run, and
/// one put out of view by a newer one keeps the time it had left).</param>
public sealed class ToastState(int maxVisible = 3) : ControlState
{
    private struct Entry
    {
        public Toast Toast;
        public double Deadline;  // when it times out: NaN while not shown, +inf while paused or without a timeout
        public double Remaining; // seconds left while paused, or while waiting after it was shown
        public double LeaveAt;   // a leaving toast is removed then (it shrinks and fades until then)
        public bool Entered;     // described once at its start (faded and lower), then at rest: it springs in
        public bool Leaving;
    }

    private Entry[] _entries = new Entry[8];
    private int _nextId = 1;

    /// <summary>Seconds a leaving toast takes to shrink and fade before it is gone.</summary>
    private const double LeaveSeconds = 0.3;

    /// <summary>How many toasts show at once.</summary>
    public int MaxVisible { get; } = Math.Max(1, maxVisible);

    /// <summary>What happened last: an action, a close or a timeout, to the toast <see cref="Target"/>.</summary>
    public ToastEvent Event { get; private set; }

    /// <summary>The id of the toast <see cref="Event"/> happened to.</summary>
    public int Target { get; private set; }

    /// <summary>
    /// Shows a toast below the others: <paramref name="text"/> in <paramref name="kind"/>'s colour, an action button
    /// labelled <paramref name="action"/> if given, and a close button. It times out after <paramref name="timeout"/>
    /// seconds (not counting while hovered or focused) unless it is an error or the timeout is 0. Returns its id.
    /// </summary>
    public int Show(string text, NoticeKind kind = NoticeKind.Info, string? action = null, double timeout = 5)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Count == _entries.Length)
        {
            Array.Resize(ref _entries, Count * 2);
        }

        int id = _nextId++;
        _entries[Count++] = new Entry
        {
            Toast = new Toast(id, text, kind, action, kind == NoticeKind.Error ? 0 : timeout),
            Deadline = double.NaN,
            Remaining = double.NaN,
        };
        return id;
    }

    /// <summary>
    /// Closes the toast <paramref name="id"/> (it shrinks away) without an event; false if it isn't showing.
    /// </summary>
    public bool Dismiss(int id)
    {
        int index = IndexOf(id);
        if (index < 0 || _entries[index].Leaving)
        {
            return false;
        }

        _entries[index].Leaving = true;
        _entries[index].LeaveAt = double.NaN; // set once rendered, when the time is known
        return true;
    }

    /// <summary>True while the toast <paramref name="id"/> is held (showing, waiting or leaving).</summary>
    public bool Contains(int id) => IndexOf(id) >= 0;

    /// <summary>Toasts held, waiting and leaving ones included.</summary>
    public int Count { get; private set; }

    /// <summary>The toast at <paramref name="index"/> (0 is the oldest).</summary>
    public Toast this[int index] =>
        (uint)index < (uint)Count ? _entries[index].Toast : throw new ArgumentOutOfRangeException(nameof(index));

    private bool _paused;

    /// <summary>Index of the oldest toast currently shown (skipping overflowed ones).</summary>
    public int FirstVisibleIndex => FirstShown();

    /// <summary>The toast at <paramref name="index"/>.</summary>
    public Toast GetToast(int index) => _entries[index].Toast;

    /// <summary>Whether the toast at <paramref name="index"/> is currently animating out.</summary>
    public bool IsLeaving(int index) => _entries[index].Leaving;

    /// <summary>Whether the toast at <paramref name="index"/> has completed its entry frame.</summary>
    public bool HasEntered(int index) => _entries[index].Entered;

    // What a click on a toast's action or close button tells the state.
    internal static int ActionPart(int id) => id * 2;

    internal static int ClosePart(int id) => (id * 2) + 1;

    /// <inheritdoc/>
    protected override void OnRendered() => SyncTimers();

    /// <inheritdoc/>
    protected override void OnInside() => SyncTimers();

    /// <inheritdoc/>
    protected override void OnTimer()
    {
        if (Expire(Now, out bool changed))
        {
            Send();
        }

        if (changed)
        {
            Redraw();
        }

        Due = NextDue();
    }

    /// <inheritdoc/>
    protected override void OnClick(int part)
    {
        Pressed(part / 2, part == ActionPart(part / 2), Now);
        Due = NextDue();
    }

    private void SyncTimers()
    {
        if (Sync(Now, Inside))
        {
            Redraw(); // one came in: described again at rest, and it springs there
        }

        Due = NextDue();
    }

    private int IndexOf(int id)
    {
        for (int i = 0; i < Count; i++)
        {
            if (_entries[i].Toast.Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    // The first entry described: the newest MaxVisible that aren't leaving, and the leaving ones among or after them.
    private int FirstShown()
    {
        int live = 0;
        for (int i = Count - 1; i >= 0; i--)
        {
            if (_entries[i].Leaving)
            {
                continue;
            }

            if (++live > MaxVisible)
            {
                return i + 1;
            }
        }

        return 0;
    }

    /// <summary>The soonest a timer is due (a toast timing out or a leaving one to remove), or +inf.</summary>
    private double NextDue()
    {
        double due = double.PositiveInfinity;
        for (int i = 0; i < Count; i++)
        {
            ref Entry entry = ref _entries[i];
            double dueAt = entry.Leaving ? entry.LeaveAt : entry.Deadline;
            if (dueAt < due)
            {
                due = dueAt; // NaN compares false
            }
        }

        return due;
    }

    // Starts the time of toasts that came into view, stamps leaving ones, and pauses or resumes all.
    // Returns true if one entered (it is described once more, at rest).
    private bool Sync(double now, bool paused)
    {
        bool entered = false;
        int first = FirstShown();
        if (paused != _paused)
        {
            _paused = paused;
            for (int i = 0; i < Count; i++)
            {
                ref Entry entry = ref _entries[i];
                if (entry.Leaving || double.IsNaN(entry.Deadline))
                {
                    continue;
                }

                if (paused)
                {
                    entry.Remaining = double.IsPositiveInfinity(entry.Deadline)
                        ? entry.Remaining
                        : Math.Max(0, entry.Deadline - now);
                    entry.Deadline = double.PositiveInfinity;
                }
                else if (!double.IsNaN(entry.Remaining))
                {
                    // A moment to read it after the pointer leaves.
                    entry.Deadline = now + Math.Max(entry.Remaining, 1.0);
                    entry.Remaining = double.NaN;
                }
            }
        }

        for (int i = 0; i < Count; i++)
        {
            ref Entry entry = ref _entries[i];
            if (entry.Leaving)
            {
                if (double.IsNaN(entry.LeaveAt))
                {
                    entry.LeaveAt = now + LeaveSeconds;
                }

                continue;
            }

            if (i < first)
            {
                // Waiting: its time doesn't run. One put out of view by a newer toast keeps what it had left.
                if (double.IsFinite(entry.Deadline))
                {
                    entry.Remaining = Math.Max(0, entry.Deadline - now);
                }

                entry.Deadline = double.NaN;
                continue;
            }

            if (!entry.Entered)
            {
                entry.Entered = true;
                entered = true;
            }

            if (!double.IsNaN(entry.Deadline))
            {
                continue;
            }

            // Its full time the first time it shows; back in view, what it had left, and a moment to read it.
            double time = double.IsNaN(entry.Remaining) ? entry.Toast.Timeout : Math.Max(entry.Remaining, 1.0);
            if (entry.Toast.Timeout <= 0)
            {
                entry.Deadline = double.PositiveInfinity;
                entry.Remaining = double.NaN;
            }
            else if (paused)
            {
                entry.Deadline = double.PositiveInfinity;
                entry.Remaining = time;
            }
            else
            {
                entry.Deadline = now + time;
                entry.Remaining = double.NaN;
            }
        }

        return entered;
    }

    // The first toast whose time ran out starts leaving and sets the event; leaving ones that are done are removed.
    // Others due at the same time stay due, for the next call: each timeout is its own message, as the app reads
    // one Event and Target a message. Returns true if one timed out and sets changed if the description changed.
    private bool Expire(double now, out bool changed)
    {
        bool timedOut = false;
        changed = false;
        int kept = 0;
        for (int i = 0; i < Count; i++)
        {
            ref Entry entry = ref _entries[i];
            if (entry.Leaving && entry.LeaveAt <= now)
            {
                changed = true;
                continue; // removed
            }

            if (!timedOut && !entry.Leaving && entry.Deadline <= now)
            {
                entry.Leaving = true;
                entry.LeaveAt = now + LeaveSeconds;
                Event = ToastEvent.TimedOut;
                Target = entry.Toast.Id;
                timedOut = true;
                changed = true;
            }

            _entries[kept++] = entry;
        }

        for (int i = kept; i < Count; i++)
        {
            _entries[i] = default;
        }

        Count = kept;
        return timedOut;
    }

    // A toast's action or close button was pressed: it leaves and the app hears which.
    private void Pressed(int id, bool action, double now)
    {
        int index = IndexOf(id);
        if (index < 0)
        {
            return;
        }

        Event = action ? ToastEvent.Action : ToastEvent.Closed;
        Target = id;
        if (_entries[index].Leaving)
        {
            return;
        }

        _entries[index].Leaving = true;
        _entries[index].LeaveAt = now + LeaveSeconds;
    }
}
