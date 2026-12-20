using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A search over fifty things, more than its list shows; under 500 px wide it lists two.
internal sealed partial class FindApp : App
{
    public readonly TextEditor Query = new();
    public readonly ResultsState Found = new();
    public readonly List<int> Items = [.. Enumerable.Range(0, 50)];
    public int Opened = -1;

    protected override void Render()
    {
        using (Content("Find").Pad(12))
        using (Results(Found).Grow().Gap(8))
        {
            SearchField(Query, "Find").OnChange(FindCommand);
            int shown = Below(500) ? 2 : Items.Count;
            using (ResultList(label: "Found").Grow().ScrollY())
            {
                for (int i = 0; i < shown; i++)
                {
                    int item = Items[i];
                    Result(Found, $"Item {item}", OpenCommand(item), id: item);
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
    private static HeadlessHost Open(FindApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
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
        host.Resize(601, 400);
        host.Settle();

        SemanticNode lit = Lit(host)!;
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(lit.Name).IsEqualTo($"Item {app.Opened}");
    }
}
