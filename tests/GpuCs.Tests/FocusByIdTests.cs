using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>What <c>Focus(id)</c> focuses: a row far down a list, and one of several elements with the id.</summary>
public sealed partial class FocusByIdTests
{
    // The button focused goes out of the list's window on the way: the focus isn't given to a row beside it, which
    // would bring that row into view and end the scroll there.
    [Test]
    [Arguments(Keys.F5, 8)]
    [Arguments(Keys.F6, 40)]
    [Arguments(Keys.F7, 150)]
    [Arguments(Keys.End, 999)]
    public async Task ARowFarDownAListIsScrolledToAndFocused(int key, int row)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new FarApp(), fonts);
        host.Settle();
        host.Key(Keys.Tab);
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 0");

        host.Key(key);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo($"Row {row}");

        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 0");
    }

    // A row's button deleted while focused still hands the focus to its neighbour.
    [Test]
    public async Task ARowDeletedGivesTheFocusToTheNext()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FarApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Key(Keys.Tab);
        app.DeleteFirst();
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 1");
    }

    // The bars of a chart, numbered as the names are, can't be focused: the name that comes in the next render is.
    [Test]
    public async Task AnElementThatCannotTakeTheFocusIsPassedOver()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = CommandTests.Open(new SharedApp(), fonts);
        host.Settle();
        host.Click("Rename", Role.Button);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Second");
    }

    private sealed partial class FarApp : App
    {
        private readonly List<int> _rows = [.. Enumerable.Range(0, 1000)];
        private int _on;

        public void DeleteFirst()
        {
            _rows.RemoveAt(0);
            Invalidate();
        }

        protected override void Render()
        {
            using (Container list = Column(id: "list", role: Role.List, label: "Names").Grow().MinHeight(0)
                .Virtualize(_rows.Count, 200)
                .OnKey(Keys.End, GoCommand(_rows.Count - 1))
                .OnKey(Keys.Home, GoCommand(0))
                .OnKey(Keys.F5, GoCommand(8))
                .OnKey(Keys.F6, GoCommand(40))
                .OnKey(Keys.F7, GoCommand(150)))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    using (Row(id: _rows[row]).Height(200))
                    {
                        Button($"Row {_rows[row]}", GoCommand(row), id: 100_000 + _rows[row])
                            .TabIndex(row == _on ? 0 : -1);
                    }
                }
            }
        }

        [Command]
        private void Go(int row)
        {
            _on = row;
            ScrollToRow("list", row);
            Focus(100_000 + row);
        }
    }

    private sealed partial class SharedApp : App
    {
        private readonly TextEditor _name = new("Second");
        private bool _renaming;

        protected override void Render()
        {
            Button("Rename", RenameCommand);
            using (Row(id: "bars").Decorative())
            {
                for (int bar = 0; bar < 5; bar++)
                {
                    Box(id: 100 + bar).Size(4, 20).Fill(Colors.Accent);
                }
            }

            Button("First", RenameCommand, id: 100);
            if (_renaming)
            {
                TextField(_name, id: "rename", label: "Name").OnKey(Keys.Enter, DoneCommand);
            }
            else
            {
                Button("Second", RenameCommand, id: 101);
            }
        }

        [Command]
        private void Rename()
        {
            _renaming = true;
            Focus("rename");
        }

        [Command]
        private void Done()
        {
            _renaming = false;
            Focus(101);
        }
    }
}
