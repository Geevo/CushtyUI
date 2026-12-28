using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

public class MenuTests
{
    private static readonly VectorPath Plus = VectorPath.Parse("M12 5v14M5 12h14")
        .WithStroke(2, LineCap.Round, LineJoin.Round);

    // An open menu: an item with an icon and a shortcut, an item with neither icon, a check item, and a submenu with
    // an icon.
    private sealed class IconMenuApp(bool icons) : App<Msg>
    {
        public ElementTree<Msg> AppTree => Tree;
        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Column().Id(1).Absolute(20, 20).Size(80, 28))
            using (Menu().Id(2).OnDismiss(Msg.None))
            {
                MenuItem("New", Msg.Toggle, new KeyChord(Keys.N, KeyModifiers.Ctrl), icons ? Plus : null).Id(1);
                MenuItem("Quit", Msg.Remove, new KeyChord(Keys.Q, KeyModifiers.Ctrl)).Id(2);
                MenuCheck("Wrap lines", true, Msg.Inner,
                    new KeyChord(Keys.W, KeyModifiers.Ctrl | KeyModifiers.Shift)).Id(3);
                using (SubMenu("Theme", false, Msg.Toggle, icons ? Plus : null).Id(4))
                {
                }
            }
        }
        protected override void Update(UiContext ui, Msg message) { }
    }

    // Enter goes to a dialog's button from a radio button or a checkbox in it; in a menu there is none to go to.
    [Test]
    [Arguments(Role.RadioButton)]
    [Arguments(Role.Checkbox)]
    [Arguments(Role.CheckMenuItem)]
    [Arguments(Role.RadioMenuItem)]
    public async Task EnterPicksACheckedItemOfAMenuWhateverItsRole(Role role)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int picked = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column(id: 1).Absolute(20, 20).Size(80, 28))
            using (ui.Menu().OnDismiss(Msg.None))
            {
                ui.MenuCheck("Dark", false, Msg.Toggle).Role(role, false);
            }
        }, message => picked += message == Msg.Toggle ? 1 : 0);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        host.Focus("Dark", role);
        host.Key(Keys.Enter);
        await Assert.That(picked).IsEqualTo(1);
    }

    // A role given in the call left the item unchecked, whatever it was given.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AMenuItemKeepsItsCheckWithARoleGivenInTheCall(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column(id: 1).Absolute(20, 20).Size(80, 28))
            using (ui.Menu().OnDismiss(Msg.None))
            {
                ui.MenuCheck("Dark", dark, Msg.Toggle, role: Role.RadioMenuItem);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        SemanticNode item = host.Find("Dark", Role.RadioMenuItem);
        await Assert.That(item.Is(SemanticState.Checked)).IsEqualTo(dark);
        var said = new StringWriter();
        HeadlessScript.Execute(
            host, new StringReader("actions \"Dark\" radiomenuitem\n"), said, interactive: false);
        await Assert.That(said.ToString()).Contains("click, Space or Enter");
    }

    private static RectF At(HeadlessHost host, IconMenuApp app, int visual)
    {
        host.Compositor.TryGetBounds(visual, host.Now, out RectF bounds);
        return bounds;
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AMenuLinesUpItsLabelsAndShortcutsWithAndWithoutIcons(bool icons)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new IconMenuApp(icons);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        ElementTree<Msg> tree = app.AppTree;
        int menu = tree.FindChild(tree.FindChild(ElementTree<Msg>.RootVisualId, 1), 2);
        int newItem = tree.FindChild(menu, 1), quit = tree.FindChild(menu, 2), wrap = tree.FindChild(menu, 3),
            theme = tree.FindChild(menu, 4);

        // An item with an icon holds a row of the icon and the label; one without holds the label.
        int newLabel = icons ? tree.ChildAt(tree.ChildAt(newItem, 0), 1) : tree.ChildAt(newItem, 0);
        int themeLabel = icons ? tree.ChildAt(tree.ChildAt(theme, 0), 1) : tree.ChildAt(theme, 0);
        float x = At(host, app, newLabel).X;
        await Assert.That(At(host, app, tree.ChildAt(quit, 0)).X).IsEqualTo(x).Within(0.01f);
        await Assert.That(At(host, app, tree.ChildAt(wrap, 0)).X).IsEqualTo(x).Within(0.01f);
        await Assert.That(At(host, app, themeLabel).X).IsEqualTo(x).Within(0.01f);
        if (icons)
        {
            await Assert.That(x - At(host, app, newItem).X).IsGreaterThan(30f); // past the icon
        }
        else
        {
            await Assert.That(x - At(host, app, newItem).X).IsLessThan(14f);
        }

        // Every shortcut ends at one edge, the check item's too, whose check mark sits past it.
        float right = At(host, app, tree.ChildAt(wrap, 1)).Right;
        await Assert.That(At(host, app, tree.ChildAt(newItem, 1)).Right).IsEqualTo(right).Within(0.01f);
        await Assert.That(At(host, app, tree.ChildAt(quit, 1)).Right).IsEqualTo(right).Within(0.01f);

        // The icon is decoration: the item reads as its label.
        await Assert.That(host.Find("New", Role.MenuItem).Name).IsEqualTo("New");
        await Assert.That(host.Find("Theme", Role.MenuItem).Name).IsEqualTo("Theme");
    }

    [Test]
    public async Task AMenuOpenedFromTheKeyboardIsNavigatedWithArrowsAndTabAndGivesFocusBack()
    {
        var host = new ControlFixtures.Host();
        var app = new ControlFixtures.KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        void Key(int key, KeyModifiers mods = KeyModifiers.None)
        {
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = mods });
            app.OnEventsHandled(host.Ui);
            host.Frame();
        }

        int opener = ControlFixtures.Child(app.AppTree, 2);
        int Item(int item) => ControlFixtures.Child(app.AppTree, 2, 3, item);

        Key(Keys.Tab);
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(opener);
        Key(Keys.Enter);
        await Assert.That(app.Open).IsTrue();
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(Item(0)); // opened by keyboard: first item focused

        Key(Keys.Down);
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(Item(1));
        Key(Keys.Up);
        Key(Keys.Up); // wraps
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Home);
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(Item(0));
        Key(Keys.End);
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Tab); // Tab stays inside the menu
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(Item(0));
        Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(Item(4));
        Key(Keys.Up);
        Key(Keys.Enter); // picks item 3, which closes the menu
        await Assert.That(app.Picked).IsEqualTo(1);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(opener); // focus goes back to the opener

        Key(Keys.Enter);
        Key(Keys.Escape);
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(opener);
    }

    [Test]
    public async Task AMenuOpenedWithThePointerTakesFocusOnTheFirstArrowKey()
    {
        var host = new ControlFixtures.Host();
        var app = new ControlFixtures.KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        int openerId = ControlFixtures.Child(app.AppTree, 2);
        // the press focused the opener, quietly: no ring
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(openerId);

        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Down);
        host.Frame();
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(ControlFixtures.Child(app.AppTree, 2, 3, 0));
        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Up);
        host.Frame();
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(ControlFixtures.Child(app.AppTree, 2, 3, 4));

        host.Send(app, PlatformEventKind.KeyDown, 0, 0, Keys.Escape);
        host.Frame();
        await Assert.That(app.Open).IsFalse();
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(openerId); // back on the opener the press focused
    }

    // A pick with the pointer put the focus back on the menu's opener with the ring round it, which a
    // browser shows only when the menu was used from the keyboard.
    [Test]
    public async Task AMenuPickedFromWithThePointerGivesTheFocusBackWithoutTheRing()
    {
        var host = new ControlFixtures.Host();
        var app = new ControlFixtures.KeyMenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF opener = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2));
        host.Send(app, PlatformEventKind.PointerDown, opener.X + 10, opener.Y + 10);
        host.Send(app, PlatformEventKind.PointerUp, opener.X + 10, opener.Y + 10);
        host.Frame();
        await Assert.That(app.Open).IsTrue();
        RectF item = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2, 3, 1));
        host.Send(app, PlatformEventKind.PointerDown, item.X + 4, item.Y + 4);
        host.Send(app, PlatformEventKind.PointerUp, item.X + 4, item.Y + 4);
        host.Frame();
        await Assert.That(app.Picked).IsEqualTo(1);
        await Assert.That(app.Open).IsFalse();
        // back on the opener
        await Assert.That(app.AppTree.FocusedVisualId).IsEqualTo(ControlFixtures.Child(app.AppTree, 2));
        await Assert.That(app.AppTree.FocusRingShown).IsFalse();
    }
}
