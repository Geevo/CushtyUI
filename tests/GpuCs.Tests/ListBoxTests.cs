using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct PickMsg(int Row);

/// <summary>
/// A list the user picks one row of, rather than one built by hand from buttons: one Tab stop,
/// Up and Down moving the selection and stopping at the ends, the row moved to kept in view.
/// </summary>
public class ListBoxTests
{
    internal sealed class ListApp(int count, bool virtualize) : App<PickMsg>
    {
        public int Selected;
        public int Picks;

        protected override void Render()
        {
            Root.Pad(20).Gap(8);
            Button("Before", new PickMsg(-2)).Id(1);
            Element<PickMsg> list = ListBox().Id(2).Label("Orders").Height(200);
            if (virtualize)
            {
                list.Virtualize(count, 32).Scrollbars();
            }

            using (Container<PickMsg> open = Within(list))
            {
                VirtualWindow rows = open.RowsOnScreen;
                for (int i = virtualize ? rows.First : 0; i < (virtualize ? rows.End : count); i++)
                {
                    using (ListItem(i == Selected, new PickMsg(i))
                        .Id(i)
                        .Height(virtualize ? 32 : Length.Auto))
                    {
                        Text($"Order {i}");
                    }
                }
            }

            Button("After", new PickMsg(-1)).Id(3);
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
            if (message.Row == -2)
            {
                ScrollIntoView("order-400"); // a row that isn't realised has no element to scroll to
            }

            if (message.Row < 0)
            {
                return;
            }

            Selected = message.Row;
            Picks++;
        }
    }

    [Test]
    public async Task AListBoxIsOneTabStopAndUpDownSelectWithoutWrapping()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp(4, virtualize: false) { Theme = Theme.Dark };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();

        host.Focus("Before", Role.Button);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 0");
        await Assert.That(host.Find("Orders").Role).IsEqualTo(Role.ListBox);
        await Assert.That(host.Find("Order 0").Is(SemanticState.Selected)).IsTrue();

        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(1);
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 1");
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(3);
        int picks = app.Picks;
        host.Key(Keys.Down);
        host.Settle(); // the last stays the last
        await Assert.That(app.Selected).IsEqualTo(3);
        await Assert.That(app.Picks).IsEqualTo(picks);
        host.Key(Keys.Right);
        host.Settle(); // left and right are not the list's
        await Assert.That(app.Selected).IsEqualTo(3);
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(0);
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(0);

        // One stop: Tab leaves the list for what comes after it, Shift+Tab comes back to the selected row.
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Settle();
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused!.Name).IsEqualTo("After");
        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 2");
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test]
    public async Task AVirtualListBoxKeepsTheRowMovedToInView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp(500, virtualize: true) { Theme = Theme.Dark };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Order 0");
        for (int i = 0; i < 40; i++)
        {
            host.Key(Keys.Down);
            host.Settle();
        }

        await Assert.That(app.Selected).IsEqualTo(40);
        SemanticNode row = host.Focused!;
        await Assert.That(row.Name).IsEqualTo("Order 40");
        RectF list = host.Find("Orders").Bounds;
        await Assert.That(row.Bounds.Y).IsGreaterThanOrEqualTo(list.Y - 0.5f);
        await Assert.That(row.Bounds.Y + row.Bounds.Height).IsLessThanOrEqualTo(list.Y + list.Height + 0.5f);
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(499);
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 499");
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(0);
        await Assert.That(host.Focused!.Name).IsEqualTo("Order 0");
    }

    [Test]
    public async Task AScrollIntoViewThatFindsNothingSaysSo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp(500, virtualize: true) { Theme = Theme.Dark };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("click \"Before\"\n"), output, interactive: false);
        string text = output.ToString();
        await Assert.That(text).Contains("note: ScrollIntoView(\"order-400\"): no element has that id");
        await Assert.That(text).Contains("ScrollToRow(listId, row)");
    }

    [Test]
    public async Task AListBoxAndItsItemsOpenAsTheyreMade()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TextLayoutTests.SpacedApp { Theme = Theme.Dark };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts, Render = false });
        host.Settle();

        await Assert.That(host.Find("Threads").Role).IsEqualTo(Role.ListBox);
        await Assert.That(host.Find("Thread 1").Role).IsEqualTo(Role.Option);
        await Assert.That(host.Find("Thread 0").Is(SemanticState.Selected)).IsTrue();
        await Assert.That(host.Find("Thread 1").Bounds.Height).IsEqualTo(40f);
        // A list given no height fits its rows, though it scrolls when given one they don't fit.
        await Assert.That(host.Find("Threads").Bounds.Bottom).IsEqualTo(host.Find("Thread 2").Bounds.Bottom);

        host.Click("Thread 2", Role.Option);
        host.Settle();
        await Assert.That(app.Selected).IsEqualTo(2);
        await Assert.That(host.Find("Thread 2").Is(SemanticState.Selected)).IsTrue();
    }

    // A list given no height beside something else in a row fits its rows as it does in a column: what lets it scroll
    // when given a height they don't fit doesn't make it nothing tall where it's given none.
    internal sealed class ListInRowApp : App<PickMsg>
    {
        protected override void Render()
        {
            using (Row().Gap(8))
            {
                Text("Pick one");
                using (ListBox(id: 1, label: "Threads"))
                {
                    for (int row = 0; row < 3; row++)
                    {
                        using (ListItem(row == 0, new PickMsg(row), id: row).Height(40))
                        {
                            Text($"Thread {row}");
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message) { }
    }

    [Test]
    public async Task AListBoxInARowFitsItsRows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ListInRowApp { Theme = Theme.Dark },
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Find("Threads").Bounds.Bottom).IsEqualTo(host.Find("Thread 2").Bounds.Bottom);
    }

    // A tab strip gives a selected item its own fill: written after Fill, PreserveSelectionFill(false) lost it
    // and the row kept the selection colour with no warning. The fill set while the selection fill was kept applies
    // once it's turned off, in either order.
    [Test]
    public async Task AFillBeforeTurningOffTheSelectionFillStillApplies()
    {
        var ui = new Ui<PickMsg>();
        ui.Reset(400, 300);
        var mine = new ColorF(0.2f, 0.4f, 0.6f, 1);
        var hover = new ColorF(0.3f, 0.5f, 0.7f, 1);
        Element<PickMsg> after = ui.Box().PreserveSelectionFill().Fill(mine).HoverFill(hover)
            .PreserveSelectionFill(false);
        Element<PickMsg> before = ui.Box().PreserveSelectionFill().PreserveSelectionFill(false).Fill(mine);
        Element<PickMsg> kept = ui.Box().Fill(ColorF.White).PreserveSelectionFill().Fill(mine);
        await Assert.That(ui.Items[after.Index].Paint.Fill).IsEqualTo(mine);
        await Assert.That(ui.Items[after.Index].Paint.HoverFill).IsEqualTo(hover);
        await Assert.That(ui.Items[before.Index].Paint.Fill).IsEqualTo(mine);
        await Assert.That(ui.Items[kept.Index].Paint.Fill).IsEqualTo(ColorF.White);
    }

    // Growing across a row counted as growing down it too, which left the list no height of its own.
    [Test]
    public async Task AListGrowingAcrossARowKeepsItsRowsHeight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new GrowingListApp(), new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        RectF list = host.Find("Towns").Bounds;
        await Assert.That(list.Height).IsGreaterThan(60).Because("three rows");
        await Assert.That(list.Width).IsGreaterThan(250).Because("it grows across the row");
    }
}

internal sealed partial class GrowingListApp : App
{
    protected override void Render()
    {
        using (Row().ItemsStart())
        {
            Text("Town");
            using (ListBox(label: "Towns").Grow())
            {
                for (int town = 0; town < 3; town++)
                {
                    using (ListItem(town == 0, PickCommand, id: town))
                    {
                        Text($"Town {town}");
                    }
                }
            }
        }
    }

    [Command]
    private void Pick()
    {
    }
}
