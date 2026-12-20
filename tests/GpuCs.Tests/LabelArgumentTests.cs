using System.Numerics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A name with a value in it given in the call, label: $"Remove {name}", is formatted into the render's text as
// .Label($"...") chained after it is: the same name, and nothing allocated, a name that changes each render (a count)
// too. A call whose own text is formatted too keeps its text and its name apart, in either order, and a plain string,
// null or none still name it as before.
public class LabelArgumentTests
{
    [Test]
    public async Task ALabelWithValuesInItNamesTheElement()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LabelArgumentApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();

        await Assert.That(host.Find("Remove Ada", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Remove Grace", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Close", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Add pear to the list", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Removed 0 times from 2 people", Role.None)).IsNotNull();
        await Assert.That(host.Find("Keep the pear", Role.Button)).IsNotNull();
        await Assert.That(host.Find("Unnamed", Role.Button)).IsNotNull();

        // The text formatted before the label (and after it, the arguments named out of order) is its own.
        string tree = host.ElementDump();
        await Assert.That(tree).Contains("\"Add pear\"");
        await Assert.That(tree).Contains("\"0 removed\"");
        await Assert.That(tree).Contains("\"Keep pear\"");
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task ALabelWithValuesInItAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LabelArgumentApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        SemanticNode ada = host.Find("Remove Ada", Role.Button);
        var centre = new Vector2(ada.Bounds.X + (ada.Bounds.Width / 2), ada.Bounds.Y + (ada.Bounds.Height / 2));
        void Round()
        {
            host.Click(centre.X, centre.Y);
            host.Settle();
        }

        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                Round();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(app.Removed).IsEqualTo(20);
        await Assert.That(host.ElementDump()).Contains("\"20 removed\"");
        await Assert.That(host.Find("Removed 20 times from 2 people", Role.None)).IsNotNull();
        await Allocations.AssertNone(bytes);
    }
}

internal sealed partial class LabelArgumentApp : App
{
    private static readonly string[] People = ["Ada", "Grace"];
    private readonly string _fruit = "pear";

    public int Removed { get; private set; }

    [Command]
    private void Remove(int person) => Removed++;

    [Command]
    private void Add()
    {
    }

    protected override void Render()
    {
        using (Column().Gap(8).Pad(8))
        {
            for (int person = 0; person < People.Length; person++)
            {
                Button(GpuCs.UI.Icons.Close, RemoveCommand(person), id: person, label: $"Remove {People[person]}");
            }

            Button(GpuCs.UI.Icons.Close, AddCommand, label: "Close");
            Button($"Add {_fruit}", AddCommand, label: $"Add {_fruit} to the list");
            Text($"{Removed} removed", label: $"Removed {Removed} times from {People.Length} people");
            Button(label: $"Keep the {_fruit}", text: $"Keep {_fruit}", click: AddCommand);
            Button("Unnamed", AddCommand, label: null);
        }
    }
}
