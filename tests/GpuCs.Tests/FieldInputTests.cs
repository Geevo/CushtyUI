using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// What a key or a press in a form does, and in which order: Enter in a field with a value, Tab through a dialog, a
// press on something taller than what scrolls it.
public class FieldInputTests
{
    // Enter in a date, time or number field pressed the default button before the field's own command had run: a page
    // copying the field's value in it saved the old one.
    [Test]
    [Arguments("Time", "17:30")]
    [Arguments("Count", "42")]
    [Arguments("Date", "2026-04-01")]
    public async Task EnterTellsTheFieldsChangeThenPressesTheDefault(string field, string typed)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BookingForm();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.TypeInto(field, typed);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join(' ', app.Heard)).IsEqualTo("changed saved");
    }

    // The same, where hearing of the change turns the button off: the page as it is now has nothing for Enter.
    [Test]
    public async Task EnterFindsTheDefaultOfThePageTheChangeLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BookingForm { OffOnceChanged = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Click("Count");
        host.Key('a', KeyModifiers.Ctrl);
        host.Type("42");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join(' ', app.Heard)).IsEqualTo("changed");
    }

    // Tab in a dialog stopped at what a page's Tab passes over, a date field's part with no name among them.
    [Test]
    public async Task TabInADialogGoesWhereAPagesDoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string onPage = await Stops(new WhenForm { InDialog = false }, fonts);
        string inDialog = await Stops(new WhenForm { InDialog = true }, fonts);
        await Assert.That(inDialog).IsEqualTo("Start, End, Last");
        await Assert.That(onPage).IsEqualTo(inDialog);
    }

    // From Last on, so both start at the first stop.
    private static async Task<string> Stops(WhenForm app, FontLibrary fonts)
    {
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Click("Last", Role.Button);
        var names = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            host.Key(Keys.Tab);
            host.Settle();
            names.Add(MenuBarHost.Focused(host) ?? "nothing");
        }

        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo(names[1]);
        return string.Join(", ", names);
    }

    // A press on a day's hours, taller than the view they scroll in, threw the scroll to their top.
    [Test]
    public async Task APressLeavesTheScrollWhereItIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TallSurface();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.PointerMove(200, 150);
        host.Wheel(200, 150, 0, 300);
        host.Settle();
        float before = host.Find("Row 9", Role.Text).Bounds.Y;
        await Assert.That(before).IsLessThan(900);
        host.Click(200, 150);
        host.Settle();
        await Assert.That(app.Presses).IsEqualTo(1);
        await Assert.That(host.Find("Row 9", Role.Text).Bounds.Y).IsEqualTo(before);
    }
}

internal sealed partial class BookingForm : App
{
    private readonly DateState _date = new(new DateOnly(2026, 3, 9));
    private readonly TimeState _time = new(new TimeOnly(9, 0));
    private readonly NumberState _count = new(1);

    public List<string> Heard { get; } = [];
    public bool OffOnceChanged { get; init; }

    protected override void Render()
    {
        using (Content("Booking").Pad(20).Gap(12))
        {
            DateField(_date, ChangedCommand, label: "Date");
            TimeField(_time, ChangedCommand, label: "Time");
            NumberField(_count, ChangedCommand, label: "Count");
            Button("Save", SaveCommand, ButtonKind.Primary).Default().Disabled(OffOnceChanged && Heard.Count > 0);
        }
    }

    [Command]
    private void Changed() => Heard.Add("changed");

    [Command]
    private void Save() => Heard.Add("saved");
}

internal sealed partial class WhenForm : App
{
    private readonly DateState _start = new(new DateOnly(2026, 3, 9));
    private readonly TimeState _end = new(new TimeOnly(9, 0));

    public bool InDialog { get; init; }

    protected override void Render()
    {
        using (Content("When").Pad(20).Gap(12))
        {
            if (!InDialog)
            {
                Fields();
            }
        }

        if (InDialog)
        {
            using (Dialog(label: "When").Width(300).OnDismiss(NothingCommand))
            {
                Fields();
            }
        }
    }

    private void Fields()
    {
        DateField(_start, NothingCommand, label: "Start");
        Button("Skipped", NothingCommand).TabIndex(-1);
        TimeField(_end, NothingCommand, label: "End");
        Button("Last", NothingCommand);
    }

    [Command]
    private void Nothing()
    {
    }
}

internal sealed partial class TallSurface : App
{
    public int Presses { get; private set; }

    protected override void Render()
    {
        using (Content("Day"))
        using (Column(id: "view", role: Role.Region, label: "View").Grow().ScrollY())
        using (Column(id: "surface", role: Role.Group, label: "Hours").Height(2000).KeepSize()
            .Focusable().OnClick(PressCommand))
        {
            for (int row = 0; row < 20; row++)
            {
                Text($"Row {row}", id: row).Height(100);
            }
        }
    }

    [Command]
    private void Press() => Presses++;
}
