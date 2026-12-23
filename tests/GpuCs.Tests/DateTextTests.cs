using System.Globalization;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A date typed into a DateField: how it's read, and what the keys and the pointer do while it is typed.
public class DateTextTests
{
    private static readonly DateOnly Today = new(2026, 11, 10);

    private static CultureInfo DayFirst(string pattern = "dd/MM/yyyy")
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.ShortDatePattern = pattern;
        return culture;
    }

    [Test]
    [Arguments("8 Mar 2027", "2027-03-08")]
    [Arguments("8/3/2027", "2027-03-08")]
    [Arguments("8.3.27", "2027-03-08")]
    [Arguments(" 08 - 03 - 2027 ", "2027-03-08")]
    [Arguments("8/3", "2026-03-08")]
    [Arguments("2027-03-08", "2027-03-08")]
    [Arguments("0803", "2026-03-08")]
    [Arguments("080327", "2027-03-08")]
    [Arguments("08032027", "2027-03-08")]
    [Arguments("20271308", null)]
    [Arguments("20270318", "2027-03-18")]
    [Arguments("8 march", "2026-03-08")]
    [Arguments("March 8th, 2027", "2027-03-08")]
    [Arguments("Monday, 8 March 2027", "2027-03-08")]
    [Arguments("2027 mar 8", "2027-03-08")]
    [Arguments("29 feb 2028", "2028-02-29")]
    [Arguments("29 feb 2027", null)]
    [Arguments("31/4", null)]
    [Arguments("8 ma", null)]
    [Arguments("8", null)]
    [Arguments("tomorrow", null)]
    [Arguments("8/3/2027/1", null)]
    [Arguments("99999999999", null)]
    [Arguments("", null)]
    public async Task ADateIsReadAsPeopleWriteIt(string text, string? expected)
    {
        bool read = DateText.TryRead(text, "d MMM yyyy", DayFirst(), Today, out DateOnly day);
        await Assert.That(read ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null).IsEqualTo(expected);
    }

    [Test]
    [Arguments("MM/dd/yyyy", "3/8/27", "2027-03-08")]
    [Arguments("yyyy/M/d", "27/3/8", "2027-03-08")]
    [Arguments("yyyy/M/d", "3/8", "2026-03-08")]
    [Arguments("yyyy/M/d", "270308", "2027-03-08")]
    [Arguments("dd.MM.yyyy", "8/3/2027", "2027-03-08")]
    public async Task NumbersAreInTheCulturesOrder(string pattern, string text, string expected)
    {
        await Assert.That(DateText.TryRead(text, "d MMM yyyy", DayFirst(pattern), Today, out DateOnly day)).IsTrue();
        await Assert.That(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).IsEqualTo(expected);
    }

    private static HeadlessHost Open(CalendarApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 480, Height = 480, Fonts = fonts, Render = false });
        host.Settle();
        return host;
    }

    private static CalendarApp App(DateOnly? date) => new(new DateState(date, culture: DayFirst()) { Today = Today });

    [Test]
    public async Task ATypedDateIsReadOnEnterAndAsTheFocusLeaves()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        CalendarApp app = App(Today);
        using HeadlessHost host = Open(app, fonts);
        host.TypeInto("Day", "8 3 27"); // the space types one: it doesn't open the calendar
        await Assert.That(app.Date.IsOpen).IsFalse();
        await Assert.That(app.Date.Value).IsEqualTo(Today);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2027, 3, 8));
        await Assert.That(host.Find("Day", Role.TextField).Value).IsEqualTo("8 Mar 2027");
        await Assert.That(app.Changes).IsEqualTo(1);
        await Assert.That(app.Date.IsOpen).IsFalse();

        host.TypeInto("Day", "9/3");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2026, 3, 9));
        await Assert.That(app.Changes).IsEqualTo(2);

        // What can't be read puts the date back.
        host.TypeInto("Day", "soon");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Find("Day", Role.TextField).Value).IsEqualTo("9 Mar 2026");
        await Assert.That(app.Changes).IsEqualTo(2);

        // Up goes on from what is typed, whose text it leaves ready to type over.
        host.TypeInto("Day", "1/4/26");
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2026, 4, 2));
        host.Type("5/6");
        host.Key(Keys.Enter);
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2026, 6, 5));
    }

    // Deleting the text of one that may be empty clears it; of one that may not, puts it back.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task DeletingTheTextClearsAnOptionalDate(bool optional)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        CalendarApp app = App(optional ? null : Today);
        app.Date.Date = Today;
        using HeadlessHost host = Open(app, fonts);
        host.TypeInto("Day", "");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Date.Date).IsEqualTo(optional ? null : Today);
        await Assert.That(app.Changes).IsEqualTo(optional ? 1 : 0);
        await Assert.That(host.Find("Day", Role.ComboBox).Value).IsEqualTo(optional ? "" : "10 Nov 2026");
    }

    // A press on the date opens the calendar and leaves the date to be typed, the calendar following it.
    [Test]
    public async Task APressOpensTheCalendarAndTheDateCanStillBeTyped()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        CalendarApp app = App(Today);
        using HeadlessHost host = Open(app, fonts);
        host.Click("Day", Role.TextField);
        host.Settle();
        await Assert.That(app.Date.IsOpen).IsTrue();
        await Assert.That(host.Find("Day", Role.TextField).Is(SemanticState.Focused)).IsTrue();
        host.Click("Day", Role.TextField); // places the caret: the calendar stays
        host.Settle();
        await Assert.That(app.Date.IsOpen).IsTrue();
        host.TypeInto("Day", "8/3/27");
        host.Settle();
        await Assert.That(host.Find("March 2027")).IsNotNull();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Date.IsOpen).IsFalse();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2027, 3, 8));

        // Down goes into the calendar.
        host.Click("Day", Role.TextField);
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(host.Find("Monday, 8 March 2027", Role.TableCell).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Right);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2027, 3, 9));
        await Assert.That(host.Find("Day", Role.TextField).Is(SemanticState.Focused)).IsTrue();
    }

    // The clear button made the field 2 px taller, and the date was cut off beside it.
    [Test]
    public async Task ADateFieldKeepsItsHeightWithAClearButton()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        CalendarApp app = App(null);
        using HeadlessHost host = Open(app, fonts);
        float empty = host.Find("Day", Role.ComboBox).Bounds.Height;
        app.Date.Date = Today;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Find("Clear date", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Day", Role.ComboBox).Bounds.Height).IsEqualTo(empty);
    }

    // A screen reader presses the field to open and close its calendar, and sets its text.
    [Test]
    public async Task AScreenReaderOpensTheCalendarAndSetsTheDate()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        CalendarApp app = App(Today);
        using HeadlessHost host = Open(app, fonts);
        var actions = (ISemanticActions)app;
        int box = host.Find("Day", Role.ComboBox).VisualId;
        await Assert.That(actions.Activate(box)).IsTrue();
        host.Settle();
        await Assert.That(app.Date.IsOpen).IsTrue();
        await Assert.That(host.Find("Tuesday, 10 November 2026", Role.TableCell).Is(SemanticState.Focused)).IsTrue();
        await Assert.That(actions.Expand(box, false)).IsTrue();
        host.Settle();
        await Assert.That(app.Date.IsOpen).IsFalse();
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(actions.SetText(host.Find("Day", Role.TextField).VisualId, "8/3/2027")).IsTrue();
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2027, 3, 8));
    }
}
