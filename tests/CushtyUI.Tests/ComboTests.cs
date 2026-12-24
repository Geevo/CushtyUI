using System.Globalization;
using System.Text.RegularExpressions;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public readonly record struct ComboMsg(int Kind);

// An editable combo box and a chip field, with the app filtering their suggestions.
internal sealed class ComboApp : App<ComboMsg>
{
    public const int Width = 560, Height = 420;
    public const int CountryChanged = 1, FruitChanged = 2, ToChanged = 3, Other = 4;

    public static readonly string[] Countries = BuildCountries();
    public static readonly string[] Fruits = ["Apple", "Apricot", "Banana", "Cherry", "Grape", "Mango", "Pear"];
    public static readonly string[] Contacts = ["Ann Archer", "Bob Baker", "Bea Brooks", "Cal Cole", "Dee Drake"];

    public readonly ComboState Country = new();
    public readonly ComboState Fruit = new(mustMatch: true);
    public readonly ChipState To = new();
    public readonly List<string> CountryList = [.. Countries];
    public readonly List<string> FruitList = [.. Fruits];
    public readonly List<string> ToList = [.. Contacts];
    public readonly List<(int Kind, ComboEvent Event)> Events = [];

    private static string[] BuildCountries()
    {
        string[] named = ["Austria", "Belgium", "Germany", "Georgia", "Ghana", "Greece", "Norway", "Portugal", "Spain"];
        var all = new List<string>(named);
        for (int i = 0; i < 991; i++)
        {
            all.Add($"Region {i:000}");
        }

        return [.. all];
    }

    public void Rerender() => Invalidate();

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24);
        using (Column().Id(1).Gap(14).FillWidth())
        {
            ChipField(To, ToList, new ComboMsg(ToChanged), "Recipients").Id(1).Width(420).Label("To");
            ComboBox(Country, CountryList, new ComboMsg(CountryChanged), "Country")
                .Id(2)
                .Width(260)
                .Label("Country");
            ComboBox(Fruit, FruitList, new ComboMsg(FruitChanged), "Fruit").Id(3).Width(260).Label("Fruit");
            Button("Other", new ComboMsg(Other)).Id(4);
        }
    }

    protected override void Update(UiContext ctx, ComboMsg msg)
    {
        ComboState? state = msg.Kind switch
        {
            CountryChanged => Country,
            FruitChanged => Fruit,
            ToChanged => To,
            _ => null,
        };
        if (state == null)
        {
            return;
        }

        Events.Add((msg.Kind, state.Event));
        (string[] source, List<string> list) = msg.Kind switch
        {
            CountryChanged => (Countries, CountryList),
            FruitChanged => (Fruits, FruitList),
            _ => (Contacts, ToList),
        };
        list.Clear();
        ReadOnlySpan<char> typed = state.Editor.Text.Trim();
        foreach (string candidate in source)
        {
            if (candidate.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(candidate);
            }
        }
    }
}

public class ComboTests
{
    private static HeadlessHost Open(ComboApp app, FontLibrary fonts, float scale = 1) =>
        new(app, new HeadlessOptions
        {
            Width = ComboApp.Width,
            Height = ComboApp.Height,
            Scale = scale,
            Fonts = fonts,
        });

    private static int FramesOver(HeadlessHost host, double seconds)
    {
        int before = host.FramesRendered;
        host.Advance(seconds);
        return host.FramesRendered - before;
    }

    private static int CountRole(HeadlessHost host, Role role)
    {
        int count = 0;
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == role)
            {
                count++;
            }
        }

        return count;
    }

    private static SemanticNode? Selected(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.Option && node.Is(SemanticState.Selected))
            {
                return node;
            }
        }

        return null;
    }

    [Test]
    public async Task TypingFiltersAndTheKeysTakeASuggestionWhileTheTextKeepsFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        await Assert.That(host.Find("Country", Role.ComboBox).Is(SemanticState.Expanded)).IsFalse();
        host.Focus("Country", Role.TextField);
        host.Type("ge");
        host.Settle();
        await Assert.That(app.Events[^1]).IsEqualTo((ComboApp.CountryChanged, ComboEvent.Edited));
        // Open with the app's filtered list: Germany and Georgia.
        await Assert.That(host.Find("Country", Role.ComboBox).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(CountRole(host, Role.Option)).IsEqualTo(2);
        await Assert.That(Selected(host)).IsNull();
        // The list is below the field, at least as wide.
        SemanticNode box = host.Find("Country", Role.ComboBox), germany = host.Find("Germany", Role.Option);
        await Assert.That(germany.Bounds.Y).IsGreaterThanOrEqualTo(box.Bounds.Bottom);

        host.Key(Keys.Down);
        host.Key(Keys.Down);
        await Assert.That(Selected(host)!.Name).IsEqualTo("Georgia");
        await Assert.That(host.Focused!.Role).IsEqualTo(Role.TextField); // the focus stayed in the text
        host.Key(Keys.Up);
        await Assert.That(Selected(host)!.Name).IsEqualTo("Germany");
        host.Key(Keys.Up); // back to the text: nothing active
        await Assert.That(Selected(host)).IsNull();
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Events[^1]).IsEqualTo((ComboApp.CountryChanged, ComboEvent.Picked));
        await Assert.That(app.Country.Value).IsEqualTo("Germany");
        await Assert.That(app.Country.Editor.Text.ToString()).IsEqualTo("Germany");
        await Assert.That(CountRole(host, Role.Option)).IsEqualTo(0);
        await Assert.That(host.Find("Country", Role.ComboBox).Value).IsEqualTo("Germany");

        // A click on a suggestion takes it; the focus stays in the text.
        host.Key('a', KeyModifiers.Ctrl);
        host.Type("sp");
        host.Settle();
        host.Click("Spain", Role.Option);
        host.Settle();
        await Assert.That(app.Country.Value).IsEqualTo("Spain");
        await Assert.That(host.Focused!.Role).IsEqualTo(Role.TextField);
        await Assert.That(CountRole(host, Role.Option)).IsEqualTo(0);
    }

    [Test]
    public async Task EscapeClosesThenClearsAndFreeTextIsAcceptedUnlessItMustMatch()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Country", Role.TextField);
        host.Type("Atlantis");
        host.Settle();
        await Assert.That(CountRole(host, Role.Option)).IsEqualTo(0); // nothing matches: no list
        host.Key(Keys.Enter);
        await Assert.That(app.Events[^1]).IsEqualTo((ComboApp.CountryChanged, ComboEvent.Committed));
        await Assert.That(app.Country.Value).IsEqualTo("Atlantis");

        host.Key('a', KeyModifiers.Ctrl);
        host.Type("gr");
        host.Settle();
        await Assert.That(CountRole(host, Role.Option)).IsGreaterThan(0);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(CountRole(host, Role.Option)).IsEqualTo(0);
        await Assert.That(app.Country.Editor.Text.ToString()).IsEqualTo("gr");
        host.Key(Keys.Escape); // closed: clears
        host.Settle();
        await Assert.That(app.Country.Editor.Text.ToString()).IsEqualTo("");
        await Assert.That(host.Focused!.Role).IsEqualTo(Role.TextField);
        host.Key(Keys.Escape); // empty: leaves the field
        await Assert.That(host.Focused).IsNull();

        // Fruit must match: other text goes back on leaving; a match in any case is taken as the suggestion.
        host.Focus("Fruit", Role.TextField);
        host.Type("mango");
        host.Key(Keys.Escape);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Fruit.Value).IsEqualTo("Mango");
        await Assert.That(app.Fruit.Editor.Text.ToString()).IsEqualTo("Mango");
        await Assert.That(app.Events[^1]).IsEqualTo((ComboApp.FruitChanged, ComboEvent.Picked));
        host.Focus("Fruit", Role.TextField);
        host.Key('a', KeyModifiers.Ctrl);
        host.Type("Durian");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Fruit.Editor.Text.ToString()).IsEqualTo("Mango");
        await Assert.That(app.Fruit.Value).IsEqualTo("Mango");
    }

    [Test]
    public async Task ALongListIsVirtualisedAndTheActiveSuggestionScrollsIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Country", Role.TextField);
        host.Settle();
        int blink = FramesOver(host, 2); // the caret's blink, focused with the list shut
        host.Key(Keys.Down); // opens on everything, the first active
        host.Settle();
        await Assert.That(app.Country.IsOpen).IsTrue();
        await Assert.That(Selected(host)!.Name).IsEqualTo("Austria");
        await Assert.That(CountRole(host, Role.Option)).IsLessThan(60); // of 1000
        // Idle with the list open draws nothing more than the caret's blink.
        await Assert.That(FramesOver(host, 2)).IsEqualTo(blink);
        for (int i = 0; i < 130; i++)
        {
            host.Key(Keys.PageDown);
        }

        host.Settle();
        SemanticNode active = Selected(host)
            ?? throw new InvalidOperationException($"active {app.Country.Active}\n{host.Dump()}");
        await Assert.That(app.Country.Active).IsEqualTo(ComboApp.Countries.Length - 1);
        await Assert.That(active.Name).IsEqualTo("Region 990");
        await Assert.That(active.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(CountRole(host, Role.Option)).IsLessThan(60);
        host.Key(Keys.Enter);
        await Assert.That(app.Country.Value).IsEqualTo("Region 990");
    }

    // The selected chip was an index the app's changes to the list didn't move: with Bob selected and Ann removed,
    // Delete removed Cal, now where Bob was. It follows its chip, and goes when its chip does.
    [Test]
    public async Task ASelectedChipFollowsItsChipWhenTheAppChangesTheList()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        app.To.Chips.AddRange(["Ann Archer", "Bob Baker", "Cal Cole"]);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("To", Role.TextField);
        host.Key(Keys.Backspace);
        host.Key(Keys.Left);
        await Assert.That(app.To.SelectedChip).IsEqualTo(1);
        app.To.Chips.RemoveAt(0);
        app.Rerender();
        host.Settle();
        await Assert.That(app.To.SelectedChip).IsEqualTo(0);
        host.Key(Keys.Delete);
        host.Settle();
        await Assert.That(app.To.Removed).IsEqualTo("Bob Baker");
        await Assert.That(string.Join("|", app.To.Chips)).IsEqualTo("Cal Cole");

        // With its chip gone, nothing is selected: Delete removes nothing.
        host.Key(Keys.Backspace);
        await Assert.That(app.To.SelectedChip).IsEqualTo(0);
        app.To.Chips.Clear();
        app.To.Chips.Add("Dee Drake");
        app.Rerender();
        host.Settle();
        await Assert.That(app.To.SelectedChip).IsEqualTo(-1);
        host.Key(Keys.Delete);
        host.Settle();
        await Assert.That(string.Join("|", app.To.Chips)).IsEqualTo("Dee Drake");
    }

    [Test]
    public async Task AChipFieldMakesSelectsAndRemovesChips()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("To", Role.TextField);
        // A suggestion taken makes a chip; so does Enter, or a comma, on other text.
        host.Type("bea");
        host.Settle();
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Events[^1]).IsEqualTo((ComboApp.ToChanged, ComboEvent.ChipAdded));
        host.Type("pat@cushtyui.test");
        host.Key(Keys.Enter);
        host.Type("ann archer");
        host.Settle();
        host.Type(",");
        host.Settle();
        await Assert.That(string.Join("|", app.To.Chips)).IsEqualTo("Bea Brooks|pat@cushtyui.test|Ann Archer");
        await Assert.That(app.To.Editor.Text.ToString()).IsEqualTo("");
        // Read as a list of items, each with its remove button, before the text, which keeps the focus.
        await Assert.That(host.Find("pat@cushtyui.test", Role.ListItem).Is(SemanticState.Visible)).IsTrue();
        await Assert.That(CountRole(host, Role.ListItem)).IsEqualTo(3);
        await Assert.That(host.Focused!.Role).IsEqualTo(Role.TextField);
        // The text comes after the last chip: beside it, or on the next line when there's no room (as here).
        RectF lastChip = host.Find("Ann Archer", Role.ListItem).Bounds, typing = host.Find("To", Role.TextField).Bounds;
        await Assert.That(typing.X > lastChip.Right || typing.Y >= lastChip.Bottom).IsTrue();

        // Backspace in the empty text selects the last chip; again removes it. Left and Right move; Right past the
        // last goes back to the text.
        host.Key(Keys.Backspace);
        await Assert.That(app.To.SelectedChip).IsEqualTo(2);
        host.Key(Keys.Left);
        host.Key(Keys.Left);
        host.Key(Keys.Left);
        await Assert.That(app.To.SelectedChip).IsEqualTo(0);
        host.Key(Keys.Right);
        host.Key(Keys.Delete);
        host.Settle();
        await Assert.That(app.Events[^1]).IsEqualTo((ComboApp.ToChanged, ComboEvent.ChipRemoved));
        await Assert.That(app.To.Removed).IsEqualTo("pat@cushtyui.test");
        await Assert.That(string.Join("|", app.To.Chips)).IsEqualTo("Bea Brooks|Ann Archer");
        host.Key(Keys.Backspace);
        host.Key(Keys.Right);
        host.Key(Keys.Right);
        await Assert.That(app.To.SelectedChip).IsEqualTo(-1);
        host.Key(Keys.Backspace);
        host.Key(Keys.Backspace);
        host.Settle();
        await Assert.That(string.Join("|", app.To.Chips)).IsEqualTo("Bea Brooks");
        // A chip's remove button removes it; the focus stays in the text, and Tab doesn't stop on the buttons.
        host.Click("Remove Bea Brooks", Role.Button); // named by its chip, so each row's button is its own
        host.Settle();
        await Assert.That(app.To.Chips.Count).IsEqualTo(0);
        await Assert.That(host.Focused!.Role).IsEqualTo(Role.TextField);
        host.Type("dee");
        host.Key(Keys.Tab); // leaving makes the text a chip
        host.Settle();
        await Assert.That(string.Join("|", app.To.Chips)).IsEqualTo("dee");
        await Assert.That(host.Focused!.Name).IsEqualTo("Country");

        // The same chip again, in any case, is refused: the app hears ChipRefused and the text stays to correct.
        host.Focus("To", Role.TextField);
        host.Type("DEE");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join("|", app.To.Chips)).IsEqualTo("dee");
        await Assert.That(app.Events[^1]).IsEqualTo((ComboApp.ToChanged, ComboEvent.ChipRefused));
        await Assert.That(app.To.Refused).IsEqualTo("dee");
        await Assert.That(app.To.Editor.Value).IsEqualTo("DEE");
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task ComboAndChipsMatchTheirGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp { Theme = dark ? Theme.Dark : Theme.Light };
        app.To.Chips.Add("Bea Brooks");
        app.To.Chips.Add("pat@cushtyui.test");
        using HeadlessHost host = Open(app, fonts, scale);
        host.Settle();
        host.Focus("Country", Role.TextField);
        host.Type("ge");
        host.Settle();
        host.Key(Keys.Down);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"combo-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersSeeTheComboBoxItsActiveSuggestionAndChips()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = ComboApp.Width,
            Height = ComboApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        bool pressed = false;
        // The client sets the text to "ge"; then Down, as the user would, makes a suggestion the active one.
        var (code, log) = AccessibilityTests.RunAtSpi(host, "combo", stepHost =>
        {
            if (pressed || !app.Country.IsOpen || !app.Country.Editor.Text.SequenceEqual("ge"))
            {
                return;
            }

            pressed = true;
            stepHost.Key(Keys.Down);
        });
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    private static void Press(HeadlessHost host, SemanticNode node) =>
        host.Click(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);

    [Test]
    [NotInParallel] // allocation counters
    public async Task ComboBoxesAndChipsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        app.Events.Capacity = 8192;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        // Places found once: finding reads the whole tree.
        SemanticNode country = host.Find("Country", Role.ComboBox), to = host.Find("To", Role.ComboBox);
        Press(host, to);
        host.Type("a");
        host.Settle();
        SemanticNode first = host.Find("Ann Archer", Role.Option);
        host.Key(Keys.Escape);
        host.Key(Keys.Escape);
        host.Settle();
        void Round()
        {
            // Typing filters, the keys step and Enter takes one.
            Press(host, country);
            host.Key(Keys.A, KeyModifiers.Ctrl);
            host.Type("ge");
            host.Settle();
            host.Key(Keys.Down);
            host.Key(Keys.Down);
            host.Key(Keys.Enter);
            host.Settle();
            // A long list, paged through.
            host.Key(Keys.A, KeyModifiers.Ctrl);
            host.Type("re");
            host.Settle();
            for (int i = 0; i < 6; i++)
            {
                host.Key(Keys.PageDown);
            }

            host.Settle();
            for (int i = 0; i < 6; i++)
            {
                host.Key(Keys.PageUp);
            }

            host.Settle();
            host.Key(Keys.Escape);
            host.Key(Keys.Escape);
            host.Settle();
            // Chips: one taken from the keys, one clicked, then both removed.
            Press(host, to);
            host.Type("bo");
            host.Settle();
            host.Key(Keys.Down);
            host.Key(Keys.Enter);
            host.Settle();
            host.Type("a");
            host.Settle();
            host.Click(first.Bounds.X + first.Bounds.Width / 2, first.Bounds.Y + first.Bounds.Height / 2);
            host.Settle();
            host.Type("pat@cushtyui.test,"); // typed, not a suggestion: the same text makes no new string
            host.Settle();
            for (int i = 0; i < 6; i++)
            {
                host.Key(Keys.Backspace);
            }

            host.Settle();
            host.Key(Keys.Tab);
            host.Settle();
            // Free text in the combo box, accepted with Enter.
            host.Type("Atlantis");
            host.Key(Keys.Enter);
            host.Settle();
            host.Key(Keys.Escape);
            host.Key(Keys.Escape);
            host.Key(Keys.Tab);
            host.Settle();
        }

        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.Events.Count(entry => entry is (ComboApp.CountryChanged, ComboEvent.Picked)))
            .IsEqualTo(20);
        await Assert.That(app.To.Chips.Count).IsEqualTo(0);
        await Assert.That(app.Events.Count(entry => entry.Event == ComboEvent.ChipAdded)).IsEqualTo(60);
        await Assert.That(app.Events.Count(entry => entry is (ComboApp.CountryChanged, ComboEvent.Committed)))
            .IsGreaterThanOrEqualTo(20);
        await Allocations.AssertNone(bytes);
    }

    [Test]
    public async Task AChipFieldWrapsOntoMoreLinesAsItFills()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ComboApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RectF one = host.Find("To", Role.ComboBox).Bounds;
        float countryY = host.Find("Country", Role.ComboBox).Bounds.Y;
        await Assert.That(one.Height).IsEqualTo(30);
        // Six chips don't fit 420: the field grows a line, and what follows moves down with it.
        app.To.Chips.AddRange(
            ["Ann Archer", "Bob Baker", "Bea Brooks", "Cal Cole", "Dee Drake", "someone@cushtyui.test"]);
        app.Rerender();
        host.Settle();
        RectF box = host.Find("To", Role.ComboBox).Bounds;
        RectF first = host.Find("Ann Archer", Role.ListItem).Bounds;
        RectF last = host.Find("someone@cushtyui.test", Role.ListItem).Bounds;
        RectF text = host.Find("To", Role.TextField).Bounds;
        await Assert.That(box.Height).IsGreaterThan(50);
        await Assert.That(last.Y).IsGreaterThan(first.Bottom);
        await Assert.That(last.Bottom).IsLessThanOrEqualTo(box.Bottom);
        await Assert.That(host.Find("Country", Role.ComboBox).Bounds.Y - countryY).IsEqualTo(box.Height - one.Height);
        // The text sits on the last line, after the last chip, and takes the rest of it.
        await Assert.That(text.X).IsGreaterThan(last.Right);
        await Assert.That(text.Y).IsGreaterThan(first.Bottom);
        await Assert.That(text.Right).IsEqualTo(box.Right - 3).Within(1f);
        // Removing them brings it back to one line.
        host.Focus("To", Role.TextField);
        for (int i = 0; i < 12; i++)
        {
            host.Key(Keys.Backspace);
        }

        host.Settle();
        await Assert.That(app.To.Chips.Count).IsEqualTo(0);
        await Assert.That(host.Find("To", Role.ComboBox).Bounds.Height).IsEqualTo(30);
        await Assert.That(host.Find("Country", Role.ComboBox).Bounds.Y).IsEqualTo(countryY);
    }
}

// A combo box and a chip field given everything they suggest, on a page that filters nothing.
internal sealed partial class WoodApp : App
{
    public static readonly string[] Woods = ["Ash", "Oak", "Pine", "Spruce", "Pitch pine"];
    public static readonly string[] Uses = ["Handles", "Beams", "Shelves", "Boxes", "Floors"];
    public readonly ComboState Wood = new(mustMatch: true);
    public readonly ChipState Woodpile = new();
    public int Changes;

    protected override void Render()
    {
        using (Column().Pad(16).Gap(12).Width(300))
        {
            ComboBox(Wood, Woods, ChangeCommand, "Wood", descriptions: Uses, id: "wood", label: "Wood");
            ChipField(Woodpile, Woods, ChangeCommand, id: "pile", label: "Pile");
        }
    }

    [Command]
    private void Change() => Changes++;
}

public class ComboFilterTests
{
    private static HeadlessHost Open(WoodApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 500, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static string Options(HeadlessHost host) => string.Join(
        ", ",
        host.Semantics().Where(node => node.Role == Role.Option).Select(node => $"{node.Name}: {node.Description}"));

    [Test]
    public async Task TheListShowsWhatHoldsTheTypedText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WoodApp();
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Wood", Role.TextField);
        host.Type("PI");
        host.Settle();
        await Assert.That(Options(host)).IsEqualTo("Pine: Shelves, Pitch pine: Floors");
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That((app.Wood.Value, app.Wood.Picked)).IsEqualTo(("Pitch pine", 4));

        // Opened on the wood it has, it's all of them to choose another from.
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(Options(host).Split(", ").Length).IsEqualTo(5);
    }

    [Test]
    public async Task AClickTakesTheRowClicked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WoodApp();
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Wood", Role.TextField);
        host.Type("spr");
        host.Settle();
        host.Click("Spruce", Role.Option);
        await Assert.That((app.Wood.Value, app.Wood.Picked)).IsEqualTo(("Spruce", 3));
    }

    [Test]
    public async Task WhatIsAChipAlreadyIsNotSuggested()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WoodApp();
        app.Woodpile.Chips.Add("Pine");
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Pile", Role.TextField);
        host.Type("pi");
        host.Settle();
        await Assert.That(Options(host)).IsEqualTo("Pitch pine: ");
        // Down and Enter with no frame between, as a script or a fast hand does it.
        host.Key(Keys.Escape);
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        await Assert.That(app.Woodpile.Chips[^1]).IsEqualTo("Pitch pine");
    }

    [Test]
    public async Task AnAppThatChoosesItsOwnIsShownThemAll()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WoodApp();
        app.Wood.Filters = false;
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Wood", Role.TextField);
        host.Type("timber");
        host.Settle();
        await Assert.That(Options(host).Split(", ").Length).IsEqualTo(5);
    }
}

// A combo box's suggestions with what each is for beside it, as a datalist's labels are: split sizes with their discs.
public class ComboDescriptionTests
{
    private sealed class SplitApp : App<SubMsg>
    {
        public readonly ComboState SplitSize = new();
        public readonly List<string> Sizes = ["10m", "700m", "4092m", "4480m"];
        public readonly List<string> Meant = ["10 MB", "700 MB (CD)", "4092 MB (FAT32)", "4480 MB (DVD)"];
        public bool OnADialog;

        protected override void Render()
        {
            Root.AlignItems(Align.Start).Pad(16);
            if (!OnADialog)
            {
                ComboBox(SplitSize, Sizes, new SubMsg(1), "Size", descriptions: Meant).Id(1).Width(260).Label("Split");
                return;
            }

            Box(id: 2).Width(400).Height(300).Fill(Colors.Surface); // the page under the dialog
            using (Dialog(id: 3, label: "New archive").Width(320).OnDismiss(new SubMsg(0)))
            {
                ComboBox(SplitSize, Sizes, new SubMsg(1), "Size", descriptions: Meant).Id(1).Width(260).Label("Split");
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    [Test]
    public async Task EachSuggestionShowsWhatItIsForAndTakesOnlyItsValue()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SplitApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 400, Fonts = fonts });
        host.Settle();
        host.Click("Split", Role.ComboBox);
        host.Key(Keys.Down);
        host.Settle();
        SemanticNode cd = host.Find("700m", Role.Option);
        await Assert.That(cd.Description).IsEqualTo("700 MB (CD)");
        // Drawn after the value, inside the row: parts of the option, as its name and description are read.
        string parts = host.ElementDump(parts: true);
        Match meant = Regex.Match(parts, @"Text ""700 MB \(CD\)"" \[(\d+),\d+ (\d+)x");
        await Assert.That(meant.Success).IsTrue().Because(parts);
        float meantX = float.Parse(meant.Groups[1].Value, CultureInfo.InvariantCulture);
        float meantWidth = float.Parse(meant.Groups[2].Value, CultureInfo.InvariantCulture);
        await Assert.That(meantX).IsGreaterThan(cd.Bounds.X + 60);
        await Assert.That(meantX + meantWidth).IsLessThanOrEqualTo(cd.Bounds.Right);
        await Assert.That(host.Check()).IsEmpty();

        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.SplitSize.Editor.Text.ToString()).IsEqualTo("700m");
    }

    // The description is readable on the highlighted option, in light and dark and in a dark theme an app made whose
    // muted text is 3.8:1 on its highlight (#A5ABB3 on #394B69), on a dialog too: drawn over a page that paints, a
    // dialog was left out of making text readable on its fills.
    [Test]
    [Arguments(0, false)]
    [Arguments(1, false)]
    [Arguments(2, false)]
    [Arguments(2, true)]
    public async Task ADescriptionIsReadableOnTheHighlight(int theme, bool onADialog)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        Theme own = Theme.Dark with
        {
            MutedText = ColorF.FromRgb(0xA5ABB3),
            Selection = ColorF.FromRgb(0x394B69),
        };
        var app = new SplitApp
        {
            Theme = theme switch
            {
                0 => Theme.Light,
                1 => Theme.Dark,
                _ => own,
            },
            OnADialog = onADialog,
        };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 400, Fonts = fonts });
        host.Settle();
        host.Click("Split", Role.ComboBox);
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(host.Find("700m", Role.Option).Is(SemanticState.Selected)).IsTrue();
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems).IsEmpty().Because(string.Join("\n", problems));
    }
}
