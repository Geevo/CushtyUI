using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// Editor tabs, each with a close button inside it, and a list of options, each with a remove button inside it.
internal sealed partial class NestedControlsApp : App
{
    private static readonly string[] Files = ["Program.cs", "Page.cs"];
    public int Picked;
    public int Closed = -1;
    public int Removed = -1;

    protected override void Render()
    {
        Root.Pad(16).Gap(12);
        using (Row(role: Role.TabList, label: "Files").Gap(4))
        {
            for (int file = 0; file < Files.Length; file++)
            {
                bool picked = file == Picked;
                using (Row(id: file).Gap(6).ItemsCenter().Pad(6).OnClick(PickCommand(file)).Role(Role.Tab, picked))
                {
                    Text(Files[file]);
                    Button("x", CloseCommand(file), id: 1).Label($"Close {Files[file]}");
                }
            }
        }

        using (Column(role: Role.List, label: "People").Gap(4))
        {
            using (Row().Gap(6).ItemsCenter().Pad(6).OnClick(PickCommand(0)).Role(Role.Option, false))
            {
                Text("Ada");
                Button("Remove", RemoveCommand(0));
            }
        }
    }

    [Command]
    private void Pick(int file) => Picked = file;

    [Command]
    private void Close(int file) => Closed = file;

    [Command]
    private void Remove(int person) => Removed = person;
}

// A board's cards as options, one with an editor in it and one with a slider.
internal sealed partial class EditedCardApp : App
{
    public readonly RichTextState Note = new();
    private readonly SliderState _size = new();

    protected override void Render()
    {
        Root.Pad(16).Gap(12);
        using (Column(role: Role.ListBox, label: "Cards").Gap(4))
        {
            using (Column(id: 1, role: Role.Option, label: "First").Height(80))
            {
                RichTextEditor(Note, ChangedCommand, ChangedCommand, id: "note", label: "Note").Grow();
            }

            using (Column(id: 2, role: Role.Option, label: "Second").Height(80))
            {
                Slider(_size, ChangedCommand, label: "Size");
            }
        }
    }

    [Command]
    private void Changed()
    {
    }
}

public class NestedControlsTests
{
    // An editor in an option had the focus and took the keys, but was in no screen reader's tree, and a script's
    // type said nothing had focus.
    [Test]
    public async Task AnEditorOrASliderInsideAnOptionIsInTheTreeUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new EditedCardApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();

        SemanticNode editor = host.Click("Note");
        host.Settle();
        await Assert.That(host.Semantics()[editor.Parent].Name).IsEqualTo("First");
        await Assert.That(host.Focused?.Name).IsEqualTo("Note");
        host.Type("Tea");
        await Assert.That(app.Note.ToPlainText().Trim()).IsEqualTo("Tea");

        SemanticNode slider = host.Find("Size", Role.Slider);
        await Assert.That(host.Semantics()[slider.Parent].Name).IsEqualTo("Second");
    }

    // A control inside a tab or an option is its own control to a screen reader: it appears under the tab, named on
    // its own and clicked on its own, and the tab's name is its own words without the button's.
    [Test]
    public async Task AButtonInsideATabOrAnOptionIsInTheTreeUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NestedControlsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();

        IReadOnlyList<SemanticNode> nodes = host.Semantics();
        SemanticNode tab = host.Find("Page.cs", Role.Tab);
        SemanticNode close = host.Find("Close Page.cs", Role.Button);
        await Assert.That(tab.Name).IsEqualTo("Page.cs");
        await Assert.That(nodes[close.Parent]).IsEqualTo(tab);

        SemanticNode option = host.Find("Ada", Role.Option);
        SemanticNode remove = host.Find("Remove", Role.Button);
        await Assert.That(option.Name).IsEqualTo("Ada");
        await Assert.That(nodes[remove.Parent]).IsEqualTo(option);

        host.Click("Close Page.cs", Role.Button);
        await Assert.That(app.Closed).IsEqualTo(1);
        await Assert.That(app.Picked).IsEqualTo(0);
        host.Click("Remove", Role.Button);
        await Assert.That(app.Removed).IsEqualTo(0);
        await Assert.That(host.Check().Count).IsEqualTo(0).Because(string.Join("\n", host.Check()));
    }
}
