using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// Every way a control gets its name and description: Label, LabelledBy, placeholder, tooltip, DescribedBy,
/// Description.
/// </summary>
internal sealed class NamingApp : App<SMsg>
{
    private readonly SliderState _a = new(0, 10, 1, step: 1), _b = new(0, 10, 2, step: 1), _c = new(0, 10, 3, step: 1);
    private readonly TextEditor _name = new(), _search = new();

    protected override void Render()
    {
        Root.Pad(8).Gap(4);
        // Two copies of one component: both use the key "label", and each slider finds the one in its own row.
        using (Row().Id(1).Gap(4))
        {
            Text("Volume").Id("label");
            Slider(_a, new SMsg(Act.Volume)).Id(1).Width(80).LabelledBy("label");
        }

        using (Row().Id(2).Gap(4))
        {
            Text("Zoom").Id("label");
            Slider(_b, new SMsg(Act.Volume)).Id(1).Width(80).LabelledBy("label");
        }

        Slider(_c, new SMsg(Act.Volume)).Id(3).Width(80).LabelledBy("label").Label("Explicit"); // Label wins
        Text("Full name").Id("name");
        TextField(_name, "e.g. Ada").Id(4).Width(120).LabelledBy("name"); // beats the placeholder
        TextField(_search, "Search").Id(5).Width(120);                    // placeholder is the fallback name
        Box().Id(6).Size(20, 20).OnClick(new SMsg(Act.Save)).Tooltip("Delete"); // icon button: tooltip names it
        Text("Help").Id(7).Tooltip("Opens the manual");                          // tooltip describes it
        Text("Save").Id(8).OnClick(new SMsg(Act.Save)).DescribedBy("hint");
        Text("Writes to disk").Id("hint");
        Text("Go").Id(9).OnClick(new SMsg(Act.Save)).Description("Starts the run");
        Box().Id(10).Size(20, 20).OnClick(new SMsg(Act.Save));                   // nothing to say: unnamed
    }

    protected override void Update(UiContext ui, SMsg message) { }
}

public class AccessibleNameTests
{
    private static HeadlessHost Host(FontLibrary fonts) =>
        new(new NamingApp(), new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });

    private static SemanticNode ByKey(IReadOnlyList<SemanticNode> nodes, int key, Role role)
    {
        foreach (SemanticNode node in nodes)
        {
            if (node.Key == key && node.Role == role)
            {
                return node;
            }
        }

        throw new InvalidOperationException($"no {role} with key {key}");
    }

    private static SemanticNode ById(IReadOnlyList<SemanticNode> nodes, int id)
    {
        foreach (SemanticNode node in nodes)
        {
            if (node.VisualId == id)
            {
                return node;
            }
        }

        throw new InvalidOperationException($"no node #{id}");
    }

    [Test]
    public async Task LabelledByFindsTheNearestKeyAndLabelStillWins()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(fonts);
        host.Settle();
        var nodes = host.Semantics();

        SemanticNode volume = nodes.First(node => node.Role == Role.Slider);
        SemanticNode zoom = nodes.Where(node => node.Role == Role.Slider).Skip(1).First();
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
        await Assert.That(host.Dump()).Contains("button \"Go\" description=\"Starts the run\" focusable id=9");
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
        await Assert.That(host.Dump()).Contains("button unnamed focusable id=10");

        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("names\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output.ToString()).Contains("1 control(s) with no name");
        await Assert.That(output.ToString()).Contains("id=10");

        // The settings screen names everything, so the same check passes there.
        using var settings = new HeadlessHost(new SettingsApp(),
            new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });
        output = new StringWriter();
        await Assert.That(HeadlessScript.Execute(settings, new StringReader("names\n"), output, interactive: false))
            .IsEqualTo(0);
    }

    // A shot of a group of cards found nothing when the cards were unnamed columns titled by bold text. A card
    // (a column with a fill or border) is named by bold one-line text first in it, and any container by a first child
    // with Role.Heading; a plain column with bold text first, or a title with nothing under it, names nothing, nor
    // does a heading with only a button pinned over it (a link to copy, shown on hover), which named a group
    // with the heading's words, heard twice.
    [Test]
    public async Task ACardIsNamedByItsTitle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            Theme theme = ui.Theme;
            using (ui.Column().Id(1).Pad(20).Gap(12))
            {
                using (ui.Column().Id(1).Pad(16).Gap(8).Fill(theme.Surface).Border(1, theme.Border))
                {
                    ui.Text("Ingredients").Id(1).Bold();
                    ui.Text("Flour, 200 g").Id(2);
                }

                using (ui.Column().Id(2).Gap(8))
                {
                    ui.Text("Method").Id(1).FontSize(18).Role(Role.Heading);
                    ui.Text("Mix and bake").Id(2);
                }

                using (ui.Column().Id(3).Gap(8))
                {
                    ui.Text("Notes").Id(1).Bold();
                    ui.Text("None yet").Id(2);
                }

                using (ui.Column().Id(4).Pad(16).Fill(theme.Surface))
                {
                    ui.Text("Alone").Id(1).Bold();
                }

                using (ui.Column().Id(5).PadEnd(30))
                {
                    ui.Text("Lists and tables").Id(1).Role(Role.Heading);
                    using (ui.Row().Id(2).Pin(Align.End, Align.Center).ShowOnHover())
                    {
                        ui.Button("Copy heading link", Msg.Toggle).Id(1);
                    }
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 500, Fonts = fonts });
        host.Settle();
        SemanticNode card = host.Find("Ingredients", Role.Group);
        await Assert.That(card.Bounds.Height).IsGreaterThan(host.Find("Ingredients", Role.Text).Bounds.Height + 20);
        await Assert.That(host.Find("Method", Role.Group).Bounds.Height).IsGreaterThan(40);
        int untitled = host.Semantics()
            .Count(node => node.Role == Role.Group && node.Name is "Notes" or "Alone" or "Lists and tables");
        await Assert.That(untitled)
            .IsEqualTo(0);

        SkipUndrawn.RequireDrawing();
        var output = new StringWriter();
        string png = Path.Combine(Path.GetTempPath(), $"cushtyui-card-{Environment.ProcessId}.png");
        int code = HeadlessScript.Execute(host, new StringReader($"shot {png} \"Ingredients\" group\n"), output,
            interactive: false);
        await Assert.That(code).IsEqualTo(0);
        File.Delete(png);
    }

    // HeadingLevel(2) on text set a level a screen reader never heard: only Role.Heading reported one. It makes the
    // text a heading at that level, as h2 does.
    [Test]
    public async Task AHeadingLevelMakesAHeading()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16).Gap(8);
            ui.Text("Installation").Id(1).HeadingLevel(2);
            ui.Text("Run the installer.").Id(2);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        SemanticNode heading = host.Find("Installation", Role.Heading);
        await Assert.That(heading.Level).IsEqualTo(2);
        await Assert.That(host.Check()).IsEmpty();
    }
}
