using CushtyUI.Hosting;
using CushtyUI.Platform.Uia;
using CushtyUI.Text;

namespace CushtyUI.Tests;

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

    private static int IdOf(UiaBridge bridge, string name, Role role)
    {
        SemanticNode[] nodes = bridge.Current.Nodes;
        int found = Array.FindIndex(nodes, node => node.Name == name && node.Role == role);
        return nodes[found].VisualId;
    }

    // The row a cell is in, as the bridge gives it.
    private static int RowOf(UiaBridge bridge, string cell)
    {
        SemanticNode[] nodes = bridge.Current.Nodes;
        int index = Array.FindIndex(nodes, node => node.Name == cell && node.Role == Role.TableCell);
        while (nodes[index].Role != Role.TableRow)
        {
            index = nodes[index].Parent;
        }

        return nodes[index].VisualId;
    }

    // The bridge kept a provider for each element a client read until it was disposed, and each replacement of a
    // button is an element of its own: after 300 the cache held 300 for a tree of two. A gone element's provider is
    // let go as the tree is read again.
    [Test]
    public async Task TheProvidersOfGoneElementsAreLetGo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int version = 0;
        var app = new SceneApp(ui => ui.Button("Save", Msg.Toggle).Id(version));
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
        var app = new SceneApp(ui => ui.Slider(volume, Msg.Inner).Id(1).Width(200).Label("Volume").ValueText("62 %"));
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
        var app = new SceneApp(ui => ui.NumberField(amount, Msg.Inner).Id(1).Width(200).Label("Amount"));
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
        var app = new SceneApp(ui => ui.NumberField(amount, Msg.Inner).Id(1).Width(200).Label("Amount"));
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

    // AddToSelection on a table's row ran a plain click, so with row 0 selected, adding row 1 left only row 1, and
    // RemoveFromSelection did nothing. A row joins or leaves the selection, the rest kept, as Ctrl+click does.
    [Test]
    public async Task ATableRowJoinsAndLeavesTheSelection()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts, Render = false });
        host.Settle();
        app.TableState.Select(0);
        app.Invalidate();
        host.Settle();
        using UiaBridge bridge = Bridge(host);
        var second = (ISelectionItemProvider)bridge.Element(RowOf(bridge, TableApp.Name(1)));
        second.AddToSelection();
        bridge.Pump();
        host.Settle();
        await Assert.That(app.TableState.IsSelected(0)).IsTrue();
        await Assert.That(app.TableState.IsSelected(1)).IsTrue();
        second.RemoveFromSelection();
        bridge.Pump();
        host.Settle();
        await Assert.That(app.TableState.IsSelected(0)).IsTrue();
        await Assert.That(app.TableState.IsSelected(1)).IsFalse();
    }

    private static readonly SelectOption[] Sizes = ["Small", "Medium", "Large"];
    private static readonly string[] Fruits = ["Apple", "Banana", "Cherry"];

    // A select and a combo box said they expand and collapse, but Expand left both closed and Collapse left an open
    // select open, and closed they read as leaves though they have options.
    [Test]
    public async Task ADropdownExpandsAndCollapses()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var size = new SelectState(0);
        var fruit = new ComboState();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Gap(8))
            {
                ui.Select(size, Sizes, Msg.Inner, id: 1, label: "Size").Width(200);
                ui.ComboBox(fruit, Fruits, Msg.Inner, "Fruit", id: 2, label: "Fruit").Width(200);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        using UiaBridge bridge = Bridge(host);
        var select = (IExpandCollapseProvider)bridge.Element(IdOf(bridge, "Size", Role.ComboBox));
        var combo = (IExpandCollapseProvider)bridge.Element(IdOf(bridge, "Fruit", Role.ComboBox));
        const int Collapsed = 0;
        const int Expanded = 1;
        await Assert.That(select.GetExpandCollapseState()).IsEqualTo(Collapsed);
        await Assert.That(combo.GetExpandCollapseState()).IsEqualTo(Collapsed);
        select.Expand();
        bridge.Pump();
        host.Settle();
        bridge.Refresh(force: true);
        await Assert.That(size.IsOpen).IsTrue();
        await Assert.That(select.GetExpandCollapseState()).IsEqualTo(Expanded);
        select.Collapse();
        bridge.Pump();
        host.Settle();
        await Assert.That(size.IsOpen).IsFalse();
        combo.Expand();
        bridge.Pump();
        host.Settle();
        bridge.Refresh(force: true);
        await Assert.That(fruit.IsOpen).IsTrue();
        await Assert.That(combo.GetExpandCollapseState()).IsEqualTo(Expanded);
        combo.Collapse();
        bridge.Pump();
        host.Settle();
        await Assert.That(fruit.IsOpen).IsFalse();
    }

    // An expander's header is a button the tree says is expandable, but ExpandCollapse was for combo boxes, tree
    // items and menu items only, so a client couldn't read whether it was open.
    [Test]
    public async Task AnExpandersHeaderSaysWhetherItsOpen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        var app = new SceneApp(ui =>
        {
            using (ui.Expander("More", open, Msg.Toggle).Id(1))
            {
                ui.Text("Inside").Id(1);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        using UiaBridge bridge = Bridge(host);
        UiaElement header = bridge.Element(IdOf(bridge, "More", Role.Button));
        var expander = header.GetPatternProvider(UiaNative.PatternExpandCollapse) as IExpandCollapseProvider;
        await Assert.That(expander).IsNotNull();
        await Assert.That(expander!.GetExpandCollapseState()).IsEqualTo(0);
        open = true;
        app.Invalidate();
        host.Settle();
        bridge.Refresh(force: true);
        await Assert.That(expander.GetExpandCollapseState()).IsEqualTo(1);
    }

    // A menu's item that is one choice of several: a menu item to a client, selected while it is the one picked.
    [Test]
    public async Task AMenusChoiceIsAMenuItemThatIsSelectedOrNot()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column(id: 1).Absolute(20, 20).Size(80, 28))
            using (ui.Menu().OnDismiss(Msg.None))
            {
                ui.MenuCheck("Dark", true, Msg.Toggle, role: Role.RadioMenuItem);
                ui.MenuCheck("Light", false, Msg.Toggle, role: Role.RadioMenuItem);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        using UiaBridge bridge = Bridge(host);
        await Assert.That(IsSelected("Dark")).IsTrue();
        await Assert.That(IsSelected("Light")).IsFalse();

        bool IsSelected(string name)
        {
            UiaElement item = bridge.Element(IdOf(bridge, name, Role.RadioMenuItem));
            return ((ISelectionItemProvider)item.GetPatternProvider(UiaNative.PatternSelectionItem)!).GetIsSelected();
        }
    }

    // Words given without a number were dropped.
    [Test]
    public async Task ValueTextAloneIsRead()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Box().Id(1).Size(100, 20).Role(Role.Image).Label("Rating")
            .ValueText("3 of 5 stars"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Rating").Value).IsEqualTo("3 of 5 stars");
    }
}
