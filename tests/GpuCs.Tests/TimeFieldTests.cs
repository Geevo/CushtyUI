using System.Globalization;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A time of day typed as people write one, stepped, and shown as the language does.</summary>
public class TimeFieldTests
{
    // The tests run with no language data, so these are written out.
    private static readonly CultureInfo British = Writes("HH:mm", "am", "pm");
    private static readonly CultureInfo American = Writes("h:mm\u202Ftt", "AM", "PM");

    private static CultureInfo Writes(string pattern, string morning, string afternoon)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.ShortTimePattern = pattern;
        culture.DateTimeFormat.AMDesignator = morning;
        culture.DateTimeFormat.PMDesignator = afternoon;
        return culture;
    }

    private sealed class TimeApp(TimeState time) : App<SubMsg>
    {
        public int Changes;

        protected override void Render()
        {
            using (Column().Pad(20).Gap(10))
            {
                TimeField(time, new SubMsg(1), label: "Starts").Width(140);
                Button("Next", new SubMsg(2));
            }
        }

        protected override void Update(UiContext ui, SubMsg message) => Changes += message.Act == 1 ? 1 : 0;
    }

    [Test]
    [Arguments("9", 9, 0)]
    [Arguments("930", 9, 30)]
    [Arguments("1430", 14, 30)]
    [Arguments("9:30", 9, 30)]
    [Arguments("9.30 pm", 21, 30)]
    [Arguments("9h30", 9, 30)]
    [Arguments("12am", 0, 0)]
    [Arguments("12:15 PM", 12, 15)]
    [Arguments("7p", 19, 0)]
    [Arguments("14:05:20", 14, 5)]
    public async Task ItReadsATimeAsPeopleTypeIt(string typed, int hour, int minute)
    {
        await Assert.That(TimeText.TryRead(typed, British, out int minutes)).IsTrue();
        await Assert.That(minutes).IsEqualTo((hour * 60) + minute);
    }

    [Test]
    [Arguments("")]
    [Arguments("noon")]
    [Arguments("25:00")]
    [Arguments("9:75")]
    [Arguments("13am")]
    [Arguments("12345")]
    [Arguments("9:30 xm")]
    public async Task ItRefusesWhatIsNoTime(string typed) =>
        await Assert.That(TimeText.TryRead(typed, British, out _)).IsFalse();

    // Whatever a language writes, its field reads back when it's left untouched.
    [Test]
    [Arguments("HH:mm", "", "")]
    [Arguments("H.mm", "ap.", "ip.")]
    [Arguments("h:mm tt", "a. m.", "p. m.")]
    [Arguments("tt h:mm", "\u4E0A\u5348", "\u4E0B\u5348")]
    [Arguments("h:mm tt", "\u0635", "\u0645")]
    [Arguments("HH 'h' mm", "AM", "PM")]
    [Arguments("H:mm '\u0447.'", "", "")]
    [Arguments("tt 'ga' h:mm", "\u014Bdi", "\u0263etr")]
    public async Task ALanguagesOwnFormReadsBack(string pattern, string morning, string afternoon)
    {
        CultureInfo culture = Writes(pattern, morning, afternoon);
        foreach (int minutes in (int[])[0, 5, 9 * 60, (12 * 60) + 30, (21 * 60) + 45])
        {
            string shown = new TimeOnly(minutes / 60, minutes % 60).ToString("t", culture);
            await Assert.That(TimeText.TryRead(shown, culture, out int read)).IsTrue().Because(shown);
            await Assert.That(read).IsEqualTo(minutes).Because(shown);
        }
    }

    [Test]
    public async Task ItIsTypedAndStepped()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var time = new TimeState(new TimeOnly(9, 7), new TimeOnly(8, 0), new TimeOnly(18, 0), step: 15, British);
        var app = new TimeApp(time);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Starts", Role.SpinButton).Value).IsEqualTo("09:07");

        host.Focus("Starts", Role.SpinButton);
        host.Key(Keys.Up); // to the next quarter
        await Assert.That(time.Value).IsEqualTo(new TimeOnly(9, 15));
        host.Key(Keys.Down);
        await Assert.That(time.Value).IsEqualTo(new TimeOnly(9, 0));
        host.Key(Keys.PageDown);
        host.Key(Keys.PageDown); // an hour before 8 isn't taken
        await Assert.That(time.Value).IsEqualTo(new TimeOnly(8, 0));
        await Assert.That(time.CanStep(-1)).IsFalse();
        await Assert.That(app.Changes).IsEqualTo(3);

        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Type("1642");
        await Assert.That(time.Value).IsEqualTo(new TimeOnly(8, 0)); // not while it's typed
        host.Key(Keys.Enter);
        await Assert.That(time.Value).IsEqualTo(new TimeOnly(16, 42));
        await Assert.That(time.Editor.Text.ToString()).IsEqualTo("16:42");

        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Type("later");
        host.Key(Keys.Tab);
        await Assert.That(time.Editor.Text.ToString()).IsEqualTo("16:42");
        await Assert.That(app.Changes).IsEqualTo(4);
    }

    [Test]
    public async Task AnOptionalOneCanBeEmptied()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var time = new TimeState(null, culture: American);
        var app = new TimeApp(time);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(time.Time).IsNull();

        host.Focus("Starts", Role.SpinButton);
        host.Type("7p");
        host.Key(Keys.Tab);
        await Assert.That(time.Time).IsEqualTo(new TimeOnly(19, 0));
        await Assert.That(time.Editor.Text.ToString()).StartsWith("7:00").And.EndsWith("PM");

        host.Focus("Starts", Role.SpinButton);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Key(Keys.Delete);
        host.Key(Keys.Tab);
        await Assert.That(time.Time).IsNull();
        await Assert.That(app.Changes).IsEqualTo(2);
        await Assert.That(() => new TimeState(TimeOnly.MinValue).Time = null).Throws<InvalidOperationException>();
    }
}
