using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A document's source field and a button that goes back to it where it was left, as switching tabs does: ScrollTo
// its offset, then Focus it.
internal sealed partial class ReturnToSourceApp : ComponentApp
{
    public readonly TextEditor Source = new() { Multiline = true };
    public float Offset;

    protected override void Render()
    {
        Root.Pad(16).Gap(12);
        Button("Back", BackCommand);
        TextField(Source, "Source", id: "source").Size(300, 118).Label("Source");
    }

    [Command]
    private void Back()
    {
        ScrollTo("source", Offset);
        Focus("source");
    }
}

public class FocusKeepsScrollTests
{
    // Focusing a field shows its caret, but a scroll asked for in the same command is what was asked: the field
    // stays where ScrollTo put it, though its caret is further down.
    [Test]
    public async Task ScrollToThenFocusLeavesTheFieldWhereItWasScrolled()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReturnToSourceApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 260, Fonts = fonts });
        host.Settle();
        string line = "A line of the document long enough to wrap once it reaches the edge of the field. ";
        host.TypeInto("Source", string.Concat(Enumerable.Repeat(line, 10)));
        host.Settle();
        float bottom = app.ScrollOffsetOf("source").Y;
        await Assert.That(bottom).IsGreaterThan(40);

        app.Offset = 24;
        host.Focus("Back", Role.Button);
        host.Settle();
        host.Click("Back", Role.Button);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Source");
        await Assert.That(app.ScrollOffsetOf("source").Y).IsEqualTo(24);
    }
}
