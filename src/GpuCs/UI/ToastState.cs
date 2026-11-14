namespace GpuCs.UI;

/// <summary>What last happened to a toast (see <see cref="ToastState.Event"/>).</summary>
public enum ToastEvent : byte
{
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
/// App-owned toasts for <see cref="Ui{TMsg}.Toasts"/>: keep one instance per window and pass it on every render.
/// <see cref="Show"/> adds a toast; the element tree runs their timers (paused while the pointer is over the stack or
/// the focus is in it), and each one that closes, times out or has its action pressed sets <see cref="Event"/> and
/// <see cref="Target"/> and delivers the stack's message. Showing, closing and timing out allocate nothing once the
/// toast list has grown (the strings are the app's).
/// </summary>
public sealed class ToastState
{
    internal struct Entry
    {
        public Toast Toast;
        public double Deadline;  // when it times out: NaN until first shown, +inf while paused or without a timeout
        public double Remaining; // seconds left while paused
        public double LeaveAt;   // a leaving toast is removed then (it shrinks and fades until then)
        public bool Entered;     // described once at its start (faded and lower), then at rest: it springs in
        public bool Leaving;
    }

    private Entry[] _entries = new Entry[8];
    private int _count;
    private int _nextId = 1;

    /// <summary>Seconds a leaving toast takes to shrink and fade before it is gone.</summary>
    internal const double LeaveSeconds = 0.3;

    /// <param name="maxVisible">How many toasts show at once: the newest; older ones wait (their time doesn't run).</param>
    public ToastState(int maxVisible = 3) => MaxVisible = Math.Max(1, maxVisible);

    /// <summary>How many toasts show at once.</summary>
    public int MaxVisible { get; }

    /// <summary>What happened last: an action, a close or a timeout, to the toast <see cref="Target"/>.</summary>
    public ToastEvent Event { get; internal set; }

    /// <summary>The id of the toast <see cref="Event"/> happened to.</summary>
    public int Target { get; internal set; }

    /// <summary>
    /// Shows a toast below the others: <paramref name="text"/> in <paramref name="kind"/>'s colour, an action button
    /// labelled <paramref name="action"/> if given, and a close button. It times out after <paramref name="timeout"/>
    /// seconds (not counting while hovered or focused) unless it is an error or the timeout is 0. Returns its id.
    /// </summary>
    public int Show(string text, NoticeKind kind = NoticeKind.Info, string? action = null, double timeout = 5)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_count == _entries.Length) Array.Resize(ref _entries, _count * 2);
        int id = _nextId++;
        _entries[_count++] = new Entry
        {
            Toast = new Toast(id, text, kind, action, kind == NoticeKind.Error ? 0 : timeout),
            Deadline = double.NaN,
            Remaining = double.NaN,
        };
        Version++;
        return id;
    }

    /// <summary>Closes the toast <paramref name="id"/> (it shrinks away) without an event; false if it isn't showing.</summary>
    public bool Dismiss(int id)
    {
        int i = IndexOf(id);
        if (i < 0 || _entries[i].Leaving) return false;
        _entries[i].Leaving = true;
        _entries[i].LeaveAt = double.NaN; // set by the tree, which keeps the time
        Version++;
        return true;
    }

    /// <summary>True while the toast <paramref name="id"/> is held (showing, waiting or leaving).</summary>
    public bool Contains(int id) => IndexOf(id) >= 0;

    /// <summary>Toasts held, waiting and leaving ones included.</summary>
    public int Count => _count;

    /// <summary>The toast at <paramref name="index"/> (0 is the oldest).</summary>
    public Toast this[int index] => (uint)index < (uint)_count ? _entries[index].Toast : throw new ArgumentOutOfRangeException(nameof(index));

    internal int Version;
    internal bool Paused;

    internal ref Entry EntryAt(int index) => ref _entries[index];

    private int IndexOf(int id)
    {
        for (int i = 0; i < _count; i++)
            if (_entries[i].Toast.Id == id) return i;
        return -1;
    }

    // The first entry described: the newest MaxVisible that aren't leaving, and the leaving ones among or after them.
    internal int FirstShown()
    {
        int live = 0;
        for (int i = _count - 1; i >= 0; i--)
        {
            if (_entries[i].Leaving) continue;
            if (++live > MaxVisible) return i + 1;
        }
        return 0;
    }

    /// <summary>The soonest a timer is due (a toast timing out or a leaving one to remove), or +inf.</summary>
    internal double NextDue()
    {
        double due = double.PositiveInfinity;
        for (int i = 0; i < _count; i++)
        {
            ref Entry e = ref _entries[i];
            double t = e.Leaving ? e.LeaveAt : e.Deadline;
            if (t < due) due = t; // NaN compares false
        }
        return due;
    }

    // Starts the time of toasts that came into view, stamps leaving ones, and pauses or resumes all.
    // Returns true if one entered (it is described once more, at rest).
    internal bool Sync(double now, bool paused)
    {
        bool entered = false;
        int first = FirstShown();
        if (paused != Paused)
        {
            Paused = paused;
            for (int i = 0; i < _count; i++)
            {
                ref Entry e = ref _entries[i];
                if (e.Leaving || double.IsNaN(e.Deadline)) continue;
                if (paused)
                {
                    e.Remaining = double.IsPositiveInfinity(e.Deadline) ? e.Remaining : Math.Max(0, e.Deadline - now);
                    e.Deadline = double.PositiveInfinity;
                }
                else if (!double.IsNaN(e.Remaining))
                {
                    e.Deadline = now + Math.Max(e.Remaining, 1.0); // a moment to read it after the pointer leaves
                    e.Remaining = double.NaN;
                }
            }
        }
        for (int i = 0; i < _count; i++)
        {
            ref Entry e = ref _entries[i];
            if (e.Leaving)
            {
                if (double.IsNaN(e.LeaveAt)) e.LeaveAt = now + LeaveSeconds;
                continue;
            }
            if (i < first) continue; // waiting: its time hasn't started
            if (!e.Entered)
            {
                e.Entered = true;
                entered = true;
            }
            if (!double.IsNaN(e.Deadline)) continue;
            if (e.Toast.Timeout <= 0) e.Deadline = double.PositiveInfinity;
            else if (paused)
            {
                e.Deadline = double.PositiveInfinity;
                e.Remaining = e.Toast.Timeout;
            }
            else e.Deadline = now + e.Toast.Timeout;
        }
        return entered;
    }

    // Toasts whose time ran out start leaving (the first sets the event); leaving ones that are done are removed.
    // Returns true if one timed out (the app hears of it) and sets changed if the description changed.
    internal bool Expire(double now, out bool changed)
    {
        bool timedOut = false;
        changed = false;
        int w = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Entry e = ref _entries[i];
            if (e.Leaving && e.LeaveAt <= now)
            {
                changed = true;
                continue; // removed
            }
            if (!e.Leaving && e.Deadline <= now)
            {
                e.Leaving = true;
                e.LeaveAt = now + LeaveSeconds;
                if (!timedOut)
                {
                    Event = ToastEvent.TimedOut;
                    Target = e.Toast.Id;
                }
                timedOut = true;
                changed = true;
            }
            _entries[w++] = e;
        }
        for (int i = w; i < _count; i++) _entries[i] = default;
        _count = w;
        if (changed) Version++;
        return timedOut;
    }

    // A toast's action or close button was pressed: it leaves and the app hears which.
    internal void Pressed(int id, bool action, double now)
    {
        int i = IndexOf(id);
        if (i < 0) return;
        Event = action ? ToastEvent.Action : ToastEvent.Closed;
        Target = id;
        if (_entries[i].Leaving) return;
        _entries[i].Leaving = true;
        _entries[i].LeaveAt = now + LeaveSeconds;
        Version++;
    }
}
