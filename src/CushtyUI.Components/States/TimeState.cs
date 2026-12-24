using System.Globalization;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// App-owned state of a <c>TimeField</c>, a time of day to the minute: keep one instance per field and pass it on every
/// render. It is typed as people write it (<c>9:30</c>, <c>930</c>, <c>9.30 pm</c>, <c>14:05</c>) and shown as the
/// language does, on a 12 or a 24 hour clock. The field reads what is typed into <see cref="Value"/> on Enter or as the
/// focus leaves it, or as it steps, and delivers its message if the time changed. A time that may be left out is
/// <c>new TimeState(null)</c>, <see cref="Optional"/>: <see cref="Time"/> is null while the field is empty.
/// </summary>
public sealed class TimeState : StepperState, IValueSource
{
    private const int Hour = 60;
    private const int Day = 24 * Hour;

    private readonly CultureInfo? _culture;
    private readonly int _min;
    private readonly int _max;
    private CultureInfo? _shownIn; // the culture the text was written in
    private int _minutes; // since midnight
    private bool _empty;

    /// <summary>A time field with a starting time, or empty, and the earliest and latest it takes.</summary>
    /// <param name="value">The starting time, or null for none: a field that may be left empty.</param>
    /// <param name="min">The earliest time it takes (default: midnight).</param>
    /// <param name="max">The latest (default: 23:59).</param>
    /// <param name="step">
    /// The minutes Up, Down and the steppers move it by, to the next multiple of them: 15 for quarter hours. Any minute
    /// can still be typed. Page Up and Page Down move an hour.
    /// </param>
    /// <param name="culture">How it is written (default: as the app's language does, following it).</param>
    public TimeState(
        TimeOnly? value, TimeOnly? min = null, TimeOnly? max = null, int step = 1, CultureInfo? culture = null)
        : base(new TextEditor(16) { MaxLength = 48 })
    {
        if (max < min)
        {
            throw new ArgumentException("max must not be before min.", nameof(max));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(step, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(step, Day / 2);
        _culture = culture;
        _min = min is { } earliest ? MinutesOf(earliest) : 0;
        _max = max is { } latest ? MinutesOf(latest) : Day - 1;
        Step = step;
        Optional = value is null;
        _empty = value is null;
        _minutes = value is { } time ? Math.Clamp(MinutesOf(time), _min, _max) : 0;
        Show();
    }

    /// <summary>The earliest time it takes.</summary>
    public TimeOnly Min => TimeOf(_min);

    /// <summary>The latest time it takes.</summary>
    public TimeOnly Max => TimeOf(_max);

    /// <summary>The minutes a step moves it by.</summary>
    public int Step { get; }

    /// <summary>
    /// The time, within [Min, Max]. While an <see cref="Optional"/> field is empty, the time it would step from, the
    /// clock's; <see cref="Time"/> says whether it has one.
    /// </summary>
    public TimeOnly Value
    {
        get => TimeOf(Minutes);
        set => Set(Math.Clamp(MinutesOf(value), _min, _max));
    }

    /// <summary>The time, or null while an <see cref="Optional"/> field is empty. Setting null empties it.</summary>
    public TimeOnly? Time
    {
        get => _empty ? null : Value;
        set
        {
            if (value is { } time)
            {
                Value = time;
                return;
            }

            if (!Optional)
            {
                throw new InvalidOperationException(
                    "Only an optional time can be empty: new TimeState(null), or { Optional = true }.");
            }

            Empty();
        }
    }

    /// <summary>The field may be left empty. True when made with no time.</summary>
    public bool Optional { get; init; }

    /// <summary>What an <see cref="Optional"/> field shows while it is empty.</summary>
    public string Placeholder { get => field ?? CushtyWords.NoTime; set; }

    /// <summary>The culture given, or the app's language's as it is now.</summary>
    public CultureInfo Culture => _culture ?? AppLanguage.Culture;

    private int Minutes => _empty ? Math.Clamp(MinutesOf(TimeOnly.FromDateTime(DateTime.Now)), _min, _max) : _minutes;

    /// <inheritdoc/>
    public override bool StepBy(int steps) => Set(Stepped(StepStart(), steps));

    /// <inheritdoc/>
    public override bool CanStep(int steps)
    {
        int from = StepStart();
        return Stepped(from, steps) != from;
    }

    /// <inheritdoc/>
    public override bool Commit()
    {
        if (Optional && Editor.Text.Trim().IsEmpty)
        {
            return Empty();
        }

        if (TimeText.TryRead(Editor.Text, Culture, out int typed))
        {
            return Set(Math.Clamp(typed, _min, _max));
        }

        Show();
        return false;
    }

    double IValueSource.Value => _empty ? double.NaN : _minutes;

    double IValueSource.Minimum => _min;

    double IValueSource.Maximum => _max;

    double IValueSource.Step => Step;

    string IValueSource.ValueText => _empty ? "" : Value.ToString("t", Culture);

    // The text again when the language changed, unless it's being typed.
    internal void FollowLanguage()
    {
        if (!Focused && !ReferenceEquals(_shownIn, Culture))
        {
            Show();
        }
    }

    private protected override bool StepPage(int direction)
    {
        int from = StepStart();
        int to = from + (direction * Hour);
        return Set(to < _min || to > _max ? from : to);
    }

    /// <inheritdoc/>
    protected override bool OnSetValue(double value)
    {
        if (double.IsNaN(value))
        {
            return false;
        }

        Tell(Set((int)Math.Clamp(Math.Round(value), _min, _max)));
        return true;
    }

    private int StepStart() =>
        TimeText.TryRead(Editor.Text, Culture, out int typed) ? Math.Clamp(typed, _min, _max) : Minutes;

    // To the multiple of Step that many on; short of one past an end of the range.
    private int Stepped(int from, int steps)
    {
        int direction = Math.Sign(steps);
        for (int i = 0; i < Math.Abs(steps); i++)
        {
            int into = from % Step;
            int away = direction < 0 && into > 0 ? into : Step - into;
            if (direction < 0 && into == 0)
            {
                away = Step;
            }

            int to = from + (direction * away);
            if (to < _min || to > _max)
            {
                break;
            }

            from = to;
        }

        return from;
    }

    private bool Set(int minutes)
    {
        bool changed = _empty || minutes != _minutes;
        _minutes = minutes;
        _empty = false;
        Show();
        return changed;
    }

    private bool Empty()
    {
        bool changed = !_empty;
        _empty = true;
        Show();
        return changed;
    }

    private void Show()
    {
        _shownIn = Culture;
        Span<char> text = stackalloc char[64];
        int length = 0;
        if (!_empty && !Value.TryFormat(text, out length, "t", _shownIn))
        {
            length = 0;
        }

        if (!Editor.Text.SequenceEqual(text[..length]))
        {
            Editor.SetText(text[..length]);
        }
    }

    private static int MinutesOf(TimeOnly time) => (time.Hour * Hour) + time.Minute;

    private static TimeOnly TimeOf(int minutes) => new(minutes / Hour, minutes % Hour);
}
