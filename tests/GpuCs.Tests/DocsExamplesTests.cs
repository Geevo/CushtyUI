using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// What docs/reference.md says of asking before a window closes, typing with no field, the keys held at a click and
// one text in two editors, written as it writes them.
internal sealed partial class DocsApp : App
{
    private readonly TextState _typed = new();
    public readonly CodeEditorState Code = new(string.Join('\n', Enumerable.Range(1, 200)), "cs");
    public string Typed = "";
    public KeyModifiers Held;
    public bool Unsaved = true;
    public bool Closed;
    private bool _asksToClose;

    public float ScrolledTo(string id) => ScrollOffsetOf(id).Y;

    public override bool OnCloseRequested(UiContext ui, CloseReason reason)
    {
        _asksToClose = Unsaved;
        return !Unsaved;
    }

    public override void OnClosed(UiContext ui)
    {
        Closed = true;
    }

    protected override void Render()
    {
        Box(id: "terminal", role: Role.Group, label: "Terminal").Size(100, 40).Focusable()
            .OnText(_typed, TypeTextCommand);
        Button("Row", PickCommand);
        using (Row().Height(200).Gap(8))
        {
            CodeEditor(Code, id: "left", label: "Left").Share();
            CodeEditor(Code, id: "right", label: "Right").Share();
        }

        if (_asksToClose)
        {
            Confirm("Discard your changes?", "They aren't saved.", "Discard", DiscardCommand, KeepCommand,
                ButtonKind.Destructive);
        }
    }

    [Command]
    private void Discard() => CloseWindow();

    [Command]
    private void Keep() => _asksToClose = false;

    [Command]
    private void TypeText() => Typed += _typed.Text.ToString();

    [Command]
    private void Pick() => Held = Modifiers;
}

public class DocsExamplesTests
{
    [Test]
    public async Task UnsavedWorkIsAskedAboutBeforeTheWindowCloses()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DocsApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.RequestClose();
        host.Settle();
        host.Key(Keys.Enter); // Cancel, as Discard can't be undone
        host.Settle();
        await Assert.That(host.Semantics().Any(node => node.Name == "Discard")).IsFalse();
        await Assert.That(app.Closed).IsFalse();

        host.RequestClose();
        host.Settle();
        host.Click("Discard", Role.Button);
        await Assert.That(app.Closed).IsTrue();
    }

    [Test]
    public async Task TypingWithNoFieldAndTheKeysHeldAtAClickAreHeard()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DocsApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Focus("Terminal", Role.Group);
        host.Type("ls");
        string said = HeadlessScriptTests.Run(host, "click \"Row\" button shift");

        await Assert.That(said).DoesNotContain("error:");
        await Assert.That(app.Typed).IsEqualTo("ls");
        await Assert.That(app.Held).IsEqualTo(KeyModifiers.Shift);
    }

    [Test]
    public async Task TwoEditorsOfOneStateShareItsTextAndScrollAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DocsApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        HeadlessScriptTests.Run(host, "scroll \"Left\" 300");
        await Assert.That(app.ScrolledTo("left")).IsGreaterThan(100);
        await Assert.That(app.ScrolledTo("right")).IsEqualTo(0);

        host.Click("Right", Role.TextField);
        host.Key(Keys.Home, KeyModifiers.Ctrl);
        host.Type("x");
        await Assert.That(app.Code.Editor.Value).StartsWith("x1\n2");
        await Assert.That(host.Find("Left", Role.TextField).Value).StartsWith("x1");
    }
}
