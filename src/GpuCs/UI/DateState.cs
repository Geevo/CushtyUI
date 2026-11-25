using System.Globalization;

namespace GpuCs.UI;

/// <summary>
/// A field that opens a popup the element tree opens and closes itself (a date's calendar, a colour's picker).
/// </summary>
internal interface IFieldPopup
{
    bool IsOpen { get; set; }
    bool OpenedByKey { get; set; }
    /// <summary>The popup is about to open: start it from the value.</summary>
    void Opening();
}

/// <summary>
/// App-owned state of a <see cref="Ui{TMsg}.DateField"/>: keep one instance per field and pass it on every render.
/// The tree opens and closes the calendar itself, moves through it, and writes <see cref="Value"/> when a day is
/// picked (or Up and Down move it on the closed field), then delivers the field's message.
/// </summary>
public sealed class DateState : IFieldPopup
{
    private DateOnly _value;

    /// <param name="value">The starting date.</param>
    /// <param name="min">The earliest date that can be picked (default: none).</param>
    /// <param name="max">The latest (default: none).</param>
    /// <param name="culture">Month and day names, and the first day of the week (default: the current culture).</param>
    public DateState(DateOnly value, DateOnly? min = null, DateOnly? max = null, CultureInfo? culture = null)
    {
        Min = min ?? DateOnly.MinValue;
        Max = max ?? DateOnly.MaxValue;
        if (Max < Min)
        {
            throw new ArgumentException("max must not be before min.", nameof(max));
        }

        Culture = culture ?? CultureInfo.CurrentCulture;
        DateTimeFormatInfo format = Culture.DateTimeFormat;
        FirstDayOfWeek = format.FirstDayOfWeek;
        DayNames = new string[7];
        DayFullNames = new string[7];
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)FirstDayOfWeek + i) % 7);
            DayNames[i] = format.GetShortestDayName(day);
            DayFullNames[i] = format.GetDayName(day);
        }

        _value = Clamp(value);
        Shown = FirstOfMonth(_value);
        Focus = _value;
    }

    public DateOnly Min { get; }
    public DateOnly Max { get; }

    /// <summary>The date, within [Min, Max].</summary>
    public DateOnly Value
    {
        get => _value;
        set => _value = Clamp(value);
    }

    /// <summary>
    /// How the field shows the date (a <see cref="DateOnly"/> format string, in <see cref="Culture"/>).
    /// </summary>
    public string Format { get; set; } = "d MMM yyyy";

    public CultureInfo Culture { get; }

    /// <summary>The calendar's first column.</summary>
    public DayOfWeek FirstDayOfWeek { get; }

    /// <summary>The day the calendar marks as today (default: the clock's). Set it for a fixed picture.</summary>
    public DateOnly? Today { get; set; }

    /// <summary>The calendar is open.</summary>
    public bool IsOpen { get; internal set; }

    /// <summary>Closes the calendar.</summary>
    public void Close() => IsOpen = false;

    bool IFieldPopup.IsOpen { get => IsOpen; set => IsOpen = value; }
    bool IFieldPopup.OpenedByKey { get => OpenedByKey; set => OpenedByKey = value; }

    void IFieldPopup.Opening()
    {
        Focus = _value;
        Shown = FirstOfMonth(_value);
    }

    // The month the calendar shows (its first day), and the day the keyboard is on.
    internal DateOnly Shown;
    internal DateOnly Focus;
    internal bool OpenedByKey;
    internal readonly string[] DayNames, DayFullNames;

    internal DateOnly TodayOrNow => Today ?? DateOnly.FromDateTime(DateTime.Now);

    /// <summary>True if <paramref name="day"/> can be picked.</summary>
    public bool InRange(DateOnly day) => day >= Min && day <= Max;

    internal DateOnly Clamp(DateOnly day)
    {
        if (day < Min)
        {
            return Min;
        }

        return day > Max ? Max : day;
    }

    internal static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    // The first cell of the grid: the week day the month starts on, going back to the culture's first day.
    internal DateOnly GridStart
    {
        get
        {
            int back = ((int)Shown.DayOfWeek - (int)FirstDayOfWeek + 7) % 7;
            return Shown.DayNumber - back < DateOnly.MinValue.DayNumber ? DateOnly.MinValue : Shown.AddDays(-back);
        }
    }

    // Moves the keyboard's day, showing its month; false if it can't go there (out of range).
    internal bool MoveFocus(DateOnly to)
    {
        to = Clamp(to);
        if (to == Focus)
        {
            return false;
        }

        Focus = to;
        Shown = FirstOfMonth(to);
        return true;
    }

    internal bool Pick(DateOnly day)
    {
        day = Clamp(day);
        IsOpen = false;
        if (day == _value)
        {
            return false;
        }

        _value = day;
        return true;
    }

    // Writes the field's text into dest.
    internal int FormatValue(Span<char> dest) => _value.TryFormat(dest, out int length, Format, Culture) ? length : 0;

    internal static readonly string[] Numbers = MakeNumbers();

    private static string[] MakeNumbers()
    {
        string[] numbers = new string[32];
        for (int i = 0; i < numbers.Length; i++)
        {
            numbers[i] = i.ToString(CultureInfo.InvariantCulture);
        }

        return numbers;
    }
}
