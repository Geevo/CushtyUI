using System.Globalization;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public readonly record struct FieldsMsg(int Kind);

// Fields together: a number, a decimal, a password, a date and a colour, in a form.
internal sealed class FieldsApp : App<FieldsMsg>
{
    public const int Width = 560, Height = 520;
    public static readonly CultureInfo Culture = MondayFirst();
    public readonly NumberState Quantity = new(3, 0, 20);
    public readonly NumberState Price = new(9.5, 0, 1000, 0.25, decimals: 2);
    public readonly TextEditor Password = new();
    public readonly DateState Start = new(new DateOnly(2026, 11, 14), new DateOnly(2026, 1, 1),
        new DateOnly(2027, 6, 30), Culture)
    {
        Today = new DateOnly(2026, 11, 10),
    };
    public readonly ColorState Accent = new(new ColorF(0.2f, 0.45f, 0.9f), alpha: true);
    public bool Revealed;
    public bool Asking;
    public readonly int[] Counts = new int[8];
    public double FieldTimerDue => Tree.ControlTimerDue;

    // Globalization is invariant (no culture data ships): weeks there start on Sunday, so set Monday by hand.
    private static CultureInfo MondayFirst()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        return culture;
    }

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24);
        using (Column().Id(1).Gap(12))
        {
            using (Field(CurrentUi, 1, "Quantity"))
            {
                NumberField(Quantity, new FieldsMsg(1)).Id(2).Width(120).Label("Quantity");
            }

            using (Field(CurrentUi, 2, "Price"))
            {
                NumberField(Price, new FieldsMsg(2)).Id(2).Width(140).Label("Price");
            }

            using (Field(CurrentUi, 3, "Password"))
            {
                PasswordField(Password, "Required", Revealed, new FieldsMsg(3)).Id(2).Width(220).Label("Password");
            }

            using (Field(CurrentUi, 4, "Start date"))
            {
                DateField(Start, new FieldsMsg(4)).Id(2).Width(180).Label("Start date");
            }

            using (Field(CurrentUi, 5, "Accent"))
            {
                ColorField(Accent, new FieldsMsg(5)).Id(2).Width(160).Label("Accent");
            }
        }

        if (Asking)
        {
            using (Dialog(id: 2, label: "Saving"))
            {
                Button("Done", new FieldsMsg(6)).Id(1);
            }
        }
    }

    private static Container<FieldsMsg> Field(Ui<FieldsMsg> ui, int key, string label)
    {
        Container<FieldsMsg> row = ui.Row().Id(key).Gap(16).AlignItems(Align.Center);
        ui.Text(label).Id(1).Width(100).Role(Role.Decoration);
        return row;
    }

    protected override void Update(UiContext ctx, FieldsMsg msg)
    {
        Counts[msg.Kind]++;
        if (msg.Kind == 3)
        {
            Revealed = !Revealed;
        }
    }
}

public class FieldsTests
{
    private static HeadlessHost Open(FieldsApp app, FontLibrary fonts, float scale = 1) =>
        new(app,
            new HeadlessOptions { Width = FieldsApp.Width, Height = FieldsApp.Height, Scale = scale, Fonts = fonts });

    private static void Press(HeadlessHost host, SemanticNode node) =>
        host.Click(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);

    private static void SelectAllAndType(HeadlessHost host, string text)
    {
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Type(text);
    }

    // Typed after Tab, 24.5 went in beside the 0.00 there, which made no number, so the field put 0.00 back.
    [Test]
    public async Task TabIntoAFieldSelectsItsTextSoTypingReplacesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Price", Role.SpinButton);
        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Price");
        host.Type("2.5");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Price.Value).IsEqualTo(2.5);

        // What Tab selected isn't left looking selected behind it.
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(app.Price.Editor.HasSelection).IsTrue();
        host.Key(Keys.Tab);
        await Assert.That(app.Price.Editor.HasSelection).IsFalse();
    }

    [Test]
    public async Task ANumberFieldStepsFiltersAndCommits()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Quantity", Role.SpinButton);
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(app.Quantity.Value).IsEqualTo(4);
        await Assert.That(app.Quantity.Editor.Text.ToString()).IsEqualTo("4");
        await Assert.That(app.Counts[1]).IsEqualTo(1);
        host.Key(Keys.PageUp); // ten steps, held at the maximum
        host.Settle();
        await Assert.That(app.Quantity.Value).IsEqualTo(14);
        SelectAllAndType(host, "1x2");     // letters don't go in
        await Assert.That(app.Quantity.Editor.Text.ToString()).IsEqualTo("12");
        await Assert.That(app.Quantity.Value).IsEqualTo(14); // not yet: typing isn't the value
        host.Key(Keys.Tab);                // focus leaving reads it
        host.Settle();
        await Assert.That(app.Quantity.Value).IsEqualTo(12);
        await Assert.That(app.Counts[1]).IsEqualTo(3);
        host.Focus("Quantity", Role.SpinButton);
        SelectAllAndType(host, "99");
        host.Key(Keys.Enter);              // Enter reads it, clamped
        host.Settle();
        await Assert.That(app.Quantity.Value).IsEqualTo(20);
        await Assert.That(app.Quantity.Editor.Text.ToString()).IsEqualTo("20");
        SelectAllAndType(host, "-");       // not a number: the value comes back
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Quantity.Editor.Text.ToString()).IsEqualTo("20");
        await Assert.That(app.Counts[1]).IsEqualTo(4);

        // Decimals round to the field's places; steps of a quarter.
        host.Focus("Price", Role.SpinButton);
        SelectAllAndType(host, "3,14159");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Price.Value).IsEqualTo(3.14);
        await Assert.That(app.Price.Editor.Text.ToString()).IsEqualTo("3.14");
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.Price.Value).IsEqualTo(2.89);
    }

    [Test]
    public async Task SteppersStepAndRepeatWhileHeld()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode field = host.Find("Quantity", Role.SpinButton);
        // The steppers sit at the box's right end, the up one above.
        RectF box = field.Bounds;
        float x = box.Right + 11 + 1, up = box.Y + box.Height / 4, down = box.Y + box.Height * 3 / 4;
        host.Click(x, up);
        host.Settle();
        await Assert.That(app.Quantity.Value).IsEqualTo(4);
        await Assert.That(host.Find("Quantity", Role.SpinButton).State.HasFlag(SemanticState.Focused)).IsTrue();
        host.Click(x, down);
        host.Click(x, down);
        host.Settle();
        await Assert.That(app.Quantity.Value).IsEqualTo(2);
        host.PointerDown(x, up);           // held: one step, then after 0.4 s, one every 0.06 s
        host.Advance(0.3);
        await Assert.That(app.Quantity.Value).IsEqualTo(3);
        host.Advance(0.4);
        double held = app.Quantity.Value;
        await Assert.That(held).IsGreaterThanOrEqualTo(7).And.IsLessThanOrEqualTo(9);
        host.PointerUp(x, up);
        host.Advance(0.5);
        await Assert.That(app.Quantity.Value).IsEqualTo(held);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SteppersAtTheLimitFollowTheTextBeingEdited(bool up)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        double limit = up ? app.Quantity.Max : app.Quantity.Min;
        app.Quantity.Set(limit);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();

        RectF box = host.Find("Quantity", Role.SpinButton).Bounds;
        float x = box.Right + 12;
        float y = box.Y + (box.Height * (up ? 0.25f : 0.75f));
        host.PointerDown(x, y);
        await Assert.That(host.Find("Quantity", Role.SpinButton).Is(SemanticState.Focused)).IsFalse();
        await Assert.That(double.IsPositiveInfinity(app.FieldTimerDue)).IsTrue();
        host.PointerUp(x, y);

        host.Focus("Quantity", Role.SpinButton);
        SelectAllAndType(host, up ? "19" : "1");
        host.Settle();

        await Assert.That(app.Quantity.Value).IsEqualTo(limit);
        host.Click(x, y);
        host.Settle();

        await Assert.That(app.Quantity.Editor.Text.ToString()).IsEqualTo(up ? "20" : "0");
        await Assert.That(app.Counts[1]).IsEqualTo(0);

        SelectAllAndType(host, up ? "18" : "2");
        host.Settle();
        host.PointerDown(x, y);
        await Assert.That(double.IsFinite(app.FieldTimerDue)).IsTrue();
        host.Advance(0.5);

        await Assert.That(app.Quantity.Value).IsEqualTo(limit);
        await Assert.That(app.Counts[1]).IsEqualTo(2);
        await Assert.That(double.IsPositiveInfinity(app.FieldTimerDue)).IsTrue();
        host.PointerUp(x, y);
    }

    [Test]
    public async Task APasswordShowsDotsAndCannotBeCopied()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Password", Role.PasswordText);
        host.Type("hunter2");
        host.Settle();
        await Assert.That(app.Password.Text.ToString()).IsEqualTo("hunter2");
        SemanticNode field = host.Find("Password", Role.PasswordText);
        await Assert.That(field.Value).IsEqualTo("•••••••");
        host.TextInput.Clipboard = "before";
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Key(Keys.C, KeyModifiers.Ctrl);
        host.Key(Keys.X, KeyModifiers.Ctrl);
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("before");
        await Assert.That(app.Password.Text.ToString()).IsEqualTo("hunter2");
        host.Key(Keys.End);
        host.Key(Keys.Backspace, KeyModifiers.Ctrl); // no words in a password: one character goes
        await Assert.That(app.Password.Text.ToString()).IsEqualTo("hunter");
        // No undo history: what was typed and deleted isn't kept.
        await Assert.That(app.Password.KeepsUndo).IsFalse();
        await Assert.That(app.Password.CanUndo).IsFalse();
        host.Key(Keys.Z, KeyModifiers.Ctrl);
        await Assert.That(app.Password.Text.ToString()).IsEqualTo("hunter");
        // The reveal button: pressed, the text shows and the focus stays in the field. It isn't a Tab stop.
        Press(host, host.Find("Show password", Role.Button));
        host.Settle();
        await Assert.That(app.Revealed).IsTrue();
        SemanticNode shown = host.Find("Password", Role.TextField);
        await Assert.That(shown.Value).IsEqualTo("hunter");
        await Assert.That(shown.State.HasFlag(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Tab);
        await Assert.That(host.Find("Start date", Role.TextField).State.HasFlag(SemanticState.Focused)).IsTrue();
    }

    // A held stepper went on stepping under a dialog opened while it was held, from 4 to 10 in 0.8 s.
    [Test]
    public async Task AHeldStepperStopsWhenADialogOpens()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RectF box = host.Find("Quantity", Role.SpinButton).Bounds;
        float x = box.Right + 11 + 1, up = box.Y + box.Height / 4;
        host.PointerDown(x, up);
        host.Advance(0.1);
        await Assert.That(app.Quantity.Value).IsEqualTo(4);
        app.Asking = true;
        app.Invalidate();
        host.Advance(0.8);
        await Assert.That(app.Quantity.Value).IsEqualTo(4);
        host.PointerUp(x, up);
        host.Settle();
        await Assert.That(app.Counts[1]).IsEqualTo(1);
    }

    // A number field whose Max had more places than it shows kept the Max, shown rounded, and Tab through the field
    // read the shown number back: the value changed with no edit.
    [Test]
    public async Task ANumberFieldsValueIsTheNumberItShows()
    {
        var number = new NumberState(1.25, 0, 1.25, 0.1, decimals: 1);
        await Assert.That(number.Value).IsEqualTo(1.2);
        await Assert.That(number.Editor.Text.ToString()).IsEqualTo("1.2");
        await Assert.That(number.CanStep(1)).IsFalse();
        await Assert.That(number.Commit()).IsFalse();
        await Assert.That(number.StepBy(1)).IsFalse();
        var low = new NumberState(0, 0.05, 1, 0.1, decimals: 1);
        await Assert.That(low.Value).IsEqualTo(0.1);
        await Assert.That(low.CanStep(-1)).IsFalse();
    }

    // A screen reader's value for a number field went through a float, so 1000000.01 was set as 1000000.00 though
    // typing it kept the cent. It's set as asked.
    [Test]
    public async Task AScreenReadersValueForANumberFieldKeepsItsPlaces()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var amount = new NumberState(0, 0, 10_000_000, 0.01, decimals: 2);
        var app = new SceneApp(ui => ui.NumberField(amount, Msg.Inner).Id(1).Width(200).Label("Amount"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        var actions = (ISemanticActions)app;
        await Assert.That(actions.SetValue(host.Find("Amount", Role.SpinButton).VisualId, 1_000_000.01)).IsTrue();
        host.Settle();
        await Assert.That(amount.Value).IsEqualTo(1_000_000.01);
        await Assert.That(amount.Editor.Text.ToString()).IsEqualTo("1000000.01");
    }

    // The picker put the hue and alpha of a colour set exactly on the sliders' steps: #FF000001 came out #FF000000,
    // and #6366F1 as #6365F1.
    [Test]
    public async Task AColourSetExactlyKeepsItsHex()
    {
        var accent = new ColorState(new ColorF(0x63 / 255f, 0x66 / 255f, 0xF1 / 255f));
        await Assert.That(Hex(accent.Color, false)).IsEqualTo("#6366F1");
        var faint = new ColorState(ColorF.White, alpha: true);
        faint.Hex.SetText("#FF000001");
        await Assert.That(faint.Commit()).IsTrue();
        await Assert.That(Hex(faint.Color, true)).IsEqualTo("#FF000001");
        for (int level = 0; level < 256; level++)
        {
            var color = new ColorF(level / 255f, (255 - level) / 255f, (level * 7 % 256) / 255f, level / 255f);
            await Assert.That(Hex(new ColorState(color, alpha: true).Color, true)).IsEqualTo(Hex(color, true));
        }
    }

    private static string Hex(ColorF color, bool alpha)
    {
        char[] hex = new char[9];
        return new string(hex, 0, ColorState.WriteHex(color, alpha, hex));
    }

    // A culture whose calendar is another than the Gregorian. Globalization is invariant here, and its culture takes
    // only the Gregorian calendar through the setter, so the calendar is put in its field.
    private static CultureInfo CultureWith(Calendar calendar)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        typeof(DateTimeFormatInfo)
            .GetField("calendar", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(culture.DateTimeFormat, calendar);
        return culture;
    }

    private static CultureInfo HijriUmAlQura() => CultureWith(new UmAlQuraCalendar());

    // Shift+Page Down went 12 months on, which from a Hebrew year of 12 into a leap year of 13 lands on the month
    // before the same one: 23 Nisan 5786 went to 23 Adar II 5787. A year on is the same month by name, and from a
    // leap year 12 months were right (23 Nisan 5784 to 23 Nisan 5785) and stay so.
    [Test]
    [Arguments(2026, 4, 10, 2027, 4, 30)]
    [Arguments(2024, 5, 1, 2025, 4, 21)]
    public async Task ShiftPageDownInAHebrewCalendarGoesToTheSameMonthAYearOn(
        int year, int month, int day, int nextYear, int nextMonth, int nextDay)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var start = new DateOnly(year, month, day);
        var app = new CalendarApp(new DateState(start, culture: CultureWith(new HebrewCalendar())));
        using HeadlessHost host = new(app, new HeadlessOptions { Width = 480, Height = 480, Fonts = fonts });
        host.Settle();
        host.Focus("Day", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.PageDown, KeyModifiers.Shift);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(nextYear, nextMonth, nextDay));
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.PageUp, KeyModifiers.Shift);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(start);
    }

    // A date that may be left out (a due date): made with none, it shows its placeholder and no day is selected; a
    // day picked fills it, and its clear button, or deleting its text, empties it again. A required one can't be.
    [Test]
    public async Task AnOptionalDateStartsEmptyAndIsClearedByItsButtonOrDelete()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var today = new DateOnly(2026, 11, 10);
        var app = new CalendarApp(new DateState(null, culture: CultureInfo.InvariantCulture) { Today = today });
        using HeadlessHost host = new(app, new HeadlessOptions { Width = 480, Height = 480, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Date.Date).IsNull();
        await Assert.That(app.Date.Optional).IsTrue();
        await Assert.That(host.ElementDump(0, int.MaxValue, true)).Contains("No date");
        await Assert.That(Semantics.FindAll(host.Semantics(), "Clear date", Role.Button).Count).IsEqualTo(0);

        host.Click("Day", Role.ComboBox);
        host.Settle();
        await Assert.That(host.Find("Tuesday, 10 November 2026").Is(SemanticState.Selected)).IsFalse();
        host.Click("Friday, 13 November 2026");
        host.Settle();
        await Assert.That(app.Date.Date).IsEqualTo(new DateOnly(2026, 11, 13));

        host.Click("Clear date", Role.Button);
        host.Settle();
        await Assert.That(app.Date.Date).IsNull();
        await Assert.That(host.Find("Day", Role.ComboBox).Value).IsEqualTo("");

        host.Focus("Day", Role.ComboBox);
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(app.Date.Date).IsEqualTo(today);
        host.Key(Keys.Delete);
        host.Settle();
        await Assert.That(app.Date.Date).IsNull();

        var required = new DateState(today);
        await Assert.That(required.Optional).IsFalse();
        await Assert.That(() => required.Date = null).Throws<InvalidOperationException>();
    }

    // With a dialog open a press on the form did nothing, but a screen reader's actions still focused, opened, typed
    // into and set the fields behind it.
    [Test]
    public async Task AScreenReadersActionsDontReachBehindADialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp { Asking = true };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        var actions = (ISemanticActions)app;
        int quantity = host.Find("Quantity", Role.SpinButton).VisualId;
        int price = host.Find("Price", Role.SpinButton).VisualId;
        int start = host.Find("Start date", Role.ComboBox).VisualId;
        await Assert.That(actions.SetValue(quantity, 7)).IsFalse();
        await Assert.That(actions.Step(quantity, 1)).IsFalse();
        await Assert.That(actions.Focus(quantity)).IsFalse();
        await Assert.That(actions.SetText(price, "5")).IsFalse();
        await Assert.That(actions.Activate(start)).IsFalse();
        host.Settle();
        await Assert.That(app.Quantity.Value).IsEqualTo(3);
        await Assert.That(app.Price.Editor.Text.ToString()).IsEqualTo("9.50");
        await Assert.That(app.Start.IsOpen).IsFalse();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Done");
        await Assert.That(actions.Activate(host.Find("Done", Role.Button).VisualId)).IsTrue();

        // Without the dialog, they reach the form.
        app.Asking = false;
        app.Invalidate();
        host.Settle();
        await Assert.That(actions.SetValue(host.Find("Quantity", Role.SpinButton).VisualId, 7)).IsTrue();
        await Assert.That(app.Quantity.Value).IsEqualTo(7);
    }

    // The calendar's month was the culture's (Rajab 1447, named as invariant names its seventh month) and its days
    // the Gregorian January's, from 28 December, which has no 1 Rajab (21 December) in it.
    [Test]
    public async Task ACalendarShowsTheMonthOfItsCulturesCalendar()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CalendarApp(new DateState(new DateOnly(2026, 1, 1), culture: HijriUmAlQura()));
        using HeadlessHost host = new(app, new HeadlessOptions { Width = 480, Height = 480, Fonts = fonts });
        host.Settle();
        host.Focus("Day", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Find("July 1447")).IsNotNull();
        await Assert.That(host.Find("Sunday, 1 July 1447", Role.TableCell)).IsNotNull();
        await Assert.That(host.Find("Thursday, 12 July 1447", Role.TableCell).State.HasFlag(SemanticState.Focused))
            .IsTrue();
        host.Click(host.Find("Next month", Role.Button).Bounds.Center.X, host.Find("Next month").Bounds.Center.Y);
        host.Settle();
        await Assert.That(host.Find("August 1447")).IsNotNull();
        await Assert.That(host.Find("Tuesday, 1 August 1447", Role.TableCell)).IsNotNull();
    }

    // A date past the culture's calendar threw as the field drew it; it's held at the calendar's last day.
    [Test]
    public async Task ADatePastTheCulturesCalendarIsHeldAtItsEnd()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CalendarApp(new DateState(new DateOnly(2090, 1, 1), culture: HijriUmAlQura()));
        using HeadlessHost host = new(app, new HeadlessOptions { Width = 480, Height = 480, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Date.Value).IsEqualTo(new DateOnly(2077, 11, 16));
        host.Focus("Day", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Date.IsOpen).IsTrue();
        await Assert.That(host.Find("Next month", Role.Button).State.HasFlag(SemanticState.Disabled)).IsTrue();
    }

    [Test]
    public async Task ACalendarIsDrivenFromTheKeyboard()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Start date", Role.ComboBox);
        host.Key(Keys.Up);                 // closed: a day on
        host.Settle();
        await Assert.That(app.Start.Value).IsEqualTo(new DateOnly(2026, 11, 15));
        await Assert.That(host.Find("Start date", Role.ComboBox).Value).IsEqualTo("15 Nov 2026");
        host.Key(Keys.Enter);              // opens, on the day
        host.Settle();
        await Assert.That(app.Start.IsOpen).IsTrue();
        SemanticNode day = host.Find("Sunday, 15 November 2026", Role.TableCell);
        await Assert.That(day.State.HasFlag(SemanticState.Focused)).IsTrue();
        await Assert.That(day.State.HasFlag(SemanticState.Selected)).IsTrue();
        host.Key(Keys.Right);              // Monday 16th
        host.Key(Keys.Down);               // Monday 23rd
        host.Key(Keys.End);                // Sunday 29th (the culture starts weeks on Monday)
        host.Key(Keys.Right);              // Monday 30th
        host.Key(Keys.Right);              // Tuesday 1 December: the month turns
        host.Settle();
        await Assert.That(host.Find("Tuesday, 1 December 2026", Role.TableCell).State.HasFlag(SemanticState.Focused))
            .IsTrue();
        host.Key(Keys.PageDown, KeyModifiers.Shift); // a year on: held at the end of the range, 30 June 2027
        host.Settle();
        await Assert.That(host.Find("Wednesday, 30 June 2027", Role.TableCell).State.HasFlag(SemanticState.Focused))
            .IsTrue();
        host.Key(Keys.PageUp);             // 30 May 2027
        host.Settle();
        host.Key(Keys.Enter);              // picks it: closed, focus back on the field
        host.Settle();
        await Assert.That(app.Start.Value).IsEqualTo(new DateOnly(2027, 5, 30));
        await Assert.That(app.Start.IsOpen).IsFalse();
        await Assert.That(host.Find("Start date", Role.TextField).State.HasFlag(SemanticState.Focused)).IsTrue();
        await Assert.That(app.Counts[4]).IsEqualTo(2);
        host.Key(Keys.Space);              // Escape closes without a change
        host.Settle();
        host.Key(Keys.Left);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Start.IsOpen).IsFalse();
        await Assert.That(app.Start.Value).IsEqualTo(new DateOnly(2027, 5, 30));
        await Assert.That(app.Counts[4]).IsEqualTo(2);
    }

    [Test]
    public async Task ACalendarIsDrivenWithThePointer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Start date", Role.ComboBox);
        host.Settle();
        await Assert.That(app.Start.IsOpen).IsTrue();
        host.Click("Previous month", Role.Button);
        host.Settle();
        host.Click("Saturday, 3 October 2026", Role.TableCell);
        host.Settle();
        await Assert.That(app.Start.Value).IsEqualTo(new DateOnly(2026, 10, 3));
        await Assert.That(app.Start.IsOpen).IsFalse();
        host.Click("Start date", Role.ComboBox);
        host.Settle();
        Press(host, host.Find("Quantity", Role.SpinButton)); // a press outside closes it and goes no further
        host.Settle();
        await Assert.That(app.Start.IsOpen).IsFalse();
        await Assert.That(host.Find("Quantity", Role.SpinButton).State.HasFlag(SemanticState.Focused)).IsFalse();
        // Out of the range: January 2026 has no previous month, and the days before it can't be picked.
        host.Click("Start date", Role.ComboBox);
        host.Settle();
        for (int i = 0; i < 12; i++)
        {
            host.Click("Previous month", Role.Button);
        }

        host.Settle();
        await Assert.That(host.Find("Previous month", Role.Button).State.HasFlag(SemanticState.Disabled)).IsTrue();
        SemanticNode lastOfYear = host.Find("Wednesday, 31 December 2025", Role.TableCell);
        await Assert.That(lastOfYear.State.HasFlag(SemanticState.Disabled)).IsTrue();
        host.Click("Wednesday, 31 December 2025", Role.TableCell);
        host.Settle();
        await Assert.That(app.Start.Value).IsEqualTo(new DateOnly(2026, 10, 3));
    }

    [Test]
    public async Task AColourPickerTakesDragsKeysAndHex()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Accent", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Settle();
        SemanticNode pad = host.Find("Saturation and brightness", Role.Slider);
        await Assert.That(pad.State.HasFlag(SemanticState.Focused)).IsTrue();
        // The square's corner: full saturation and brightness.
        host.PointerMove(pad.Bounds.Right - 1, pad.Bounds.Y + 1);
        host.PointerDown(pad.Bounds.Right - 1, pad.Bounds.Y + 1);
        host.DragTo(pad.Bounds.Right - 1, pad.Bounds.Y + 1, pad.Bounds.Right + 40, pad.Bounds.Y - 40);
        host.Settle();
        await Assert.That(app.Accent.Saturation).IsEqualTo(1f);
        await Assert.That(app.Accent.Brightness).IsEqualTo(1f);
        await Assert.That(app.Accent.IsOpen).IsTrue();
        host.Key(Keys.Down, KeyModifiers.Shift);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(MathF.Abs(app.Accent.Brightness - 0.9f)).IsLessThan(1e-4f);
        await Assert.That(MathF.Abs(app.Accent.Saturation - 0.99f)).IsLessThan(1e-4f);
        // The hue slider: Home is red.
        host.Key(Keys.Tab);
        await Assert.That(host.Find("Hue", Role.Slider).State.HasFlag(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(app.Accent.Hue).IsEqualTo(0f);
        // The hex: read on Enter, and shown as the colour moves.
        host.Focus("Hex", Role.TextField);
        SelectAllAndType(host, "#0f0");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Accent.Color).IsEqualTo(new ColorF(0, 1, 0, 1));
        await Assert.That(app.Accent.Hex.Text.ToString()).IsEqualTo("#00FF00FF");
        await Assert.That(host.Find("Accent", Role.ComboBox).Value).IsEqualTo("#00FF00FF");
        SelectAllAndType(host, "#12345680");
        host.Key(Keys.Escape);             // closes; the hex is read as focus leaves it
        host.Settle();
        await Assert.That(app.Accent.IsOpen).IsFalse();
        await Assert.That(app.Accent.Hex.Text.ToString()).IsEqualTo("#12345680");
        await Assert.That(host.Find("Accent", Role.ComboBox).State.HasFlag(SemanticState.Focused)).IsTrue();
        int changes = app.Counts[5];
        await Assert.That(changes).IsGreaterThanOrEqualTo(5);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task AFormWithACalendarOpenMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp { Theme = dark ? Theme.Dark : Theme.Light };
        using HeadlessHost host = Open(app, fonts, scale);
        host.Settle();
        host.Focus("Password", Role.PasswordText);
        host.Type("secret");
        host.Focus("Start date", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.Right);
        host.PointerMove(FieldsApp.Width - 2, FieldsApp.Height - 2);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"fields-calendar-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task AColourPickerMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp { Theme = dark ? Theme.Dark : Theme.Light, Revealed = true };
        app.Password.SetText("secret");
        using HeadlessHost host = Open(app, fonts, scale);
        host.Settle();
        host.Click("Accent", Role.ComboBox);
        host.Settle();
        host.Focus("Quantity", Role.SpinButton); // the ring goes round the box
        host.Settle();
        host.PointerMove(FieldsApp.Width - 2, FieldsApp.Height - 2);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"fields-colour-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersSeeSpinButtonsPasswordsACalendarAndAColourButton()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new FieldsApp(), new HeadlessOptions
        {
            Width = FieldsApp.Width,
            Height = FieldsApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "fields");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    [Test]
    public async Task NothingIsDrawnWhileACalendarOrPickerIsOpen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Start date", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Key(Keys.Down);
        host.Settle();
        int frames = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0);
        host.Key(Keys.Escape);
        host.Focus("Accent", Role.ComboBox);
        host.Key(Keys.Enter);
        host.Settle();
        frames = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0);
    }

    /// <summary>
    /// Under NativeAOT: stepping and typing into number fields, typing a password, moving through the calendar
    /// across months and picking, dragging in the colour square and the hue slider, and typing a hex allocate
    /// nothing once warm.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task FieldsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode quantity = host.Find("Quantity", Role.SpinButton);
        RectF box = quantity.Bounds;
        float sx = box.Right + 12, sy = box.Y + box.Height / 4;
        SemanticNode dateField = host.Find("Start date", Role.ComboBox),
            colorField = host.Find("Accent", Role.ComboBox);
        SemanticNode password = host.Find("Password", Role.PasswordText);
        Press(host, colorField); // the square's place, found once: finding reads the whole tree
        host.Settle();
        RectF padBox = host.Find("Saturation and brightness", Role.Slider).Bounds;
        host.Key(Keys.Escape);
        host.Settle();
        float px = padBox.X + 20, py = padBox.Y + 20;
        void Round()
        {
            Press(host, quantity);
            host.Key(Keys.Up);
            host.Key(Keys.Down);
            host.Key(Keys.A, KeyModifiers.Ctrl);
            host.Type("7");
            host.Key(Keys.Enter);
            host.Key(Keys.Tab);
            host.Settle();
            host.Click(sx, sy);
            host.Settle();
            Press(host, password);
            host.Type("abc");
            host.Key(Keys.Backspace);
            host.Key(Keys.Backspace);
            host.Key(Keys.Backspace);
            host.Settle();
            Press(host, dateField);
            host.Settle();
            host.Key(Keys.Down);   // into the calendar, on the day
            host.Key(Keys.PageDown);
            host.Settle();
            host.Key(Keys.PageUp);
            host.Settle();
            host.Key(Keys.Down);
            host.Key(Keys.Up);
            host.Key(Keys.Enter);
            host.Settle();
            Press(host, colorField);
            host.Settle();
            host.PointerMove(px, py);
            host.PointerDown(px, py);
            for (int i = 1; i <= 6; i++)
            {
                host.PointerMove(px + i * 10, py + i * 5);
            }

            for (int i = 5; i >= 0; i--)
            {
                host.PointerMove(px + i * 10, py + i * 5);
            }

            host.PointerUp(px, py);
            host.Settle();
            host.Key(Keys.Tab);
            host.Key(Keys.Right);
            host.Key(Keys.Left);
            host.Key(Keys.Escape);
            host.Settle();
        }

        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.Quantity.Value).IsEqualTo(8);
        await Assert.That(app.Password.Text.ToString()).IsEqualTo("");
        await Assert.That(app.Start.IsOpen).IsFalse();
        await Assert.That(app.Accent.IsOpen).IsFalse();
        await Allocations.AssertNone(bytes);
    }

    // An invite form: a bad email's error came under the field below the window's edge, so pressing Enter seemed to
    // do nothing (check passed it), and it took ten lines and a ScrollIntoView found by grep to tie the message to the
    // field. ui.Field names the control by its label, marks it invalid with the message as its description, and
    // scrolls the message into view when it appears.
    [Test]
    public async Task AFieldsErrorNamesItAndScrollsIntoViewWhenItAppears()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var email = new TextEditor();
        string? error = null;
        int childrenBeforeInput = -1;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Grow().Scroll().Pad(16).Gap(12))
            {
                ui.Button("Send invite", Msg.Toggle, ButtonKind.Primary).Id(1);
                ui.Box().Id(2).Height(170);
                using (ui.Field("Email address", error, "They get a link to join.").Id("email").Width(260))
                {
                    childrenBeforeInput = ui.Parent.ChildCount;
                    ui.TextField(email, "name@cushtyui.test").Id(1);
                }

                ui.Box().Id(3).Height(8);
            }
        }, _ => error = "Enter an email address like name@cushtyui.test.")
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 360, Height = 300, Fonts = fonts, Render = false });
        host.Settle();

        await Assert.That(childrenBeforeInput).IsEqualTo(1); // the field already has its label
        SemanticNode field = host.Find("Email address"); // the field, not its label
        await Assert.That(field.Role).IsEqualTo(Role.TextField);
        SemanticNode label = host.Find("Email address", Role.Text);
        await Assert.That(label.Bounds.Bottom).IsLessThanOrEqualTo(field.Bounds.Y);
        await Assert.That(field.Description).IsEqualTo("They get a link to join.");
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");

        host.Click("Send invite");
        host.Settle();
        field = host.Find("Email address", Role.TextField);
        await Assert.That(field.Is(SemanticState.Invalid)).IsTrue();
        await Assert.That(field.ToString()).Contains(" invalid");
        await Assert.That(field.Description).IsEqualTo("Enter an email address like name@cushtyui.test.");
        SemanticNode message = host.Find("Enter an email address like name@cushtyui.test.", Role.Text);
        await Assert.That(message.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(message.Bounds.Y).IsGreaterThanOrEqualTo(field.Bounds.Bottom);
        await Assert.That(message.Bounds.Bottom).IsLessThanOrEqualTo(300);
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }

    // A container marked by FieldMeta alone has no label child: its first child is the control, which takes the
    // label and the error.
    [Test]
    public async Task AContainerMarkedAsAFieldLabelsItsFirstChild()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var email = new TextEditor();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(16))
            {
                using (ui.Column(id: "email").Width(260).FieldMeta("Email address", "Enter an email address."))
                {
                    ui.TextField(email, "name@cushtyui.test").Id(1);
                }
            }
        }, _ => { })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 360, Height = 300, Fonts = fonts, Render = false });
        host.Settle();

        SemanticNode field = host.Find("Email address", Role.TextField);
        await Assert.That(field.Is(SemanticState.Invalid)).IsTrue();
        await Assert.That(field.Description).IsEqualTo("Enter an email address.");
    }

    [Test]
    public async Task AFullMultilineFieldScrolledPartWayDrawsItsTextInsideItsBorder()
    {
        // A multiline field focused and full, as the Gallery's Notes, scrolled back a little at a time so lines are
        // cut off at its top: a line passes under its border. It was drawn over it, clipped only to its outer edge.
        using FontLibrary fonts = Headless.BundledFonts();
        var notes = new TextEditor() { Multiline = true };
        var app = new SceneApp(ui => ui.TextField(notes, "Notes").Id(1).Size(300, 118).Label("Notes"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        string line = "Fields grow with what is typed into them when they are multiline, and scroll once they reach "
            + "their height. ";
        host.TypeInto("Notes", string.Concat(Enumerable.Repeat(line, 8)));
        host.Settle();
        RectF field = host.Find("Notes", Role.TextField).Bounds;
        float scale = host.Compositor.Scale;
        int top = (int)MathF.Round(field.Y * scale);
        int cut = 0;
        for (int step = 0; step < 12; step++)
        {
            host.Wheel(field.X + 40, field.Y + 40, 0, -1);
            host.Settle();

            // Every pixel of the top border's two rows, from past its rounded corner to short of the bar, is the
            // border's colour.
            var shot = host.Capture();
            for (int row = top; row < top + (int)(2 * scale); row++)
            {
                byte first = shot.Pixel((int)((field.X + 16) * scale), row)[0];
                for (float x = field.X + 16; x < field.Right - 24; x++)
                {
                    byte red = shot.Pixel((int)(x * scale), row)[0];
                    await Assert.That(red).IsEqualTo(first).Because($"step {step}, border row {row - top} at {x}");
                }
            }

            // Whether a line was cut off there: text just under the border, unlike the field's fill.
            int under = top + (int)(2 * scale);
            byte fill = shot.Pixel((int)((field.X + 16) * scale), under)[0];
            for (float x = field.X + 16; x < field.Right - 24; x++)
            {
                if (Math.Abs(shot.Pixel((int)(x * scale), under)[0] - fill) > 60)
                {
                    cut++;
                    break;
                }
            }
        }

        await Assert.That(cut).IsGreaterThan(0);
    }

    // Opened by a press, which focuses nothing, a picker closed by Escape left the keyboard nowhere.
    [Test]
    [Arguments("Date")]
    [Arguments("Colour")]
    public async Task EscapeLeavesTheFocusOnAPickerOpenedByThePointer(string name)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new PickersApp(), new HeadlessOptions { Width = 500, Height = 500, Fonts = fonts, Render = false });
        host.Settle();
        host.Click(name, Role.ComboBox);
        host.Settle();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Find(name, Role.ComboBox).Is(SemanticState.Expanded)).IsFalse();
        Role focused = name == "Date" ? Role.TextField : Role.ComboBox; // a date is typed in its text
        await Assert.That(host.Find(name, focused).Is(SemanticState.Focused)).IsTrue();
    }
}

// A password field that appears in an open dialog and is focused by its key, with a change message on each edit.
// A date field alone, in a culture of the app's choosing.
internal sealed class CalendarApp(DateState date) : App<FieldsMsg>
{
    public readonly DateState Date = date;
    public int Changes;

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24).Gap(12);
        DateField(Date, new FieldsMsg(4)).Id(1).Width(180).Label("Day");
        Button("Next", new FieldsMsg(1)).Id(2);
    }

    protected override void Update(UiContext ui, FieldsMsg message) => Changes += message.Kind == 4 ? 1 : 0;
}

internal sealed class AskPasswordApp : App<FieldsMsg>
{
    public readonly TextEditor Password = new();
    public int Changes;
    public bool Wrong;

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(20).Gap(12);
        Button("Ask", new FieldsMsg(1), id: "ask");
        string? error = Wrong ? "Wrong password" : null;
        PasswordField(Password, id: "password", label: "Password")
            .Width(220)
            .OnChange(new FieldsMsg(2)).Error(error);
    }

    protected override void Update(UiContext ui, FieldsMsg message)
    {
        if (message.Kind == 1)
        {
            Focus("password");
        }
        else
        {
            Changes++;
        }
    }
}

public class PasswordFieldTests
{
    // Focus(key) on a password field focuses its text, its onChange comes with each edit, and the headless click and
    // typeinto reach it as they do a text field.
    [Test]
    public async Task APasswordFieldIsFocusedByItsKeyAndSaysWhenItChanges()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AskPasswordApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        host.Click("Ask", Role.Button);
        host.Settle();
        await Assert.That(host.Find("Password", Role.PasswordText).Is(SemanticState.Focused)).IsTrue();

        host.Type("ab"); // one input event
        host.Key(Keys.Backspace);
        host.Settle();
        await Assert.That(app.Changes).IsEqualTo(2);

        host.Click("Ask", Role.Button);
        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Click("Password");
        host.Settle();
        await Assert.That(host.Find("Password", Role.PasswordText).Is(SemanticState.Focused)).IsTrue();

        host.TypeInto("Password", "xyz");
        host.Settle();
        await Assert.That(app.Password.Text.ToString()).IsEqualTo("xyz");
    }

    // A wrong password keeps the field red while it has the focus, which it does then, as the dialog's only field: the
    // focus ring was the accent, and only the line under it said what was wrong.
    [Test]
    public async Task AFocusedFieldWhoseValueIsWrongHasARingInTheErrorColour()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AskPasswordApp { Wrong = true };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 160, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Tab);
        host.Settle();
        SemanticNode field = host.Find("Password", Role.PasswordText);
        await Assert.That(field.Is(SemanticState.Focused)).IsTrue();
        await Assert.That(field.Is(SemanticState.Invalid)).IsTrue();
        RectF box = app.BoundsOf("password");
        ReadOnlySpan<byte> edge = host.Capture().Pixel((int)box.X, (int)(box.Y + box.Height / 2));
        ColorF error = app.Theme.Resolve(host.Ui.SystemTheme).Error;
        int[] edgeColour = [edge[0], edge[1], edge[2]];
        int[] errorColour = [(int)(error.R * 255), (int)(error.G * 255), (int)(error.B * 255)];
        for (int channel = 0; channel < 3; channel++)
        {
            await Assert.That(Math.Abs(edgeColour[channel] - errorColour[channel])).IsLessThan(40)
                .Because($"the ring's left edge is {string.Join(",", edgeColour)}");
        }
    }
}

internal sealed partial class PickersApp : App
{
    private readonly DateState _date = new(new DateOnly(2026, 5, 4));
    private readonly ColorState _colour = new(new ColorF(0, 0, 0, 1), alpha: true);

    protected override void Render()
    {
        DateField(_date, label: "Date");
        ColorField(_colour, label: "Colour");
    }
}
