using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Every way a control gets its name and description: Label, LabelledBy, placeholder, tooltip, DescribedBy, Description.</summary>
internal sealed class NamingApp : UiApp<SMsg>
{
    private readonly SliderState _a = new(0, 10, 1, step: 1), _b = new(0, 10, 2, step: 1), _c = new(0, 10, 3, step: 1);
    private readonly TextEditor _name = new(), _search = new();

    protected override void Render(Ui<SMsg> ui)
    {
        ui.Root.Padding(8).Gap(4);
        // Two copies of one component: both use the key "label", and each slider finds the one in its own row.
        using (ui.Row().Key(1).Gap(4).Begin())
        {
            ui.Text("Volume").Key("label");
            ui.Slider(_a, new SMsg(Act.Volume)).Key(1).Width(80).LabelledBy("label");
        }
        using (ui.Row().Key(2).Gap(4).Begin())
        {
            ui.Text("Zoom").Key("label");
            ui.Slider(_b, new SMsg(Act.Volume)).Key(1).Width(80).LabelledBy("label");
        }
        ui.Slider(_c, new SMsg(Act.Volume)).Key(3).Width(80).LabelledBy("label").Label("Explicit"); // Label wins
        ui.Text("Full name").Key("name");
        ui.TextField(_name, "e.g. Ada").Key(4).Width(120).LabelledBy("name"); // beats the placeholder
        ui.TextField(_search, "Search").Key(5).Width(120);                    // placeholder is the fallback name
        ui.Box().Key(6).Size(20, 20).OnClick(new SMsg(Act.Save)).Tooltip("Delete");         // icon button: tooltip names it
        ui.Text("Help").Key(7).Tooltip("Opens the manual");                                  // tooltip describes it
        ui.Text("Save").Key(8).OnClick(new SMsg(Act.Save)).DescribedBy("hint");
        ui.Text("Writes to disk").Key("hint");
        ui.Text("Go").Key(9).OnClick(new SMsg(Act.Save)).Description("Starts the run");
        ui.Box().Key(10).Size(20, 20).OnClick(new SMsg(Act.Save));                           // nothing to say: unnamed
    }

    protected override void Update(UiContext ui, SMsg m) { }
}

public class NamingTests
{
    private static HeadlessHost Host(FontLibrary fonts) =>
        new(new NamingApp(), new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });

    private static SemanticNode ByKey(IReadOnlyList<SemanticNode> nodes, int key, Role role)
    {
        foreach (SemanticNode n in nodes)
            if (n.Key == key && n.Role == role) return n;
        throw new InvalidOperationException($"no {role} with key {key}");
    }

    private static SemanticNode ById(IReadOnlyList<SemanticNode> nodes, int id)
    {
        foreach (SemanticNode n in nodes)
            if (n.VisualId == id) return n;
        throw new InvalidOperationException($"no node #{id}");
    }

    [Test]
    public async Task LabelledByFindsTheNearestKeyAndLabelStillWins()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(fonts);
        host.Settle();
        var nodes = host.Semantics();

        SemanticNode volume = nodes.Where(n => n.Role == Role.Slider).First();
        SemanticNode zoom = nodes.Where(n => n.Role == Role.Slider).Skip(1).First();
        await Assert.That(volume.Name).IsEqualTo("Volume");
        await Assert.That(zoom.Name).IsEqualTo("Zoom");
        await Assert.That(ById(nodes, volume.LabelledBy).Name).IsEqualTo("Volume");
        await Assert.That(ById(nodes, zoom.LabelledBy).Name).IsEqualTo("Zoom");
        await Assert.That(ById(nodes, zoom.LabelledBy).Role).IsEqualTo(Role.Text);

        await Assert.That(ByKey(nodes, 3, Role.Slider).Name).IsEqualTo("Explicit");
        await Assert.That(ByKey(nodes, 4, Role.TextField).Name).IsEqualTo("Full name");
        await Assert.That(ByKey(nodes, 5, Role.TextField).Name).IsEqualTo("Search");
        await Assert.That(ByKey(nodes, 5, Role.TextField).LabelledBy).IsEqualTo(0);
    }

    [Test]
    public async Task TooltipsDescriptionsAndDescribedBy()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(fonts);
        host.Settle();
        var nodes = host.Semantics();

        SemanticNode icon = ByKey(nodes, 6, Role.Button);
        await Assert.That(icon.Name).IsEqualTo("Delete");
        await Assert.That(icon.Description).IsEqualTo(""); // not said twice

        SemanticNode help = ByKey(nodes, 7, Role.Text);
        await Assert.That(help.Name).IsEqualTo("Help");
        await Assert.That(help.Description).IsEqualTo("Opens the manual");

        SemanticNode save = ByKey(nodes, 8, Role.Button);
        await Assert.That(save.Description).IsEqualTo("Writes to disk");
        await Assert.That(ById(nodes, save.DescribedBy).Name).IsEqualTo("Writes to disk");

        await Assert.That(ByKey(nodes, 9, Role.Button).Description).IsEqualTo("Starts the run");
        await Assert.That(host.Dump()).Contains("button \"Go\" description=\"Starts the run\" focusable key=9");
    }

    [Test]
    public async Task UnnamedControlsShowInTheDumpAndFailTheNamesCheck()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(fonts);
        host.Settle();

        List<SemanticNode> unnamed = Semantics.FindUnnamed(host.Semantics());
        await Assert.That(unnamed.Count).IsEqualTo(1);
        await Assert.That(unnamed[0].Key).IsEqualTo(10);
        await Assert.That(host.Dump()).Contains("button unnamed focusable key=10");

        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("names\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output.ToString()).Contains("1 control(s) with no name");
        await Assert.That(output.ToString()).Contains("key=10");

        // The settings screen names everything, so the same check passes there.
        using var settings = new HeadlessHost(new SettingsApp(), new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });
        output = new StringWriter();
        await Assert.That(HeadlessScript.Execute(settings, new StringReader("names\n"), output, interactive: false)).IsEqualTo(0);
    }
}
