using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct PickMsg(int Row);

/// <summary>
/// A list the user picks one row of, as both agents of the third trial built by hand from buttons: one Tab stop,
/// Up and Down moving the selection and stopping at the ends, the row moved to kept in view.
/// </summary>
public class ListBoxTests
{
    internal sealed class ListApp(int count, bool virtualize) : UiApp<PickMsg>
    {
        public int Selected;
        public int Picks;

        protected override void Render(Ui<PickMsg> ui)
        {
            ui.Root.Padding(20).Gap(8);
            ui.Button(new PickMsg(-2), "Before").Key(1);
            Element<PickMsg> list = ui.ListBox().Key(2).Label("Orders").Height(200);
            if (virtualize) list.Virtualize(count, 32).Scrollbars();
            using (var rows = list.Begin())
                for (int i = virtualize ? rows.First : 0; i < (virtualize ? rows.End : count); i++)
                    using (ui.ListItem(i == Selected, new PickMsg(i)).Key(i).Height(virtualize ? 32 : float.NaN).Begin())
                        ui.Text($"Order {i}");
            ui.Button(new PickMsg(-1), "After").Key(3);
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
            if (message.Row == -2) ScrollIntoView("order-400"); // a row that isn't realised has no element to scroll to
            if (message.Row < 0) return;
            Selected = message.Row;
            Picks++;
        }
    }

    [Test]
    public async Task AListBoxIsOneTabStopAndUpDownSelectWithoutWrapping()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp(4, virtualize: false) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();

        host.Focus("Before", Role.Button);
        host.Key(Keys.Tab); host.Settle();
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 0");
        await Assert.That(host.Find("Orders").Role).IsEqualTo(Role.ListBox);
        await Assert.That(host.Find("Order 0").Is(SemanticState.Selected)).IsTrue();

        host.Key(Keys.Down); host.Settle();
        await Assert.That(app.Selected).IsEqualTo(1);
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 1");
        host.Key(Keys.End); host.Settle();
        await Assert.That(app.Selected).IsEqualTo(3);
        int picks = app.Picks;
        host.Key(Keys.Down); host.Settle(); // the last stays the last
        await Assert.That(app.Selected).IsEqualTo(3);
        await Assert.That(app.Picks).IsEqualTo(picks);
        host.Key(Keys.Right); host.Settle(); // left and right are not the list's
        await Assert.That(app.Selected).IsEqualTo(3);
        host.Key(Keys.Home); host.Settle();
        await Assert.That(app.Selected).IsEqualTo(0);
        host.Key(Keys.Up); host.Settle();
        await Assert.That(app.Selected).IsEqualTo(0);

        // One stop: Tab leaves the list for what comes after it, Shift+Tab comes back to the selected row.
        host.Key(Keys.Down); host.Key(Keys.Down); host.Settle();
        host.Key(Keys.Tab); host.Settle();
        await Assert.That(host.Focused!.Name).IsEqualTo("After");
        host.Key(Keys.Tab, KeyModifiers.Shift); host.Settle();
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 2");
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test]
    public async Task AVirtualListBoxKeepsTheRowMovedToInView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp(500, virtualize: true) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Order 0");
        for (int i = 0; i < 40; i++) { host.Key(Keys.Down); host.Settle(); }
        await Assert.That(app.Selected).IsEqualTo(40);
        SemanticNode row = host.Focused!;
        await Assert.That(row.Name).IsEqualTo("Order 40");
        RectF list = host.Find("Orders").Bounds;
        await Assert.That(row.Bounds.Y).IsGreaterThanOrEqualTo(list.Y - 0.5f);
        await Assert.That(row.Bounds.Y + row.Bounds.Height).IsLessThanOrEqualTo(list.Y + list.Height + 0.5f);
        host.Key(Keys.End); host.Settle();
        await Assert.That(app.Selected).IsEqualTo(499);
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 499");
        host.Key(Keys.Home); host.Settle();
        await Assert.That(app.Selected).IsEqualTo(0);
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 0");
    }

    [Test]
    public async Task AScrollIntoViewThatFindsNothingSaysSo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp(500, virtualize: true) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("click \"Before\"\n"), output, interactive: false);
        string text = output.ToString();
        await Assert.That(text).Contains("note: ScrollIntoView(\"order-400\"): no element has that key");
        await Assert.That(text).Contains("ScrollToRow(listKey, row)");
    }
}

/// <summary>A dialog asking to confirm the action its page's button named: the script means the dialog's.</summary>
public class ModalLookupTests
{
    [Test]
    public async Task ANameInTheOpenDialogAndBehindItMeansTheDialogs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        int refunded = 0;
        var app = new SceneApp(ui =>
        {
            ui.Button(Msg.Toggle, "Refund").Key(1);
            if (open)
                using (ui.Dialog().Key(2).OnDismiss(Msg.Toggle).Label("Refund order").Begin())
                {
                    ui.Text("Refund $40 to the card it came from?").Key(1);
                    ui.Button(Msg.Remove, "Refund").Key(2);
                }
        }, m => { if (m == Msg.Toggle) open = !open; else if (m == Msg.Remove) { refunded++; open = false; } }) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        host.Click("Refund", Role.Button);
        host.Settle();
        await Assert.That(open).IsTrue();
        await Assert.That(host.Find("Refund order").Is(SemanticState.Modal)).IsTrue();
        host.Click("Refund", Role.Button); // was: 2 elements match
        host.Settle();
        await Assert.That(refunded).IsEqualTo(1);
        await Assert.That(open).IsFalse();
    }
}

/// <summary>The focused element going with what held it: focus goes to the nearest place still there, not nowhere.</summary>
public class OrphanFocusTests
{
    [Test]
    public async Task FocusOnARemovedElementMovesToTheNearestThatStays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int step = 0;
        var name = new TextEditor();
        var app = new SceneApp(ui =>
        {
            ui.Button(Msg.None, "Help").Key(1);
            using (ui.Column().Key(2).Gap(8).Label("Wizard").Begin())
            {
                ui.Text(step == 0 ? "Step one" : "Step two").Key(1);
                if (step == 0)
                    using (ui.Row().Key(2).Begin())
                        ui.Button(Msg.Toggle, "Next").Key(1);
                else
                {
                    ui.TextField(name, "Name").Key(3);
                    ui.Button(Msg.Toggle, "Back").Key(4);
                }
            }
        }, m => { if (m == Msg.Toggle) step = 1 - step; }) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Next", Role.Button);
        host.Key(Keys.Enter); host.Settle();
        await Assert.That(step).IsEqualTo(1);
        // Next went with its row; the wizard stayed, so focus is on its first control, not lost and not on Help.
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");
    }
}

public class FieldKeyTests
{
    // A search field over its results: Down moves through them while the caret stays in the field.
    [Test]
    public async Task AOneLineFieldWithOnKeySeesUpDownAndEnter()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var key = new KeyState();
        var search = new TextEditor();
        var seen = new List<int>();
        var app = new SceneApp(ui => ui.TextField(search, "Search").Key(1).OnKey(key, Msg.Inner),
            m => { if (m == Msg.Inner) seen.Add(key.Key); }) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Search");
        host.Key(Keys.Down); host.Key(Keys.Up); host.Key(Keys.Enter); host.Settle();
        await Assert.That(string.Join(",", seen)).IsEqualTo($"{Keys.Down},{Keys.Up},{Keys.Enter}");
        await Assert.That(host.Focused!.Name).IsEqualTo("Search");
    }
}

public class ScriptArgumentTests
{
    [Test]
    public async Task ScrollTakesARoleExpectSelectedAndGoneAndABadNumberSaysSo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListBoxTests.ListApp(500, virtualize: true) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        string Run(string script)
        {
            var output = new StringWriter();
            HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
            return output.ToString();
        }
        string ok = Run("scroll \"Orders\" listbox 400\nexpect \"Order 0\" selected\nexpect \"Order 1\" unselected\nexpect \"Order 0\" hidden\nexpect \"Order 400\" gone\n");
        await Assert.That(ok).Contains("> expect \"Order 400\" gone\nok"); // a row the list hasn't realised has no element
        await Assert.That(ok).DoesNotContain("error");
        string bad = Run("scroll \"Orders\" listbox lots\n");
        await Assert.That(bad).Contains("error: line 1: expected a number, not \"lots\"");
    }
}

public class ClickFocusTests
{
    // A mouse user clicks Refund, the confirm opens, Escape shuts it: focus is back on Refund, and Tab goes on from it.
    [Test]
    public async Task AClickedButtonTakesTheFocusQuietlyAndTabGoesOnFromIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Gap(8).Begin())
            {
                ui.Button(Msg.None, "Print").Key(1);
                ui.Button(Msg.Toggle, "Refund").Key(2);
                ui.Button(Msg.None, "Archive").Key(3);
            }
            if (open)
                using (ui.Dialog().Key(2).OnDismiss(Msg.Toggle).Label("Refund order").Begin())
                    ui.Button(Msg.Toggle, "Cancel").Key(1);
        }, m => { if (m == Msg.Toggle) open = !open; }) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Click("Refund", Role.Button); host.Settle();
        await Assert.That(open).IsTrue();
        host.Key(Keys.Escape); host.Settle();
        await Assert.That(open).IsFalse();
        await Assert.That(host.Focused?.Name).IsEqualTo("Refund");
        host.Key(Keys.Tab); host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Archive");
    }
}

public class DumpFoldTests
{
    // A test app's Orders page dumped 4.7 KB, 26 of its 36 lines off-screen rows: dump folds a run of hidden siblings.
    [Test]
    public async Task DumpFoldsHiddenRowsAndDumpAllListsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListBoxTests.ListApp(40, virtualize: false) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        string Run(string script)
        {
            var output = new StringWriter();
            HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
            return output.ToString();
        }
        string folded = Run("dump\n"), all = Run("dump all\n");
        await Assert.That(all).Contains("\"Order 39\"");
        await Assert.That(folded).Contains("more hidden: \"Order ");
        await Assert.That(folded).Contains(", … \"Order 39\" (dump all lists them)");
        await Assert.That(folded).DoesNotContain("\"Order 20\"");
        await Assert.That(folded).Contains("\"After\""); // what comes after the run is still there
        await Assert.That(folded.Length).IsLessThan(all.Length / 2);
    }
}
