using GpuCs.Desktop;
using GpuCs.Platform.Uia;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// UI Automation's providers, read as a client would, off Windows too: the bridge is made over a headless app's
// windows and its providers called directly (WindowsUiaTests drives a real client on Windows).
public class UiaBridgeTests
{
    private static UiaBridge Bridge(HeadlessHost host)
    {
        var bridge = new UiaBridge((ISemanticTree)host.WindowActions, host.WindowActions, _ => -1, static () => { });
        bridge.Refresh(force: true);
        return bridge;
    }

    private static int IdOf(UiaBridge bridge, Role role)
    {
        foreach (SemanticNode node in bridge.Current.Nodes)
        {
            if (node.Role == role)
            {
                return node.VisualId;
            }
        }

        return -1;
    }

    // The bridge kept a provider for each element a client read until it was disposed, and each replacement of a
    // button is an element of its own: after 300 the cache held 300 for a tree of two. A gone element's provider is
    // let go as the tree is read again.
    [Test]
    public async Task TheProvidersOfGoneElementsAreLetGo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int version = 0;
        var app = new SceneApp(ui => ui.Button(Msg.Toggle, "Save").Key(version));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        using UiaBridge bridge = Bridge(host);
        const int Replacements = 300;
        for (int replacement = 0; replacement < Replacements; replacement++)
        {
            version++;
            app.Invalidate();
            host.Settle();
            bridge.Refresh(force: true);
            UiaElement button = bridge.Element(IdOf(bridge, Role.Button));
            await Assert.That(button).IsNotNull();
        }

        await Assert.That(bridge.ProviderCount).IsLessThanOrEqualTo(bridge.Current.Nodes.Length);
    }

    // RangeValue read a slider's value from its text, so one shown as "62 %" was 0: the tree gives the number.
    [Test]
    public async Task ASlidersRangeValueIsItsNumberNotItsText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var volume = new SliderState(0, 100, 62, step: 1);
        var app = new SceneApp(ui => ui.Slider(volume, Msg.Inner).Key(1).Width(200).Label("Volume").ValueText("62 %"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        using UiaBridge bridge = Bridge(host);
        var range = (IRangeValueProvider)bridge.Element(IdOf(bridge, Role.Slider));
        await Assert.That(range.GetValue()).IsEqualTo(62);
        await Assert.That(range.GetMaximum()).IsEqualTo(100);
    }

    // A number field's bounds went through a float, so 1000000.01 to 1000000.03 was 1000000 to 1000000 though the
    // field held 1000000.02. They're given as they are.
    [Test]
    public async Task ANumberFieldsRangeKeepsItsPlaces()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var amount = new NumberState(1_000_000.02, 1_000_000.01, 1_000_000.03, 0.01, decimals: 2);
        var app = new SceneApp(ui => ui.NumberField(amount, Msg.Inner).Key(1).Width(200).Label("Amount"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        SemanticNode field = host.Find("Amount", Role.SpinButton);
        double min = field.Min;
        double max = field.Max;
        double step = field.Step;
        await Assert.That(min).IsEqualTo(1_000_000.01);
        await Assert.That(max).IsEqualTo(1_000_000.03);
        await Assert.That(step).IsEqualTo(0.01);
        using UiaBridge bridge = Bridge(host);
        var range = (IRangeValueProvider)bridge.Element(IdOf(bridge, Role.SpinButton));
        await Assert.That(range.GetMinimum()).IsEqualTo(1_000_000.01);
        await Assert.That(range.GetMaximum()).IsEqualTo(1_000_000.03);
    }

    // A window's root first asked for through another element (a focus query reaching a child window's button,
    // which asks for its fragment root) before its window had said it was its root was given a plain provider,
    // kept, with no fragment-root interface. A node with no parent is a root however it's first asked for.
    [Test]
    public async Task AWindowsRootIsAFragmentRootHoweverItsFirstAskedFor()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new OneButtonMainApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Title = "Main", Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Click("Open Preview", Role.Button);
        host.Settle();
        using UiaBridge bridge = Bridge(host);
        SemanticNode[] nodes = bridge.Current.Nodes;
        int button = Array.FindIndex(nodes, node => node.Name == "Preview" && node.Role == Role.Button);
        int frame = Array.FindIndex(nodes, node => node.Name == "Preview" && node.Parent < 0);
        IRawElementProviderFragmentRoot? root = bridge.Element(nodes[button].VisualId).GetFragmentRoot();
        await Assert.That(root).IsNotNull();
        await Assert.That(ReferenceEquals(root, bridge.Element(nodes[frame].VisualId))).IsTrue();
    }

    // A number field's text being typed, "-", isn't a number yet, and RangeValue read it as 0, outside the field's
    // 10 to 100, while the field held 17. The tree gives the value it holds.
    [Test]
    public async Task ANumberFieldsDraftReadsAsTheValueItHolds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var amount = new NumberState(17, 10, 100, 1);
        var app = new SceneApp(ui => ui.NumberField(amount, Msg.Inner).Key(1).Width(200).Label("Amount"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        amount.Editor.SetText("-");
        app.Invalidate();
        host.Settle();
        await Assert.That(amount.Value).IsEqualTo(17);
        using UiaBridge bridge = Bridge(host);
        var range = (IRangeValueProvider)bridge.Element(IdOf(bridge, Role.SpinButton));
        await Assert.That(range.GetValue()).IsEqualTo(17);
    }
}
