using System.Globalization;
using GpuCs.Platform;

namespace GpuCs.UI;

/// <summary>
/// App-owned state of a <c>DateField</c>: keep one instance per field and pass it on every render. The field opens and
/// closes the calendar itself, moves through it, and writes <see cref="Value"/> when a day is picked (or Up and Down
/// move it on the closed field), then delivers the field's message. A date that may be left out (a due date) is
/// <c>new DateState(null)</c>, <see cref="Optional"/>: it shows <see cref="Placeholder"/> while it has none, a button
/// that clears it while it has one, and <see cref="Date"/> is null while it has none.
/// </summary>
public sealed class DateState : ControlState, IValueSource
{
    // The field's parts; a day's is its number.
    internal const int FieldPart = -1;
    internal const int PreviousPart = -2;
    internal const int NextPart = -3;
    internal const int ClearPart = -4;

    private DateOnly _value;
    private bool _empty;

    /// <summary>A date field with a starting date, or empty, and the earliest and latest it takes.</summary>
    /// <param name="value">The starting date, or null for none: a field that may be left empty.</param>
    /// <param name="min">The earliest date that can be picked (default: none).</param>
    /// <param name="max">The latest (default: none).</param>
    /// <param name="culture">
    /// Month and day names, and the first day of the week (default: the app's language's, following it as it changes).
    /// </param>
    public DateState(DateOnly? value, DateOnly? min = null, DateOnly? max = null, CultureInfo? culture = null)
    {
        if (max < min)
        {
            throw new ArgumentException("max must not be before min.", nameof(max));
        }

        _culture = culture;

        // The culture's calendar may hold fewer days than a DateOnly (Um Al-Qura's run from 1900 to 2077): the range
        // is cut to them, as a day past them can't be named or shown in it.
        DateOnly first = DateOnly.FromDateTime(Calendar.MinSupportedDateTime);
        DateOnly last = DateOnly.FromDateTime(Calendar.MaxSupportedDateTime);
        Min = Within(min ?? first, first, last);
        Max = Within(max ?? last, first, last);
        if (Max < Min)
        {
            throw new ArgumentException("min and max are outside the culture's calendar.", nameof(culture));
        }

        _value = Clamp(value ?? DateOnly.FromDateTime(DateTime.Now));
        _empty = value is null;
        Optional = value is null;
        Shown = FirstOfMonth(_value);
        Focus = _value;
    }

    // The culture's calendar, whose months the picker shows: a Gregorian month is not a Hijri one.
    private Calendar Calendar => Culture.DateTimeFormat.Calendar; // the language shown can change it

    /// <summary>The earliest date that can be picked.</summary>
    public DateOnly Min { get; }

    /// <summary>The latest date that can be picked.</summary>
    public DateOnly Max { get; }

    /// <summary>
    /// The date, within [Min, Max]. While an <see cref="Optional"/> field has none, the day its calendar opens on
    /// (<see cref="Today"/>); <see cref="Date"/> says whether it has one.
    /// </summary>
    public DateOnly Value
    {
        get => _empty ? Clamp(TodayOrNow) : _value;
        set
        {
            _value = Clamp(value);
            _empty = false;
        }
    }

    /// <summary>
    /// The date, or null while an <see cref="Optional"/> field has none. Setting null empties it, as its clear button
    /// and Delete do.
    /// </summary>
    public DateOnly? Date
    {
        get => _empty ? null : _value;
        set
        {
            if (value is { } day)
            {
                Value = day;
                return;
            }

            if (!Optional)
            {
                throw new InvalidOperationException(
                    "Only an optional date can be empty: new DateState(null), or { Optional = true }.");
            }

            _empty = true;
        }
    }

    /// <summary>
    /// The field may be left without a date: it shows <see cref="Placeholder"/> while it has none and a button that
    /// clears it while it has one, and Delete or Backspace on it clears it too. True when made with no date.
    /// </summary>
    public bool Optional { get; init; }

    /// <summary>What an <see cref="Optional"/> field shows while it has no date.</summary>
    public string Placeholder { get => field ?? GpuCsWords.NoDate; set; }

    /// <summary>
    /// How the field shows the date (a <see cref="DateOnly"/> format string, in <see cref="Culture"/>): as the
    /// language writes one with a short month unless set, <c>8 Mar 2026</c> or <c>8. März 2026</c>.
    /// </summary>
    public string Format { get => field ?? DatePatterns.Of(Culture).Short; set; }

    /// <summary>The culture given, or the app's language's as it is now.</summary>
    public CultureInfo Culture => _culture ?? AppLanguage.Culture;

    private readonly CultureInfo? _culture;
    private CultureInfo? _namedIn; // the culture DayNames were read from

    /// <summary>The calendar's first column.</summary>
    public DayOfWeek FirstDayOfWeek
    {
        get
        {
            ReadNames();
            return field;
        }

        private set;
    }

    /// <summary>The day the calendar marks as today (default: the clock's). Set it for a fixed picture.</summary>
    public DateOnly? Today { get; set; }

    /// <summary>The calendar is open.</summary>
    public bool IsOpen { get; internal set; }

    /// <summary>Closes the calendar.</summary>
    public void Close() => IsOpen = false;

    // The month the calendar shows (its first day), and the day the keyboard is on.
    internal DateOnly Shown;
    internal DateOnly Focus;
    private bool _openedByKey;
    internal string[] DayNames
    {
        get
        {
            ReadNames();
            return field;
        }

        private set;
    } = new string[7];

    internal string[] DayFullNames
    {
        get
        {
            ReadNames();
            return field;
        }

        private set;
    } = new string[7];

    // The day names and first day of the week, read again when the language (and with it the culture) changes.
    private void ReadNames()
    {
        CultureInfo culture = Culture;
        if (ReferenceEquals(culture, _namedIn))
        {
            return;
        }

        _namedIn = culture;
        DateTimeFormatInfo format = culture.DateTimeFormat;
        DayOfWeek first = format.FirstDayOfWeek;
        FirstDayOfWeek = first;
        string[] shortest = new string[7];
        string[] full = new string[7];
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)first + i) % 7);
            shortest[i] = format.GetShortestDayName(day);
            full[i] = format.GetDayName(day);
        }

        DayNames = shortest;
        DayFullNames = full;
    }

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
    internal DateOnly CalendarFirst => DateOnly.FromDateTime(Calendar.MinSupportedDateTime);
    internal DateOnly CalendarLast => DateOnly.FromDateTime(Calendar.MaxSupportedDateTime);

    // Whether the calendar holds the day: only those it holds can be put in a cell.
    internal bool InCalendar(DateOnly day) => day >= CalendarFirst && day <= CalendarLast;

    // The day's number in its month, in the culture's calendar.
    /// <summary>Day of the month in the active calendar.</summary>
    public int DayOfMonth(DateOnly day) => Calendar.GetDayOfMonth(day.ToDateTime(TimeOnly.MinValue));

    internal int DaysInMonth(DateOnly day)
    {
        DateTime time = day.ToDateTime(TimeOnly.MinValue);
        return Calendar.GetDaysInMonth(Calendar.GetYear(time), Calendar.GetMonth(time));
    }

    /// <summary>Whether two dates fall in the same month of the active calendar.</summary>
    public bool SameMonth(DateOnly day, DateOnly other)
    {
        DateTime time = day.ToDateTime(TimeOnly.MinValue);
        DateTime otherTime = other.ToDateTime(TimeOnly.MinValue);
        return Calendar.GetYear(time) == Calendar.GetYear(otherTime)
            && Calendar.GetMonth(time) == Calendar.GetMonth(otherTime);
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
            return DateOnly.FromDateTime(Calendar.AddMonths(day.ToDateTime(TimeOnly.MinValue), months));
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
            DateTime moved = Calendar.AddYears(time, years);
            int months = Calendar.GetMonthsInYear(Calendar.GetYear(time), Calendar.GetEra(time));
            int month = Calendar.GetMonth(time);
            int year = Calendar.GetYear(moved);
            int era = Calendar.GetEra(moved);
            int movedMonths = Calendar.GetMonthsInYear(year, era);
            if (movedMonths != months && month * 2 > months)
            {
                int movedMonth = Math.Clamp(movedMonths - (months - month), 1, movedMonths);
                int movedDay = Math.Min(Calendar.GetDayOfMonth(time), Calendar.GetDaysInMonth(year, movedMonth, era));
                moved = Calendar.ToDateTime(year, movedMonth, movedDay, 0, 0, 0, 0, era);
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
        if (day == _value && !_empty)
        {
            return false;
        }

        Value = day;
        return true;
    }

    // Writes the field's text into dest.
    /// <summary>
    /// Formats <see cref="Value"/> into <paramref name="dest"/> using <see cref="Format"/>; nothing while the field has
    /// no date.
    /// </summary>
    public int FormatValue(Span<char> dest) =>
        !_empty && _value.TryFormat(dest, out int length, Format, Culture) ? length : 0;

    double IValueSource.Value => double.NaN;

    double IValueSource.Minimum => 0;

    double IValueSource.Maximum => 0;

    double IValueSource.Step => 0;

    string IValueSource.ValueText
    {
        get
        {
            Span<char> text = stackalloc char[64];
            return text[..FormatValue(text)].ToString();
        }
    }

    // The closed field: Space, Enter and Alt+Down open it, Up and Down move a day. The calendar: the arrows, Home, End,
    // Page Up and Page Down (Shift: a year) move the day, Enter and Space pick it, and Alt+Up closes it.
    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        bool activate = plain && key is Keys.Enter or Keys.KeypadEnter or Keys.Space;
        if (!IsOpen)
        {
            return FocusedPart == FieldPart && ClosedKey(key, alt, plain, activate);
        }

        switch (FocusedPart)
        {
            case null or FieldPart:
                // Opened with the pointer, nothing in it has the focus: the keys that move go to the day.
                if (plain && IsMove(key))
                {
                    FocusPart(Focus.DayNumber);
                    return true;
                }

                return false;
            case PreviousPart or NextPart:
                if (activate)
                {
                    TurnMonth(FocusedPart == NextPart ? 1 : -1);
                }

                return activate;
            case { } day:
                if (alt && key == Keys.Up)
                {
                    FocusMainPart();
                    OnDismiss();
                    return true;
                }

                return plain && DayKey(key, DateOnly.FromDayNumber(day), (modifiers & KeyModifiers.Shift) != 0);
        }
    }

    private static bool IsMove(int key) =>
        key is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End;

    private bool ClosedKey(int key, bool alt, bool plain, bool activate)
    {
        bool upOrDown = key is Keys.Up or Keys.Down;
        if (activate || (alt && upOrDown))
        {
            Open(byKey: true);
            return true;
        }

        if (plain && key is Keys.Delete or Keys.Backspace && Optional)
        {
            Clear();
            return true;
        }

        if (!plain || !upOrDown)
        {
            return false;
        }

        // An empty field starts from today; one with a date moves a day.
        DateOnly? before = Date;
        Value = before is { } day ? AddDays(day, key == Keys.Up ? 1 : -1) : TodayOrNow;
        if (Date != before)
        {
            Redraw();
            Send();
        }

        return true;
    }

    private void Clear()
    {
        if (_empty)
        {
            return;
        }

        _empty = true;
        Redraw();
        Send();
    }

    private bool DayKey(int key, DateOnly day, bool shift)
    {
        int week = ((int)day.DayOfWeek - (int)FirstDayOfWeek + 7) % 7;
        DateOnly to;
        switch (key)
        {
            case Keys.Enter or Keys.KeypadEnter or Keys.Space:
                PickDay(day);
                return true;
            case Keys.Left:
                to = AddDays(day, -1);
                break;
            case Keys.Right:
                to = AddDays(day, 1);
                break;
            case Keys.Up:
                to = AddDays(day, -7);
                break;
            case Keys.Down:
                to = AddDays(day, 7);
                break;
            case Keys.Home:
                to = AddDays(day, -week);
                break;
            case Keys.End:
                to = AddDays(day, 6 - week);
                break;
            case Keys.PageUp:
                to = shift ? AddYears(day, -1) : AddMonths(day, -1);
                break;
            case Keys.PageDown:
                to = shift ? AddYears(day, 1) : AddMonths(day, 1);
                break;
            default:
                return false;
        }

        DateOnly shown = Shown;
        Focus = day;
        if (MoveFocus(to))
        {
            FocusPart(Focus.DayNumber);
            if (Shown != shown)
            {
                Redraw();
            }
        }

        return true;
    }

    /// <inheritdoc/>
    protected override void OnClick(int part)
    {
        switch (part)
        {
            case FieldPart when IsOpen:
                OnDismiss();
                break;
            case FieldPart:
                Open(ClickedByKey);
                break;
            case PreviousPart or NextPart:
                TurnMonth(part == NextPart ? 1 : -1);
                break;
            case ClearPart:
                Clear();
                break;
            default:
                PickDay(DateOnly.FromDayNumber(part));
                break;
        }
    }

    /// <inheritdoc/>
    protected override string? NameOf(int part) =>
        part >= 0 ? DateOnly.FromDayNumber(part).ToString(DatePatterns.Of(Culture).Named, Culture) : null;

    /// <inheritdoc/>
    protected override void OnOpened()
    {
        if (_openedByKey)
        {
            FocusPart(Focus.DayNumber);
        }
    }

    /// <inheritdoc/>
    protected override void OnDismiss()
    {
        IsOpen = false;
        Redraw();
    }

    private void Open(bool byKey)
    {
        Focus = Value;
        Shown = FirstOfMonth(Focus);
        IsOpen = true;
        _openedByKey = byKey;
        Redraw();
    }

    private void TurnMonth(int by)
    {
        DateOnly shown = FirstOfMonth(AddMonths(Shown, by));
        if (shown == Shown)
        {
            return;
        }

        Shown = shown;
        int day = Math.Min(DayOfMonth(Focus), DaysInMonth(shown));
        Focus = Clamp(shown.AddDays(day - 1));
        Redraw();
    }

    // The calendar closes, and the focus, if it was in it, goes back to the field.
    private void PickDay(DateOnly day)
    {
        if (FocusedPart is not (null or FieldPart))
        {
            FocusMainPart();
        }

        if (Pick(day))
        {
            Send();
        }

        Redraw();
    }

    private static DateOnly AddDays(DateOnly day, int days)
    {
        long dayNumber = (long)day.DayNumber + days;
        long clamped = Math.Clamp(dayNumber, DateOnly.MinValue.DayNumber, DateOnly.MaxValue.DayNumber);
        return DateOnly.FromDayNumber((int)clamped);
    }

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
