using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Which option was picked (a radio, a tab or a select option); -1 for the field after the group.</summary>
public readonly record struct Pick(int Index);

/// <summary>A button, a radio group of five sizes ("Medium" disabled), and a text field after it.</summary>
internal sealed class RadioApp : UiApp<Pick>
{
    public static readonly string[] Sizes = ["Small", "Medium", "Large", "Huge", "Giant"];
    public int Selected = 2;
    public int Picks;
    public readonly GpuCs.Text.TextEditor After = new();

    protected override void Render(Ui<Pick> ui)
    {
        ui.Root.Padding(12).Gap(8);
        ui.Box().Size(80, 24).Fill(ui.Theme.Surface).OnClick(new Pick(-1)).Label("Before");
        using (ui.RadioGroup().Label("Size").Key(1).Begin())
        {
            for (int i = 0; i < Sizes.Length; i++)
            {
                var radio = ui.Radio(Selected == i, new Pick(i), Sizes[i]).Key(10 + i);
                if (i == 1)
                {
                    radio.Disabled();
                }
            }
        }

        ui.TextField(After).Width(160).Label("After");
    }

    protected override void Update(UiContext ui, Pick message)
    {
        if (message.Index < 0)
        {
            return;
        }

        Selected = message.Index;
        Picks++;
    }

}

/// <summary>
/// A select of 30 countries ("Chile" disabled, "Canada" with a second line, "Austria" with an icon) between two
/// buttons.
/// </summary>
internal sealed class SelectApp(bool atBottom = false) : UiApp<Pick>
{
    public static readonly SelectOption[] Countries =
    [
        new("Austria", Icon: GpuCs.Imaging.VectorPath.Parse("M12 4a8 8 0 1 0 0 16a8 8 0 1 0 0-16z")),
        "Belgium", "Brazil", new("Canada", "North America"), new("Chile", Disabled: true),
        "Denmark", "Egypt", "Finland", "France", "Germany",
        "Greece", "Hungary", "India", "Ireland", "Italy", "Japan", "Kenya", "Mexico", "Nepal", "Norway",
        "Peru", "Poland", "Portugal", "Spain", "Sweden", "Togo", "Uganda", "Vietnam", "Wales", "Zambia",
    ];
    public readonly SelectState Country = new(2);
    public int Changes;

    protected override void Render(Ui<Pick> ui)
    {
        ui.Root.Padding(12).Gap(8);
        if (atBottom)
        {
            ui.Spacer();
        }

        ui.Box().Size(80, 24).Fill(ui.Theme.Surface).OnClick(new Pick(-1)).Label("Before");
        ui.Select(Country, Countries, new Pick(0)).Key(1).Width(140).Label("Country");
        ui.Box().Size(80, 24).Fill(ui.Theme.Surface).OnClick(new Pick(-1)).Label("After");
    }

    protected override void Update(UiContext ui, Pick message)
    {
        if (message.Index >= 0)
        {
            Changes++;
        }
    }
}

/// <summary>Twelve tabs (the fourth disabled) in a row too narrow for them, a panel, and a button below.</summary>
internal sealed class TabsApp : UiApp<Pick>
{
    public static readonly string[] Names =
    [
        "Inbox", "Drafts", "Sent", "Spam", "Archive", "Starred", "Snoozed", "Important", "Chats", "Scheduled", "Trash",
        "All mail",
    ];
    public int Selected;
    public int Changes;

    protected override void Render(Ui<Pick> ui)
    {
        ui.Root.Padding(12).Gap(8);
        using (ui.Tabs().Key(1).Label("Folders").Begin())
        {
            for (int i = 0; i < Names.Length; i++)
            {
                Element<Pick> tab = ui.Tab(i == Selected, new Pick(i), Names[i]).Key(i + 1);
                if (i == 3)
                {
                    tab.Disabled();
                }
            }
        }

        using (ui.TabPanel().Key(2).Label(Names[Selected]).Begin())
        {
            ui.Text(Names[Selected]);
        }

        ui.Box().Key(3).Size(80, 24).Fill(ui.Theme.Surface).OnClick(new Pick(-1)).Label("Below");
    }

    protected override void Update(UiContext ui, Pick message)
    {
        if (message.Index < 0)
        {
            return;
        }

        Selected = message.Index;
        Changes++;
    }
}

/// <summary>One of each new control, for the screen reader check.</summary>
internal sealed class ChoicesApp : UiApp<Pick>
{
    private static readonly SelectOption[] Countries = ["Austria", "Brazil", "Canada"];
    private readonly SelectState _country = new(1);
    private int _size = 1, _tab;

    protected override void Render(Ui<Pick> ui)
    {
        ui.Root.Padding(12).Gap(8);
        using (ui.RadioGroup().Key(1).Label("Size").Begin())
        {
            ui.Radio(_size == 0, new Pick(0), "Small").Key(1);
            ui.Radio(_size == 1, new Pick(1), "Medium").Key(2);
            ui.Radio(_size == 2, new Pick(2), "Large").Key(3);
        }

        ui.Select(_country, Countries, new Pick(-1)).Key(2).Width(160).Label("Country");
        using (ui.Tabs().Key(3).Label("Folders").Begin())
        {
            ui.Tab(_tab == 0, new Pick(10), "Inbox").Key(1);
            ui.Tab(_tab == 1, new Pick(11), "Sent").Key(2);
        }

        using (ui.TabPanel().Key(4).Label(_tab == 0 ? "Inbox" : "Sent").Begin())
        {
            ui.Progress(0.4f).Key(1).Width(160).Label("Upload");
        }

        ui.Spinner().Key(5).Label("Loading");
    }

    protected override void Update(UiContext ui, Pick message)
    {
        if (message.Index is >= 0 and < 3)
        {
            _size = message.Index;
        }
        else if (message.Index >= 10)
        {
            _tab = message.Index - 10;
        }
    }
}

public class ChoiceTests
{
    private static HeadlessHost Open<T>(T app, FontLibrary fonts, int width = 320, int height = 260)
        where T : DesktopApp =>
        new(app, new HeadlessOptions { Width = width, Height = height, Fonts = fonts });

    private static string Focused(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Is(SemanticState.Focused))
            {
                return node.Name;
            }
        }

        return "";
    }

    [Test]
    public async Task TabEntersARadioGroupOnItsSelectedOptionAndLeavesItWithTheNextTab()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RadioApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsEqualTo("Before");
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsEqualTo("Large");
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsEqualTo("After");
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(Focused(host)).IsEqualTo("Large");
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(Focused(host)).IsEqualTo("Before");
        await Assert.That(app.Picks).IsEqualTo(0); // Tab only focuses
    }

    [Test]
    public async Task ArrowsMoveAndSelectSkippingDisabledOptionsAndWrapping()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RadioApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Tab); // on "Large"
        host.Key(Keys.Up);
        await Assert.That(app.Selected).IsEqualTo(0); // past the disabled "Medium"
        await Assert.That(Focused(host)).IsEqualTo("Small");
        host.Key(Keys.Left);
        await Assert.That(app.Selected).IsEqualTo(4); // wraps to the end
        host.Key(Keys.Down);
        await Assert.That(app.Selected).IsEqualTo(0); // and back round
        host.Key(Keys.Right);
        await Assert.That(app.Selected).IsEqualTo(2);
        await Assert.That(Focused(host)).IsEqualTo("Large");
        await Assert.That(app.Picks).IsEqualTo(4);

        // Space on the selected option keeps it selected; Tab now enters on it.
        host.Key(Keys.Space);
        await Assert.That(app.Selected).IsEqualTo(2);
        host.Key(Keys.Tab);
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(Focused(host)).IsEqualTo("Large");
    }

    [Test]
    public async Task ARadioGroupReadsAsOneGroupOfCheckedAndUncheckedRadios()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RadioApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode group = host.Find("Size", Role.RadioGroup);
        int radios = 0;
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role != Role.RadioButton)
            {
                continue;
            }

            radios++;
            await Assert.That(node.Depth).IsEqualTo(group.Depth + 1);
            await Assert.That(node.Is(SemanticState.Checked)).IsEqualTo(node.Name == "Large");
            await Assert.That(node.Is(SemanticState.Disabled)).IsEqualTo(node.Name == "Medium");
        }

        await Assert.That(radios).IsEqualTo(5);
        await Assert.That(host.Find("Large", Role.RadioButton).ToString()).Contains("radio \"Large\" checked");

        // Clicking an option selects it.
        SemanticNode huge = host.Find("Huge", Role.RadioButton);
        host.Click(huge.Bounds.X + 4, huge.Bounds.Y + huge.Bounds.Height / 2);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(3);
        await Assert.That(host.Find("Huge", Role.RadioButton).Is(SemanticState.Checked)).IsTrue();
    }

    private static string Value(HeadlessHost host) => host.Find("Country", Role.ComboBox).Value ?? "";
    private static bool Expanded(HeadlessHost host) => host.Find("Country", Role.ComboBox).Is(SemanticState.Expanded);

    [Test]
    public async Task ASelectWorksWithTheKeyboardAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SelectApp();
        using HeadlessHost host = Open(app, fonts, 320, 400);
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsEqualTo("Country");
        await Assert.That(Value(host)).IsEqualTo("Brazil");

        // Closed: Up and Down change the value, skipping the disabled option.
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        await Assert.That(Value(host)).IsEqualTo("Denmark");
        host.Key(Keys.Up);
        host.Key(Keys.Home);
        await Assert.That(Value(host)).IsEqualTo("Austria");
        await Assert.That(app.Changes).IsEqualTo(4);

        // Space opens on the selected option; Down moves; Enter picks and closes, back on the button.
        host.Key(Keys.Space);
        host.Settle();
        await Assert.That(Expanded(host)).IsTrue();
        await Assert.That(Focused(host)).IsEqualTo("Austria");
        await Assert.That(host.Find("Austria", Role.Option).Is(SemanticState.Selected)).IsTrue();
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        await Assert.That(Focused(host)).IsEqualTo("Brazil");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(Expanded(host)).IsFalse();
        await Assert.That(Value(host)).IsEqualTo("Brazil");
        await Assert.That(Focused(host)).IsEqualTo("Country");
        await Assert.That(app.Changes).IsEqualTo(5);

        // Alt+Down opens; type-ahead moves (a pause starts over; the same letter cycles); Escape keeps the value.
        host.Key(Keys.Down, KeyModifiers.Alt);
        host.Settle();
        host.Key('p');
        await Assert.That(Focused(host)).IsEqualTo("Peru");
        host.Key('o');
        await Assert.That(Focused(host)).IsEqualTo("Poland");
        host.Advance(1.5);
        host.Key('s');
        await Assert.That(Focused(host)).IsEqualTo("Spain");
        host.Key('s');
        await Assert.That(Focused(host)).IsEqualTo("Sweden");
        host.Key(Keys.End);
        await Assert.That(Focused(host)).IsEqualTo("Zambia");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(Expanded(host)).IsFalse();
        await Assert.That(Value(host)).IsEqualTo("Brazil");
        await Assert.That(Focused(host)).IsEqualTo("Country");
        await Assert.That(app.Changes).IsEqualTo(5);

        // Enter opens too, and Enter on the selected option closes without a change.
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(Expanded(host)).IsFalse();
        await Assert.That(app.Changes).IsEqualTo(5);
    }

    [Test]
    public async Task ASelectListOpensBelowAtLeastAsWideScrollsToTheValueAndPicksOnClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SelectApp();
        app.Country.Selected = 25; // Togo, far down the list
        using HeadlessHost host = Open(app, fonts, 320, 400);
        host.Settle();
        SemanticNode button = host.Find("Country", Role.ComboBox);
        host.Click(button.Bounds.X + 10, button.Bounds.Y + 10);
        host.Settle();
        await Assert.That(Expanded(host)).IsTrue();
        SemanticNode list = FindRole(host, Role.ListBox);
        await Assert.That(list.Bounds.Y).IsGreaterThanOrEqualTo(button.Bounds.Bottom);
        await Assert.That(list.Bounds.Width).IsGreaterThanOrEqualTo(button.Bounds.Width);
        SemanticNode togo = host.Find("Togo", Role.Option);
        await Assert.That(togo.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(togo.Bounds.Y).IsGreaterThanOrEqualTo(list.Bounds.Y);
        await Assert.That(togo.Bounds.Bottom).IsLessThanOrEqualTo(list.Bounds.Bottom);
        await Assert.That(togo.Is(SemanticState.Focused)).IsFalse(); // opened by the pointer: no focus ring

        // An option with a second line is named by its label; picking it by click closes the list.
        await Assert.That(host.Find("Canada", Role.Option).Name).IsEqualTo("Canada");
        SemanticNode uganda = host.Find("Uganda", Role.Option);
        host.Click(uganda.Bounds.X + 10, uganda.Bounds.Y + uganda.Bounds.Height / 2);
        host.Settle();
        await Assert.That(Expanded(host)).IsFalse();
        await Assert.That(Value(host)).IsEqualTo("Uganda");
        await Assert.That(app.Changes).IsEqualTo(1);

        // A press outside closes without a change, and goes no further.
        host.Click(button.Bounds.X + 10, button.Bounds.Y + 10);
        host.Settle();
        await Assert.That(Expanded(host)).IsTrue();
        host.Click(300, 390);
        host.Settle();
        await Assert.That(Expanded(host)).IsFalse();
        // A press on the button while open closes it.
        host.Click(button.Bounds.X + 10, button.Bounds.Y + 10);
        host.Settle();
        host.Click(button.Bounds.X + 10, button.Bounds.Y + 10);
        host.Settle();
        await Assert.That(Expanded(host)).IsFalse();
        await Assert.That(app.Changes).IsEqualTo(1);

        // Opened by the pointer, the arrows move from the value straight away: Down, Down, Up, Enter is one on.
        host.Click(button.Bounds.X + 10, button.Bounds.Y + 10);
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Key(Keys.Up);
        await Assert.That(host.Find("Vietnam", Role.Option).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(Value(host)).IsEqualTo("Vietnam");
        await Assert.That(app.Changes).IsEqualTo(2);
        // Focus went from the list to the button, so the keyboard carries on from there.
        await Assert.That(host.Find("Country", Role.ComboBox).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Up);
        await Assert.That(Value(host)).IsEqualTo("Uganda");
    }

    [Test]
    public async Task ASelectListFlipsAboveWhenThereIsNoRoomBelow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SelectApp(atBottom: true);
        using HeadlessHost host = Open(app, fonts, 320, 400);
        host.Settle();
        SemanticNode button = host.Find("Country", Role.ComboBox);
        host.Click(button.Bounds.X + 10, button.Bounds.Y + 10);
        host.Settle();
        SemanticNode list = FindRole(host, Role.ListBox);
        await Assert.That(list.Bounds.Bottom).IsLessThanOrEqualTo(button.Bounds.Y);
        await Assert.That(list.Bounds.Y).IsGreaterThanOrEqualTo(0f);
    }

    private static SemanticNode FindRole(HeadlessHost host, Role role)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == role)
            {
                return node;
            }
        }

        throw new InvalidOperationException($"No {role}:\n{host.Dump()}");
    }

    private static string SelectedTab(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.Tab && node.Is(SemanticState.Selected))
            {
                return node.Name;
            }
        }

        return "";
    }

    // True when the accent underline is drawn under the middle of the named tab.
    private static bool UnderlineUnder(HeadlessHost host, string tab)
    {
        SemanticNode tabNode = host.Find(tab, Role.Tab), list = FindRole(host, Role.TabList);
        Span<byte> pixel = host.Capture().Pixel((int)tabNode.Bounds.Center.X, (int)list.Bounds.Bottom - 1);
        ColorF accent = Theme.Dark.Accent;
        return Math.Abs(pixel[0] - accent.R * 255) < 40
            && Math.Abs(pixel[1] - accent.G * 255) < 40
            && Math.Abs(pixel[2] - accent.B * 255) < 40;
    }

    [Test]
    public async Task TabsWorkWithTheKeyboardAndKeepTheSelectedTabInView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TabsApp { Selected = 1 };
        using HeadlessHost host = Open(app, fonts, 320, 200);
        host.Settle();
        await Assert.That(UnderlineUnder(host, "Drafts")).IsTrue();
        await Assert.That(host.Find("Drafts", Role.Tab).Is(SemanticState.Selected)).IsTrue();

        // One Tab stop, entered on the selected tab.
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsEqualTo("Drafts");
        // Right moves and selects, skipping the disabled one; Left back.
        host.Key(Keys.Right);
        host.Key(Keys.Right);
        await Assert.That(Focused(host)).IsEqualTo("Archive");
        await Assert.That(SelectedTab(host)).IsEqualTo("Archive");
        host.Key(Keys.Left);
        await Assert.That(SelectedTab(host)).IsEqualTo("Sent");
        host.Settle();
        await Assert.That(UnderlineUnder(host, "Sent")).IsTrue();
        await Assert.That(UnderlineUnder(host, "Drafts")).IsFalse();

        // End jumps to the last tab, off the right edge at first: the row scrolls it into view.
        await Assert.That(host.Find("All mail", Role.Tab).Is(SemanticState.Visible)).IsFalse();
        host.Key(Keys.End);
        host.Settle();
        SemanticNode last = host.Find("All mail", Role.Tab), list = FindRole(host, Role.TabList);
        await Assert.That(last.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(last.Bounds.Right).IsLessThanOrEqualTo(list.Bounds.Right + 0.5f);
        await Assert.That(UnderlineUnder(host, "All mail")).IsTrue();
        // Right wraps to the first; Home too.
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(SelectedTab(host)).IsEqualTo("Inbox");
        await Assert.That(host.Find("Inbox", Role.Tab).Is(SemanticState.Visible)).IsTrue();
        host.Key(Keys.End);
        host.Key(Keys.Home);
        await Assert.That(SelectedTab(host)).IsEqualTo("Inbox");

        // Tab leaves the list; Ctrl+Tab and Ctrl+Shift+Tab cycle from outside it.
        host.Key(Keys.Tab);
        await Assert.That(Focused(host)).IsEqualTo("Below");
        host.Key(Keys.Tab, KeyModifiers.Ctrl);
        await Assert.That(SelectedTab(host)).IsEqualTo("Drafts");
        host.Key(Keys.Tab, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Key(Keys.Tab, KeyModifiers.Ctrl | KeyModifiers.Shift);
        await Assert.That(SelectedTab(host)).IsEqualTo("All mail");
        await Assert.That(app.Changes).IsEqualTo(10);

        // Semantics: a named tab list of tabs, and the panel.
        await Assert.That(FindRole(host, Role.TabList).Name).IsEqualTo("Folders");
        await Assert.That(FindRole(host, Role.TabPanel).Name).IsEqualTo("All mail");
    }

    [Test]
    public async Task TheUnderlineStretchesAsItGoesAndCatchesUp()
    {
        // From Inbox to Sent, past Drafts: the leading edge goes ahead and the trailing one catches up, so on the
        // way the underline is drawn wider than either tab; it ends as wide as Sent.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TabsApp();
        using HeadlessHost host = Open(app, fonts, 320, 200);
        host.Settle();
        int resting = UnderlineWidth(host);
        SemanticNode inbox = host.Find("Inbox", Role.Tab), sent = host.Find("Sent", Role.Tab);
        await Assert.That(Math.Abs(resting - inbox.Bounds.Width)).IsLessThanOrEqualTo(2f);
        host.Click(sent.Bounds.Center.X, sent.Bounds.Center.Y);
        host.Pump();
        int widest = 0;
        for (int i = 0; i < 40; i++)
        {
            host.Advance(1.0 / 60);
            widest = Math.Max(widest, UnderlineWidth(host));
        }

        await Assert.That(widest).IsGreaterThan((int)(1.5f * Math.Max(inbox.Bounds.Width, sent.Bounds.Width)));
        host.Settle();
        await Assert.That(Math.Abs(UnderlineWidth(host) - sent.Bounds.Width)).IsLessThanOrEqualTo(2f);
        await Assert.That(UnderlineUnder(host, "Sent")).IsTrue();
    }

    // Pixels of accent along the bottom row of the tab list.
    private static int UnderlineWidth(HeadlessHost host)
    {
        SemanticNode list = FindRole(host, Role.TabList);
        RgbaImage image = host.Capture();
        ColorF accent = Theme.Dark.Accent;
        int y = (int)list.Bounds.Bottom - 1, count = 0;
        for (int x = Math.Max(0, (int)list.Bounds.X); x < Math.Min(image.Width, (int)list.Bounds.Right); x++)
        {
            Span<byte> pixel = image.Pixel(x, y);
            if (Math.Abs(pixel[0] - accent.R * 255) < 40
                && Math.Abs(pixel[1] - accent.G * 255) < 40
                && Math.Abs(pixel[2] - accent.B * 255) < 40)
            {
                count++;
            }
        }

        return count;
    }

    [Test]
    public async Task TheUnderlineSlidesAndAClickSelects()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TabsApp();
        using HeadlessHost host = Open(app, fonts, 320, 200);
        host.Settle();
        SemanticNode sent = host.Find("Sent", Role.Tab);
        int frames = host.FramesRendered;
        host.Click(sent.Bounds.Center.X, sent.Bounds.Center.Y);
        host.Pump();
        await Assert.That(app.Selected).IsEqualTo(2);
        await Assert.That(UnderlineUnder(host, "Sent")).IsFalse(); // still on its way
        host.Settle();
        await Assert.That(UnderlineUnder(host, "Sent")).IsTrue();
        await Assert.That(UnderlineUnder(host, "Inbox")).IsFalse();
        await Assert.That(host.FramesRendered - frames).IsGreaterThan(3);
        // A disabled tab ignores clicks.
        SemanticNode spam = host.Find("Spam", Role.Tab);
        host.Click(spam.Bounds.Center.X, spam.Bounds.Center.Y);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(2);
        // The wheel scrolls the row sideways.
        float x = host.Find("Sent", Role.Tab).Bounds.X;
        host.Wheel(sent.Bounds.Center.X, sent.Bounds.Center.Y, 0, 120);
        host.Settle();
        await Assert.That(host.Find("Sent", Role.Tab).Bounds.X).IsLessThan(x);
    }

    [Test, NotInParallel("atspi")] // AtSpiCheck.py finds the app by process, so one app on the bus at a time
    public async Task RadiosSelectsTabsAndProgressReadCorrectlyOverAtSpi()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new ChoicesApp(), new HeadlessOptions
        {
            Width = 320,
            Height = 400,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "choices");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    /// <summary>
    /// Under NativeAOT: opening a select, moving, picking, closing it, and changing tab allocate nothing once warm.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task SelectsAndTabsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ChoicesApp(),
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts });
        host.Settle();
        SemanticNode select = host.Find("Country", Role.ComboBox);
        SemanticNode inbox = host.Find("Inbox", Role.Tab), sent = host.Find("Sent", Role.Tab);
        void Round()
        {
            host.Click(select.Bounds.X + 10, select.Bounds.Y + 10); // open with the pointer
            host.Settle();
            host.Key(Keys.Down);
            host.Key(Keys.Enter); // Canada
            host.Settle();
            host.Key(Keys.Enter); // open with the keyboard
            host.Settle();
            host.Key(Keys.Up);
            host.Key(Keys.Enter); // Brazil
            host.Settle();
            host.Click(select.Bounds.X + 10, select.Bounds.Y + 10);
            host.Settle();
            host.Key(Keys.Escape);
            host.Settle();
            host.Click(sent.Bounds.X + 5, sent.Bounds.Y + 5);
            host.Settle();
            host.Key(Keys.Tab, KeyModifiers.Ctrl); // back to Inbox (it wraps) from the keyboard
            host.Settle();
        }

        for (int i = 0; i < 5; i++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(host.Find("Country", Role.ComboBox).Value).IsEqualTo("Brazil");
        await Assert.That(host.Find("Inbox", Role.Tab).Is(SemanticState.Selected)).IsTrue();
        await Allocations.AssertNone(bytes);
    }
}
