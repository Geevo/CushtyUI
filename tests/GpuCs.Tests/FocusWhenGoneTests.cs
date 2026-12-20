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

public class FocusWhenGoneTests
{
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
}
