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
        if (max < min)
        {
            throw new ArgumentException("max must not be before min.", nameof(max));
        }

        Culture = culture ?? CultureInfo.CurrentCulture;
        DateTimeFormatInfo format = Culture.DateTimeFormat;
        _calendar = format.Calendar;

        // The culture's calendar may hold fewer days than a DateOnly (Um Al-Qura's run from 1900 to 2077): the range
        // is cut to them, as a day past them can't be named or shown in it.
        DateOnly first = DateOnly.FromDateTime(_calendar.MinSupportedDateTime);
        DateOnly last = DateOnly.FromDateTime(_calendar.MaxSupportedDateTime);
        Min = Within(min ?? first, first, last);
        Max = Within(max ?? last, first, last);
        if (Max < Min)
        {
            throw new ArgumentException("min and max are outside the culture's calendar.", nameof(culture));
        }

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

    // The culture's calendar, whose months the picker shows: a Gregorian month is not a Hijri one.
    private readonly Calendar _calendar;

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

    /// <summary>First day of the month currently shown in the calendar popup.</summary>
    public DateOnly ShownMonth => Shown;

    /// <summary>The date highlighted as today (explicit <see cref="Today"/> or current local date).</summary>
    public DateOnly EffectiveToday => TodayOrNow;

    /// <summary>First day shown in the 6-week calendar grid.</summary>
    public DateOnly CalendarGridStart => GridStart;

    /// <summary>Latest date supported by the active calendar.</summary>
    public DateOnly MaxCalendarDate => CalendarLast;

    /// <summary>Short weekday column headings in week order.</summary>
    public ReadOnlySpan<string> ShortDayNames => DayNames;

    /// <summary>Full weekday column headings for screen readers.</summary>
    public ReadOnlySpan<string> LongDayNames => DayFullNames;

    /// <summary>Cached string for a day-of-month number.</summary>
    public static string DayNumberLabel(int day) => Numbers[day];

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

    private static DateOnly Within(DateOnly day, DateOnly first, DateOnly last)
    {
        if (day < first)
        {
            return first;
        }

        return day > last ? last : day;
    }

    // The earliest and latest days the calendar holds.
    internal DateOnly CalendarFirst => DateOnly.FromDateTime(_calendar.MinSupportedDateTime);
    internal DateOnly CalendarLast => DateOnly.FromDateTime(_calendar.MaxSupportedDateTime);

    // Whether the calendar holds the day: only those it holds can be put in a cell.
    internal bool InCalendar(DateOnly day) => day >= CalendarFirst && day <= CalendarLast;

    // The day's number in its month, in the culture's calendar.
    /// <summary>Day of the month in the active calendar.</summary>
    public int DayOfMonth(DateOnly day) => _calendar.GetDayOfMonth(day.ToDateTime(TimeOnly.MinValue));

    internal int DaysInMonth(DateOnly day)
    {
        DateTime time = day.ToDateTime(TimeOnly.MinValue);
        return _calendar.GetDaysInMonth(_calendar.GetYear(time), _calendar.GetMonth(time));
    }

    /// <summary>Whether two dates fall in the same month of the active calendar.</summary>
    public bool SameMonth(DateOnly day, DateOnly other)
    {
        DateTime time = day.ToDateTime(TimeOnly.MinValue);
        DateTime otherTime = other.ToDateTime(TimeOnly.MinValue);
        return _calendar.GetYear(time) == _calendar.GetYear(otherTime)
            && _calendar.GetMonth(time) == _calendar.GetMonth(otherTime);
    }

    // The first day of the day's month in the culture's calendar, or the calendar's first day.
    /// <summary>First day of <paramref name="day"/>'s month in the active calendar.</summary>
    public DateOnly FirstOfMonth(DateOnly day)
    {
        DateOnly first = day.AddDays(1 - DayOfMonth(day));
        return first < CalendarFirst ? CalendarFirst : first;
    }

    // Months added in the culture's calendar, the day kept where the month has it, held at the calendar's first and
    // last days.
    /// <summary>Adds <paramref name="months"/> in the active calendar, clamped to its supported range.</summary>
    public DateOnly AddMonths(DateOnly day, int months)
    {
        try
        {
            return DateOnly.FromDateTime(_calendar.AddMonths(day.ToDateTime(TimeOnly.MinValue), months));
        }
        catch (ArgumentException)
        {
            return months < 0 ? CalendarFirst : CalendarLast;
        }
    }

    // Years added in the culture's calendar: the same month, by name, held at the calendar's first and last days. A
    // year's months don't all keep their numbers where years have more or fewer: a Hebrew leap year puts a month
    // before Nisan, so a month in a year's second half keeps its place from the year's end (23 Nisan 5786 is month 7
    // of 12, 23 Nisan 5787 month 8 of 13).
    internal DateOnly AddYears(DateOnly day, int years)
    {
        DateTime time = day.ToDateTime(TimeOnly.MinValue);
        try
        {
            DateTime moved = _calendar.AddYears(time, years);
            int months = _calendar.GetMonthsInYear(_calendar.GetYear(time), _calendar.GetEra(time));
            int month = _calendar.GetMonth(time);
            int year = _calendar.GetYear(moved);
            int era = _calendar.GetEra(moved);
            int movedMonths = _calendar.GetMonthsInYear(year, era);
            if (movedMonths != months && month * 2 > months)
            {
                int movedMonth = Math.Clamp(movedMonths - (months - month), 1, movedMonths);
                int movedDay = Math.Min(_calendar.GetDayOfMonth(time), _calendar.GetDaysInMonth(year, movedMonth, era));
                moved = _calendar.ToDateTime(year, movedMonth, movedDay, 0, 0, 0, 0, era);
            }

            return DateOnly.FromDateTime(moved);
        }
        catch (ArgumentException)
        {
            return years < 0 ? CalendarFirst : CalendarLast;
        }
    }

    // The first cell of the grid: the week day the month starts on, going back to the culture's first day.
    internal DateOnly GridStart
    {
        get
        {
            int back = ((int)Shown.DayOfWeek - (int)FirstDayOfWeek + 7) % 7;
            return Shown.DayNumber - back < CalendarFirst.DayNumber ? CalendarFirst : Shown.AddDays(-back);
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
    /// <summary>Formats <see cref="Value"/> into <paramref name="dest"/> using <see cref="Format"/>.</summary>
    public int FormatValue(Span<char> dest) => _value.TryFormat(dest, out int length, Format, Culture) ? length : 0;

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
