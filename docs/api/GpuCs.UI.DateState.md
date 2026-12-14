# DateState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned state of a `DateField`: keep one instance per field and pass it on every render. The tree opens and closes the calendar itself, moves through it, and writes `DateState.Value` when a day is picked (or Up and Down move it on the closed field), then delivers the field's message.

- `DateState(DateOnly value, DateOnly? min = null, DateOnly? max = null, CultureInfo? culture = null)`
- `DateOnly CalendarGridStart { get; }`: First day shown in the 6-week calendar grid.
- `CultureInfo Culture { get; }`
- `DateOnly EffectiveToday { get; }`: The date highlighted as today (explicit `DateState.Today` or current local date).
- `DayOfWeek FirstDayOfWeek { get; }`: The calendar's first column.
- `string Format { get; set; }`: How the field shows the date (a `DateOnly` format string, in `DateState.Culture`).
- `bool IsOpen { get; internal set; }`: The calendar is open.
- `ReadOnlySpan<string> LongDayNames { get; }`: Full weekday column headings for screen readers.
- `DateOnly Max { get; }`
- `DateOnly MaxCalendarDate { get; }`: Latest date supported by the active calendar.
- `DateOnly Min { get; }`
- `ReadOnlySpan<string> ShortDayNames { get; }`: Short weekday column headings in week order.
- `DateOnly ShownMonth { get; }`: First day of the month currently shown in the calendar popup.
- `DateOnly? Today { get; set; }`: The day the calendar marks as today (default: the clock's). Set it for a fixed picture.
- `DateOnly Value { get; set; }`: The date, within [Min, Max].
- `DateOnly AddMonths(DateOnly day, int months)`: Adds `months` in the active calendar, clamped to its supported range.
- `void Close()`: Closes the calendar.
- `static string DayNumberLabel(int day)`: Cached string for a day-of-month number.
- `int DayOfMonth(DateOnly day)`: Day of the month in the active calendar.
- `DateOnly FirstOfMonth(DateOnly day)`: First day of `day`'s month in the active calendar.
- `int FormatValue(Span<char> dest)`: Formats `DateState.Value` into `dest` using `DateState.Format`.
- `bool InRange(DateOnly day)`: True if `day` can be picked.
- `bool SameMonth(DateOnly day, DateOnly other)`: Whether two dates fall in the same month of the active calendar.
