using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// Rows, each with its own remove button, as a list of things to do has.
internal sealed partial class ChoresApp : App
{
    public readonly List<(int Id, string Name)> Chores = [(1, "Dishes"), (2, "Laundry"), (3, "Bins"), (4, "Plants")];

    protected override void Render()
    {
        using (Content("Chores").Pad(12).Gap(8))
        {
            Button("Add", AddCommand);
            using (Column().Gap(4))
            {
                foreach ((int id, string name) in Chores)
                {
                    using (Row(id: id).Gap(8).ItemsCenter())
                    {
                        Text(name).Grow();
                        Button("Remove", RemoveCommand(id)).Label($"Remove {name}");
                    }
                }
            }
        }
    }

    [Command]
    private void Add() => Chores.Add((Chores.Count + 10, "More"));

    [Command]
    private void Remove(int id) => Chores.RemoveAll(chore => chore.Id == id);
}

// The same rows keyed by Guid, as a database's rows often are: id: chore.Id takes it with no string made.
internal sealed partial class GuidChoresApp : App
{
    public readonly List<(Guid Id, string Name)> Chores =
        [(Guid.NewGuid(), "Dishes"), (Guid.NewGuid(), "Laundry"), (Guid.NewGuid(), "Bins")];

    protected override void Render()
    {
        using (Content("Chores").Pad(12).Gap(8))
        {
            foreach ((Guid id, string name) in Chores)
            {
                using (Row(id: id).Gap(8).ItemsCenter())
                {
                    Text(name).Grow();
                    Button("Done", DoneCommand(name)).Label($"Done {name}");
                }
            }
        }
    }

    [Command]
    private void Done(string name) => Chores.RemoveAll(chore => chore.Name == name);
}

// One Guid used everywhere an id goes: a row's id, a field's LabelledBy, Focus, FocusIsIn and ScrollIntoView.
internal sealed partial class GuidEverywhereApp : App
{
    public readonly Guid[] Rows = [.. Enumerable.Range(0, 40).Select(_ => Guid.NewGuid())];
    public readonly Guid Title = Guid.NewGuid();
    public readonly TextEditor Note = new();
    public bool InLast;

    protected override void Render()
    {
        using (Content("Rows").Pad(12).Gap(8))
        {
            Text("Note", id: Title);
            TextField(Note, "").LabelledBy(Title);
            using (Column(id: "rows").Height(200).ScrollY().Gap(4))
            {
                for (int row = 0; row < Rows.Length; row++)
                {
                    Button("Open", OpenCommand(row), id: Rows[row]).Label("Row");
                }
            }
        }
    }

    [Command]
    private void Open(int row) => InLast = FocusIsIn(Rows[row]);

    public void FocusLast()
    {
        Focus(Rows[^1]);
        ScrollIntoView(Rows[^1]);
    }
}

// Rows deleted through a question, the usual way to delete: what asked is gone by the time the dialog closes.
internal sealed partial class AskedChoresApp : App
{
    public readonly List<string> Chores = ["Dishes", "Laundry", "Bins"];
    public readonly TableState ChoreRows = new(new TableColumn("Chore", 200));
    public bool InTable;
    private string? _asked;

    protected override void Render()
    {
        using (Content("Chores").Pad(12).Gap(8))
        {
            Button("First in the window", CancelCommand);
            if (InTable)
            {
                using Container table = Table(ChoreRows, Chores.Count, OpenCommand, id: "table", label: "Chores");
                foreach (int row in table.RowsOnScreen)
                {
                    using (TableRow(ChoreRows, row, id: Chores[row]))
                    {
                        Text(Chores[row]);
                    }
                }
            }
            else
            {
                foreach (string chore in Chores)
                {
                    Button(chore, AskCommand(chore), id: chore);
                }
            }

            if (_asked != null)
            {
                Confirm("Delete it?", "It can't be undone.", "Delete", DeleteCommand, CancelCommand);
            }
        }
    }

    public void FocusTable() => Focus("table");

    [Command]
    private void Open()
    {
        if (ChoreRows.Action == TableAction.Activate)
        {
            _asked = Chores[ChoreRows.Target];
        }
    }

    [Command]
    private void Ask(string chore) => _asked = chore;

    [Command]
    private void Cancel() => _asked = null;

    [Command]
    private void Delete()
    {
        Chores.Remove(_asked!);
        _asked = null;
    }
}

public class FocusWhenGoneTests
{
    // The focus went to the window's first control: the dialog had nowhere to give it back to.
    [Test]
    [Arguments("Laundry", "Bins")]
    [Arguments("Bins", "Laundry")]
    public async Task DeletedThroughADialogTheFocusGoesToTheNextOne(string deleted, string next)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AskedChoresApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click(deleted, Role.Button);
        host.Settle();
        host.Click("Delete", Role.Button);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo(next);

        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo(next); // still there, so it goes back to it
    }

    [Test]
    [Arguments(0, "Laundry")]
    [Arguments(2, "Laundry")]
    public async Task ATablesRowDeletedThroughADialogLeavesTheFocusInTheTable(int row, string next)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AskedChoresApp { InTable = true };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        app.FocusTable();
        host.Settle();
        await Assert.That(FocusedRow(host)).IsEqualTo("Dishes");
        for (int i = 0; i < row; i++)
        {
            host.Key(Keys.Down);
            host.Settle();
        }

        host.Key(Keys.Enter);
        host.Settle();
        host.Click("Delete", Role.Button);
        host.Settle();
        await Assert.That(app.Chores.Count).IsEqualTo(2);
        await Assert.That(FocusedRow(host)).IsEqualTo(next);
    }

    // The words in the row the focus is on; a row has no name of its own.
    private static string? FocusedRow(HeadlessHost host)
    {
        SemanticNode[] page = [.. host.Semantics()];
        return page
            .Where(cell => cell.Role == Role.TableCell && page[cell.Parent].Is(SemanticState.Focused))
            .Select(cell => cell.Name)
            .FirstOrDefault();
    }

    // A Guid that's an element's id finds it in every call that takes an id, as a string or a number does.
    [Test]
    public async Task AGuidIdWorksInEveryCallThatTakesAnId()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GuidEverywhereApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Note", Role.TextField).Role).IsEqualTo(Role.TextField);

        app.FocusLast();
        host.Settle();
        SemanticNode last = host.Focused!;
        await Assert.That(last.Bounds.Bottom).IsLessThanOrEqualTo(300f);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.InLast).IsTrue();
        await Assert.That(app.BoundsOf(app.Rows[^1])).IsEqualTo(last.Bounds);
    }

    // Rows keyed by Guid keep their own state when one before them goes: the focus stays on its row's button.
    [Test]
    public async Task RowsKeyedByGuidKeepTheirFocusWhenOneBeforeGoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GuidChoresApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Focus("Done Laundry", Role.Button);
        host.Settle();
        app.Chores.RemoveAt(0);
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Done Laundry");
        await Assert.That(ElementIds.Of(app.Chores[0].Id)).IsNotEqualTo(ElementIds.Of(app.Chores[1].Id));
    }

    // A row removed with its own button: the focus goes to the next row's button, not back to the top of the window,
    // and from the last row to the one before.
    [Test]
    public async Task TheFocusGoesToTheNextRowAndFromTheLastToTheOneBefore()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChoresApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();

        host.Focus("Remove Laundry", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Remove Bins");

        host.Focus("Remove Plants", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Remove Bins");
    }

    // The part of the window with the focus is another at this width: the focus goes to a control of the new one, not
    // to the title bar's Close, where Enter would shut the window.
    [Test]
    public async Task FocusLostAsTheLayoutChangesStaysOffTheWindowsButtons()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new TitledApp(),
            new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts, Frame = WindowFrame.Custom });
        host.Settle();
        host.Click("Wide", Role.Button);
        host.Settle();
        host.Resize(350, 300);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Narrow");
    }
}

// A title bar of the app's own over a page laid out in two ways.
internal sealed partial class TitledApp : App
{
    protected override void Render()
    {
        using (TitleBar())
        {
            Text("Titled").Grow();
            WindowButtons();
        }

        if (Below(400))
        {
            using (Row().Pad(20))
            {
                Text("A row");
                Button("Narrow", NoneCommand);
            }
        }
        else
        {
            using (Column().Pad(20))
            {
                Button("Wide", NoneCommand);
            }
        }
    }

    [Command]
    private void None()
    {
    }
}
