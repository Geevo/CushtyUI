using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A source editor that indents on Tab and outdents on Shift+Tab, and a plain field in a column that binds Tab.
internal sealed partial class TabBindingApp : ComponentApp
{
    private readonly TextEditor _source = new() { Multiline = true };
    private readonly TextEditor _plain = new();

    public int Indents { get; private set; }

    public int Outdents { get; private set; }

    public int ColumnTabs { get; private set; }

    public bool TabMoves { get; set; }

    public ElementTree<Command> AppTree => Tree;

    [Command]
    private void Indent() => Indents++;

    [Command]
    private void Outdent() => Outdents++;

    [Command]
    private void ColumnTab() => ColumnTabs++;

    [Command]
    private void Done()
    {
    }

    protected override void Render()
    {
        Root.Pad(20).Gap(8).Fill(Colors.Background);
        TextField(_source, "Markdown", label: "Source")
            .Height(120)
            .OnKey(Keys.Tab, TabMoves ? null : IndentCommand)
            .OnKey(Keys.Tab, KeyModifiers.Shift, OutdentCommand);
        using (Column().OnKey(Keys.Tab, ColumnTabCommand))
        {
            TextField(_plain, "Plain", label: "Plain");
        }

        Button("Done", DoneCommand);
    }
}

// Tab moves the focus past every binding but the focused element's own: an editor that binds Tab keeps it, to indent.
public class TabBindingTests
{
    private static HeadlessHost Open(FontLibrary fonts, TabBindingApp app)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task AFieldThatBindsTabAndShiftTabKeepsThemAndTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TabBindingApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Source");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Indents).IsEqualTo(1);
        await Assert.That(host.Focused?.Name).IsEqualTo("Source");
        await Assert.That(app.AppTree.FocusRingShown).IsFalse(); // a Tab that moved no focus rings nothing

        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(app.Outdents).IsEqualTo(1);
        await Assert.That(host.Focused?.Name).IsEqualTo("Source");
    }

    [Test]
    public async Task TabUnboundMovesTheFocusAgain()
    {
        // The way out of the trap: the app unbinds Tab, as Ctrl+M does in VS Code.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TabBindingApp { TabMoves = true };
        using HeadlessHost host = Open(fonts, app);
        host.Click("Source");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.Indents).IsEqualTo(0);
        await Assert.That(host.Focused?.Name).IsEqualTo("Plain");
    }

    [Test]
    public async Task ATabBoundAroundTheFocusedFieldStillMovesTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TabBindingApp();
        using HeadlessHost host = Open(fonts, app);
        host.Click("Plain");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(app.ColumnTabs).IsEqualTo(0);
        await Assert.That(host.Focused?.Name).IsEqualTo("Done");
    }
}
