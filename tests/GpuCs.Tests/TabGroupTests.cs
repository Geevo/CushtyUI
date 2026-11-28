using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A panel's tab indices order the panel's own stops: its TabIndex(1) goes first in the panel, not first on the page,
/// and the panel takes its place in the page's order as one stop.
/// </summary>
public class TabGroupTests
{
    [Test]
    public async Task TabIndexesInsideAGroupOrderOnlyItsOwnStops()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new TabGroupPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 480, Height = 200, Fonts = fonts });
        host.Settle();
        var order = new List<string?>();
        for (int i = 0; i < 6; i++)
        {
            host.Key(Keys.Tab);
            order.Add(FocusedName(host));
        }

        // Late's 1 is the page's; the panel's 1 and 2 are the panel's, which sits at Start's level, after it.
        await Assert.That(string.Join(", ", order)).IsEqualTo("Late, Start, Panel one, Panel two, Panel plain, Late");
        var back = new List<string?>();
        for (int i = 0; i < 5; i++)
        {
            host.Key(Keys.Tab, KeyModifiers.Shift);
            back.Add(FocusedName(host));
        }

        await Assert.That(string.Join(", ", back)).IsEqualTo("Panel plain, Panel two, Panel one, Start, Late");
    }

    [Test]
    public async Task AGroupsOwnIndexPlacesItInThePage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new TabGroupPage { PanelIndex = 2 };
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 480, Height = 200, Fonts = fonts });
        host.Settle();
        var order = new List<string?>();
        for (int i = 0; i < 5; i++)
        {
            host.Key(Keys.Tab);
            order.Add(FocusedName(host));
        }

        await Assert.That(string.Join(", ", order)).IsEqualTo("Late, Panel one, Panel two, Panel plain, Start");
    }

    // Focusable(false) keeps a box that takes a click out of the focus: Tab passes it, and a click on it runs its
    // command without focusing it, as a click handler on a web page's nav (a crumb bar's room between its crumbs).
    [Test]
    public async Task AClickableBoxMadeUnfocusableIsNoTabStop()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new UnfocusableClickPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 480, Height = 200, Fonts = fonts });
        host.Settle();
        var order = new List<string?>();
        for (int i = 0; i < 3; i++)
        {
            host.Key(Keys.Tab);
            order.Add(FocusedName(host));
        }

        await Assert.That(string.Join(", ", order)).IsEqualTo("First, Last, First");
        await Assert.That(host.Find("Location").Is(SemanticState.Focusable)).IsFalse();

        host.Click("Location");
        host.Settle();
        await Assert.That(page.Clicks).IsEqualTo(1);
        await Assert.That(host.Find("Location").Is(SemanticState.Focused)).IsFalse();
    }

    private static string? FocusedName(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Is(SemanticState.Focused))
            {
                return node.Name;
            }
        }

        return null;
    }
}

internal sealed class TabGroupPage : UiApp
{
    public int PanelIndex;

    protected override void Render(Ui<Command> ui)
    {
        ui.Root.Padding(10).Gap(10).Direction(Axis.Row);
        Stop(ui, "Start").Focusable();
        using (ui.Column().Key("Panel").Gap(4).TabGroup(PanelIndex).Begin())
        {
            Stop(ui, "Panel two").TabIndex(2);
            Stop(ui, "Panel plain").Focusable();
            Stop(ui, "Panel one").TabIndex(1);
        }

        Stop(ui, "Late").TabIndex(1);
    }

    private static Element<Command> Stop(Ui<Command> ui, string name) =>
        ui.Box().Key(name).Size(80, 24).Fill(ui.Theme.Surface).Label(name).Role(Role.Group);
}

internal sealed class UnfocusableClickPage : UiApp<int>
{
    public int Clicks;

    protected override void Render(Ui<int> ui)
    {
        ui.Root.Padding(10).Gap(10).Direction(Axis.Row);
        ui.Text("First").Key(1).Padding(8).OnClick(0);
        ui.Box().Key(2).Size(120, 32).Fill(ui.Theme.Surface).Label("Location").OnClick(1).Focusable(false);
        ui.Text("Last").Key(3).Padding(8).OnClick(0);
    }

    protected override void Update(UiContext ctx, int msg)
    {
        if (msg == 1)
        {
            Clicks++;
        }
    }
}
