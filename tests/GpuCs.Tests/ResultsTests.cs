using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A search over fifty things, more than its list shows; under 500 px wide it lists fewer, and while it waits, none.
internal sealed partial class FindApp : App
{
    public readonly TextEditor Query = new();
    public readonly ResultsState Found = new();
    public readonly List<int> Items = [.. Enumerable.Range(0, 50)];
    public int Opened = -1;
    public int Narrow = 2;
    public bool Waiting;
    public int Disabled = -1;
    public bool AllDisabled;

    protected override void Render()
    {
        using (Content("Find").Pad(12))
        using (Results(Found).Grow().Gap(8))
        {
            SearchField(Query, "Find").OnChange(FindCommand);
            int shown = ByWidth(500, Narrow, Items.Count);
            if (Waiting)
            {
                shown = 0;
            }

            using (ResultList(label: "Found").Grow().ScrollY())
            {
                for (int i = 0; i < shown; i++)
                {
                    int item = Items[i];
                    bool disabled = AllDisabled || item == Disabled;
                    Result(Found, $"Item {item}", OpenCommand(item), id: item).Disabled(disabled);
                }
            }
        }
    }

    [Command]
    private void Find()
    {
    }

    [Command]
    private void Open(int item) => Opened = item;
}

public class ResultsTests
{
    private static HeadlessHost Open(FindApp app, FontLibrary fonts, int height = 400)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = height, Fonts = fonts });
        host.Settle();
        host.Click("Find", Role.TextField);
        host.Type("i");
        host.Settle();
        return host;
    }

    private static SemanticNode? Lit(HeadlessHost host) =>
        host.Semantics().FirstOrDefault(node => node.Role == Role.Option && node.Is(SemanticState.Selected));

    private static bool InView(HeadlessHost host, SemanticNode option)
    {
        SemanticNode list = host.Find("Found", Role.ListBox);
        return option.Bounds.Y >= list.Bounds.Y - 0.5f && option.Bounds.Bottom <= list.Bounds.Bottom + 0.5f;
    }

    // Typing lights the first result: scrolled away by Page Down, it's brought back into view, as the keys do.
    [Test]
    public async Task TypingLightsTheFirstResultInView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp();
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.PageDown);
        host.Key(Keys.PageDown);
        host.Key(Keys.PageDown);
        host.Settle();
        host.Type("t");
        host.Settle();

        SemanticNode lit = Lit(host)!;
        await Assert.That(lit.Name).IsEqualTo("Item 0");
        await Assert.That(InView(host, lit)).IsTrue().Because($"lit at {lit.Bounds}");

        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(0);
    }

    // Fewer results than the one lit: the last is lit, and Enter takes the one lit.
    [Test]
    public async Task FewerResultsLightTheLastAndEnterTakesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp();
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 3");

        host.Resize(400, 400);
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 1");

        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(1);
    }

    // Fewer results than the one lit in a smaller window, the last of them below the list: it's lit and brought into
    // view.
    [Test]
    public async Task FewerResultsBringTheLastLitIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp { Narrow = 23 };
        using HeadlessHost host = Open(app, fonts, height: 900);
        host.Key(Keys.PageDown);
        host.Key(Keys.PageDown);
        host.Key(Keys.PageDown);
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 24");

        host.Resize(400, 400);
        host.Settle();
        SemanticNode lit = Lit(host)!;
        await Assert.That(lit.Name).IsEqualTo("Item 22");
        await Assert.That(InView(host, lit)).IsTrue().Because($"lit at {lit.Bounds}");
    }

    // Results that come after the typing, none listed while the search runs: the first is lit when they come.
    [Test]
    public async Task ResultsThatComeLaterLightTheFirst()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp { Waiting = true };
        using HeadlessHost host = Open(app, fonts);
        await Assert.That(Lit(host)).IsNull();

        app.Waiting = false;
        app.Invalidate();
        host.Pump();
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 0");

        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(0);
    }

    // A search that waits before it runs: the old results stay as it's typed, go while it runs, and the new come.
    // The first of the new is lit, as typing asked.
    [Test]
    public async Task ResultsAfterADebouncedSearchLightTheFirst()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp();
        using HeadlessHost host = Open(app, fonts);
        host.Type("t");
        host.Settle();
        app.Waiting = true;
        app.Invalidate();
        host.Pump();
        host.Settle();
        app.Waiting = false;
        app.Invalidate();
        host.Pump();
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 0");

        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(0);
    }

    // A result that can't be taken is passed over: typing lights the first that can, and the keys go round it.
    [Test]
    public async Task ADisabledResultIsNeverLit()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp { Disabled = 0 };
        using HeadlessHost host = Open(app, fonts);
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 1");

        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 1");

        app.Disabled = 2;
        app.Invalidate();
        host.Pump();
        host.Settle();
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 3");
    }

    // New results put straight in place of the old, the old one's first disabled so its second was lit: the new
    // first is lit, as typing asked, not the one in the old one's place.
    [Test]
    public async Task ResultsReplacedInPlaceLightTheNewFirst()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp { Disabled = 0 };
        using HeadlessHost host = Open(app, fonts);
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 1");

        for (int i = 0; i < app.Items.Count; i++)
        {
            app.Items[i] += 100;
        }

        app.Invalidate();
        host.Pump();
        host.Settle();
        await Assert.That(Lit(host)?.Name).IsEqualTo("Item 100");
    }

    // Down with no result that can be taken lights none and leaves typing's wish: the first lit when there is one.
    [Test]
    public async Task DownWithNoneToTakeKeepsTheFirstWanted()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp { AllDisabled = true };
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(Lit(host)).IsNull();

        app.AllDisabled = false;
        app.Invalidate();
        host.Pump();
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(0);
    }

    // The results put in another order with one lit: what Enter takes is the one lit, whichever it is now.
    [Test]
    public async Task ReorderedResultsEnterTakesTheOneLit()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FindApp();
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Settle();
        app.Items.Reverse();
        app.Invalidate();
        host.Pump();
        host.Settle();

        SemanticNode lit = Lit(host)!;
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(lit.Name).IsEqualTo($"Item {app.Opened}");
    }
}
